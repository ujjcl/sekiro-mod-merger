using System.Collections.Generic;

namespace SekiroModMerger.Core.Diff;

public enum ConflictSeverity {
    Info,       // Cleanly merged, no collision
    Warning,    // Non-breaking conflict resolved by policy
    Error       // Hard collision requiring user decision
}

public enum ChangeKind {
    CleanMerge,
    ConflictResolved,
    AddedRow,
    SmartMerged
}

public enum ChangeDomain {
    Param,
    Event,
    Animation,
    Text,
    Map,
    Texture,
    WholeFile
}

public class MergeChangeEntry {
    public ChangeKind Kind { get; set; }
    public ChangeDomain Domain { get; set; } = ChangeDomain.Param;
    public string KindBadge => Kind switch {
        ChangeKind.CleanMerge => "CLEAN",
        ChangeKind.ConflictResolved => ResolvedByManualOverride ? "MANUAL" : "CONFLICT",
        ChangeKind.AddedRow => "ADDED",
        ChangeKind.SmartMerged => "SMART",
        _ => "CHANGE"
    };
    public string DomainBadge => Domain switch {
        ChangeDomain.Param => "PARAM",
        ChangeDomain.Event => "EMEVD",
        ChangeDomain.Animation => "ANIBND",
        ChangeDomain.Text => "TEXT",
        ChangeDomain.Map => "MSB",
        ChangeDomain.Texture => "TPF",
        ChangeDomain.WholeFile => "FILE",
        _ => "PARAM"
    };
    public string TableName { get; set; } = "";
    public int RowID { get; set; }
    public string RowName { get; set; } = "";
    public string FieldName { get; set; } = "";
    public string FriendlyFieldName => Domain == ChangeDomain.Param
        ? FriendlyFieldNameResolver.Resolve(TableName, FieldName)
        : FieldName;
    public GameplayCategory Category => Domain == ChangeDomain.Param
        ? GameplayCategoryClassifier.Classify(TableName, FieldName)
        : GameplayCategory.Other;
    public string CategoryDisplayName => Domain == ChangeDomain.Param
        ? GameplayCategoryClassifier.GetMetadata(Category).DisplayName
        : DomainBadge;
    public bool ResolvedByCategoryRule { get; set; }
    public bool ResolvedByManualOverride { get; set; }

    /// <summary>Exact override key for Interactive Conflict Studio (Param / Event / Animation / File).</summary>
    public string OverrideKey { get; set; } = "";

    public string VanillaValue { get; set; } = "";
    public string ModAValue { get; set; } = "";
    public string ModBValue { get; set; } = "";
    public List<string> PerModValues { get; set; } = new();
    public string FinalValue { get; set; } = "";
    public string SourceMod { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Timestamp { get; set; } = "";
}

public class FieldConflict {
    public ChangeDomain Domain { get; set; } = ChangeDomain.Param;
    public string ParamName { get; set; } = "";
    public int RowID { get; set; }
    public string RowName { get; set; } = "";
    public string FieldName { get; set; } = "";
    public string OverrideKey { get; set; } = "";
    public GameplayCategory Category => Domain == ChangeDomain.Param
        ? GameplayCategoryClassifier.Classify(ParamName, FieldName)
        : GameplayCategory.Other;
    public bool ResolvedByCategoryRule { get; set; }
    public bool ResolvedByManualOverride { get; set; }
    public object? VanillaValue { get; set; }
    public object? ModAValue { get; set; }
    public object? ModBValue { get; set; }
    public object? ResolvedValue { get; set; }
    public string ChosenSource { get; set; } = "";
}

public class ConflictReport {
    public int TotalMergedRows { get; set; }
    public int TotalAddedRowsModA { get; set; }
    public int TotalAddedRowsModB { get; set; }
    public int TotalModifiedFieldsClean { get; set; }
    public List<FieldConflict> Conflicts { get; set; } = new();
    public List<MergeChangeEntry> Changes { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public HashSet<string> HealedLegacyMods { get; set; } = new(System.StringComparer.OrdinalIgnoreCase);
}
