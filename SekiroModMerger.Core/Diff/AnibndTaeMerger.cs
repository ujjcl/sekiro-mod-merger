using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SoulsFormats;
using SoulsFormats.Formats.TAE;

namespace SekiroModMerger.Core.Diff;

/// <summary>
/// 3-Way ANIBND + TAE animation merger for Sekiro: Shadows Die Twice.
/// Merges character and boss animation binders (e.g. chr/c0000.anibnd.dcx, chr/cXXXX.anibnd.dcx) at two levels:
///   1) Individual .hkx animation clips inside BND4 (3-way byte diff against Vanilla)
///   2) Individual TAE.Animation entries inside .tae TimeAct files (per-Animation.ID 3-way merge,
///      comparing animation metadata, events, timings, and parameter bytes against Vanilla)
/// Preserves non-overlapping edits from both mods, reports colliding Animation IDs for manual
/// selection, and falls back to the preferred mod if a TAE sub-file fails to parse.
/// </summary>
public static class AnibndTaeMerger {
    public static (byte[] MergedBytes, ConflictReport Report) MergeAnibnd(
        byte[]? vanillaBytes,
        byte[] modABytes,
        byte[] modBBytes,
        string relPath,
        ConflictPolicy policy = ConflictPolicy.PreferModB,
        string modAName = "Mod A",
        string modBName = "Mod B",
        StepManualOverrideContext? manualOverrides = null) {

        var report = new ConflictReport();
        string nowStr = DateTime.Now.ToString("HH:mm:ss.fff");
        string fileLabel = Path.GetFileName(relPath);

        var bndV = vanillaBytes != null ? BND4.Read(vanillaBytes) : null;
        var bndA = BND4.Read(modABytes);
        var bndB = BND4.Read(modBBytes);

        // Anchor header/compression settings to preferred mod (or vanilla if available)
        byte[] anchorRaw = (policy == ConflictPolicy.PreferModB) ? modBBytes : modABytes;
        var resultBnd = BND4.Read(anchorRaw);

        var mapV = bndV != null ? IndexFiles(bndV) : new Dictionary<string, BinderFile>(StringComparer.OrdinalIgnoreCase);
        var mapA = IndexFiles(bndA);
        var mapB = IndexFiles(bndB);

        var allNames = mapV.Keys.Union(mapA.Keys, StringComparer.OrdinalIgnoreCase)
            .Union(mapB.Keys, StringComparer.OrdinalIgnoreCase)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        int mergedHkxCount = 0;
        int mergedTaeAnims = 0;

        foreach (var name in allNames) {
            bool inV = mapV.TryGetValue(name, out var fV);
            bool inA = mapA.TryGetValue(name, out var fA);
            bool inB = mapB.TryGetValue(name, out var fB);

            if (!inA && !inB) continue;

            bool isTae = name.EndsWith(".tae", StringComparison.OrdinalIgnoreCase);

            // Fast path: identical to vanilla in both mods
            if (inV && inA && inB &&
                fA!.Bytes.AsSpan().SequenceEqual(fV!.Bytes) &&
                fB!.Bytes.AsSpan().SequenceEqual(fV.Bytes)) {
                UpsertFile(resultBnd, fV);
                continue;
            }

            // Exclusive new sub-file in Mod A (e.g. new custom .hkx combat art animation!)
            if (inA && !inV && !inB) {
                var (mChoice, _) = manualOverrides != null
                    ? manualOverrides.TryGetAnimation(relPath, name)
                    : (ManualOverrideChoice.None, "");
                if (mChoice == ManualOverrideChoice.UseVanilla) {
                    RemoveFile(resultBnd, name);
                    continue;
                }
                UpsertFile(resultBnd, fA!);
                mergedHkxCount++;
                report.TotalAddedRowsModA++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.AddedRow,
                    Domain = ChangeDomain.Animation,
                    TableName = fileLabel,
                    RowID = fA!.ID,
                    RowName = name,
                    FieldName = isTae ? "TAE File" : "Animation Clip",
                    OverrideKey = ManualOverrideSet.MakeAnimationKey(relPath, name),
                    VanillaValue = "(None)",
                    ModAValue = $"{fA.Bytes.Length:N0} B",
                    ModBValue = "(None)",
                    FinalValue = $"{fA.Bytes.Length:N0} B",
                    SourceMod = modAName,
                    Reason = $"New animation entry added by {modAName}",
                    Timestamp = nowStr
                });
                continue;
            }

            // Exclusive new sub-file in Mod B
            if (inB && !inV && !inA) {
                var (mChoice, _) = manualOverrides != null
                    ? manualOverrides.TryGetAnimation(relPath, name)
                    : (ManualOverrideChoice.None, "");
                if (mChoice == ManualOverrideChoice.UseVanilla) {
                    RemoveFile(resultBnd, name);
                    continue;
                }
                UpsertFile(resultBnd, fB!);
                mergedHkxCount++;
                report.TotalAddedRowsModB++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.AddedRow,
                    Domain = ChangeDomain.Animation,
                    TableName = fileLabel,
                    RowID = fB!.ID,
                    RowName = name,
                    FieldName = isTae ? "TAE File" : "Animation Clip",
                    OverrideKey = ManualOverrideSet.MakeAnimationKey(relPath, name),
                    VanillaValue = "(None)",
                    ModAValue = "(None)",
                    ModBValue = $"{fB.Bytes.Length:N0} B",
                    FinalValue = $"{fB.Bytes.Length:N0} B",
                    SourceMod = modBName,
                    Reason = $"New animation entry added by {modBName}",
                    Timestamp = nowStr
                });
                continue;
            }

            // TAE TimeAct event file: per-Animation.ID 3-way merge
            if (isTae && inA && inB) {
                bool aDiffV = !inV || !fA!.Bytes.AsSpan().SequenceEqual(fV!.Bytes);
                bool bDiffV = !inV || !fB!.Bytes.AsSpan().SequenceEqual(fV!.Bytes);

                if (inV && aDiffV && !bDiffV) {
                    UpsertFile(resultBnd, fA!);
                    mergedTaeAnims++;
                    report.TotalModifiedFieldsClean++;
                    continue;
                }
                if (inV && !aDiffV && bDiffV) {
                    UpsertFile(resultBnd, fB!);
                    mergedTaeAnims++;
                    report.TotalModifiedFieldsClean++;
                    continue;
                }
                if (fA!.Bytes.AsSpan().SequenceEqual(fB!.Bytes)) {
                    UpsertFile(resultBnd, fA);
                    continue;
                }

                try {
                    var (mergedTaeBytes, taeMergedCount) = MergeTaeFile(
                        fV?.Bytes, fA.Bytes, fB.Bytes, relPath, fileLabel, name, policy, modAName, modBName, manualOverrides, report, nowStr);
                    var template = (policy == ConflictPolicy.PreferModB) ? fB : fA;
                    UpsertFileBytes(resultBnd, template, mergedTaeBytes);
                    mergedTaeAnims += taeMergedCount;
                } catch (Exception ex) {
                    var fallback = (policy == ConflictPolicy.PreferModB) ? fB : fA;
                    UpsertFile(resultBnd, fallback);
                    report.Warnings.Add($"[ANIBND/TAE] Non-standard TAE layout in {fileLabel}/{name} ({ex.Message}); preserved intact from {(policy == ConflictPolicy.PreferModB ? modBName : modAName)}.");
                }
                continue;
            }

            // Sub-file (.hkx / metadata) present in Vanilla and/or both mods
            string subOverrideKey = ManualOverrideSet.MakeAnimationKey(relPath, name);
            var (subManual, subManualLabel) = manualOverrides != null
                ? manualOverrides.TryGetAnimation(relPath, name)
                : (ManualOverrideChoice.None, "");

            if (inV) {
                bool aChanged = inA && !fA!.Bytes.AsSpan().SequenceEqual(fV!.Bytes);
                bool bChanged = inB && !fB!.Bytes.AsSpan().SequenceEqual(fV!.Bytes);

                if (subManual == ManualOverrideChoice.UseVanilla) {
                    UpsertFile(resultBnd, fV!);
                    if (aChanged || bChanged) {
                        RecordSubfileManual(report, fileLabel, fV!.ID, name, subOverrideKey, fV, fA, fB, fV, "Vanilla", "Manual Override: Reverted clip to Vanilla", nowStr);
                    }
                    continue;
                }
                if (subManual == ManualOverrideChoice.UseModA && inA) {
                    UpsertFile(resultBnd, fA!);
                    RecordSubfileManual(report, fileLabel, fA!.ID, name, subOverrideKey, fV, fA, fB, fA, modAName, $"Manual Override: {subManualLabel} chosen by user", nowStr);
                    continue;
                }
                if (subManual == ManualOverrideChoice.UseModB && inB) {
                    UpsertFile(resultBnd, fB!);
                    RecordSubfileManual(report, fileLabel, fB!.ID, name, subOverrideKey, fV, fA, fB, fB, modBName, $"Manual Override: {subManualLabel} chosen by user", nowStr);
                    continue;
                }

                if (!aChanged && !bChanged) {
                    UpsertFile(resultBnd, fV!);
                } else if (aChanged && !bChanged) {
                    UpsertFile(resultBnd, fA!);
                    mergedHkxCount++;
                    report.TotalModifiedFieldsClean++;
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.CleanMerge,
                        Domain = ChangeDomain.Animation,
                        TableName = fileLabel,
                        RowID = fA!.ID,
                        RowName = name,
                        FieldName = "Animation Clip",
                        OverrideKey = subOverrideKey,
                        VanillaValue = $"{fV!.Bytes.Length:N0} B",
                        ModAValue = $"{fA.Bytes.Length:N0} B (Modified)",
                        ModBValue = $"{fV.Bytes.Length:N0} B",
                        FinalValue = $"{fA.Bytes.Length:N0} B",
                        SourceMod = modAName,
                        Reason = $"3-Way ANIBND: Modified only by {modAName}",
                        Timestamp = nowStr
                    });
                } else if (!aChanged && bChanged) {
                    UpsertFile(resultBnd, fB!);
                    mergedHkxCount++;
                    report.TotalModifiedFieldsClean++;
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.CleanMerge,
                        Domain = ChangeDomain.Animation,
                        TableName = fileLabel,
                        RowID = fB!.ID,
                        RowName = name,
                        FieldName = "Animation Clip",
                        OverrideKey = subOverrideKey,
                        VanillaValue = $"{fV!.Bytes.Length:N0} B",
                        ModAValue = $"{fV.Bytes.Length:N0} B",
                        ModBValue = $"{fB.Bytes.Length:N0} B (Modified)",
                        FinalValue = $"{fB.Bytes.Length:N0} B",
                        SourceMod = modBName,
                        Reason = $"3-Way ANIBND: Modified only by {modBName}",
                        Timestamp = nowStr
                    });
                } else {
                    if (fA!.Bytes.AsSpan().SequenceEqual(fB!.Bytes)) {
                        UpsertFile(resultBnd, fA);
                        report.TotalModifiedFieldsClean++;
                    } else {
                        var chosen = (policy == ConflictPolicy.PreferModB) ? fB : fA;
                        string winner = (policy == ConflictPolicy.PreferModB) ? modBName : modAName;
                        UpsertFile(resultBnd, chosen);
                        RecordSubfileConflict(report, fileLabel, chosen.ID, name, subOverrideKey, fV, fA, fB, chosen, winner, nowStr);
                    }
                }
            } else if (inA && inB) {
                if (subManual == ManualOverrideChoice.UseModA) {
                    UpsertFile(resultBnd, fA!);
                    RecordSubfileManual(report, fileLabel, fA!.ID, name, subOverrideKey, null, fA, fB, fA, modAName, $"Manual Override: {subManualLabel} chosen by user", nowStr);
                } else if (subManual == ManualOverrideChoice.UseModB) {
                    UpsertFile(resultBnd, fB!);
                    RecordSubfileManual(report, fileLabel, fB!.ID, name, subOverrideKey, null, fA, fB, fB, modBName, $"Manual Override: {subManualLabel} chosen by user", nowStr);
                } else if (fA!.Bytes.AsSpan().SequenceEqual(fB!.Bytes)) {
                    UpsertFile(resultBnd, fA);
                } else {
                    var chosen = (policy == ConflictPolicy.PreferModB) ? fB : fA;
                    string winner = (policy == ConflictPolicy.PreferModB) ? modBName : modAName;
                    UpsertFile(resultBnd, chosen);
                    RecordSubfileConflict(report, fileLabel, chosen.ID, name, subOverrideKey, null, fA, fB, chosen, winner, nowStr);
                }
            }
        }

        // FromSoftware BND4 requires files sorted by ID for fast lookup
        resultBnd.Files = resultBnd.Files.OrderBy(f => f.ID).ToList();

        if (mergedHkxCount > 0 || mergedTaeAnims > 0) {
            report.Warnings.Add($"[ANIBND/TAE 3-Way Engine] {fileLabel}: Merged {mergedHkxCount} animation clip(s) & {mergedTaeAnims} TAE animation track(s) cleanly.");
        }

        return (resultBnd.Write(), report);
    }

    private static (byte[] MergedBytes, int MergedCount) MergeTaeFile(
        byte[]? vanillaBytes,
        byte[] modABytes,
        byte[] modBBytes,
        string relPath,
        string fileLabel,
        string taeFileName,
        ConflictPolicy policy,
        string modAName,
        string modBName,
        StepManualOverrideContext? manualOverrides,
        ConflictReport report,
        string nowStr) {

        TAE? taeV = vanillaBytes != null ? TAE.Read(vanillaBytes) : null;
        TAE taeA = TAE.Read(modABytes);
        TAE taeB = TAE.Read(modBBytes);

        byte[] baseRaw = (policy == ConflictPolicy.PreferModB) ? modBBytes : modABytes;
        TAE resultTae = TAE.Read(baseRaw);
        bool bigEndian = resultTae.BigEndian;

        var mapV = taeV != null
            ? taeV.Animations.GroupBy(a => a.ID).ToDictionary(g => g.Key, g => g.First())
            : new Dictionary<long, TAE.Animation>();
        var mapA = taeA.Animations.GroupBy(a => a.ID).ToDictionary(g => g.Key, g => g.First());
        var mapB = taeB.Animations.GroupBy(a => a.ID).ToDictionary(g => g.Key, g => g.First());

        var allAnimIds = mapV.Keys.Union(mapA.Keys).Union(mapB.Keys).OrderBy(id => id).ToList();
        var mergedAnims = new List<TAE.Animation>(allAnimIds.Count);
        int mergedCount = 0;

        foreach (long animId in allAnimIds) {
            bool inV = mapV.TryGetValue(animId, out var aV);
            bool inA = mapA.TryGetValue(animId, out var aA);
            bool inB = mapB.TryGetValue(animId, out var aB);

            string subId = $"{taeFileName}:{animId}";
            string overrideKey = ManualOverrideSet.MakeAnimationKey(relPath, subId);
            var (mChoice, mLabel) = manualOverrides != null
                ? manualOverrides.TryGetAnimation(relPath, subId)
                : (ManualOverrideChoice.None, "");

            if (inA && !inV && !inB) {
                if (mChoice == ManualOverrideChoice.UseVanilla) continue;
                mergedAnims.Add(aA!);
                mergedCount++;
                report.TotalModifiedFieldsClean++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.AddedRow,
                    Domain = ChangeDomain.Animation,
                    TableName = $"{fileLabel}/{taeFileName}",
                    RowID = (int)(animId % int.MaxValue),
                    RowName = $"Anim {animId}",
                    FieldName = "TAE Track",
                    OverrideKey = overrideKey,
                    VanillaValue = "(None)",
                    ModAValue = $"{aA!.Events.Count} events",
                    ModBValue = "(None)",
                    FinalValue = $"{aA.Events.Count} events",
                    SourceMod = modAName,
                    Reason = $"New TAE animation {animId} added by {modAName}",
                    Timestamp = nowStr
                });
                continue;
            }

            if (inB && !inV && !inA) {
                if (mChoice == ManualOverrideChoice.UseVanilla) continue;
                mergedAnims.Add(aB!);
                mergedCount++;
                report.TotalModifiedFieldsClean++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.AddedRow,
                    Domain = ChangeDomain.Animation,
                    TableName = $"{fileLabel}/{taeFileName}",
                    RowID = (int)(animId % int.MaxValue),
                    RowName = $"Anim {animId}",
                    FieldName = "TAE Track",
                    OverrideKey = overrideKey,
                    VanillaValue = "(None)",
                    ModAValue = "(None)",
                    ModBValue = $"{aB!.Events.Count} events",
                    FinalValue = $"{aB.Events.Count} events",
                    SourceMod = modBName,
                    Reason = $"New TAE animation {animId} added by {modBName}",
                    Timestamp = nowStr
                });
                continue;
            }

            if (inV) {
                bool aChanged = inA && !AreTaeAnimationsIdentical(aA!, aV!, bigEndian);
                bool bChanged = inB && !AreTaeAnimationsIdentical(aB!, aV!, bigEndian);

                if (mChoice == ManualOverrideChoice.UseVanilla) {
                    mergedAnims.Add(aV!);
                    if (aChanged || bChanged) {
                        RecordTaeManual(report, $"{fileLabel}/{taeFileName}", animId, overrideKey, aV, aA, aB, aV!, "Vanilla", "Manual Override: Reverted TAE track to Vanilla", nowStr);
                    }
                    continue;
                }
                if (mChoice == ManualOverrideChoice.UseModA && inA) {
                    mergedAnims.Add(aA!);
                    RecordTaeManual(report, $"{fileLabel}/{taeFileName}", animId, overrideKey, aV, aA, aB, aA!, modAName, $"Manual Override: {mLabel} chosen by user", nowStr);
                    continue;
                }
                if (mChoice == ManualOverrideChoice.UseModB && inB) {
                    mergedAnims.Add(aB!);
                    RecordTaeManual(report, $"{fileLabel}/{taeFileName}", animId, overrideKey, aV, aA, aB, aB!, modBName, $"Manual Override: {mLabel} chosen by user", nowStr);
                    continue;
                }

                if (!aChanged && !bChanged) {
                    mergedAnims.Add(aV!);
                } else if (aChanged && !bChanged) {
                    mergedAnims.Add(aA!);
                    mergedCount++;
                    report.TotalModifiedFieldsClean++;
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.CleanMerge,
                        Domain = ChangeDomain.Animation,
                        TableName = $"{fileLabel}/{taeFileName}",
                        RowID = (int)(animId % int.MaxValue),
                        RowName = $"Anim {animId}",
                        FieldName = "TAE Events",
                        OverrideKey = overrideKey,
                        VanillaValue = $"{aV!.Events.Count} events",
                        ModAValue = $"{aA!.Events.Count} events (Modified)",
                        ModBValue = $"{aV.Events.Count} events",
                        FinalValue = $"{aA.Events.Count} events",
                        SourceMod = modAName,
                        Reason = $"3-Way TAE: Modified only by {modAName}",
                        Timestamp = nowStr
                    });
                } else if (!aChanged && bChanged) {
                    mergedAnims.Add(aB!);
                    mergedCount++;
                    report.TotalModifiedFieldsClean++;
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.CleanMerge,
                        Domain = ChangeDomain.Animation,
                        TableName = $"{fileLabel}/{taeFileName}",
                        RowID = (int)(animId % int.MaxValue),
                        RowName = $"Anim {animId}",
                        FieldName = "TAE Events",
                        OverrideKey = overrideKey,
                        VanillaValue = $"{aV!.Events.Count} events",
                        ModAValue = $"{aV.Events.Count} events",
                        ModBValue = $"{aB!.Events.Count} events (Modified)",
                        FinalValue = $"{aB.Events.Count} events",
                        SourceMod = modBName,
                        Reason = $"3-Way TAE: Modified only by {modBName}",
                        Timestamp = nowStr
                    });
                } else {
                    if (AreTaeAnimationsIdentical(aA!, aB!, bigEndian)) {
                        mergedAnims.Add(aA!);
                        report.TotalModifiedFieldsClean++;
                    } else {
                        var chosen = (policy == ConflictPolicy.PreferModB) ? aB! : aA!;
                        string winner = (policy == ConflictPolicy.PreferModB) ? modBName : modAName;
                        mergedAnims.Add(chosen);
                        RecordTaeConflict(report, $"{fileLabel}/{taeFileName}", animId, overrideKey, aV, aA!, aB!, chosen, winner, nowStr);
                    }
                }
            } else if (inA && inB) {
                if (mChoice == ManualOverrideChoice.UseModA) {
                    mergedAnims.Add(aA!);
                    RecordTaeManual(report, $"{fileLabel}/{taeFileName}", animId, overrideKey, null, aA, aB, aA!, modAName, $"Manual Override: {mLabel} chosen by user", nowStr);
                } else if (mChoice == ManualOverrideChoice.UseModB) {
                    mergedAnims.Add(aB!);
                    RecordTaeManual(report, $"{fileLabel}/{taeFileName}", animId, overrideKey, null, aA, aB, aB!, modBName, $"Manual Override: {mLabel} chosen by user", nowStr);
                } else if (AreTaeAnimationsIdentical(aA!, aB!, bigEndian)) {
                    mergedAnims.Add(aA!);
                } else {
                    var chosen = (policy == ConflictPolicy.PreferModB) ? aB! : aA!;
                    string winner = (policy == ConflictPolicy.PreferModB) ? modBName : modAName;
                    mergedAnims.Add(chosen);
                    RecordTaeConflict(report, $"{fileLabel}/{taeFileName}", animId, overrideKey, null, aA!, aB!, chosen, winner, nowStr);
                }
            }
        }

        resultTae.Animations = mergedAnims;
        return (resultTae.Write(), mergedCount);
    }

    private static bool AreTaeAnimationsIdentical(TAE.Animation a, TAE.Animation b, bool bigEndian) {
        if (!string.Equals(a.AnimFileName, b.AnimFileName, StringComparison.OrdinalIgnoreCase)) return false;
        if ((a.MiniHeader == null) != (b.MiniHeader == null)) return false;
        if (a.MiniHeader != null && b.MiniHeader != null && a.MiniHeader.Type != b.MiniHeader.Type) return false;
        if (a.Events.Count != b.Events.Count) return false;

        for (int i = 0; i < a.Events.Count; i++) {
            var evA = a.Events[i];
            var evB = b.Events[i];
            if (evA.Type != evB.Type || evA.Unk04 != evB.Unk04) return false;
            if (Math.Abs(evA.StartTime - evB.StartTime) > 1e-5f) return false;
            if (Math.Abs(evA.EndTime - evB.EndTime) > 1e-5f) return false;
            var pA = evA.GetParameterBytes(bigEndian);
            var pB = evB.GetParameterBytes(bigEndian);
            if (!pA.AsSpan().SequenceEqual(pB)) return false;
        }
        return true;
    }

    private static Dictionary<string, BinderFile> IndexFiles(BND4 bnd) {
        return bnd.Files
            .GroupBy(f => Path.GetFileName(f.Name), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
    }

    private static void UpsertFile(BND4 bnd, BinderFile src) {
        string name = Path.GetFileName(src.Name);
        var existing = bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing != null) {
            existing.Bytes = src.Bytes;
            return;
        }
        int id = bnd.Files.Any(f => f.ID == src.ID)
            ? (bnd.Files.Count > 0 ? bnd.Files.Max(f => f.ID) + 1 : 0)
            : src.ID;
        bnd.Files.Add(new BinderFile(src.Flags, id, src.Name, src.Bytes));
    }

    private static void UpsertFileBytes(BND4 bnd, BinderFile template, byte[] bytes) {
        string name = Path.GetFileName(template.Name);
        var existing = bnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing != null) {
            existing.Bytes = bytes;
            return;
        }
        int id = bnd.Files.Any(f => f.ID == template.ID)
            ? (bnd.Files.Count > 0 ? bnd.Files.Max(f => f.ID) + 1 : 0)
            : template.ID;
        bnd.Files.Add(new BinderFile(template.Flags, id, template.Name, bytes));
    }

    private static void RemoveFile(BND4 bnd, string fileName) {
        bnd.Files.RemoveAll(f => Path.GetFileName(f.Name).Equals(fileName, StringComparison.OrdinalIgnoreCase));
    }

    private static void RecordTaeManual(ConflictReport report, string tableLabel, long animId, string key, TAE.Animation? aV, TAE.Animation? aA, TAE.Animation? aB, TAE.Animation chosen, string winner, string reason, string nowStr) {
        report.Conflicts.Add(new FieldConflict {
            Domain = ChangeDomain.Animation,
            ParamName = tableLabel,
            RowID = (int)(animId % int.MaxValue),
            RowName = $"Anim {animId}",
            FieldName = "TAE Events",
            OverrideKey = key,
            ResolvedByManualOverride = true,
            VanillaValue = aV != null ? $"{aV.Events.Count} events" : "(None)",
            ModAValue = aA != null ? $"{aA.Events.Count} events" : "(None)",
            ModBValue = aB != null ? $"{aB.Events.Count} events" : "(None)",
            ResolvedValue = $"{chosen.Events.Count} events ({winner})",
            ChosenSource = winner
        });
        report.Changes.Add(new MergeChangeEntry {
            Kind = ChangeKind.ConflictResolved,
            Domain = ChangeDomain.Animation,
            TableName = tableLabel,
            RowID = (int)(animId % int.MaxValue),
            RowName = $"Anim {animId}",
            FieldName = "TAE Events",
            OverrideKey = key,
            ResolvedByManualOverride = true,
            VanillaValue = aV != null ? $"{aV.Events.Count} events" : "(None)",
            ModAValue = aA != null ? $"{aA.Events.Count} events" : "(None)",
            ModBValue = aB != null ? $"{aB.Events.Count} events" : "(None)",
            FinalValue = $"{chosen.Events.Count} events ({winner})",
            SourceMod = winner,
            Reason = reason,
            Timestamp = nowStr
        });
    }

    private static void RecordTaeConflict(ConflictReport report, string tableLabel, long animId, string key, TAE.Animation? aV, TAE.Animation aA, TAE.Animation aB, TAE.Animation chosen, string winner, string nowStr) {
        report.Conflicts.Add(new FieldConflict {
            Domain = ChangeDomain.Animation,
            ParamName = tableLabel,
            RowID = (int)(animId % int.MaxValue),
            RowName = $"Anim {animId}",
            FieldName = "TAE Events",
            OverrideKey = key,
            VanillaValue = aV != null ? $"{aV.Events.Count} events" : "(None)",
            ModAValue = $"{aA.Events.Count} events",
            ModBValue = $"{aB.Events.Count} events",
            ResolvedValue = $"{chosen.Events.Count} events ({winner})",
            ChosenSource = winner
        });
        report.Changes.Add(new MergeChangeEntry {
            Kind = ChangeKind.ConflictResolved,
            Domain = ChangeDomain.Animation,
            TableName = tableLabel,
            RowID = (int)(animId % int.MaxValue),
            RowName = $"Anim {animId}",
            FieldName = "TAE Events",
            OverrideKey = key,
            VanillaValue = aV != null ? $"{aV.Events.Count} events" : "(None)",
            ModAValue = $"{aA.Events.Count} events",
            ModBValue = $"{aB.Events.Count} events",
            FinalValue = $"{chosen.Events.Count} events ({winner})",
            SourceMod = winner,
            Reason = $"Both mods modified TAE Anim {animId}; resolved in favor of {winner}",
            Timestamp = nowStr
        });
    }

    private static void RecordSubfileManual(ConflictReport report, string fileLabel, int id, string name, string key, BinderFile? fV, BinderFile? fA, BinderFile? fB, BinderFile chosen, string winner, string reason, string nowStr) {
        report.Conflicts.Add(new FieldConflict {
            Domain = ChangeDomain.Animation,
            ParamName = fileLabel,
            RowID = id,
            RowName = name,
            FieldName = "Animation Clip",
            OverrideKey = key,
            ResolvedByManualOverride = true,
            VanillaValue = fV != null ? $"{fV.Bytes.Length:N0} B" : "(None)",
            ModAValue = fA != null ? $"{fA.Bytes.Length:N0} B" : "(None)",
            ModBValue = fB != null ? $"{fB.Bytes.Length:N0} B" : "(None)",
            ResolvedValue = $"{chosen.Bytes.Length:N0} B ({winner})",
            ChosenSource = winner
        });
        report.Changes.Add(new MergeChangeEntry {
            Kind = ChangeKind.ConflictResolved,
            Domain = ChangeDomain.Animation,
            TableName = fileLabel,
            RowID = id,
            RowName = name,
            FieldName = "Animation Clip",
            OverrideKey = key,
            ResolvedByManualOverride = true,
            VanillaValue = fV != null ? $"{fV.Bytes.Length:N0} B" : "(None)",
            ModAValue = fA != null ? $"{fA.Bytes.Length:N0} B" : "(None)",
            ModBValue = fB != null ? $"{fB.Bytes.Length:N0} B" : "(None)",
            FinalValue = $"{chosen.Bytes.Length:N0} B ({winner})",
            SourceMod = winner,
            Reason = reason,
            Timestamp = nowStr
        });
    }

    private static void RecordSubfileConflict(ConflictReport report, string fileLabel, int id, string name, string key, BinderFile? fV, BinderFile fA, BinderFile fB, BinderFile chosen, string winner, string nowStr) {
        report.Conflicts.Add(new FieldConflict {
            Domain = ChangeDomain.Animation,
            ParamName = fileLabel,
            RowID = id,
            RowName = name,
            FieldName = "Animation Clip",
            OverrideKey = key,
            VanillaValue = fV != null ? $"{fV.Bytes.Length:N0} B" : "(None)",
            ModAValue = $"{fA.Bytes.Length:N0} B",
            ModBValue = $"{fB.Bytes.Length:N0} B",
            ResolvedValue = $"{chosen.Bytes.Length:N0} B ({winner})",
            ChosenSource = winner
        });
        report.Changes.Add(new MergeChangeEntry {
            Kind = ChangeKind.ConflictResolved,
            Domain = ChangeDomain.Animation,
            TableName = fileLabel,
            RowID = id,
            RowName = name,
            FieldName = "Animation Clip",
            OverrideKey = key,
            VanillaValue = fV != null ? $"{fV.Bytes.Length:N0} B" : "(None)",
            ModAValue = $"{fA.Bytes.Length:N0} B",
            ModBValue = $"{fB.Bytes.Length:N0} B",
            FinalValue = $"{chosen.Bytes.Length:N0} B ({winner})",
            SourceMod = winner,
            Reason = $"Both mods modified {name}; resolved in favor of {winner}",
            Timestamp = nowStr
        });
    }
}
