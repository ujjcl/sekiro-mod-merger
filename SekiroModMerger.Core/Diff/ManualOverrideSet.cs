using System;
using System.Collections.Generic;

namespace SekiroModMerger.Core.Diff;

public enum ManualOverrideChoice {
    None,
    UseModA,
    UseModB,
    UseVanilla
}

/// <summary>
/// Tier-1 (highest priority) surgical override decisions made by the user in Interactive Conflict Studio.
/// Hierarchy: ManualOverrideSet > CategoryRuleSet > Load Order Policy.
/// Persisted per Profile so user choices survive re-merges and tool updates.
/// </summary>
public class ManualOverrideSet {
    public const string VanillaToken = "__VANILLA__";

    /// <summary>Key: "TableName:RowID:FieldName" -> Value: Winner display mod name or VanillaToken.</summary>
    public Dictionary<string, string> ParamFieldOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Key: "event/common.emevd.dcx:EventID" -> Value: Winner display mod name or VanillaToken.</summary>
    public Dictionary<string, string> EventOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Key: "chr/c0000.anibnd.dcx:a00.tae:AnimID" or "chr/c0000.anibnd.dcx:a000_050100.hkx" -> Value: Winner mod name or VanillaToken.</summary>
    public Dictionary<string, string> AnimationOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Key: Normalized relative path (e.g. "action/script/c0000.hks") -> Value: Winner display mod name.</summary>
    public Dictionary<string, string> FileOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int TotalCount =>
        ParamFieldOverrides.Count + EventOverrides.Count + AnimationOverrides.Count + FileOverrides.Count;

    public bool HasAnyOverrides => TotalCount > 0;

    public static string MakeParamKey(string tableName, int rowId, string fieldName) =>
        $"{tableName}:{rowId}:{fieldName}";

    public static string MakeEventKey(string relPath, long eventId) =>
        $"{relPath.Replace('\\', '/').ToLowerInvariant()}:{eventId}";

    public static string MakeAnimationKey(string relPath, string subId) =>
        $"{relPath.Replace('\\', '/').ToLowerInvariant()}:{subId}";

    public static string MakeFileKey(string relPath) =>
        relPath.Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    public ManualOverrideSet Clone() {
        return new ManualOverrideSet {
            ParamFieldOverrides = new Dictionary<string, string>(ParamFieldOverrides, StringComparer.OrdinalIgnoreCase),
            EventOverrides = new Dictionary<string, string>(EventOverrides, StringComparer.OrdinalIgnoreCase),
            AnimationOverrides = new Dictionary<string, string>(AnimationOverrides, StringComparer.OrdinalIgnoreCase),
            FileOverrides = new Dictionary<string, string>(FileOverrides, StringComparer.OrdinalIgnoreCase)
        };
    }

    public void Clear() {
        ParamFieldOverrides.Clear();
        EventOverrides.Clear();
        AnimationOverrides.Clear();
        FileOverrides.Clear();
    }

    /// <summary>Removes any override pointing to a mod name that is no longer present in the load order.</summary>
    public int PruneMissingMods(IEnumerable<string> validModNames) {
        var valid = new HashSet<string>(validModNames, StringComparer.OrdinalIgnoreCase) { VanillaToken };
        int removed = 0;
        removed += PruneDict(ParamFieldOverrides, valid);
        removed += PruneDict(EventOverrides, valid);
        removed += PruneDict(AnimationOverrides, valid);
        removed += PruneDict(FileOverrides, valid);
        return removed;
    }

    private static int PruneDict(Dictionary<string, string> dict, HashSet<string> valid) {
        var stale = new List<string>();
        foreach (var kv in dict) {
            if (!valid.Contains(kv.Value)) stale.Add(kv.Key);
        }
        foreach (var k in stale) dict.Remove(k);
        return stale.Count;
    }
}

/// <summary>
/// Step-scoped manual override resolution context passed into mergers at step i of an N-mod chain.
/// Exact N-mod math:
///   - If target == VanillaToken -> UseVanilla
///   - If targetIndex == stepModBIndex -> UseModB
///   - If targetIndex < stepModBIndex -> UseModA (already inside Accumulated 0..i-1)
///   - Otherwise -> None (fall through to CategoryRuleSet / Load Order)
/// </summary>
public class StepManualOverrideContext {
    public Dictionary<string, (ManualOverrideChoice Choice, string Label)> ParamFieldChoices { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (ManualOverrideChoice Choice, string Label)> EventChoices { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (ManualOverrideChoice Choice, string Label)> AnimationChoices { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (ManualOverrideChoice Choice, string Label)> FileChoices { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasAny =>
        ParamFieldChoices.Count > 0 || EventChoices.Count > 0 || AnimationChoices.Count > 0 || FileChoices.Count > 0;

    public static StepManualOverrideContext? BuildForStep(
        ManualOverrideSet? overrides,
        int stepModBIndex,
        bool isFirstPair,
        IList<string> displayNames) {

        if (overrides == null || !overrides.HasAnyOverrides) return null;

        var ctx = new StepManualOverrideContext();

        void Populate(Dictionary<string, string> source, Dictionary<string, (ManualOverrideChoice, string)> dest) {
            foreach (var kv in source) {
                if (kv.Value.Equals(ManualOverrideSet.VanillaToken, StringComparison.OrdinalIgnoreCase)) {
                    dest[kv.Key] = (ManualOverrideChoice.UseVanilla, "Vanilla");
                    continue;
                }

                int wIdx = -1;
                for (int i = 0; i < displayNames.Count; i++) {
                    if (displayNames[i].Equals(kv.Value, StringComparison.OrdinalIgnoreCase)) {
                        wIdx = i;
                        break;
                    }
                }
                if (wIdx < 0) continue;

                if (isFirstPair) {
                    if (wIdx == 0) dest[kv.Key] = (ManualOverrideChoice.UseModA, displayNames[wIdx]);
                    else if (wIdx == 1) dest[kv.Key] = (ManualOverrideChoice.UseModB, displayNames[wIdx]);
                } else {
                    if (wIdx == stepModBIndex) dest[kv.Key] = (ManualOverrideChoice.UseModB, displayNames[wIdx]);
                    else if (wIdx < stepModBIndex) dest[kv.Key] = (ManualOverrideChoice.UseModA, displayNames[wIdx]);
                }
            }
        }

        Populate(overrides.ParamFieldOverrides, ctx.ParamFieldChoices);
        Populate(overrides.EventOverrides, ctx.EventChoices);
        Populate(overrides.AnimationOverrides, ctx.AnimationChoices);
        Populate(overrides.FileOverrides, ctx.FileChoices);

        return ctx.HasAny ? ctx : null;
    }

    public (ManualOverrideChoice Choice, string Label) TryGetParamField(string tableName, int rowId, string fieldName) {
        if (ParamFieldChoices.TryGetValue(ManualOverrideSet.MakeParamKey(tableName, rowId, fieldName), out var res)) {
            return res;
        }
        return (ManualOverrideChoice.None, "");
    }

    public (ManualOverrideChoice Choice, string Label) TryGetEvent(string relPath, long eventId) {
        if (EventChoices.TryGetValue(ManualOverrideSet.MakeEventKey(relPath, eventId), out var res)) {
            return res;
        }
        return (ManualOverrideChoice.None, "");
    }

    public (ManualOverrideChoice Choice, string Label) TryGetAnimation(string relPath, string subId) {
        if (AnimationChoices.TryGetValue(ManualOverrideSet.MakeAnimationKey(relPath, subId), out var res)) {
            return res;
        }
        return (ManualOverrideChoice.None, "");
    }

    public (ManualOverrideChoice Choice, string Label) TryGetFile(string relPath) {
        if (FileChoices.TryGetValue(ManualOverrideSet.MakeFileKey(relPath), out var res)) {
            return res;
        }
        return (ManualOverrideChoice.None, "");
    }
}
