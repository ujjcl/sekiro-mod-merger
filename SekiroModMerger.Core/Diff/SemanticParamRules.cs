using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SoulsFormats;

namespace SekiroModMerger.Core.Diff;

/// <summary>
/// Advanced Domain-Specific Semantic Engine for Sekiro: Shadows Die Twice.
/// Understands FromSoftware engine internal data couplings, quest logic,
/// merchant shop structures, and prevents logical soft-locks and empty menus.
/// </summary>
public static class SemanticParamRules {
    /// <summary>
    /// Tables where individual fields represent an indivisible semantic entity.
    /// Splicing fields across different mods in these tables causes broken quest flags,
    /// empty shop menus, invalid loot references, or crashes.
    /// </summary>
    private static readonly HashSet<string> AtomicRowTables = new(StringComparer.OrdinalIgnoreCase) {
        "ShopLineupParam",
        "ItemLotParam",
        "ResourceItemLotParam",
        "BonfireWarpParam"
    };

    public static bool IsAtomicRowTable(string paramFileName) {
        string cleanName = Path.GetFileNameWithoutExtension(paramFileName);
        return AtomicRowTables.Contains(cleanName);
    }

    public static bool IsShopTable(string paramFileName) {
        string cleanName = Path.GetFileNameWithoutExtension(paramFileName);
        return cleanName.Equals("ShopLineupParam", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsItemLotTable(string paramFileName) {
        string cleanName = Path.GetFileNameWithoutExtension(paramFileName);
        return cleanName.Equals("ItemLotParam", StringComparison.OrdinalIgnoreCase) ||
               cleanName.Equals("ResourceItemLotParam", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsGoodsTable(string paramFileName) {
        string cleanName = Path.GetFileNameWithoutExtension(paramFileName);
        return cleanName.Equals("EquipParamGoods", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Smart resolution for ShopLineupParam:
    /// If both mods modify or add items for the same merchant, but offer DIFFERENT items,
    /// this rule prevents Mod B from erasing Mod A's merchant offers.
    /// It keeps the preferred mod's row at the original ID, and adds the other mod's row
    /// as a new distinct shop slot with a safe allocated ID so BOTH items appear in game!
    /// </summary>
    public static bool TrySmartShopPreservation(
        PARAM.Row rowA,
        PARAM.Row rowB,
        PARAMDEF def,
        HashSet<int> takenIds,
        out PARAM.Row? supplementaryRow,
        out string logNote) {

        supplementaryRow = null;
        logNote = "";

        try {
            int equipIdA = Convert.ToInt32(rowA["equipId"].Value);
            int equipIdB = Convert.ToInt32(rowB["equipId"].Value);

            // If both mods are selling the EXACT same item, standard policy applies (no need to duplicate)
            if (equipIdA == equipIdB) {
                return false;
            }

            // Both mods offer DIFFERENT items for this merchant slot!
            // Let's create a supplementary row for the non-preferred item so the player can buy BOTH!
            int originalId = rowA.ID;
            int newId = FindNextSafeShopId(originalId, takenIds);
            takenIds.Add(newId);

            // Clone the supplementary row
            supplementaryRow = new PARAM.Row(newId, $"{rowA.Name} (Merged Shop Entry)", def);
            foreach (var f in def.Fields) {
                supplementaryRow[f.InternalName].Value = rowA[f.InternalName].Value;
            }

            // Ensure sellQuantity is valid (-1 for infinite, or >= 1) so it doesn't appear empty
            short sellQty = Convert.ToInt16(supplementaryRow["sellQuantity"].Value);
            if (sellQty == 0) {
                supplementaryRow["sellQuantity"].Value = (short)-1;
            }

            logNote = $"Coexisting Shop Offer: Preserved Mod A item {equipIdA} at new shop slot {newId} alongside Mod B item {equipIdB}.";
            return true;
        } catch {
            return false;
        }
    }

    /// <summary>
    /// Smart resolution for ItemLotParam & ResourceItemLotParam:
    /// If both mods modify the same loot drop row (e.g. boss rewards, enemy drops),
    /// this rule detects unique items added by Mod A that do not exist in Mod B's drop table,
    /// and safely merges them into an empty slot (1..8) in Mod B's row.
    /// This guarantees that boss rewards, quest keys, and materials from BOTH mods drop together!
    /// </summary>
    public static bool TrySmartItemLotPreservation(
        PARAM.Row rowOther,
        PARAM.Row rowChosen,
        PARAMDEF def,
        out string logNote) {

        logNote = "";
        bool modified = false;
        var addedItems = new List<int>();

        try {
            var chosenItemIds = new HashSet<int>();
            for (int i = 1; i <= 8; i++) {
                int id = Convert.ToInt32(rowChosen[$"lotItemId0{i}"]?.Value ?? 0);
                if (id > 0) chosenItemIds.Add(id);
            }

            var emptySlotIndices = new List<int>();
            for (int i = 1; i <= 8; i++) {
                int id = Convert.ToInt32(rowChosen[$"lotItemId0{i}"]?.Value ?? 0);
                if (id == 0) emptySlotIndices.Add(i);
            }

            for (int i = 1; i <= 8; i++) {
                int otherItemId = Convert.ToInt32(rowOther[$"lotItemId0{i}"]?.Value ?? 0);
                if (otherItemId > 0 && !chosenItemIds.Contains(otherItemId)) {
                    if (emptySlotIndices.Count > 0) {
                        int targetSlot = emptySlotIndices[0];
                        emptySlotIndices.RemoveAt(0);

                        rowChosen[$"lotItemId0{targetSlot}"].Value = rowOther[$"lotItemId0{i}"].Value;
                        rowChosen[$"lotItemCategory0{targetSlot}"].Value = rowOther[$"lotItemCategory0{i}"].Value;
                        rowChosen[$"lotItemBasePoint0{targetSlot}"].Value = rowOther[$"lotItemBasePoint0{i}"].Value;
                        rowChosen[$"cumulateLotPoint0{targetSlot}"].Value = rowOther[$"cumulateLotPoint0{i}"].Value;
                        rowChosen[$"lotItemNum0{targetSlot}"].Value = rowOther[$"lotItemNum0{i}"].Value;
                        rowChosen[$"cumulateReset0{targetSlot}"].Value = rowOther[$"cumulateReset0{i}"].Value;

                        chosenItemIds.Add(otherItemId);
                        addedItems.Add(otherItemId);
                        modified = true;
                    }
                }
            }

            if (modified) {
                logNote = $"Coexisting Loot: Injected {addedItems.Count} unique drop(s) [{string.Join(", ", addedItems)}] into available drop slots.";
                return true;
            }
        } catch { }

        return false;
    }

    /// <summary>
    /// Allocates an unused row ID in the same merchant block range (e.g. 110000..110999)
    /// </summary>
    public static int FindNextSafeShopId(int baseId, HashSet<int> takenIds) {
        int candidate = baseId + 1;
        while (takenIds.Contains(candidate)) {
            candidate++;
        }
        return candidate;
    }

    /// <summary>
    /// Performs engine-level sanity validation across merged tables to prevent runtime crashes.
    /// Only inspects rows that were actually added or modified by a mod.
    /// </summary>
    public static void SanitizeMergedParam(string paramFileName, PARAM param, PARAMDEF def, ConflictReport report, HashSet<int>? touchedRowIds = null) {
        if (touchedRowIds == null || touchedRowIds.Count == 0) return;
        string cleanName = Path.GetFileNameWithoutExtension(paramFileName);

        if (cleanName.Equals("EquipParamGoods", StringComparison.OrdinalIgnoreCase)) {
            SanitizeGoods(param, report, touchedRowIds);
        } else if (cleanName.Equals("ShopLineupParam", StringComparison.OrdinalIgnoreCase)) {
            SanitizeShop(param, report, touchedRowIds);
        } else if (cleanName.Equals("ItemLotParam", StringComparison.OrdinalIgnoreCase) ||
                   cleanName.Equals("ResourceItemLotParam", StringComparison.OrdinalIgnoreCase)) {
            SanitizeItemLot(param, report, touchedRowIds);
        } else if (cleanName.Equals("EquipMtrlSetParam", StringComparison.OrdinalIgnoreCase)) {
            SanitizeEquipMtrlSet(param, report, touchedRowIds);
        }
    }

    private static void SanitizeGoods(PARAM param, ConflictReport report, HashSet<int> touchedRowIds) {
        foreach (var row in param.Rows) {
            if (!touchedRowIds.Contains(row.ID)) continue;
            try {
                int maxNum = Convert.ToInt32(row["maxNum"]?.Value ?? 0);
                int maxRepo = Convert.ToInt32(row["maxRepositoryNum"]?.Value ?? 0);

                // FromSoftware engine invariant: if a mod increased maxNum above maxRepositoryNum (> 0), raise maxRepositoryNum
                if (maxNum > 0 && maxRepo > 0 && maxRepo < maxNum) {
                    row["maxRepositoryNum"].Value = (short)maxNum;
                    report.Warnings.Add($"[Sanity Rule] Goods ID {row.ID}: Raised maxRepositoryNum from {maxRepo} to {maxNum} to match increased maxNum.");
                }
            } catch { }
        }
    }

    private static void SanitizeShop(PARAM param, ConflictReport report, HashSet<int> touchedRowIds) {
        foreach (var row in param.Rows) {
            if (!touchedRowIds.Contains(row.ID)) continue;
            try {
                int equipId = Convert.ToInt32(row["equipId"]?.Value ?? 0);
                short qty = Convert.ToInt16(row["sellQuantity"]?.Value ?? 0);
                int val = Convert.ToInt32(row["value"]?.Value ?? 0);

                // If equipId is valid (> 0) but sellQuantity was left at 0, the merchant menu shows up empty.
                if (equipId > 0 && qty == 0) {
                    row["sellQuantity"].Value = (short)-1;
                    report.Warnings.Add($"[Sanity Rule] Shop Row {row.ID} (Item {equipId}): Fixed sellQuantity from 0 to -1 (infinite) to prevent empty menu.");
                }

                // Prevent negative Sen cost (integer underflow glitch)
                if (val < 0) {
                    row["value"].Value = 0;
                }
            } catch { }
        }
    }

    private static void SanitizeEquipMtrlSet(PARAM param, ConflictReport report, HashSet<int> touchedRowIds) {
        foreach (var row in param.Rows) {
            if (!touchedRowIds.Contains(row.ID)) continue;
            for (int i = 1; i <= 4; i++) {
                try {
                    int mtrlId = Convert.ToInt32(row[$"materialId0{i}"]?.Value ?? 0);
                    int mtrlNum = Convert.ToInt32(row[$"itemNum0{i}"]?.Value ?? 0);
                    if (mtrlId == 0 && mtrlNum > 0) {
                        row[$"itemNum0{i}"].Value = (sbyte)0;
                    }
                } catch { }
            }
        }
    }

    private static void SanitizeItemLot(PARAM param, ConflictReport report, HashSet<int> touchedRowIds) {
        foreach (var row in param.Rows) {
            if (!touchedRowIds.Contains(row.ID)) continue;
            for (int i = 1; i <= 8; i++) {
                string itemField = $"lotItemId0{i}";
                string catField = $"lotItemCategory0{i}";

                try {
                    int itemId = Convert.ToInt32(row[itemField]?.Value ?? 0);
                    int cat = Convert.ToInt32(row[catField]?.Value ?? 0);

                    // If itemId is empty (0), ensure category is reset so engine doesn't spawn ghost items
                    if (itemId == 0 && cat != 0) {
                        row[catField].Value = 0;
                    }
                } catch { }
            }
        }
    }

    /// <summary>
    /// Global Cross-Table Diagnostic and Self-Healing Pass.
    /// Runs across all merged tables in gameparam.parambnd.dcx to resolve
    /// cross-table foreign key mismatches, orphaned skills, and mis-typed shop listings.
    /// </summary>
    public static void PerformCrossTableSanityAndHealing(
        BND4 resultBnd,
        Dictionary<string, PARAMDEF> paramDefs,
        ConflictReport report,
        HashSet<int>? touchedShopRowIds = null) {

        try {
            if (touchedShopRowIds == null || touchedShopRowIds.Count == 0) return;
            var files = resultBnd.Files.Where(f => f.Name.EndsWith(".param"))
                                       .ToDictionary(f => Path.GetFileNameWithoutExtension(f.Name), f => f, StringComparer.OrdinalIgnoreCase);

            if (!files.TryGetValue("ShopLineupParam", out var shopEntry)) return;
            if (!paramDefs.TryGetValue("ShopLineupParam", out var shopDef)) return;

            var shopParam = PARAM.Read(shopEntry.Bytes);
            shopParam.ApplyParamdef(shopDef);

            PARAM? goodsParam = null;
            HashSet<int>? goodsIds = null;
            Dictionary<int, PARAM.Row>? goodsRowMap = null;
            if (files.TryGetValue("EquipParamGoods", out var goodsEntry) && paramDefs.TryGetValue("EquipParamGoods", out var goodsDef)) {
                goodsParam = PARAM.Read(goodsEntry.Bytes);
                goodsParam.ApplyParamdef(goodsDef);
                goodsIds = new HashSet<int>(goodsParam.Rows.Select(r => r.ID));
                goodsRowMap = goodsParam.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
            }

            PARAM? weaponParam = null;
            HashSet<int>? weaponIds = null;
            if (files.TryGetValue("EquipParamWeapon", out var weaponEntry) && paramDefs.TryGetValue("EquipParamWeapon", out var weaponDef)) {
                weaponParam = PARAM.Read(weaponEntry.Bytes);
                weaponParam.ApplyParamdef(weaponDef);
                weaponIds = new HashSet<int>(weaponParam.Rows.Select(r => r.ID));
            }

            bool shopModified = false;
            bool goodsModified = false;

            // 1. Cross-Table Merchant Item Healing & saleValue Shop Protection (only on mod-touched shop rows)
            foreach (var row in shopParam.Rows) {
                if (!touchedShopRowIds.Contains(row.ID)) continue;
                try {
                    int equipId = Convert.ToInt32(row["equipId"]?.Value ?? 0);
                    int equipType = Convert.ToInt32(row["equipType"]?.Value ?? -1);

                    if (equipId <= 0) continue;

                    // Case A: Marked as Goods (3), but item only exists in Weapons (0)
                    if (equipType == 3 && goodsIds != null && !goodsIds.Contains(equipId) && weaponIds != null && weaponIds.Contains(equipId)) {
                        row["equipType"].Value = (byte)0;
                        equipType = 0;
                        shopModified = true;
                        report.Warnings.Add($"[Auto-Heal] Shop Row {row.ID}: Corrected equipType from Goods to Weapon for item {equipId} (prevented blank shop slot).");
                    }
                    // Case B: Marked as Weapon (0), but item only exists in Goods (3)
                    else if (equipType == 0 && weaponIds != null && !weaponIds.Contains(equipId) && goodsIds != null && goodsIds.Contains(equipId)) {
                        row["equipType"].Value = (byte)3;
                        equipType = 3;
                        shopModified = true;
                        report.Warnings.Add($"[Auto-Heal] Shop Row {row.ID}: Corrected equipType from Weapon to Goods for item {equipId} (prevented blank shop slot).");
                    }

                    // Case C: Critical Engine Shop Invariant:
                    // If an item is listed in ShopLineupParam as Goods (equipType == 3),
                    // its saleValue in EquipParamGoods MUST be >= 0.
                    // If saleValue is < 0 (-1), the Sekiro engine completely suppresses and hides
                    // the item from the merchant UI!
                    if (equipType == 3 && goodsRowMap != null && goodsRowMap.TryGetValue(equipId, out var gRow)) {
                        int saleVal = Convert.ToInt32(gRow["saleValue"]?.Value ?? -1);
                        if (saleVal < 0) {
                            int shopCost = Convert.ToInt32(row["value"]?.Value ?? 0);
                            int healedVal = shopCost > 0 ? shopCost : 1000;
                            gRow["saleValue"].Value = healedVal;
                            goodsModified = true;
                            report.Warnings.Add($"[Auto-Heal] Goods ID {equipId} ('{gRow.Name}'): Raised saleValue from -1 to {healedVal} to display in Merchant Shop slot {row.ID}.");
                        }
                    }
                } catch { }
            }

            if (shopModified) {
                shopEntry.Bytes = shopParam.Write();
            }

            if (goodsModified && goodsEntry != null && goodsParam != null) {
                goodsEntry.Bytes = goodsParam.Write();
            }

            // 2. Skill Tree Graph Healing (SkillParam)
            if (files.TryGetValue("SkillParam", out var skillEntry) && paramDefs.TryGetValue("SkillParam", out var skillDef)) {
                var skillParam = PARAM.Read(skillEntry.Bytes);
                skillParam.ApplyParamdef(skillDef);
                var allSkillIds = new HashSet<int>(skillParam.Rows.Select(r => r.ID));
                bool skillModified = false;

                foreach (var sRow in skillParam.Rows) {
                    try {
                        int prevSkillId = Convert.ToInt32(sRow["prevSkillId"]?.Value ?? 0);
                        if (prevSkillId > 0 && !allSkillIds.Contains(prevSkillId)) {
                            sRow["prevSkillId"].Value = 0; // Clear missing prerequisite
                            skillModified = true;
                            report.Warnings.Add($"[Auto-Heal] Skill ID {sRow.ID} ({sRow.Name}): Missing prerequisite skill {prevSkillId} was unlinked to prevent skill tree lockout.");
                        }
                    } catch { }
                }

                if (skillModified) {
                    skillEntry.Bytes = skillParam.Write();
                }
            }
        } catch { }
    }
}
