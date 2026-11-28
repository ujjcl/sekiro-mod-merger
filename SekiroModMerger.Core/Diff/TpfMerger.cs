using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SoulsFormats;

namespace SekiroModMerger.Core.Diff;

/// <summary>
/// Advanced 3-Way Container Merger for Sekiro Texture Binders (*.tpf.dcx).
/// Merges individual DDS textures inside HUD and menu containers (e.g. 01_common.tpf.dcx),
/// allowing custom item icons, HUD modifications, and button prompts from multiple mods to coexist!
/// </summary>
public static class TpfMerger {
    public static (byte[] MergedBytes, ConflictReport Report) MergeTpf(
        byte[]? vanillaBytes,
        byte[] modABytes,
        byte[] modBBytes,
        string containerPath,
        ConflictPolicy policy = ConflictPolicy.PreferModB) {

        var report = new ConflictReport();
        var tpfA = TPF.Read(modABytes);
        var tpfB = TPF.Read(modBBytes);
        var tpfV = vanillaBytes != null ? TPF.Read(vanillaBytes) : null;

        var resultTpf = (policy == ConflictPolicy.PreferModB) ? TPF.Read(modBBytes) : TPF.Read(modABytes);

        var vTextures = tpfV != null
            ? tpfV.Textures.ToDictionary(t => t.Name.ToLowerInvariant(), t => t.Bytes)
            : new Dictionary<string, byte[]>();

        var aTextures = tpfA.Textures.ToDictionary(t => t.Name.ToLowerInvariant(), t => t);
        var bTextures = tpfB.Textures.ToDictionary(t => t.Name.ToLowerInvariant(), t => t);

        var allNames = aTextures.Keys.Union(bTextures.Keys, StringComparer.OrdinalIgnoreCase).Distinct();

        resultTpf.Textures.Clear();

        foreach (var name in allNames) {
            bool inA = aTextures.TryGetValue(name, out var texA);
            bool inB = bTextures.TryGetValue(name, out var texB);
            bool inV = vTextures.TryGetValue(name, out var bytesV);

            // Case 1: Only in Mod A
            if (inA && !inB) {
                resultTpf.Textures.Add(texA!);
                report.TotalAddedRowsModA++;
                continue;
            }

            // Case 2: Only in Mod B
            if (inB && !inA) {
                resultTpf.Textures.Add(texB!);
                report.TotalAddedRowsModB++;
                continue;
            }

            // Case 3: In both mods
            if (inA && inB) {
                bool aChanged = !inV || !texA!.Bytes.SequenceEqual(bytesV!);
                bool bChanged = !inV || !texB!.Bytes.SequenceEqual(bytesV!);

                TPF.Texture chosenTex;
                if (aChanged && !bChanged) {
                    chosenTex = texA!;
                    report.TotalModifiedFieldsClean++;
                } else if (!aChanged && bChanged) {
                    chosenTex = texB!;
                    report.TotalModifiedFieldsClean++;
                } else if (texA!.Bytes.SequenceEqual(texB!.Bytes)) {
                    chosenTex = texA!;
                    report.TotalModifiedFieldsClean++;
                } else {
                    chosenTex = (policy == ConflictPolicy.PreferModB) ? texB! : texA!;
                    report.Conflicts.Add(new FieldConflict {
                        ParamName = containerPath,
                        RowID = 0,
                        RowName = chosenTex.Name,
                        FieldName = "<Texture Collision>",
                        VanillaValue = inV ? $"{bytesV!.Length} bytes" : "Non-existent",
                        ModAValue = $"Mod A: {texA!.Bytes.Length} bytes",
                        ModBValue = $"Mod B: {texB!.Bytes.Length} bytes",
                        ResolvedValue = $"{chosenTex.Name} ({(policy == ConflictPolicy.PreferModB ? "Mod B" : "Mod A")})",
                        ChosenSource = (policy == ConflictPolicy.PreferModB) ? "Mod B" : "Mod A"
                    });
                }

                resultTpf.Textures.Add(chosenTex);
            }
        }

        return (resultTpf.Write(), report);
    }
}
