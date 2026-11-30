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
                    } else if (TryMergeTaeAnimationEvents(aV!, aA!, aB!, policy, bigEndian, out var mergedAnim, out string mergeDesc)) {
                        mergedAnims.Add(mergedAnim!);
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
                            ModBValue = $"{aB!.Events.Count} events (Modified)",
                            FinalValue = $"{mergedAnim!.Events.Count} events (Combined)",
                            SourceMod = $"{modAName} + {modBName}",
                            Reason = $"3-Way TAE Event Merge: {mergeDesc}",
                            Timestamp = nowStr
                        });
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

    private static bool AreMiniHeadersEqual(TAE.Animation.AnimMiniHeader? a, TAE.Animation.AnimMiniHeader? b) {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;
        if (a.Type != b.Type) return false;

        if (a is TAE.Animation.AnimMiniHeader.Standard sA && b is TAE.Animation.AnimMiniHeader.Standard sB) {
            return sA.IsLoopByDefault == sB.IsLoopByDefault &&
                   sA.ImportsHKX == sB.ImportsHKX &&
                   sA.AllowDelayLoad == sB.AllowDelayLoad &&
                   sA.ImportHKXSourceAnimID == sB.ImportHKXSourceAnimID;
        }
        if (a is TAE.Animation.AnimMiniHeader.ImportOtherAnim iA && b is TAE.Animation.AnimMiniHeader.ImportOtherAnim iB) {
            return iA.ImportFromAnimID == iB.ImportFromAnimID &&
                   iA.Unknown == iB.Unknown;
        }
        return true;
    }

    private static ReadOnlySpan<byte> TrimTrailingZeros(byte[] bytes) {
        int end = bytes.Length;
        while (end > 0 && bytes[end - 1] == 0) end--;
        return bytes.AsSpan(0, end);
    }

    /// <summary>
    /// Builds a DSAnimStudio-normalized signature for a TAE event:
    /// strips trailing 0x00 template alignment padding bytes added on save by DSAnimStudio
    /// and quantizes timestamps to 0.0001s to ignore float round-trip jitter.
    /// </summary>
    private static string GetCanonicalEventSignature(TAE.Event ev, bool bigEndian) {
        int startQ = (int)Math.Round(ev.StartTime * 10000f);
        int endQ = (int)Math.Round(ev.EndTime * 10000f);
        var trimmed = TrimTrailingZeros(ev.GetParameterBytes(bigEndian));
        return $"{ev.Type}|{ev.Unk04}|{startQ}|{endQ}|{Convert.ToHexString(trimmed)}";
    }

    /// <summary>
    /// Semantic TAE animation equality that ignores DSAnimStudio save artifacts:
    /// - Event list reordering (order-insensitive multiset comparison)
    /// - Trailing 0x00 parameter padding added by DSAnimStudio templates
    /// - Non-runtime AnimFileName authoring comment notes
    /// while strictly checking MiniHeader HKX/import metadata, event types, timings, and non-zero parameters.
    /// </summary>
    private static bool AreTaeAnimationsIdentical(TAE.Animation a, TAE.Animation b, bool bigEndian) {
        if (!AreMiniHeadersEqual(a.MiniHeader, b.MiniHeader)) return false;
        if (a.Events.Count != b.Events.Count) return false;
        if (a.Events.Count == 0) return true;

        var counts = new Dictionary<string, int>(a.Events.Count, StringComparer.Ordinal);
        for (int i = 0; i < a.Events.Count; i++) {
            string sig = GetCanonicalEventSignature(a.Events[i], bigEndian);
            counts[sig] = counts.TryGetValue(sig, out int c) ? c + 1 : 1;
        }
        for (int i = 0; i < b.Events.Count; i++) {
            string sig = GetCanonicalEventSignature(b.Events[i], bigEndian);
            if (!counts.TryGetValue(sig, out int c) || c <= 0) return false;
            counts[sig] = c - 1;
        }
        return true;
    }

    private static bool AreEventGroupsEqual(TAE.EventGroup a, TAE.EventGroup b) {
        return a.GroupType == b.GroupType &&
               a.GroupData.DataType == b.GroupData.DataType &&
               a.GroupData.CutsceneEntityType == b.GroupData.CutsceneEntityType &&
               a.GroupData.CutsceneEntityIDPart1 == b.GroupData.CutsceneEntityIDPart1 &&
               a.GroupData.CutsceneEntityIDPart2 == b.GroupData.CutsceneEntityIDPart2 &&
               a.GroupData.Area == b.GroupData.Area &&
               a.GroupData.Block == b.GroupData.Block;
    }

    /// <summary>
    /// Conservative 3-Way Event-Level TAE merger for animations touched by both mods.
    /// Combines non-overlapping event deltas safely while preserving valid EventGroups;
    /// returns false (surfacing a normal track conflict) if both mods touched the same vanilla event,
    /// modified the same Event.Type in overlapping time windows, or performed a full animation rewrite.
    /// </summary>
    private static bool TryMergeTaeAnimationEvents(
        TAE.Animation aV,
        TAE.Animation aA,
        TAE.Animation aB,
        ConflictPolicy policy,
        bool bigEndian,
        out TAE.Animation? mergedAnim,
        out string summary) {

        mergedAnim = null;
        summary = "";

        // 1. Check MiniHeader compatibility
        bool miniAChanged = !AreMiniHeadersEqual(aV.MiniHeader, aA.MiniHeader);
        bool miniBChanged = !AreMiniHeadersEqual(aV.MiniHeader, aB.MiniHeader);
        if (miniAChanged && miniBChanged && !AreMiniHeadersEqual(aA.MiniHeader, aB.MiniHeader)) {
            return false;
        }
        TAE.Animation.AnimMiniHeader? chosenMiniHeader = (miniAChanged && !miniBChanged
            ? aA.MiniHeader
            : (!miniAChanged && miniBChanged ? aB.MiniHeader : aV.MiniHeader))?.GetClone();

        // 2. Build canonical event multisets for Vanilla, Mod A, and Mod B
        var countV = new Dictionary<string, int>(aV.Events.Count, StringComparer.Ordinal);
        var vanillaEventSample = new Dictionary<string, TAE.Event>(aV.Events.Count, StringComparer.Ordinal);
        foreach (var ev in aV.Events) {
            string sig = GetCanonicalEventSignature(ev, bigEndian);
            countV[sig] = countV.TryGetValue(sig, out int c) ? c + 1 : 1;
            vanillaEventSample.TryAdd(sig, ev);
        }

        static (Dictionary<string, int> Removed, List<TAE.Event> Added) ComputeDelta(
            TAE.Animation modAnim,
            Dictionary<string, int> baseCounts,
            bool be) {
            var modCounts = new Dictionary<string, int>(modAnim.Events.Count, StringComparer.Ordinal);
            var added = new List<TAE.Event>();
            foreach (var ev in modAnim.Events) {
                string sig = GetCanonicalEventSignature(ev, be);
                int seen = modCounts.TryGetValue(sig, out int c) ? c : 0;
                int vCount = baseCounts.TryGetValue(sig, out int vc) ? vc : 0;
                if (seen >= vCount) {
                    added.Add(ev);
                }
                modCounts[sig] = seen + 1;
            }
            var removed = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var kv in baseCounts) {
                int mCount = modCounts.TryGetValue(kv.Key, out int mc) ? mc : 0;
                if (mCount < kv.Value) {
                    removed[kv.Key] = kv.Value - mCount;
                }
            }
            return (removed, added);
        }

        var (removedA, addedA) = ComputeDelta(aA, countV, bigEndian);
        var (removedB, addedB) = ComputeDelta(aB, countV, bigEndian);

        int totalRemA = removedA.Values.Sum();
        int totalRemB = removedB.Values.Sum();

        // Guard 1: Both mods removed/modified the same vanilla event
        foreach (var kv in removedA) {
            if (removedB.TryGetValue(kv.Key, out int remBCount)) {
                int vCount = countV.TryGetValue(kv.Key, out int vc) ? vc : 0;
                if (kv.Value + remBCount > vCount) {
                    return false;
                }
            }
        }

        // Guard 2: Full animation rewrite guard (never splice onto a completely overhauled animation)
        if (aV.Events.Count > 0) {
            if (totalRemA > aV.Events.Count * 0.4 || totalRemB > aV.Events.Count * 0.4) {
                return false;
            }
        }
        if ((addedA.Count >= 20 && totalRemA >= 5) || (addedB.Count >= 20 && totalRemB >= 5)) {
            return false;
        }

        // Guard 3: Same Event.Type touched in overlapping time windows
        const float TimeOverlapMargin = 0.05f;
        static List<(int Type, float Start, float End)> CollectTouchedIntervals(
            Dictionary<string, int> removed,
            List<TAE.Event> added,
            Dictionary<string, TAE.Event> vSamples) {
            var list = new List<(int, float, float)>(removed.Count + added.Count);
            foreach (var sig in removed.Keys) {
                if (vSamples.TryGetValue(sig, out var ev)) {
                    list.Add((ev.Type, Math.Min(ev.StartTime, ev.EndTime), Math.Max(ev.StartTime, ev.EndTime)));
                }
            }
            foreach (var ev in added) {
                list.Add((ev.Type, Math.Min(ev.StartTime, ev.EndTime), Math.Max(ev.StartTime, ev.EndTime)));
            }
            return list;
        }

        var intervalsA = CollectTouchedIntervals(removedA, addedA, vanillaEventSample);
        var intervalsB = CollectTouchedIntervals(removedB, addedB, vanillaEventSample);

        foreach (var tA in intervalsA) {
            foreach (var tB in intervalsB) {
                if (tA.Type == tB.Type &&
                    tA.Start <= tB.End + TimeOverlapMargin &&
                    tB.Start <= tA.End + TimeOverlapMargin) {
                    return false;
                }
            }
        }

        // 3. Construct merged animation by cloning anchor mod and applying the other mod's clean delta
        bool anchorIsB = (policy == ConflictPolicy.PreferModB);
        var anchor = anchorIsB ? aB : aA;
        var otherRemoved = new Dictionary<string, int>(anchorIsB ? removedA : removedB, StringComparer.Ordinal);
        var otherAdded = anchorIsB ? addedA : addedB;

        var result = new TAE.Animation(
            anchor.ID,
            chosenMiniHeader ?? anchor.MiniHeader?.GetClone(),
            anchor.AnimFileName);

        // Deep-clone anchor EventGroups and map old -> cloned group
        var groupMap = new Dictionary<TAE.EventGroup, TAE.EventGroup>();
        foreach (var grp in anchor.EventGroups) {
            var clonedGrp = grp.GetClone();
            groupMap[grp] = clonedGrp;
            result.EventGroups.Add(clonedGrp);
        }

        // Copy anchor events minus events removed by the other mod
        foreach (var ev in anchor.Events) {
            string sig = GetCanonicalEventSignature(ev, bigEndian);
            if (otherRemoved.TryGetValue(sig, out int remLeft) && remLeft > 0) {
                otherRemoved[sig] = remLeft - 1;
                continue;
            }
            var clonedEv = ev.GetClone(bigEndian);
            if (ev.Group != null && groupMap.TryGetValue(ev.Group, out var mappedGrp)) {
                clonedEv.Group = mappedGrp;
            } else {
                var fallbackGrp = result.EventGroups.FirstOrDefault(g => g.GroupType == clonedEv.Type);
                if (fallbackGrp == null) {
                    fallbackGrp = new TAE.EventGroup(clonedEv.Type);
                    result.EventGroups.Add(fallbackGrp);
                }
                clonedEv.Group = fallbackGrp;
            }
            result.Events.Add(clonedEv);
        }

        // Append events added by the other mod with valid EventGroup bindings
        foreach (var ev in otherAdded) {
            var clonedEv = ev.GetClone(bigEndian);
            TAE.EventGroup? targetGrp = null;
            if (ev.Group != null) {
                targetGrp = result.EventGroups.FirstOrDefault(g => AreEventGroupsEqual(g, ev.Group));
                if (targetGrp == null) {
                    targetGrp = ev.Group.GetClone();
                    result.EventGroups.Add(targetGrp);
                }
            } else {
                targetGrp = result.EventGroups.FirstOrDefault(g => g.GroupType == clonedEv.Type);
                if (targetGrp == null) {
                    targetGrp = new TAE.EventGroup(clonedEv.Type);
                    result.EventGroups.Add(targetGrp);
                }
            }
            clonedEv.Group = targetGrp;
            result.Events.Add(clonedEv);
        }

        // Prune any EventGroups left empty after removing superseded events
        var usedGroups = new HashSet<TAE.EventGroup>(result.Events.Where(e => e.Group != null).Select(e => e.Group!));
        result.EventGroups.RemoveAll(g => !usedGroups.Contains(g));

        mergedAnim = result;
        summary = $"Combined non-overlapping events (+{addedA.Count}/-{totalRemA} and +{addedB.Count}/-{totalRemB})";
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
