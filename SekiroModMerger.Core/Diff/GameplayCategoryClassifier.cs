using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SekiroModMerger.Core.Oodle;
using SekiroModMerger.Core.Vfs;
using SoulsFormats;

namespace SekiroModMerger.Core.Diff;

public enum GameplayCategory {
    SpiritEmblemCosts,
    UpgradeAndSkillCosts,
    ShopsAndPrices,
    ItemsAndConsumables,
    WeaponsAndArts,
    EnemiesAndBosses,
    CombatAndPlayer,
    LootAndDrops,
    CameraAndGrapple,
    GraphicsAndVfx,
    WorldAndMenus,
    Other
}

public sealed record CategoryMetadata(
    GameplayCategory Category,
    string DisplayName,
    string Subtitle
);

public class CategoryRuleSet {
    // Maps a GameplayCategory -> winning mod display name (or null/empty for Load Order Default)
    public Dictionary<GameplayCategory, string> WinnerByCategory { get; set; } = new();

    public bool HasActiveRules => WinnerByCategory.Values.Any(v => !string.IsNullOrWhiteSpace(v));
    public int ActiveRuleCount => WinnerByCategory.Values.Count(v => !string.IsNullOrWhiteSpace(v));

    public string? GetWinner(GameplayCategory category) {
        if (WinnerByCategory.TryGetValue(category, out var w) && !string.IsNullOrWhiteSpace(w)) {
            return w;
        }
        return null;
    }

    public CategoryRuleSet Clone() {
        return new CategoryRuleSet {
            WinnerByCategory = new Dictionary<GameplayCategory, string>(WinnerByCategory)
        };
    }
}

public class CategoryMergeContext {
    public Dictionary<GameplayCategory, ConflictPolicy> CategoryPolicies { get; } = new();
    public Dictionary<GameplayCategory, string> CategoryWinnerLabels { get; } = new();
    // Keys locked by an EARLIER step's designated category winner (so Mod A owns these exact fields!)
    public Dictionary<GameplayCategory, HashSet<string>> IncomingLockedKeys { get; } = new();

    public (ConflictPolicy Policy, bool IsCategoryRule, string? RuleLabel) ResolveFieldPolicy(
        GameplayCategory category,
        string tableName,
        int rowId,
        string fieldName,
        ConflictPolicy defaultPolicy) {

        string key = $"{tableName}|{rowId}|{fieldName}";

        // If an earlier step's designated category winner edited this exact field, Mod A wins!
        if (IncomingLockedKeys.TryGetValue(category, out var lockedSet) && lockedSet.Contains(key)) {
            CategoryWinnerLabels.TryGetValue(category, out var label);
            return (ConflictPolicy.PreferModA, true, label ?? "Category Rule");
        }

        // If this step has an explicit policy override for this category (winner is Mod A or Mod B in this step)
        if (CategoryPolicies.TryGetValue(category, out var overridePolicy)) {
            CategoryWinnerLabels.TryGetValue(category, out var label);
            return (overridePolicy, true, label ?? "Category Rule");
        }

        return (defaultPolicy, false, null);
    }
}

public static class GameplayCategoryClassifier {
    private static readonly Dictionary<GameplayCategory, CategoryMetadata> _meta = new() {
        [GameplayCategory.SpiritEmblemCosts] = new(GameplayCategory.SpiritEmblemCosts, "Spirit Emblem Costs", "Prosthetic, Combat Art, Ninjutsu & Spiritfall emblem costs"),
        [GameplayCategory.UpgradeAndSkillCosts] = new(GameplayCategory.UpgradeAndSkillCosts, "Upgrade & Skill Costs", "Prosthetic Sen/material upgrade costs & Skill Point unlocks"),
        [GameplayCategory.ShopsAndPrices] = new(GameplayCategory.ShopsAndPrices, "Shops & Prices", "Merchant inventories, stock quantities, buy & sell prices"),
        [GameplayCategory.ItemsAndConsumables] = new(GameplayCategory.ItemsAndConsumables, "Items & Consumables", "Healing Gourd, Pellets, Sugars, Confetti, carry limits & usage"),
        [GameplayCategory.WeaponsAndArts] = new(GameplayCategory.WeaponsAndArts, "Weapons, Prosthetics & Arts", "Weapon stats, Prosthetic tools, Combat Arts, skills & bullets"),
        [GameplayCategory.EnemiesAndBosses] = new(GameplayCategory.EnemiesAndBosses, "Enemies & Bosses", "Boss & enemy HP, posture, AI behavior, attacks & NG+ scaling"),
        [GameplayCategory.CombatAndPlayer] = new(GameplayCategory.CombatAndPlayer, "Combat & Player", "Player attacks, deflect/posture effects, stamina, throws & buffs"),
        [GameplayCategory.LootAndDrops] = new(GameplayCategory.LootAndDrops, "Loot & Drops", "Enemy item drops, chest/world loot tables & drop rates"),
        [GameplayCategory.CameraAndGrapple] = new(GameplayCategory.CameraAndGrapple, "Camera & Grappling Hook", "Camera distance, lock-on range & grappling hook parameters"),
        [GameplayCategory.GraphicsAndVfx] = new(GameplayCategory.GraphicsAndVfx, "Graphics, Lighting & VFX", "GraphicsConfig, lighting, fog, shadows, tone-mapping & sword VFX"),
        [GameplayCategory.WorldAndMenus] = new(GameplayCategory.WorldAndMenus, "World, Idols & Menus", "Sculptor's Idols, reflections/gauntlets, areas, menus & dialogue"),
        [GameplayCategory.Other] = new(GameplayCategory.Other, "Other Parameters", "Miscellaneous game parameters")
    };

    public static CategoryMetadata GetMetadata(GameplayCategory cat) =>
        _meta.TryGetValue(cat, out var m) ? m : _meta[GameplayCategory.Other];

    public static IReadOnlyList<CategoryMetadata> AllCategories => _meta.Values.ToList();

    public static GameplayCategory Classify(string tableName, string fieldName) {
        string t = Path.GetFileNameWithoutExtension(tableName ?? "").Trim();
        string f = (fieldName ?? "").Trim();

        // === 1. Hybrid Field-Level Overrides (isolates cross-cutting systems inside shared tables!) ===
        if (f.Equals("resourceItemA", StringComparison.OrdinalIgnoreCase) ||
            f.Equals("resourceItemB", StringComparison.OrdinalIgnoreCase) ||
            f.Equals("resourceItemC", StringComparison.OrdinalIgnoreCase) ||
            f.Equals("consumeResourceItemA", StringComparison.OrdinalIgnoreCase) ||
            f.Equals("consumeResourceItemB", StringComparison.OrdinalIgnoreCase) ||
            f.Equals("consumeResourceItemC", StringComparison.OrdinalIgnoreCase) ||
            f.Equals("mp", StringComparison.OrdinalIgnoreCase) ||
            f.Equals("consumeMp", StringComparison.OrdinalIgnoreCase)) {
            if (t.Equals("EquipParamWeapon", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("EquipParamGoods", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("MagicParam", StringComparison.OrdinalIgnoreCase) ||
                t.Equals("SwordArtsParam", StringComparison.OrdinalIgnoreCase)) {
                return GameplayCategory.SpiritEmblemCosts;
            }
        }

        if (t.Equals("EquipParamWeapon", StringComparison.OrdinalIgnoreCase) &&
            (f.Equals("baseChangePrice", StringComparison.OrdinalIgnoreCase) ||
             f.Equals("reinforcePrice", StringComparison.OrdinalIgnoreCase) ||
             f.Equals("fixPrice", StringComparison.OrdinalIgnoreCase))) {
            return GameplayCategory.UpgradeAndSkillCosts;
        }

        if (t.Equals("EquipParamGoods", StringComparison.OrdinalIgnoreCase) &&
            (f.Equals("sellValue", StringComparison.OrdinalIgnoreCase) ||
             f.Equals("saleValue", StringComparison.OrdinalIgnoreCase))) {
            return GameplayCategory.ShopsAndPrices;
        }

        // === 2. Table-Level Classification ===
        string tl = t.ToLowerInvariant();

        // Shops & Economy
        if (tl.Contains("shoplineup")) return GameplayCategory.ShopsAndPrices;
        if (tl.Contains("equipmtrlset")) return GameplayCategory.UpgradeAndSkillCosts;

        // Items & Consumables
        if (tl.Contains("equipparamgoods") || tl.Contains("estusflask") || tl.Contains("cooltime") || tl == "resourceitemparam") {
            return GameplayCategory.ItemsAndConsumables;
        }

        // Weapons, Prosthetics & Combat Arts
        if (tl.Contains("equipparamweapon") || tl.Contains("equipparamprotector") || tl.Contains("equipparamaccessory") ||
            tl.Contains("swordarts") || tl.Contains("skillparam") || tl == "magic" || tl.Contains("magicparam") ||
            tl == "bullet" || tl.Contains("bulletparam") || tl.Contains("bulletcreatelimit") || tl.Contains("reinforceparam") ||
            tl.Contains("upperarm") || tl.Contains("weapongen") || tl.Contains("protectorgen") || tl.Contains("wepabsorp") || tl.Contains("missile")) {
            return GameplayCategory.WeaponsAndArts;
        }

        // Enemies & Bosses
        if (tl.Contains("npcparam") || tl.Contains("npcthink") || tl.Contains("npcai") ||
            tl.StartsWith("ai") || tl.Contains("aistandardinfo") || tl.Contains("enemy") || tl.Contains("atkparam_npc") ||
            tl.Contains("clearcountcorrect") || tl.Contains("toughness") || tl.Contains("dyingeffect")) {
            return GameplayCategory.EnemiesAndBosses;
        }

        // Combat & Player
        if (tl.Contains("atkparam") || tl.Contains("behaviorparam") || tl == "speffectparam" || tl == "speffect" ||
            tl.Contains("charainit") || tl.Contains("moveparam") || tl.Contains("staminacontrol") ||
            tl.Contains("throwparam") || tl.Contains("throwkind") || tl.Contains("knockback") ||
            tl.Contains("calccorrect") || tl.Contains("attackelement") || tl.Contains("actionunlock") ||
            tl.Contains("tentativeplayer") || tl.Contains("chrphysics")) {
            return GameplayCategory.CombatAndPlayer;
        }

        // Loot & Drops
        if (tl.Contains("itemlot") || tl.Contains("gemdrop") || tl.Contains("gemgen") || tl.Contains("gemeffect") ||
            tl.Contains("gemcategory") || tl.Contains("multisoulbonus")) {
            return GameplayCategory.LootAndDrops;
        }

        // Camera & Grappling Hook
        if (tl.Contains("lockcam") || tl.Contains("camera") || tl.StartsWith("wire")) {
            return GameplayCategory.CameraAndGrapple;
        }

        // Graphics, Lighting & VFX
        if (tl.StartsWith("gconfig") || tl.Contains("graphicsconfig") || tl.Contains("graphicsparam") ||
            tl.EndsWith("bank") || tl.Contains("speffectvfx") || tl.Contains("modelsfx") ||
            tl.Contains("phantomparam") || tl.Contains("hiteffect") || tl.Contains("hitmtrl") || tl.Contains("footsfx") ||
            tl.Contains("decal") || tl.Contains("material") || tl.Contains("wetaspect") ||
            tl.Contains("grass") || tl.Contains("farmodel") || tl.Contains("loadbalancer") ||
            tl.StartsWith("lod") || tl.Contains("throwdirection")) {
            return GameplayCategory.GraphicsAndVfx;
        }

        // World, Idols & Menus
        if (tl.Contains("bonfirewarp") || tl.Contains("rematchwarp") || tl.Contains("gamearea") ||
            tl.Contains("gameprogress") || tl.Contains("gamesystem") || tl.Contains("gameinfo") ||
            tl.Contains("menu") || tl.Contains("actionbutton") || tl.Contains("actionguide") ||
            tl.Contains("talkparam") || tl.Contains("ceremony") || tl.Contains("cutscene") ||
            tl.Contains("objact") || tl.Contains("objectparam") || tl.Contains("mapparts") ||
            tl.Contains("playregion") || tl.Contains("knowledgeloadscreen") || tl.Contains("defaultkeyassign")) {
            return GameplayCategory.WorldAndMenus;
        }

        return GameplayCategory.Other;
    }
}

public class ModCategoryContribution {
    public string ModName { get; set; } = "";
    public int EditCount { get; set; }
}

public class CategoryScanSummary {
    public GameplayCategory Category { get; set; }
    public string DisplayName { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public int ConflictCount { get; set; }
    public int TotalUniqueEdits { get; set; }
    public List<ModCategoryContribution> ModContributions { get; set; } = new();
    public bool HasConflict => ConflictCount > 0;
}

public class ConflictScanResult {
    public int ModsScanned { get; set; }
    public int TotalConflicts => Categories.Sum(c => c.ConflictCount);
    public int ConflictingCategoryCount => Categories.Count(c => c.HasConflict);
    public List<CategoryScanSummary> Categories { get; set; } = new();
    public List<string> ModNames { get; set; } = new();
    public TimeSpan Duration { get; set; }
}

public static class ConflictScanner {
    public static ConflictScanResult ScanMods(
        string vanillaDir,
        string paramDefsDir,
        IList<string> modSources,
        IList<string> modDisplayNames) {

        var sw = System.Diagnostics.Stopwatch.StartNew();
        OodleCompressor.EnsureLoaded(vanillaDir);

        var defs = new Dictionary<string, PARAMDEF>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(paramDefsDir)) {
            foreach (var file in Directory.GetFiles(paramDefsDir, "*.xml")) {
                try {
                    var def = PARAMDEF.XmlDeserialize(file);
                    if (!string.IsNullOrEmpty(def.ParamType)) defs[def.ParamType] = def;
                    defs[Path.GetFileNameWithoutExtension(file)] = def;
                } catch { }
            }
        }

        // Prepare mod directories
        var preparedDirs = new List<string>();
        foreach (var src in modSources) {
            preparedDirs.Add(ArchiveStager.PrepareModDirectory(src));
        }

        // Find all param BND4 files touched across mods (gameparam.parambnd.dcx & graphicsconfig.parambnd.dcx)
        var modParamFiles = new List<Dictionary<string, string>>();
        var allParamRelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in preparedDirs) {
            var crawled = FolderCrawler.Crawl(dir)
                .Where(f => f.Type == ModFileType.GameParam)
                .GroupBy(f => f.RelativeNormalizedPath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().PhysicalFullPath, StringComparer.OrdinalIgnoreCase);
            modParamFiles.Add(crawled);
            foreach (var k in crawled.Keys) allParamRelPaths.Add(k);
        }

        // Track: category -> fieldKey -> list of (modIndex, valueStr)
        var catEdits = new Dictionary<GameplayCategory, Dictionary<string, List<(int ModIdx, string Val)>>>();
        foreach (var meta in GameplayCategoryClassifier.AllCategories) {
            catEdits[meta.Category] = new Dictionary<string, List<(int, string)>>(StringComparer.OrdinalIgnoreCase);
        }

        foreach (var relPath in allParamRelPaths) {
            // Find vanilla bytes
            byte[]? vanBytes = TryResolveVanilla(vanillaDir, relPath);
            if (vanBytes == null) continue;

            var vanBnd = BND4.Read(vanBytes);
            var vanTableMap = vanBnd.Files
                .Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase))
                .GroupBy(f => Path.GetFileName(f.Name), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Bytes, StringComparer.OrdinalIgnoreCase);

            var parsedVanParams = new Dictionary<string, (PARAM Param, PARAMDEF Def)>(StringComparer.OrdinalIgnoreCase);

            for (int m = 0; m < modParamFiles.Count; m++) {
                if (!modParamFiles[m].TryGetValue(relPath, out var modFilePath)) continue;

                BND4 modBnd;
                try { modBnd = BND4.Read(modFilePath); } catch { continue; }

                foreach (var modEntry in modBnd.Files.Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase))) {
                    string pName = Path.GetFileName(modEntry.Name);
                    string cleanTable = Path.GetFileNameWithoutExtension(pName);

                    if (vanTableMap.TryGetValue(pName, out var vTableBytes)) {
                        if (modEntry.Bytes.AsSpan().SequenceEqual(vTableBytes)) continue; // Byte-identical fast skip!
                    } else {
                        continue;
                    }

                    // Parse vanilla once lazily
                    if (!parsedVanParams.TryGetValue(pName, out var vanParsed)) {
                        try {
                            var vp = PARAM.Read(vTableBytes);
                            PARAMDEF? def = null;
                            if (vp.ParamType != null && defs.TryGetValue(vp.ParamType, out var d1)) def = d1;
                            else if (defs.TryGetValue(cleanTable, out var d2)) def = d2;
                            if (def == null) continue;
                            vp.ApplyParamdef(def);
                            vanParsed = (vp, def);
                            parsedVanParams[pName] = vanParsed;
                        } catch { continue; }
                    }

                    PARAM modP;
                    try {
                        modP = PARAM.Read(modEntry.Bytes);
                        modP.ApplyParamdef(vanParsed.Def);
                    } catch { continue; }

                    var vRows = vanParsed.Param.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());
                    bool isShopTbl = SemanticParamRules.IsShopTable(pName);
                    bool isGoodsTbl = SemanticParamRules.IsGoodsTable(pName);

                    foreach (var mRow in modP.Rows) {
                        if (!vRows.TryGetValue(mRow.ID, out var vRow)) {
                            // Added row: if it's a ShopLineupParam row with a unique equipId, Smart Shop preserves both (no conflict!)
                            var cat = GameplayCategoryClassifier.Classify(cleanTable, "<NewRow>");
                            string key = isShopTbl
                                ? $"{cleanTable}|{mRow.ID}|equipId={mRow["equipId"]?.Value}"
                                : $"{cleanTable}|{mRow.ID}|<NewRow>";
                            if (!catEdits[cat].TryGetValue(key, out var list)) {
                                list = new List<(int, string)>();
                                catEdits[cat][key] = list;
                            }
                            list.Add((m, $"Added:{mRow.Name}"));
                            continue;
                        }

                        for (int fi = 0; fi < vanParsed.Def.Fields.Count; fi++) {
                            var vVal = vRow.Cells[fi].Value;
                            var mVal = mRow.Cells[fi].Value;
                            if (Equals(vVal, mVal)) continue;
                            if (vVal != null && mVal != null && vVal.ToString() == mVal.ToString()) continue;

                            string fName = vanParsed.Def.Fields[fi].InternalName;

                            // Skip EquipParamGoods.saleValue negative-vs-positive pairs handled cleanly by Smart Shop Protection
                            if (isGoodsTbl && fName.Equals("saleValue", StringComparison.OrdinalIgnoreCase)) {
                                continue;
                            }

                            var cat = GameplayCategoryClassifier.Classify(cleanTable, fName);
                            string key = $"{cleanTable}|{mRow.ID}|{fName}";
                            if (!catEdits[cat].TryGetValue(key, out var list)) {
                                list = new List<(int, string)>();
                                catEdits[cat][key] = list;
                            }
                            list.Add((m, mVal?.ToString() ?? ""));
                        }
                    }
                }
            }
        }

        ArchiveStager.CleanStaging();

        var summaries = new List<CategoryScanSummary>();
        foreach (var meta in GameplayCategoryClassifier.AllCategories) {
            var fieldMap = catEdits[meta.Category];
            if (fieldMap.Count == 0) continue;

            var perModCounts = new Dictionary<int, int>();
            int conflicts = 0;

            foreach (var kv in fieldMap) {
                var distinctMods = kv.Value.GroupBy(x => x.ModIdx).Select(g => g.First()).ToList();
                foreach (var dm in distinctMods) {
                    perModCounts[dm.ModIdx] = perModCounts.GetValueOrDefault(dm.ModIdx) + 1;
                }
                if (distinctMods.Count >= 2) {
                    var distinctVals = distinctMods.Select(x => x.Val).Distinct().Count();
                    if (distinctVals >= 2) conflicts++;
                }
            }

            var contribs = perModCounts
                .OrderByDescending(kv => kv.Value)
                .Select(kv => new ModCategoryContribution {
                    ModName = kv.Key < modDisplayNames.Count ? modDisplayNames[kv.Key] : $"Mod {kv.Key + 1}",
                    EditCount = kv.Value
                }).ToList();

            summaries.Add(new CategoryScanSummary {
                Category = meta.Category,
                DisplayName = meta.DisplayName,
                Subtitle = meta.Subtitle,
                ConflictCount = conflicts,
                TotalUniqueEdits = fieldMap.Count,
                ModContributions = contribs
            });
        }

        // Order: conflicting categories first (most conflicts at top), then non-conflicting by edit count
        summaries = summaries
            .OrderByDescending(s => s.HasConflict)
            .ThenByDescending(s => s.ConflictCount)
            .ThenByDescending(s => s.TotalUniqueEdits)
            .ToList();

        sw.Stop();
        return new ConflictScanResult {
            ModsScanned = modSources.Count,
            Categories = summaries,
            ModNames = modDisplayNames.ToList(),
            Duration = sw.Elapsed
        };
    }

    public static HashSet<string> CollectModEditedKeysForCategory(
        string vanillaDir,
        string paramDefsDir,
        string preparedModDir,
        GameplayCategory targetCategory) {

        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        OodleCompressor.EnsureLoaded(vanillaDir);

        var defs = new Dictionary<string, PARAMDEF>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(paramDefsDir)) {
            foreach (var file in Directory.GetFiles(paramDefsDir, "*.xml")) {
                try {
                    var def = PARAMDEF.XmlDeserialize(file);
                    if (!string.IsNullOrEmpty(def.ParamType)) defs[def.ParamType] = def;
                    defs[Path.GetFileNameWithoutExtension(file)] = def;
                } catch { }
            }
        }

        var paramFiles = FolderCrawler.Crawl(preparedModDir)
            .Where(f => f.Type == ModFileType.GameParam)
            .ToList();

        foreach (var pf in paramFiles) {
            byte[]? vanBytes = TryResolveVanilla(vanillaDir, pf.RelativeNormalizedPath);
            if (vanBytes == null) continue;

            BND4 vanBnd, modBnd;
            try {
                vanBnd = BND4.Read(vanBytes);
                modBnd = BND4.Read(pf.PhysicalFullPath);
            } catch { continue; }

            var vanTableMap = vanBnd.Files
                .Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase))
                .GroupBy(f => Path.GetFileName(f.Name), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Bytes, StringComparer.OrdinalIgnoreCase);

            foreach (var modEntry in modBnd.Files.Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase))) {
                string pName = Path.GetFileName(modEntry.Name);
                string cleanTable = Path.GetFileNameWithoutExtension(pName);
                if (!vanTableMap.TryGetValue(pName, out var vBytes)) continue;
                if (modEntry.Bytes.AsSpan().SequenceEqual(vBytes)) continue;

                try {
                    var vp = PARAM.Read(vBytes);
                    PARAMDEF? def = null;
                    if (vp.ParamType != null && defs.TryGetValue(vp.ParamType, out var d1)) def = d1;
                    else if (defs.TryGetValue(cleanTable, out var d2)) def = d2;
                    if (def == null) continue;
                    vp.ApplyParamdef(def);

                    var mp = PARAM.Read(modEntry.Bytes);
                    mp.ApplyParamdef(def);

                    bool isAtomic = SemanticParamRules.IsAtomicRowTable(pName);
                    var vRows = vp.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First());

                    foreach (var mRow in mp.Rows) {
                        if (!vRows.TryGetValue(mRow.ID, out var vRow)) {
                            if (GameplayCategoryClassifier.Classify(cleanTable, "<NewRow>") == targetCategory) {
                                result.Add($"{cleanTable}|{mRow.ID}|<NewRow>");
                            }
                            continue;
                        }

                        bool rowModified = false;
                        for (int fi = 0; fi < def.Fields.Count; fi++) {
                            var vVal = vRow.Cells[fi].Value;
                            var mVal = mRow.Cells[fi].Value;
                            if (Equals(vVal, mVal)) continue;
                            if (vVal != null && mVal != null && vVal.ToString() == mVal.ToString()) continue;

                            rowModified = true;
                            string fName = def.Fields[fi].InternalName;
                            if (GameplayCategoryClassifier.Classify(cleanTable, fName) == targetCategory) {
                                result.Add($"{cleanTable}|{mRow.ID}|{fName}");
                            }
                        }

                        if (isAtomic && rowModified && GameplayCategoryClassifier.Classify(cleanTable, "<Row>") == targetCategory) {
                            result.Add($"{cleanTable}|{mRow.ID}|<Row>");
                        }
                    }
                } catch { }
            }
        }

        return result;
    }

    private static byte[]? TryResolveVanilla(string vanillaDir, string relPath) {
        return SekiroModMergerEngine.ResolveVanillaFileOptional(vanillaDir, relPath);
    }
}
