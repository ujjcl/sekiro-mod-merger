using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SoulsFormats;

namespace SekiroModMerger.Core.Diff;

public enum ConflictPolicy {
    PreferModA,
    PreferModB
}

public class LegacyParamInspection {
    public bool IsLegacyPre106 { get; set; }
    public int MissingTableCount { get; set; }
    public List<string> MissingTables { get; set; } = new();
    public string Summary => IsLegacyPre106
        ? $"Pre-1.06 gameparam ({MissingTableCount} newer 1.06 table(s) missing) -> Auto-Heals cleanly to 1.06 GOTY"
        : "Sekiro 1.06 GOTY compatible";
}

public class ParamMerger {
    private readonly string _paramDefsDir;
    private readonly Dictionary<string, PARAMDEF> _paramDefs = new(StringComparer.OrdinalIgnoreCase);

    public ParamMerger(string paramDefsDir) {
        _paramDefs = new Dictionary<string, PARAMDEF>(StringComparer.OrdinalIgnoreCase);
        _paramDefsDir = paramDefsDir;
        LoadParamDefs();
    }

    public static LegacyParamInspection InspectLegacyGameParam(byte[] modBndBytes, byte[] vanillaBndBytes) {
        var res = new LegacyParamInspection();
        try {
            var vBnd = BND4.Read(vanillaBndBytes);
            var mBnd = BND4.Read(modBndBytes);
            var vNames = vBnd.Files
                .Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetFileName(f.Name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var mSet = new HashSet<string>(
                mBnd.Files
                    .Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase))
                    .Select(f => Path.GetFileName(f.Name)),
                StringComparer.OrdinalIgnoreCase);

            foreach (var vName in vNames) {
                if (!mSet.Contains(vName)) {
                    res.MissingTables.Add(vName);
                }
            }
            res.MissingTableCount = res.MissingTables.Count;
            res.IsLegacyPre106 = res.MissingTableCount > 0;
        } catch {
            // Non-standard or corrupted param; handled downstream
        }
        return res;
    }

    private static void UpsertBinderFile(BND4 bnd, string paramFileName, byte[] bytes, BinderFile? templateEntry = null) {
        var existing = bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(paramFileName, StringComparison.OrdinalIgnoreCase));
        if (existing != null) {
            existing.Bytes = bytes;
            return;
        }
        int nextId = bnd.Files.Count > 0 ? bnd.Files.Max(f => f.ID) + 1 : 0;
        var flags = templateEntry?.Flags ?? (bnd.Files.Count > 0 ? bnd.Files[0].Flags : Binder.FileFlags.Flag1);
        string fullName = templateEntry?.Name ?? paramFileName;
        bnd.Files.Add(new BinderFile(flags, nextId, fullName, bytes));
    }

    private void LoadParamDefs() {
        if (!Directory.Exists(_paramDefsDir)) return;

        foreach (var file in Directory.GetFiles(_paramDefsDir, "*.xml")) {
            try {
                var def = PARAMDEF.XmlDeserialize(file);
                if (!string.IsNullOrEmpty(def.ParamType)) {
                    _paramDefs[def.ParamType] = def;
                }
                string baseName = Path.GetFileNameWithoutExtension(file);
                _paramDefs[baseName] = def;
            } catch {
                // Ignore malformed individual defs
            }
        }
    }

    public (byte[] MergedBndBytes, ConflictReport Report) MergeGameParams(
        byte[] vanillaBndBytes,
        byte[] modABndBytes,
        byte[] modBBndBytes,
        ConflictPolicy policy = ConflictPolicy.PreferModB,
        string modAName = "Mod A",
        string modBName = "Mod B",
        CategoryMergeContext? categoryContext = null,
        StepManualOverrideContext? manualOverrides = null) {

        var report = new ConflictReport();
        var vanillaBnd = BND4.Read(vanillaBndBytes);
        var modABnd = BND4.Read(modABndBytes);
        var modBBnd = BND4.Read(modBBndBytes);

        // Always anchor resultBnd to Vanilla 1.06 GOTY so legacy pre-1.06 mods missing newer tables
        // (e.g., RematchWarpParam.param) are automatically healed onto 1.06 without crashing!
        var resultBnd = BND4.Read(vanillaBndBytes);

        var vFiles = vanillaBnd.Files.Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase)).GroupBy(f => Path.GetFileName(f.Name), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var aFiles = modABnd.Files.Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase)).GroupBy(f => Path.GetFileName(f.Name), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var bFiles = modBBnd.Files.Where(f => f.Name.EndsWith(".param", StringComparison.OrdinalIgnoreCase)).GroupBy(f => Path.GetFileName(f.Name), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // Legacy 2019 -> 1.06 GOTY Auto-Healer detection
        int missingA = vFiles.Keys.Count(k => !aFiles.ContainsKey(k));
        int missingB = vFiles.Keys.Count(k => !bFiles.ContainsKey(k));
        if (missingA > 0 && !modAName.Equals("Vanilla", StringComparison.OrdinalIgnoreCase) && !modAName.StartsWith("Merged(", StringComparison.OrdinalIgnoreCase)) {
            report.HealedLegacyMods.Add(modAName);
            report.Warnings.Add($"[1.06 Auto-Healer] Upgraded legacy pre-1.06 param container from '{modAName}' onto Sekiro 1.06 GOTY baseline (preserved {missingA} newer 1.06 table(s)).");
        }
        if (missingB > 0 && !modBName.Equals("Vanilla", StringComparison.OrdinalIgnoreCase)) {
            report.HealedLegacyMods.Add(modBName);
            report.Warnings.Add($"[1.06 Auto-Healer] Upgraded legacy pre-1.06 param container from '{modBName}' onto Sekiro 1.06 GOTY baseline (preserved {missingB} newer 1.06 table(s)).");
        }

        var allParamNames = vFiles.Keys.Union(aFiles.Keys).Union(bFiles.Keys).Distinct(StringComparer.OrdinalIgnoreCase);
        var touchedShopRowIds = new HashSet<int>();

        foreach (var pName in allParamNames) {
            bool hasV = vFiles.TryGetValue(pName, out var vEntry);
            bool hasA = aFiles.TryGetValue(pName, out var aEntry);
            bool hasB = bFiles.TryGetValue(pName, out var bEntry);

            if (!hasA && !hasB) continue;

            // Fast path: if both Mod A and Mod B are byte-identical to Vanilla (and no manual Vanilla override needs inspection), skip parsing!
            if (hasV && hasA && hasB &&
                aEntry!.Bytes.AsSpan().SequenceEqual(vEntry!.Bytes) &&
                bEntry!.Bytes.AsSpan().SequenceEqual(vEntry.Bytes)) {
                continue;
            }

            // Raw bytes fallback if exclusive to one mod (not in vanilla)
            if (hasA && !hasB && !hasV) {
                UpsertBinderFile(resultBnd, pName, aEntry!.Bytes, aEntry);
                continue;
            }
            if (hasB && !hasA && !hasV) {
                UpsertBinderFile(resultBnd, pName, bEntry!.Bytes, bEntry);
                continue;
            }

            // Read raw params
            PARAM? paramV = (hasV && vEntry != null) ? PARAM.Read(vEntry.Bytes) : null;
            PARAM? paramA = (hasA && aEntry != null) ? PARAM.Read(aEntry.Bytes) : null;
            PARAM? paramB = (hasB && bEntry != null) ? PARAM.Read(bEntry.Bytes) : null;

            // Find matching PARAMDEF
            string pType = Path.GetFileNameWithoutExtension(pName);
            PARAMDEF? def = null;
            if (paramB?.ParamType != null && _paramDefs.TryGetValue(paramB.ParamType, out var defFromType)) {
                def = defFromType;
            } else if (paramA?.ParamType != null && _paramDefs.TryGetValue(paramA.ParamType, out defFromType)) {
                def = defFromType;
            } else if (paramV?.ParamType != null && _paramDefs.TryGetValue(paramV.ParamType, out defFromType)) {
                def = defFromType;
            } else if (_paramDefs.TryGetValue(pType, out var defFromName)) {
                def = defFromName;
            }

            if (def == null) {
                var chosenFallback = (policy == ConflictPolicy.PreferModB ? (bEntry ?? aEntry ?? vEntry) : (aEntry ?? bEntry ?? vEntry))!;
                UpsertBinderFile(resultBnd, pName, chosenFallback.Bytes, chosenFallback);
                report.Warnings.Add($"ParamDef missing for {pName}. Kept whole file from {(policy == ConflictPolicy.PreferModB ? modBName : modAName)}.");
                continue;
            }

            try {
                paramV?.ApplyParamdef(def);
                paramA?.ApplyParamdef(def);
                paramB?.ApplyParamdef(def);

                var mergedParam = MergeParamTables(pName, (vEntry ?? bEntry ?? aEntry)!.Bytes, paramV, paramA, paramB, def, policy, report, modAName, modBName, touchedShopRowIds, categoryContext, manualOverrides);

                UpsertBinderFile(resultBnd, pName, mergedParam.Write(), vEntry ?? bEntry ?? aEntry);
            } catch (Exception ex) {
                var chosenFallback = (policy == ConflictPolicy.PreferModB ? (bEntry ?? aEntry ?? vEntry) : (aEntry ?? bEntry ?? vEntry))!;
                UpsertBinderFile(resultBnd, pName, chosenFallback.Bytes, chosenFallback);
                report.Warnings.Add($"ParamDef layout mismatch for {pName} ({ex.Message}). Preserved intact from {(policy == ConflictPolicy.PreferModB ? modBName : modAName)}.");
            }
        }

        // Perform Global Cross-Table Semantic Self-Healing Pass on mod-touched shop rows
        SemanticParamRules.PerformCrossTableSanityAndHealing(resultBnd, _paramDefs, report, touchedShopRowIds);

        return (resultBnd.Write(), report);
    }

    private PARAM MergeParamTables(
        string paramFileName,
        byte[] templateBytes,
        PARAM? paramV,
        PARAM? paramA,
        PARAM? paramB,
        PARAMDEF def,
        ConflictPolicy policy,
        ConflictReport report,
        string modAName,
        string modBName,
        HashSet<int> touchedShopRowIds,
        CategoryMergeContext? categoryContext = null,
        StepManualOverrideContext? manualOverrides = null) {

        string cleanTableName = Path.GetFileNameWithoutExtension(paramFileName);
        string nowStr = DateTime.Now.ToString("HH:mm:ss.fff");
        var touchedRowIds = new HashSet<int>();

        PARAM resultParam = PARAM.Read(templateBytes);
        resultParam.ApplyParamdef(def);

        var rowsV = paramV != null ? paramV.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First()) : new Dictionary<int, PARAM.Row>();
        var rowsA = paramA != null ? paramA.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First()) : new Dictionary<int, PARAM.Row>();
        var rowsB = paramB != null ? paramB.Rows.GroupBy(r => r.ID).ToDictionary(g => g.Key, g => g.First()) : new Dictionary<int, PARAM.Row>();

        var allRowIds = rowsV.Keys.Union(rowsA.Keys).Union(rowsB.Keys).OrderBy(id => id).ToList();
        var allTakenIds = new HashSet<int>(allRowIds);

        resultParam.Rows.Clear();

        bool isAtomicTable = SemanticParamRules.IsAtomicRowTable(paramFileName);
        bool isGoodsTable = SemanticParamRules.IsGoodsTable(paramFileName);
        bool isShopTable = SemanticParamRules.IsShopTable(paramFileName);
        string policyRuleText = policy == ConflictPolicy.PreferModB ? "Lower mod wins" : "Higher mod wins";

        foreach (var id in allRowIds) {
            bool inV = rowsV.TryGetValue(id, out var rV);
            bool inA = rowsA.TryGetValue(id, out var rA);
            bool inB = rowsB.TryGetValue(id, out var rB);

            // Case 1: Pure additions from Mod A
            if (inA && !inV && !inB) {
                resultParam.Rows.Add(rA!);
                report.TotalAddedRowsModA++;
                touchedRowIds.Add(id);
                if (isShopTable) touchedShopRowIds.Add(id);
                string resolvedName = EnglishNameResolver.ResolveRowName(cleanTableName, id, rA!.Name, rA);
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.AddedRow,
                    TableName = cleanTableName,
                    RowID = id,
                    RowName = resolvedName,
                    FieldName = "<New Row>",
                    VanillaValue = "(None)",
                    ModAValue = "Added",
                    ModBValue = "(None)",
                    FinalValue = "Added",
                    SourceMod = modAName,
                    Reason = $"New row added by {modAName}",
                    Timestamp = nowStr
                });
                continue;
            }

            // Case 2: Pure additions from Mod B
            if (inB && !inV && !inA) {
                resultParam.Rows.Add(rB!);
                report.TotalAddedRowsModB++;
                touchedRowIds.Add(id);
                if (isShopTable) touchedShopRowIds.Add(id);
                string resolvedName = EnglishNameResolver.ResolveRowName(cleanTableName, id, rB!.Name, rB);
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.AddedRow,
                    TableName = cleanTableName,
                    RowID = id,
                    RowName = resolvedName,
                    FieldName = "<New Row>",
                    VanillaValue = "(None)",
                    ModAValue = "(None)",
                    ModBValue = "Added",
                    FinalValue = "Added",
                    SourceMod = modBName,
                    Reason = $"New row added by {modBName}",
                    Timestamp = nowStr
                });
                continue;
            }

            // Case 3: Added by BOTH Mod A and Mod B (same ID, not in vanilla)
            if (inA && inB && !inV) {
                touchedRowIds.Add(id);
                if (isShopTable) touchedShopRowIds.Add(id);
                if (AreRowsEqual(rA!, rB!, def)) {
                    resultParam.Rows.Add(rA!);
                    report.TotalAddedRowsModA++;
                    string resolvedName = EnglishNameResolver.ResolveRowName(cleanTableName, id, rA!.Name, rA);
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.AddedRow,
                        TableName = cleanTableName,
                        RowID = id,
                        RowName = resolvedName,
                        FieldName = "<New Row>",
                        VanillaValue = "(None)",
                        ModAValue = "Added",
                        ModBValue = "Added",
                        FinalValue = "Added",
                        SourceMod = "Both (Identical)",
                        Reason = "Identical new row added by both mods",
                        Timestamp = nowStr
                    });
                } else {
                    var rowCat = GameplayCategoryClassifier.Classify(cleanTableName, "<NewRow>");
                    var (rowPolicy, isCatRule, _) = categoryContext != null
                        ? categoryContext.ResolveFieldPolicy(rowCat, cleanTableName, id, "<NewRow>", policy)
                        : (policy, false, (string?)null);

                    var chosen = (rowPolicy == ConflictPolicy.PreferModB) ? rB! : rA!;
                    var other = (rowPolicy == ConflictPolicy.PreferModB) ? rA! : rB!;
                    string winnerName = (rowPolicy == ConflictPolicy.PreferModB) ? modBName : modAName;
                    resultParam.Rows.Add(chosen);
                    string resolvedName = EnglishNameResolver.ResolveRowName(cleanTableName, id, chosen.Name, chosen);

                    if (isShopTable &&
                        SemanticParamRules.TrySmartShopPreservation(other, chosen, def, allTakenIds, out var extraShopRow, out var shopNote)) {
                        resultParam.Rows.Add(extraShopRow!);
                        touchedRowIds.Add(extraShopRow!.ID);
                        touchedShopRowIds.Add(extraShopRow.ID);
                        report.TotalAddedRowsModA++;
                        report.Warnings.Add($"[Smart Shop Engine] ID Clash on {id}: {shopNote}");
                        report.Changes.Add(new MergeChangeEntry {
                            Kind = ChangeKind.SmartMerged,
                            TableName = cleanTableName,
                            RowID = id,
                            RowName = resolvedName,
                            FieldName = $"equipId -> Reallocated #{extraShopRow.ID}",
                            VanillaValue = "(None)",
                            ModAValue = FormatValue(rA!["equipId"]?.Value),
                            ModBValue = FormatValue(rB!["equipId"]?.Value),
                            FinalValue = $"Both Kept (#{id} & #{extraShopRow.ID})",
                            SourceMod = "Both (Smart Shop)",
                            Reason = shopNote,
                            Timestamp = nowStr
                        });
                    } else if (SemanticParamRules.IsItemLotTable(paramFileName) &&
                               SemanticParamRules.TrySmartItemLotPreservation(other, chosen, def, out var lootClashNote)) {
                        report.TotalModifiedFieldsClean++;
                        report.Warnings.Add($"[Smart Loot Engine] ID Clash on {id}: {lootClashNote}");
                        report.Changes.Add(new MergeChangeEntry {
                            Kind = ChangeKind.SmartMerged,
                            TableName = cleanTableName,
                            RowID = id,
                            RowName = resolvedName,
                            FieldName = "lotItemId01..08",
                            VanillaValue = "(None)",
                            ModAValue = rA!.Name ?? "Added",
                            ModBValue = rB!.Name ?? "Added",
                            FinalValue = "Combined Slots",
                            SourceMod = "Both (Smart Loot)",
                            Reason = lootClashNote,
                            Timestamp = nowStr
                        });
                    } else {
                        report.Conflicts.Add(new FieldConflict {
                            ParamName = cleanTableName,
                            RowID = id,
                            RowName = resolvedName,
                            FieldName = "<New Row ID Clash>",
                            VanillaValue = null,
                            ModAValue = rA!.Name,
                            ModBValue = rB!.Name,
                            ResolvedValue = chosen.Name,
                            ChosenSource = winnerName
                        });
                        report.Changes.Add(new MergeChangeEntry {
                            Kind = ChangeKind.ConflictResolved,
                            TableName = cleanTableName,
                            RowID = id,
                            RowName = resolvedName,
                            FieldName = "<New Row ID Clash>",
                            VanillaValue = "(None)",
                            ModAValue = rA.Name ?? "Row A",
                            ModBValue = rB.Name ?? "Row B",
                            FinalValue = chosen.Name ?? winnerName,
                            SourceMod = winnerName,
                            Reason = $"Both added Row {id} differently; resolved via '{policyRuleText}'",
                            Timestamp = nowStr
                        });
                    }
                }
                continue;
            }

            // Case 4: Exists in Vanilla and at least one Mod
            if (inV) {
                if (isAtomicTable) {
                    bool modAChangedRow = inA && !AreRowsEqual(rA!, rV!, def);
                    bool modBChangedRow = inB && !AreRowsEqual(rB!, rV!, def);

                    if (!modAChangedRow && !modBChangedRow) {
                        resultParam.Rows.Add(rV!);
                    } else if (modAChangedRow && !modBChangedRow) {
                        resultParam.Rows.Add(rA!);
                        touchedRowIds.Add(id);
                        if (isShopTable) touchedShopRowIds.Add(id);
                        RecordRowFieldDiffs(cleanTableName, id, rV!, rA!, rB, def, true, false, modAName, modBName, policy, policyRuleText, nowStr, report);
                    } else if (!modAChangedRow && modBChangedRow) {
                        resultParam.Rows.Add(rB!);
                        touchedRowIds.Add(id);
                        if (isShopTable) touchedShopRowIds.Add(id);
                        RecordRowFieldDiffs(cleanTableName, id, rV!, rA, rB!, def, false, true, modAName, modBName, policy, policyRuleText, nowStr, report);
                    } else {
                        var rowCat = GameplayCategoryClassifier.Classify(cleanTableName, "<Row>");
                        var (rowPolicy, isCatRule, _) = categoryContext != null
                            ? categoryContext.ResolveFieldPolicy(rowCat, cleanTableName, id, "<Row>", policy)
                            : (policy, false, (string?)null);

                        bool isManualRow = false;
                        if (manualOverrides != null) {
                            var (mRowChoice, _) = manualOverrides.TryGetParamField(cleanTableName, id, "<Row>");
                            if (mRowChoice == ManualOverrideChoice.UseVanilla) {
                                resultParam.Rows.Add(rV!);
                                report.TotalMergedRows++;
                                continue;
                            } else if (mRowChoice == ManualOverrideChoice.UseModA) {
                                rowPolicy = ConflictPolicy.PreferModA;
                                isManualRow = true;
                            } else if (mRowChoice == ManualOverrideChoice.UseModB) {
                                rowPolicy = ConflictPolicy.PreferModB;
                                isManualRow = true;
                            }
                        }

                        touchedRowIds.Add(id);
                        if (isShopTable) touchedShopRowIds.Add(id);
                        var chosen = (rowPolicy == ConflictPolicy.PreferModB) ? rB! : rA!;
                        var other = (rowPolicy == ConflictPolicy.PreferModB) ? rA! : rB!;
                        string effectiveRuleText = isManualRow
                            ? "Manual Override"
                            : (isCatRule ? $"Category Rule: {GameplayCategoryClassifier.GetMetadata(rowCat).DisplayName}" : policyRuleText);
                        resultParam.Rows.Add(chosen);
                        string resolvedName = EnglishNameResolver.ResolveRowName(cleanTableName, id, chosen.Name, chosen);

                        if (isShopTable &&
                            SemanticParamRules.TrySmartShopPreservation(other, chosen, def, allTakenIds, out var extraRow, out var note)) {
                            resultParam.Rows.Add(extraRow!);
                            touchedRowIds.Add(extraRow!.ID);
                            touchedShopRowIds.Add(extraRow.ID);
                            report.TotalAddedRowsModA++;
                            report.Warnings.Add($"[Smart Shop Engine] Row {id}: {note}");
                            report.Changes.Add(new MergeChangeEntry {
                                Kind = ChangeKind.SmartMerged,
                                TableName = cleanTableName,
                                RowID = id,
                                RowName = resolvedName,
                                FieldName = $"equipId -> Reallocated #{extraRow.ID}",
                                VanillaValue = FormatValue(rV!["equipId"]?.Value),
                                ModAValue = FormatValue(rA!["equipId"]?.Value),
                                ModBValue = FormatValue(rB!["equipId"]?.Value),
                                FinalValue = $"Both Kept (#{id} & #{extraRow.ID})",
                                SourceMod = "Both (Smart Shop)",
                                Reason = note,
                                Timestamp = nowStr
                            });
                        } else if (SemanticParamRules.IsItemLotTable(paramFileName) &&
                                   SemanticParamRules.TrySmartItemLotPreservation(other, chosen, def, out var lootNote)) {
                            report.TotalModifiedFieldsClean++;
                            report.Warnings.Add($"[Smart Loot Engine] Row {id}: {lootNote}");
                            report.Changes.Add(new MergeChangeEntry {
                                Kind = ChangeKind.SmartMerged,
                                TableName = cleanTableName,
                                RowID = id,
                                RowName = resolvedName,
                                FieldName = "lotItemId01..08",
                                VanillaValue = "Vanilla Slots",
                                ModAValue = "Mod A Drops",
                                ModBValue = "Mod B Drops",
                                FinalValue = "Combined Drops",
                                SourceMod = "Both (Smart Loot)",
                                Reason = lootNote,
                                Timestamp = nowStr
                            });
                        } else {
                            RecordRowFieldDiffs(cleanTableName, id, rV!, rA!, rB!, def, true, true, modAName, modBName, rowPolicy, effectiveRuleText, nowStr, report);
                        }
                    }
                    report.TotalMergedRows++;
                    continue;
                }

                // Standard Tables: 3-Way Field-by-Field Merge
                var targetRow = new PARAM.Row(id, (rB?.Name ?? rA?.Name ?? rV!.Name), def);
                string? cachedRowName = null;
                string GetRowName() => cachedRowName ??= EnglishNameResolver.ResolveRowName(cleanTableName, id, targetRow.Name, targetRow);

                for (int i = 0; i < def.Fields.Count; i++) {
                    var field = def.Fields[i];
                    string fName = field.InternalName;
                    var cellV = rV?.Cells[i];
                    var cellA = inA ? rA?.Cells[i] : null;
                    var cellB = inB ? rB?.Cells[i] : null;

                    object? valV = cellV?.Value;
                    object? valA = cellA?.Value;
                    object? valB = cellB?.Value;

                    bool modAChanged = inA && !ValuesEqual(valA, valV);
                    bool modBChanged = inB && !ValuesEqual(valB, valV);

                    if (!modAChanged && !modBChanged) {
                        targetRow.Cells[i].Value = valV!;
                        continue;
                    }

                    touchedRowIds.Add(id);

                    var fieldCat = GameplayCategoryClassifier.Classify(cleanTableName, fName);
                    string fieldOverrideKey = ManualOverrideSet.MakeParamKey(cleanTableName, id, fName);

                    // TIER 1 (HIGHEST PRIORITY): Surgical Manual Field Override from Interactive Conflict Studio
                    if (manualOverrides != null) {
                        var (mChoice, mLabel) = manualOverrides.TryGetParamField(cleanTableName, id, fName);
                        if (mChoice == ManualOverrideChoice.UseVanilla) {
                            targetRow.Cells[i].Value = valV!;
                            report.Changes.Add(new MergeChangeEntry {
                                Kind = ChangeKind.ConflictResolved,
                                Domain = ChangeDomain.Param,
                                TableName = cleanTableName,
                                RowID = id,
                                RowName = GetRowName(),
                                FieldName = fName,
                                OverrideKey = fieldOverrideKey,
                                ResolvedByManualOverride = true,
                                VanillaValue = FormatValue(valV),
                                ModAValue = FormatValue(valA),
                                ModBValue = FormatValue(valB),
                                FinalValue = FormatValue(valV),
                                SourceMod = "Vanilla",
                                Reason = "Manual Override: Reverted to Vanilla",
                                Timestamp = nowStr
                            });
                            continue;
                        }
                        if (mChoice == ManualOverrideChoice.UseModA || mChoice == ManualOverrideChoice.UseModB) {
                            object chosenVal = (mChoice == ManualOverrideChoice.UseModB) ? (valB ?? valV!) : (valA ?? valV!);
                            string winnerName = (mChoice == ManualOverrideChoice.UseModB) ? modBName : modAName;
                            string displayWinner = string.IsNullOrWhiteSpace(mLabel) ? winnerName : mLabel;
                            targetRow.Cells[i].Value = chosenVal;

                            report.Conflicts.Add(new FieldConflict {
                                Domain = ChangeDomain.Param,
                                ParamName = cleanTableName,
                                RowID = id,
                                RowName = GetRowName(),
                                FieldName = fName,
                                OverrideKey = fieldOverrideKey,
                                ResolvedByManualOverride = true,
                                VanillaValue = valV,
                                ModAValue = valA,
                                ModBValue = valB,
                                ResolvedValue = chosenVal,
                                ChosenSource = winnerName
                            });
                            report.Changes.Add(new MergeChangeEntry {
                                Kind = ChangeKind.ConflictResolved,
                                Domain = ChangeDomain.Param,
                                TableName = cleanTableName,
                                RowID = id,
                                RowName = GetRowName(),
                                FieldName = fName,
                                OverrideKey = fieldOverrideKey,
                                ResolvedByManualOverride = true,
                                VanillaValue = FormatValue(valV),
                                ModAValue = FormatValue(valA),
                                ModBValue = FormatValue(valB),
                                FinalValue = FormatValue(chosenVal),
                                SourceMod = winnerName,
                                Reason = $"Manual Override: {displayWinner} chosen by user",
                                Timestamp = nowStr
                            });
                            continue;
                        }
                    }

                    // SMART DOMAIN RULE FOR SEKIRO GOODS saleValue:
                    if (isGoodsTable && fName.Equals("saleValue", StringComparison.OrdinalIgnoreCase) && (modAChanged || modBChanged)) {
                        int svA = inA && valA != null ? Convert.ToInt32(valA) : -1;
                        int svB = inB && valB != null ? Convert.ToInt32(valB) : -1;

                        if (svA >= 0 && svB < 0) {
                            targetRow.Cells[i].Value = valA!;
                            report.TotalModifiedFieldsClean++;
                            report.Changes.Add(new MergeChangeEntry {
                                Kind = ChangeKind.SmartMerged,
                                TableName = cleanTableName,
                                RowID = id,
                                RowName = GetRowName(),
                                FieldName = fName,
                                OverrideKey = fieldOverrideKey,
                                VanillaValue = FormatValue(valV),
                                ModAValue = FormatValue(valA),
                                ModBValue = FormatValue(valB),
                                FinalValue = FormatValue(valA),
                                SourceMod = modAName,
                                Reason = $"Smart Shop Protection: Preserved purchasable saleValue={svA} from {modAName}",
                                Timestamp = nowStr
                            });
                            continue;
                        } else if (svB >= 0 && svA < 0) {
                            targetRow.Cells[i].Value = valB!;
                            report.TotalModifiedFieldsClean++;
                            report.Changes.Add(new MergeChangeEntry {
                                Kind = ChangeKind.SmartMerged,
                                TableName = cleanTableName,
                                RowID = id,
                                RowName = GetRowName(),
                                FieldName = fName,
                                OverrideKey = fieldOverrideKey,
                                VanillaValue = FormatValue(valV),
                                ModAValue = FormatValue(valA),
                                ModBValue = FormatValue(valB),
                                FinalValue = FormatValue(valB),
                                SourceMod = modBName,
                                Reason = $"Smart Shop Protection: Preserved purchasable saleValue={svB} from {modBName}",
                                Timestamp = nowStr
                            });
                            continue;
                        }
                    }

                    if (modAChanged && !modBChanged) {
                        targetRow.Cells[i].Value = valA!;
                        report.TotalModifiedFieldsClean++;
                        report.Changes.Add(new MergeChangeEntry {
                            Kind = ChangeKind.CleanMerge,
                            TableName = cleanTableName,
                            RowID = id,
                            RowName = GetRowName(),
                            FieldName = fName,
                            OverrideKey = fieldOverrideKey,
                            VanillaValue = FormatValue(valV),
                            ModAValue = FormatValue(valA),
                            ModBValue = FormatValue(valB),
                            FinalValue = FormatValue(valA),
                            SourceMod = modAName,
                            Reason = $"Modified only by {modAName}",
                            Timestamp = nowStr
                        });
                    } else if (!modAChanged && modBChanged) {
                        targetRow.Cells[i].Value = valB!;
                        report.TotalModifiedFieldsClean++;
                        report.Changes.Add(new MergeChangeEntry {
                            Kind = ChangeKind.CleanMerge,
                            TableName = cleanTableName,
                            RowID = id,
                            RowName = GetRowName(),
                            FieldName = fName,
                            OverrideKey = fieldOverrideKey,
                            VanillaValue = FormatValue(valV),
                            ModAValue = FormatValue(valA),
                            ModBValue = FormatValue(valB),
                            FinalValue = FormatValue(valB),
                            SourceMod = modBName,
                            Reason = $"Modified only by {modBName}",
                            Timestamp = nowStr
                        });
                    } else {
                        if (ValuesEqual(valA, valB)) {
                            targetRow.Cells[i].Value = valA!;
                            report.TotalModifiedFieldsClean++;
                            report.Changes.Add(new MergeChangeEntry {
                                Kind = ChangeKind.CleanMerge,
                                TableName = cleanTableName,
                                RowID = id,
                                RowName = GetRowName(),
                                FieldName = fName,
                                OverrideKey = fieldOverrideKey,
                                VanillaValue = FormatValue(valV),
                                ModAValue = FormatValue(valA),
                                ModBValue = FormatValue(valB),
                                FinalValue = FormatValue(valA),
                                SourceMod = "Both (Identical)",
                                Reason = "Both mods set the exact same value",
                                Timestamp = nowStr
                            });
                        } else {
                            var (effectivePolicy, isCatRule, _) = categoryContext != null
                                ? categoryContext.ResolveFieldPolicy(fieldCat, cleanTableName, id, fName, policy)
                                : (policy, false, (string?)null);

                            object chosenVal = (effectivePolicy == ConflictPolicy.PreferModB) ? valB! : valA!;
                            string winnerName = (effectivePolicy == ConflictPolicy.PreferModB) ? modBName : modAName;
                            targetRow.Cells[i].Value = chosenVal;

                            string conflictReason = isCatRule
                                ? $"Category Rule ({GameplayCategoryClassifier.GetMetadata(fieldCat).DisplayName}): {winnerName} wins"
                                : $"Conflict resolved in favor of {winnerName} ({policyRuleText})";

                            report.Conflicts.Add(new FieldConflict {
                                Domain = ChangeDomain.Param,
                                ParamName = cleanTableName,
                                RowID = id,
                                RowName = GetRowName(),
                                FieldName = fName,
                                OverrideKey = fieldOverrideKey,
                                ResolvedByCategoryRule = isCatRule,
                                VanillaValue = valV,
                                ModAValue = valA,
                                ModBValue = valB,
                                ResolvedValue = chosenVal,
                                ChosenSource = winnerName
                            });
                            report.Changes.Add(new MergeChangeEntry {
                                Kind = ChangeKind.ConflictResolved,
                                Domain = ChangeDomain.Param,
                                TableName = cleanTableName,
                                RowID = id,
                                RowName = GetRowName(),
                                FieldName = fName,
                                OverrideKey = fieldOverrideKey,
                                ResolvedByCategoryRule = isCatRule,
                                VanillaValue = FormatValue(valV),
                                ModAValue = FormatValue(valA),
                                ModBValue = FormatValue(valB),
                                FinalValue = FormatValue(chosenVal),
                                SourceMod = winnerName,
                                Reason = conflictReason,
                                Timestamp = nowStr
                            });
                        }
                    }
                }

                resultParam.Rows.Add(targetRow);
                report.TotalMergedRows++;
            }
        }

        SemanticParamRules.SanitizeMergedParam(paramFileName, resultParam, def, report, touchedRowIds);

        return resultParam;
    }

    private static void RecordRowFieldDiffs(
        string cleanTableName,
        int id,
        PARAM.Row rV,
        PARAM.Row? rA,
        PARAM.Row? rB,
        PARAMDEF def,
        bool modAChangedRow,
        bool modBChangedRow,
        string modAName,
        string modBName,
        ConflictPolicy policy,
        string policyRuleText,
        string nowStr,
        ConflictReport report) {

        var refRow = (policy == ConflictPolicy.PreferModB ? (rB ?? rA) : (rA ?? rB)) ?? rV;
        string rowName = EnglishNameResolver.ResolveRowName(cleanTableName, id, refRow.Name, refRow);

        for (int i = 0; i < def.Fields.Count; i++) {
            string fName = def.Fields[i].InternalName;
            object? valV = rV.Cells[i].Value;
            object? valA = rA != null ? rA.Cells[i].Value : valV;
            object? valB = rB != null ? rB.Cells[i].Value : valV;

            bool aDiff = rA != null && !ValuesEqual(valA, valV);
            bool bDiff = rB != null && !ValuesEqual(valB, valV);
            if (!aDiff && !bDiff) continue;

            if (modAChangedRow && !modBChangedRow) {
                report.TotalModifiedFieldsClean++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.CleanMerge,
                    TableName = cleanTableName,
                    RowID = id,
                    RowName = rowName,
                    FieldName = fName,
                    VanillaValue = FormatValue(valV),
                    ModAValue = FormatValue(valA),
                    ModBValue = FormatValue(valB),
                    FinalValue = FormatValue(valA),
                    SourceMod = modAName,
                    Reason = $"Modified only by {modAName}",
                    Timestamp = nowStr
                });
            } else if (!modAChangedRow && modBChangedRow) {
                report.TotalModifiedFieldsClean++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.CleanMerge,
                    TableName = cleanTableName,
                    RowID = id,
                    RowName = rowName,
                    FieldName = fName,
                    VanillaValue = FormatValue(valV),
                    ModAValue = FormatValue(valA),
                    ModBValue = FormatValue(valB),
                    FinalValue = FormatValue(valB),
                    SourceMod = modBName,
                    Reason = $"Modified only by {modBName}",
                    Timestamp = nowStr
                });
            } else {
                string winnerName = (policy == ConflictPolicy.PreferModB) ? modBName : modAName;
                object? chosenVal = (policy == ConflictPolicy.PreferModB) ? valB : valA;
                if (ValuesEqual(valA, valB)) {
                    report.TotalModifiedFieldsClean++;
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.CleanMerge,
                        TableName = cleanTableName,
                        RowID = id,
                        RowName = rowName,
                        FieldName = fName,
                        VanillaValue = FormatValue(valV),
                        ModAValue = FormatValue(valA),
                        ModBValue = FormatValue(valB),
                        FinalValue = FormatValue(valA),
                        SourceMod = "Both (Identical)",
                        Reason = "Both mods set the exact same value",
                        Timestamp = nowStr
                    });
                } else {
                    report.Conflicts.Add(new FieldConflict {
                        ParamName = cleanTableName,
                        RowID = id,
                        RowName = rowName,
                        FieldName = fName,
                        VanillaValue = valV,
                        ModAValue = valA,
                        ModBValue = valB,
                        ResolvedValue = chosenVal,
                        ChosenSource = winnerName
                    });
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.ConflictResolved,
                        TableName = cleanTableName,
                        RowID = id,
                        RowName = rowName,
                        FieldName = fName,
                        VanillaValue = FormatValue(valV),
                        ModAValue = FormatValue(valA),
                        ModBValue = FormatValue(valB),
                        FinalValue = FormatValue(chosenVal),
                        SourceMod = winnerName,
                        Reason = $"Atomic row conflict resolved in favor of {winnerName} ({policyRuleText})",
                        Timestamp = nowStr
                    });
                }
            }
        }
    }

    private static string FormatValue(object? val) {
        if (val == null) return "null";
        if (val is byte[] bytes) {
            return bytes.Length == 0 ? "[]" : $"byte[{bytes.Length}]";
        }
        if (val is float f) return f.ToString("G6");
        if (val is double d) return d.ToString("G6");
        return val.ToString() ?? "";
    }

    private static bool ValuesEqual(object? a, object? b) {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;
        if (a is byte[] ba && b is byte[] bb) return ba.AsSpan().SequenceEqual(bb);
        return a.Equals(b);
    }

    private static bool AreRowsEqual(PARAM.Row a, PARAM.Row b, PARAMDEF def) {
        if (a.Cells.Count != b.Cells.Count) return false;
        for (int i = 0; i < a.Cells.Count; i++) {
            if (!ValuesEqual(a.Cells[i].Value, b.Cells[i].Value)) return false;
        }
        return true;
    }
}
