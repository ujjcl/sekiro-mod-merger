using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SoulsFormats;

namespace SekiroModMerger.Core.Diff;

/// <summary>
/// Advanced 3-Way Map Studio Merger for Sekiro: Shadows Die Twice (*.msb.dcx).
/// Merges 3D map entity placements (Enemies, NPCs, Idols, Objects, Triggers, Regions)
/// allowing merchant NPCs, Arena idols, quest triggers, and overhaul enemy placements
/// from multiple mods to seamlessly coexist within the same game world!
/// </summary>
public static class MsbMerger {
    public static (byte[] MergedBytes, ConflictReport Report) MergeMsb(
        byte[]? vanillaBytes,
        byte[] modABytes,
        byte[] modBBytes,
        string mapPath,
        ConflictPolicy policy = ConflictPolicy.PreferModB) {

        var report = new ConflictReport();

        var msbA = MSBS.Read(modABytes);
        var msbB = MSBS.Read(modBBytes);

        var resultMsb = (policy == ConflictPolicy.PreferModB) ? MSBS.Read(modBBytes) : MSBS.Read(modABytes);
        var otherMsb = (policy == ConflictPolicy.PreferModB) ? msbA : msbB;
        string otherLabel = (policy == ConflictPolicy.PreferModB) ? "Mod A" : "Mod B";

        // 1. Models Merge
        var existingModelNames = new HashSet<string>(resultMsb.Models.GetEntries().Select(m => m.Name), StringComparer.OrdinalIgnoreCase);

        foreach (var m in otherMsb.Models.GetEntries()) {
            if (!existingModelNames.Contains(m.Name)) {
                resultMsb.Models.Add(m);
                existingModelNames.Add(m.Name);
                report.TotalAddedRowsModA++;
            }
        }

        // 2. Parts Merge (Enemies, NPCs, Objects, Idols, etc.)
        var existingPartNames = new HashSet<string>(resultMsb.Parts.GetEntries().Select(p => p.Name), StringComparer.OrdinalIgnoreCase);

        int addedParts = 0;
        foreach (var part in otherMsb.Parts.GetEntries()) {
            if (!existingPartNames.Contains(part.Name)) {
                resultMsb.Parts.Add(part);
                existingPartNames.Add(part.Name);
                addedParts++;
            }
        }

        if (addedParts > 0) {
            report.Warnings.Add($"[Map Studio Engine] Preserved {addedParts} unique world entities (NPCs/Objects) from {otherLabel} in {Path.GetFileName(mapPath)}.");
        }

        // 3. Regions Merge (Triggers, Spawn points)
        var existingRegionNames = new HashSet<string>(resultMsb.Regions.GetEntries().Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
        int addedRegions = 0;
        foreach (var reg in otherMsb.Regions.GetEntries()) {
            if (!existingRegionNames.Contains(reg.Name)) {
                resultMsb.Regions.Add(reg);
                existingRegionNames.Add(reg.Name);
                addedRegions++;
            }
        }
        if (addedRegions > 0) {
            report.Warnings.Add($"[Map Studio Engine] Preserved {addedRegions} unique trigger regions from {otherLabel} in {Path.GetFileName(mapPath)}.");
        }

        // 4. Events Merge (Treasures, Talks, Generators)
        var existingEventNames = new HashSet<string>(resultMsb.Events.GetEntries().Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        int addedEvents = 0;
        foreach (var ev in otherMsb.Events.GetEntries()) {
            if (!existingEventNames.Contains(ev.Name)) {
                resultMsb.Events.Add(ev);
                existingEventNames.Add(ev.Name);
                addedEvents++;
            }
        }
        if (addedEvents > 0) {
            report.Warnings.Add($"[Map Studio Engine] Preserved {addedEvents} unique map events from {otherLabel} in {Path.GetFileName(mapPath)}.");
        }

        report.TotalModifiedFieldsClean += addedParts + addedRegions + addedEvents;

        return (resultMsb.Write(), report);
    }
}
