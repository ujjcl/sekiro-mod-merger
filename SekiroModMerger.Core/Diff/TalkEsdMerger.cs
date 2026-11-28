using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SoulsFormats;

namespace SekiroModMerger.Core.Diff;

/// <summary>
/// Advanced 3-Way Container Merger for Sekiro Talk ESD Binders (*.talkesdbnd.dcx).
/// Dissects individual state-machine ESD files (tXXXXXX.esd) per NPC, allowing
/// merchant dialog overhauls and quest/arena mods in the same map zone to coexist!
/// </summary>
public static class TalkEsdMerger {
    public static (byte[] MergedBndBytes, ConflictReport Report) MergeTalkEsdBnd(
        byte[]? vanillaBndBytes,
        byte[] modABndBytes,
        byte[] modBBndBytes,
        string containerPath,
        ConflictPolicy policy = ConflictPolicy.PreferModB) {

        var report = new ConflictReport();
        var modABnd = BND4.Read(modABndBytes);
        var modBBnd = BND4.Read(modBBndBytes);
        var vanillaBnd = vanillaBndBytes != null ? BND4.Read(vanillaBndBytes) : null;

        var resultBnd = BND4.Read(policy == ConflictPolicy.PreferModB ? modBBndBytes : modABndBytes);

        var vFiles = vanillaBnd != null
            ? vanillaBnd.Files.ToDictionary(f => Path.GetFileName(f.Name).ToLowerInvariant(), f => f.Bytes)
            : new Dictionary<string, byte[]>();

        var aFiles = modABnd.Files.ToDictionary(f => Path.GetFileName(f.Name).ToLowerInvariant(), f => f);
        var bFiles = modBBnd.Files.ToDictionary(f => Path.GetFileName(f.Name).ToLowerInvariant(), f => f);

        var allEsdNames = aFiles.Keys.Union(bFiles.Keys, StringComparer.OrdinalIgnoreCase).Distinct();

        foreach (var esdName in allEsdNames) {
            bool inA = aFiles.TryGetValue(esdName, out var fileA);
            bool inB = bFiles.TryGetValue(esdName, out var fileB);
            bool inV = vFiles.TryGetValue(esdName, out var bytesV);

            // Case 1: Present only in Mod A
            if (inA && !inB) {
                var existing = resultBnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(esdName, StringComparison.OrdinalIgnoreCase));
                if (existing != null) {
                    existing.Bytes = fileA!.Bytes;
                } else {
                    int nextId = resultBnd.Files.Count > 0 ? resultBnd.Files.Max(f => f.ID) + 1 : 1;
                    resultBnd.Files.Add(new BinderFile(fileA!.Flags, nextId, fileA.Name, fileA.Bytes));
                }
                report.TotalAddedRowsModA++;
                continue;
            }

            // Case 2: Present only in Mod B
            if (inB && !inA) {
                var existing = resultBnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(esdName, StringComparison.OrdinalIgnoreCase));
                if (existing != null) {
                    existing.Bytes = fileB!.Bytes;
                } else {
                    int nextId = resultBnd.Files.Count > 0 ? resultBnd.Files.Max(f => f.ID) + 1 : 1;
                    resultBnd.Files.Add(new BinderFile(fileB!.Flags, nextId, fileB.Name, fileB.Bytes));
                }
                report.TotalAddedRowsModB++;
                continue;
            }

            // Case 3: Present in BOTH Mod A and Mod B
            if (inA && inB) {
                bool aChanged = !inV || !fileA!.Bytes.SequenceEqual(bytesV!);
                bool bChanged = !inV || !fileB!.Bytes.SequenceEqual(bytesV!);

                BinderFile chosenFile;
                if (aChanged && !bChanged) {
                    chosenFile = fileA!;
                    report.TotalModifiedFieldsClean++;
                } else if (!aChanged && bChanged) {
                    chosenFile = fileB!;
                    report.TotalModifiedFieldsClean++;
                } else if (fileA!.Bytes.SequenceEqual(fileB!.Bytes)) {
                    chosenFile = fileA!;
                    report.TotalModifiedFieldsClean++;
                } else {
                    // True collision on the exact same NPC's state machine!
                    chosenFile = (policy == ConflictPolicy.PreferModB) ? fileB! : fileA!;
                    report.Conflicts.Add(new FieldConflict {
                        ParamName = containerPath,
                        RowID = chosenFile.ID,
                        RowName = esdName,
                        FieldName = "<Talk ESD Script Collision>",
                        VanillaValue = inV ? $"{bytesV!.Length} bytes" : "Non-existent",
                        ModAValue = $"Mod A: {fileA!.Bytes.Length} bytes",
                        ModBValue = $"Mod B: {fileB!.Bytes.Length} bytes",
                        ResolvedValue = $"{esdName} ({(policy == ConflictPolicy.PreferModB ? "Mod B" : "Mod A")})",
                        ChosenSource = (policy == ConflictPolicy.PreferModB) ? "Mod B" : "Mod A"
                    });
                }

                var targetEntry = resultBnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(esdName, StringComparison.OrdinalIgnoreCase));
                if (targetEntry != null) {
                    targetEntry.Bytes = chosenFile.Bytes;
                } else {
                    int nextId = resultBnd.Files.Count > 0 ? resultBnd.Files.Max(f => f.ID) + 1 : 1;
                    resultBnd.Files.Add(new BinderFile(chosenFile.Flags, nextId, chosenFile.Name, chosenFile.Bytes));
                }
            }
        }

        return (resultBnd.Write(), report);
    }
}
