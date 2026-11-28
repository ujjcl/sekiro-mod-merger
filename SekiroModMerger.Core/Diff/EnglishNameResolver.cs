using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SekiroModMerger.Core.Integrity;
using SekiroModMerger.Core.Oodle;
using SoulsFormats;

namespace SekiroModMerger.Core.Diff;

public static class EnglishNameResolver {
    private static bool _initialized = false;
    private static readonly object _lock = new();
    private static readonly Dictionary<int, string> _goodsNames = new();
    private static readonly Dictionary<int, string> _weaponNames = new();
    private static readonly Dictionary<int, string> _protectorNames = new();
    private static readonly Dictionary<int, string> _npcNames = new();
    private static readonly Dictionary<int, string> _placeNames = new();

    public static void EnsureInitialized(string? vanillaDir = null) {
        if (_initialized) return;
        lock (_lock) {
            if (_initialized) return;
            try {
                string? effectiveDir = !string.IsNullOrWhiteSpace(vanillaDir)
                    ? vanillaDir
                    : SekiroLocator.DetectSekiroPath();

                OodleCompressor.EnsureLoaded(effectiveDir);

                byte[]? itemMsgBytes = SekiroModMergerEngine.ResolveVanillaFileOptional(
                    effectiveDir ?? "",
                    "msg/engus/item.msgbnd.dcx"
                );

                if (itemMsgBytes != null) {
                    var bnd = BND4.Read(itemMsgBytes);
                    LoadFmg(bnd, 10, _goodsNames);
                    LoadFmg(bnd, 11, _weaponNames);
                    LoadFmg(bnd, 12, _protectorNames);
                    LoadFmg(bnd, 18, _npcNames);
                    LoadFmg(bnd, 19, _placeNames);
                    _initialized = true;
                }
            } catch {
                // Non-fatal if msgbnd is unavailable
            }
        }
    }

    private static void LoadFmg(BND4 bnd, int fmgId, Dictionary<int, string> target) {
        var file = bnd.Files.FirstOrDefault(f => f.ID == fmgId);
        if (file == null) return;
        var fmg = FMG.Read(file.Bytes);
        foreach (var entry in fmg.Entries) {
            if (!string.IsNullOrWhiteSpace(entry.Text) && !entry.Text.Contains("<?null?>")) {
                target[entry.ID] = entry.Text.Trim();
            }
        }
    }

    public static string ResolveRowName(string paramTableName, int rowId, string? rawInternalName, PARAM.Row? row = null) {
        EnsureInitialized();
        string cleanTable = Path.GetFileNameWithoutExtension(paramTableName);
        string? eng = null;

        if (cleanTable.Equals("EquipParamGoods", StringComparison.OrdinalIgnoreCase)) {
            _goodsNames.TryGetValue(rowId, out eng);
        } else if (cleanTable.Equals("EquipParamWeapon", StringComparison.OrdinalIgnoreCase)) {
            if (!_weaponNames.TryGetValue(rowId, out eng)) {
                int baseId = (rowId / 100) * 100;
                _weaponNames.TryGetValue(baseId, out eng);
            }
        } else if (cleanTable.Equals("EquipParamProtector", StringComparison.OrdinalIgnoreCase)) {
            _protectorNames.TryGetValue(rowId, out eng);
        } else if (cleanTable.Equals("NpcParam", StringComparison.OrdinalIgnoreCase)) {
            _npcNames.TryGetValue(rowId, out eng);
        } else if (cleanTable.Equals("ShopLineupParam", StringComparison.OrdinalIgnoreCase) && row != null) {
            try {
                int equipId = Convert.ToInt32(row["equipId"]?.Value ?? 0);
                if (equipId > 0 && _goodsNames.TryGetValue(equipId, out var shopItemName)) {
                    eng = $"Shop: {shopItemName}";
                }
            } catch { }
        } else if ((cleanTable.Equals("ItemLotParam", StringComparison.OrdinalIgnoreCase) ||
                    cleanTable.Equals("ResourceItemLotParam", StringComparison.OrdinalIgnoreCase)) && row != null) {
            try {
                int lotItem = Convert.ToInt32(row["lotItemId01"]?.Value ?? 0);
                if (lotItem > 0 && _goodsNames.TryGetValue(lotItem, out var lotItemName)) {
                    eng = $"Loot: {lotItemName}";
                }
            } catch { }
        } else if (cleanTable.Equals("EquipMtrlSetParam", StringComparison.OrdinalIgnoreCase) && row != null) {
            try {
                int m1 = Convert.ToInt32(row["materialId01"]?.Value ?? 0);
                if (m1 > 0 && _goodsNames.TryGetValue(m1, out var mName)) {
                    eng = $"Cost ({mName})";
                }
            } catch { }
        }

        string internalClean = (rawInternalName ?? "").Trim();
        if (!string.IsNullOrEmpty(eng)) {
            if (!string.IsNullOrEmpty(internalClean) && !internalClean.Equals(eng, StringComparison.OrdinalIgnoreCase)) {
                // Strip noisy Japanese suffix if internalClean already has "--"
                int dashIdx = internalClean.IndexOf("--", StringComparison.Ordinal);
                string shortInternal = dashIdx > 0 ? internalClean[..dashIdx].Trim() : internalClean;
                if (shortInternal.Equals(eng, StringComparison.OrdinalIgnoreCase)) return eng;
                return $"{eng} ({shortInternal})";
            }
            return eng;
        }

        if (!string.IsNullOrEmpty(internalClean)) {
            int dashIdx = internalClean.IndexOf("--", StringComparison.Ordinal);
            return dashIdx > 0 ? internalClean[..dashIdx].Trim() : internalClean;
        }

        return $"Row {rowId}";
    }
}
