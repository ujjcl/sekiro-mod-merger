using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SoulsFormats;

namespace SekiroModMerger.Core.Diff;

/// <summary>
/// True 3-Way Event Script (EMEVD) Merge Engine for Sekiro: Shadows Die Twice.
/// Uses Vanilla EMEVD (via BdtVanillaProvider or UXM) to distinguish genuine edits from untouched vanilla events,
/// preserving independent edits from BOTH mods, synchronizing Event 0/50 initialization calls,
/// and supporting surgical per-event overrides from Interactive Conflict Studio.
/// </summary>
public static class EmevdMerger {
    public static (byte[] MergedBytes, ConflictReport Report) MergeEmevd(
        byte[]? vanillaBytes,
        byte[] modABytes,
        byte[] modBBytes,
        string scriptName,
        ConflictPolicy policy = ConflictPolicy.PreferModB,
        string modAName = "Mod A",
        string modBName = "Mod B",
        StepManualOverrideContext? manualOverrides = null) {

        var report = new ConflictReport();
        string nowStr = DateTime.Now.ToString("HH:mm:ss.fff");
        string fileLabel = Path.GetFileName(scriptName);

        EMEVD? emevdV = vanillaBytes != null ? EMEVD.Read(vanillaBytes) : null;
        EMEVD emevdA = EMEVD.Read(modABytes);
        EMEVD emevdB = EMEVD.Read(modBBytes);

        byte[] baseRaw = (policy == ConflictPolicy.PreferModB) ? modBBytes : modABytes;
        EMEVD resultEmevd = EMEVD.Read(baseRaw);

        var mapV = emevdV != null
            ? emevdV.Events.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First())
            : new Dictionary<long, EMEVD.Event>();
        var mapA = emevdA.Events.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First());
        var mapB = emevdB.Events.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First());

        var allIds = mapV.Keys.Union(mapA.Keys).Union(mapB.Keys).OrderBy(id => id).ToList();
        var mergedEvents = new List<EMEVD.Event>(allIds.Count);

        int clean3WayCount = 0;
        int uniqueAddedCount = 0;

        foreach (long id in allIds) {
            bool inV = mapV.TryGetValue(id, out var evV);
            bool inA = mapA.TryGetValue(id, out var evA);
            bool inB = mapB.TryGetValue(id, out var evB);

            // Init events (Event 0 and Event 50) are merged instruction-by-instruction via SyncInitCalls
            if (id == 0 || id == 50) {
                var initBase = (policy == ConflictPolicy.PreferModB) ? (evB ?? evA ?? evV) : (evA ?? evB ?? evV);
                var initSec = (policy == ConflictPolicy.PreferModB) ? evA : evB;
                string secName = (policy == ConflictPolicy.PreferModB) ? modAName : modBName;

                if (initBase != null) {
                    var clonedInit = CloneEvent(initBase);
                    if (initSec != null) {
                        SyncInitCallsInto(clonedInit, initSec, evV, secName, fileLabel, report);
                    }
                    mergedEvents.Add(clonedInit);
                }
                continue;
            }

            string overrideKey = ManualOverrideSet.MakeEventKey(scriptName, id);
            var (manualChoice, manualLabel) = manualOverrides != null
                ? manualOverrides.TryGetEvent(scriptName, id)
                : (ManualOverrideChoice.None, "");

            // Pure new event from Mod A
            if (inA && !inV && !inB) {
                if (manualChoice == ManualOverrideChoice.UseVanilla) continue;
                mergedEvents.Add(CloneEvent(evA!));
                uniqueAddedCount++;
                report.TotalModifiedFieldsClean++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.AddedRow,
                    Domain = ChangeDomain.Event,
                    TableName = fileLabel,
                    RowID = ClampId(id),
                    RowName = $"Event {id}",
                    FieldName = "Custom Event",
                    OverrideKey = overrideKey,
                    VanillaValue = "(None)",
                    ModAValue = $"{evA!.Instructions.Count} instr",
                    ModBValue = "(None)",
                    FinalValue = $"{evA.Instructions.Count} instr",
                    SourceMod = modAName,
                    Reason = $"New EMEVD event added by {modAName}",
                    Timestamp = nowStr
                });
                continue;
            }

            // Pure new event from Mod B
            if (inB && !inV && !inA) {
                if (manualChoice == ManualOverrideChoice.UseVanilla) continue;
                mergedEvents.Add(CloneEvent(evB!));
                uniqueAddedCount++;
                report.TotalModifiedFieldsClean++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.AddedRow,
                    Domain = ChangeDomain.Event,
                    TableName = fileLabel,
                    RowID = ClampId(id),
                    RowName = $"Event {id}",
                    FieldName = "Custom Event",
                    OverrideKey = overrideKey,
                    VanillaValue = "(None)",
                    ModAValue = "(None)",
                    ModBValue = $"{evB!.Instructions.Count} instr",
                    FinalValue = $"{evB.Instructions.Count} instr",
                    SourceMod = modBName,
                    Reason = $"New EMEVD event added by {modBName}",
                    Timestamp = nowStr
                });
                continue;
            }

            // True 3-Way Diff when Vanilla EMEVD is available!
            if (inV) {
                bool aChanged = inA && !AreEventsIdentical(evA!, evV!);
                bool bChanged = inB && !AreEventsIdentical(evB!, evV!);

                if (manualChoice == ManualOverrideChoice.UseVanilla) {
                    mergedEvents.Add(CloneEvent(evV!));
                    if (aChanged || bChanged) {
                        RecordEventManualOverride(report, fileLabel, id, overrideKey, evV, evA, evB, evV!, "Vanilla", "Manual Override: Reverted event to Vanilla", nowStr);
                    }
                    continue;
                }
                if (manualChoice == ManualOverrideChoice.UseModA && inA) {
                    mergedEvents.Add(CloneEvent(evA!));
                    RecordEventManualOverride(report, fileLabel, id, overrideKey, evV, evA, evB, evA!, modAName, $"Manual Override: {manualLabel} chosen by user", nowStr);
                    continue;
                }
                if (manualChoice == ManualOverrideChoice.UseModB && inB) {
                    mergedEvents.Add(CloneEvent(evB!));
                    RecordEventManualOverride(report, fileLabel, id, overrideKey, evV, evA, evB, evB!, modBName, $"Manual Override: {manualLabel} chosen by user", nowStr);
                    continue;
                }

                if (!aChanged && !bChanged) {
                    mergedEvents.Add(CloneEvent(evV!));
                } else if (aChanged && !bChanged) {
                    mergedEvents.Add(CloneEvent(evA!));
                    clean3WayCount++;
                    report.TotalModifiedFieldsClean++;
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.CleanMerge,
                        Domain = ChangeDomain.Event,
                        TableName = fileLabel,
                        RowID = ClampId(id),
                        RowName = $"Event {id}",
                        FieldName = "Event Logic",
                        OverrideKey = overrideKey,
                        VanillaValue = $"{evV!.Instructions.Count} instr",
                        ModAValue = $"{evA!.Instructions.Count} instr (Modified)",
                        ModBValue = $"{evV.Instructions.Count} instr",
                        FinalValue = $"{evA.Instructions.Count} instr",
                        SourceMod = modAName,
                        Reason = $"3-Way EMEVD: Modified only by {modAName}",
                        Timestamp = nowStr
                    });
                } else if (!aChanged && bChanged) {
                    mergedEvents.Add(CloneEvent(evB!));
                    clean3WayCount++;
                    report.TotalModifiedFieldsClean++;
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.CleanMerge,
                        Domain = ChangeDomain.Event,
                        TableName = fileLabel,
                        RowID = ClampId(id),
                        RowName = $"Event {id}",
                        FieldName = "Event Logic",
                        OverrideKey = overrideKey,
                        VanillaValue = $"{evV!.Instructions.Count} instr",
                        ModAValue = $"{evV.Instructions.Count} instr",
                        ModBValue = $"{evB!.Instructions.Count} instr (Modified)",
                        FinalValue = $"{evB.Instructions.Count} instr",
                        SourceMod = modBName,
                        Reason = $"3-Way EMEVD: Modified only by {modBName}",
                        Timestamp = nowStr
                    });
                } else {
                    if (AreEventsIdentical(evA!, evB!)) {
                        mergedEvents.Add(CloneEvent(evA!));
                        report.TotalModifiedFieldsClean++;
                    } else {
                        var chosen = (policy == ConflictPolicy.PreferModB) ? evB! : evA!;
                        string winner = (policy == ConflictPolicy.PreferModB) ? modBName : modAName;
                        mergedEvents.Add(CloneEvent(chosen));

                        RecordEventConflict(report, fileLabel, id, overrideKey, evV, evA!, evB!, chosen, winner, nowStr);
                    }
                }
                continue;
            }

            // Both mods have event ID (either both added custom ID, or 2-way fallback without vanilla)
            if (inA && inB) {
                if (manualChoice == ManualOverrideChoice.UseModA) {
                    mergedEvents.Add(CloneEvent(evA!));
                    RecordEventManualOverride(report, fileLabel, id, overrideKey, null, evA, evB, evA!, modAName, $"Manual Override: {manualLabel} chosen by user", nowStr);
                    continue;
                }
                if (manualChoice == ManualOverrideChoice.UseModB) {
                    mergedEvents.Add(CloneEvent(evB!));
                    RecordEventManualOverride(report, fileLabel, id, overrideKey, null, evA, evB, evB!, modBName, $"Manual Override: {manualLabel} chosen by user", nowStr);
                    continue;
                }

                if (AreEventsIdentical(evA!, evB!)) {
                    mergedEvents.Add(CloneEvent(evA!));
                } else {
                    var chosen = (policy == ConflictPolicy.PreferModB) ? evB! : evA!;
                    string winner = (policy == ConflictPolicy.PreferModB) ? modBName : modAName;
                    mergedEvents.Add(CloneEvent(chosen));
                    RecordEventConflict(report, fileLabel, id, overrideKey, null, evA!, evB!, chosen, winner, nowStr);
                }
            }
        }

        resultEmevd.Events = mergedEvents;

        if (emevdV != null && (clean3WayCount > 0 || uniqueAddedCount > 0)) {
            report.Warnings.Add($"[EMEVD 3-Way Engine] {fileLabel}: {clean3WayCount} modified vanilla event(s) + {uniqueAddedCount} custom event(s) integrated cleanly against Vanilla.");
        } else if (uniqueAddedCount > 0) {
            report.Warnings.Add($"[EMEVD Engine] {fileLabel}: Injected {uniqueAddedCount} exclusive event(s).");
        }

        byte[] outputBytes = resultEmevd.Write();
        return (outputBytes, report);
    }

    private static void RecordEventManualOverride(
        ConflictReport report,
        string fileLabel,
        long id,
        string overrideKey,
        EMEVD.Event? evV,
        EMEVD.Event? evA,
        EMEVD.Event? evB,
        EMEVD.Event chosen,
        string winner,
        string reason,
        string nowStr) {

        report.Conflicts.Add(new FieldConflict {
            Domain = ChangeDomain.Event,
            ParamName = fileLabel,
            RowID = ClampId(id),
            RowName = $"Event {id}",
            FieldName = "Event Logic",
            OverrideKey = overrideKey,
            ResolvedByManualOverride = true,
            VanillaValue = evV != null ? $"{evV.Instructions.Count} instr" : "(None)",
            ModAValue = evA != null ? $"{evA.Instructions.Count} instr" : "(None)",
            ModBValue = evB != null ? $"{evB.Instructions.Count} instr" : "(None)",
            ResolvedValue = $"{chosen.Instructions.Count} instr ({winner})",
            ChosenSource = winner
        });
        report.Changes.Add(new MergeChangeEntry {
            Kind = ChangeKind.ConflictResolved,
            Domain = ChangeDomain.Event,
            TableName = fileLabel,
            RowID = ClampId(id),
            RowName = $"Event {id}",
            FieldName = "Event Logic",
            OverrideKey = overrideKey,
            ResolvedByManualOverride = true,
            VanillaValue = evV != null ? $"{evV.Instructions.Count} instr" : "(None)",
            ModAValue = evA != null ? $"{evA.Instructions.Count} instr" : "(None)",
            ModBValue = evB != null ? $"{evB.Instructions.Count} instr" : "(None)",
            FinalValue = $"{chosen.Instructions.Count} instr ({winner})",
            SourceMod = winner,
            Reason = reason,
            Timestamp = nowStr
        });
    }

    private static void RecordEventConflict(
        ConflictReport report,
        string fileLabel,
        long id,
        string overrideKey,
        EMEVD.Event? evV,
        EMEVD.Event evA,
        EMEVD.Event evB,
        EMEVD.Event chosen,
        string winner,
        string nowStr) {

        report.Conflicts.Add(new FieldConflict {
            Domain = ChangeDomain.Event,
            ParamName = fileLabel,
            RowID = ClampId(id),
            RowName = $"Event {id}",
            FieldName = "Event Logic",
            OverrideKey = overrideKey,
            VanillaValue = evV != null ? $"{evV.Instructions.Count} instr" : "(None)",
            ModAValue = $"{evA.Instructions.Count} instr",
            ModBValue = $"{evB.Instructions.Count} instr",
            ResolvedValue = $"{chosen.Instructions.Count} instr ({winner})",
            ChosenSource = winner
        });
        report.Changes.Add(new MergeChangeEntry {
            Kind = ChangeKind.ConflictResolved,
            Domain = ChangeDomain.Event,
            TableName = fileLabel,
            RowID = ClampId(id),
            RowName = $"Event {id}",
            FieldName = "Event Logic",
            OverrideKey = overrideKey,
            VanillaValue = evV != null ? $"{evV.Instructions.Count} instr" : "(None)",
            ModAValue = $"{evA.Instructions.Count} instr",
            ModBValue = $"{evB.Instructions.Count} instr",
            FinalValue = $"{chosen.Instructions.Count} instr ({winner})",
            SourceMod = winner,
            Reason = $"Both mods modified Event {id}; resolved in favor of {winner}",
            Timestamp = nowStr
        });
    }

    private static void SyncInitCallsInto(
        EMEVD.Event resInitEvent,
        EMEVD.Event secInitEvent,
        EMEVD.Event? vanillaInitEvent,
        string secName,
        string fileLabel,
        ConflictReport report) {

        static string Sig(EMEVD.Instruction inst) =>
            $"{inst.Bank}:{inst.ID}:{Convert.ToBase64String(inst.ArgData ?? Array.Empty<byte>())}";

        var existingSigs = new HashSet<string>(
            resInitEvent.Instructions.Where(i => i.Bank == 2000).Select(Sig));
        var vanillaSigs = vanillaInitEvent != null
            ? new HashSet<string>(vanillaInitEvent.Instructions.Where(i => i.Bank == 2000).Select(Sig))
            : null;

        int injectedCount = 0;
        foreach (var inst in secInitEvent.Instructions.Where(i => i.Bank == 2000)) {
            string sig = Sig(inst);
            if (existingSigs.Contains(sig)) continue;
            // In 3-way mode, if an init call was already in vanilla and intentionally removed by the winning base mod, don't re-add it
            if (vanillaSigs != null && vanillaSigs.Contains(sig)) continue;

            resInitEvent.Instructions.Add(new EMEVD.Instruction(inst.Bank, inst.ID, (byte[])inst.ArgData.Clone()) {
                Layer = inst.Layer
            });
            existingSigs.Add(sig);
            injectedCount++;
        }

        if (injectedCount > 0) {
            report.Warnings.Add($"[EMEVD Engine] {fileLabel}: Injected {injectedCount} initialization call(s) into Event {resInitEvent.ID} from {secName}.");
        }
    }

    private static EMEVD.Event CloneEvent(EMEVD.Event src) {
        var clone = new EMEVD.Event(src.ID, src.RestBehavior) {
            Name = src.Name
        };
        foreach (var inst in src.Instructions) {
            clone.Instructions.Add(new EMEVD.Instruction(inst.Bank, inst.ID, (byte[])inst.ArgData.Clone()) {
                Layer = inst.Layer
            });
        }
        foreach (var p in src.Parameters) {
            clone.Parameters.Add(new EMEVD.Parameter(p.InstructionIndex, p.TargetStartByte, p.SourceStartByte, p.ByteCount));
        }
        return clone;
    }

    private static int ClampId(long id) => (int)(id % int.MaxValue);

    private static bool AreEventsIdentical(EMEVD.Event a, EMEVD.Event b) {
        if (a.RestBehavior != b.RestBehavior) return false;
        if (a.Instructions.Count != b.Instructions.Count) return false;
        if (a.Parameters.Count != b.Parameters.Count) return false;

        for (int i = 0; i < a.Instructions.Count; i++) {
            var instA = a.Instructions[i];
            var instB = b.Instructions[i];
            if (instA.Bank != instB.Bank || instA.ID != instB.ID || instA.Layer != instB.Layer) return false;
            if (!instA.ArgData.AsSpan().SequenceEqual(instB.ArgData)) return false;
        }

        for (int i = 0; i < a.Parameters.Count; i++) {
            var pA = a.Parameters[i];
            var pB = b.Parameters[i];
            if (pA.InstructionIndex != pB.InstructionIndex ||
                pA.TargetStartByte != pB.TargetStartByte ||
                pA.SourceStartByte != pB.SourceStartByte ||
                pA.ByteCount != pB.ByteCount) return false;
        }

        return true;
    }
}
