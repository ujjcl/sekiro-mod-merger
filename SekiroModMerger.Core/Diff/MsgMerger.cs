using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SoulsFormats;

namespace SekiroModMerger.Core.Diff;

public class MsgMerger {
    public static (byte[] MergedBndBytes, ConflictReport Report) MergeMsgBnd(
        byte[] vanillaBndBytes,
        byte[] modABndBytes,
        byte[] modBBndBytes,
        ConflictPolicy policy = ConflictPolicy.PreferModB) {

        var report = new ConflictReport();
        var vanillaBnd = BND4.Read(vanillaBndBytes);
        var modABnd = BND4.Read(modABndBytes);
        var modBBnd = BND4.Read(modBBndBytes);

        var resultBnd = BND4.Read(modBBndBytes);

        var vFiles = vanillaBnd.Files.Where(f => f.Name.EndsWith(".fmg", StringComparison.OrdinalIgnoreCase)).GroupBy(f => Path.GetFileName(f.Name), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var aFiles = modABnd.Files.Where(f => f.Name.EndsWith(".fmg", StringComparison.OrdinalIgnoreCase)).GroupBy(f => Path.GetFileName(f.Name), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var bFiles = modBBnd.Files.Where(f => f.Name.EndsWith(".fmg", StringComparison.OrdinalIgnoreCase)).GroupBy(f => Path.GetFileName(f.Name), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var allFmgNames = vFiles.Keys.Union(aFiles.Keys).Union(bFiles.Keys).Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var fName in allFmgNames) {
            bool hasV = vFiles.TryGetValue(fName, out var vEntry);
            bool hasA = aFiles.TryGetValue(fName, out var aEntry);
            bool hasB = bFiles.TryGetValue(fName, out var bEntry);

            if (!hasA && !hasB) continue;

            try {
                FMG? fmgV = hasV ? FMG.Read(vEntry!.Bytes) : null;
                FMG? fmgA = hasA ? FMG.Read(aEntry!.Bytes) : null;
                FMG? fmgB = hasB ? FMG.Read(bEntry!.Bytes) : null;

                var mergedFmg = MergeFmg(fName, fmgV, fmgA, fmgB, policy, report);

                var destEntry = resultBnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(fName, StringComparison.OrdinalIgnoreCase));
                if (destEntry != null) {
                    destEntry.Bytes = mergedFmg.Write();
                } else if (resultBnd.Files.Count > 0) {
                    var template = resultBnd.Files[0];
                    int nextId = resultBnd.Files.Max(f => f.ID) + 1;
                    resultBnd.Files.Add(new BinderFile(template.Flags, nextId, fName, mergedFmg.Write()));
                }
            } catch (Exception ex) {
                var destEntry = resultBnd.Files.FirstOrDefault(f => Path.GetFileName(f.Name).Equals(fName, StringComparison.OrdinalIgnoreCase));
                if (destEntry != null) {
                    destEntry.Bytes = (policy == ConflictPolicy.PreferModB ? (bEntry ?? aEntry ?? vEntry) : (aEntry ?? bEntry ?? vEntry))!.Bytes;
                }
                report.Warnings.Add($"FMG layout mismatch for {fName} ({ex.Message}). Preserved intact from {(policy == ConflictPolicy.PreferModB ? "Mod B" : "Mod A")}.");
            }
        }

        return (resultBnd.Write(), report);
    }

    private static FMG MergeFmg(
        string fmgName,
        FMG? fmgV,
        FMG? fmgA,
        FMG? fmgB,
        ConflictPolicy policy,
        ConflictReport report) {

        var resultFmg = new FMG {
            Version = fmgB?.Version ?? fmgA?.Version ?? fmgV?.Version ?? FMG.FMGVersion.DemonsSouls
        };

        var mapV = fmgV != null ? fmgV.Entries.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First().Text ?? "") : new Dictionary<int, string>();
        var mapA = fmgA != null ? fmgA.Entries.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First().Text ?? "") : new Dictionary<int, string>();
        var mapB = fmgB != null ? fmgB.Entries.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First().Text ?? "") : new Dictionary<int, string>();

        var allIds = mapV.Keys.Union(mapA.Keys).Union(mapB.Keys).OrderBy(id => id).ToList();

        foreach (var id in allIds) {
            bool inV = mapV.TryGetValue(id, out var textV);
            bool inA = mapA.TryGetValue(id, out var textA);
            bool inB = mapB.TryGetValue(id, out var textB);

            if (inA && !inV && !inB) {
                resultFmg.Entries.Add(new FMG.Entry(id, textA));
                report.TotalAddedRowsModA++;
                continue;
            }

            if (inB && !inV && !inA) {
                resultFmg.Entries.Add(new FMG.Entry(id, textB));
                report.TotalAddedRowsModB++;
                continue;
            }

            if (inA && inB && !inV) {
                if (textA == textB) {
                    resultFmg.Entries.Add(new FMG.Entry(id, textA));
                } else {
                    string chosen = (policy == ConflictPolicy.PreferModB) ? textB! : textA!;
                    resultFmg.Entries.Add(new FMG.Entry(id, chosen));
                    report.Conflicts.Add(new FieldConflict {
                        ParamName = fmgName,
                        RowID = id,
                        FieldName = "Text",
                        VanillaValue = null,
                        ModAValue = textA,
                        ModBValue = textB,
                        ResolvedValue = chosen,
                        ChosenSource = (policy == ConflictPolicy.PreferModB) ? "Mod B" : "Mod A"
                    });
                }
                continue;
            }

            // Exists in Vanilla
            bool modAChanged = inA && textA != textV;
            bool modBChanged = inB && textB != textV;

            if (!modAChanged && !modBChanged) {
                resultFmg.Entries.Add(new FMG.Entry(id, textV));
            } else if (modAChanged && !modBChanged) {
                resultFmg.Entries.Add(new FMG.Entry(id, textA));
                report.TotalModifiedFieldsClean++;
            } else if (!modAChanged && modBChanged) {
                resultFmg.Entries.Add(new FMG.Entry(id, textB));
                report.TotalModifiedFieldsClean++;
            } else {
                if (textA == textB) {
                    resultFmg.Entries.Add(new FMG.Entry(id, textA));
                    report.TotalModifiedFieldsClean++;
                } else {
                    string chosen = (policy == ConflictPolicy.PreferModB) ? textB! : textA!;
                    resultFmg.Entries.Add(new FMG.Entry(id, chosen));
                    report.Conflicts.Add(new FieldConflict {
                        ParamName = fmgName,
                        RowID = id,
                        FieldName = "Text",
                        VanillaValue = textV,
                        ModAValue = textA,
                        ModBValue = textB,
                        ResolvedValue = chosen,
                        ChosenSource = (policy == ConflictPolicy.PreferModB) ? "Mod B" : "Mod A"
                    });
                }
            }
        }

        return resultFmg;
    }
}
