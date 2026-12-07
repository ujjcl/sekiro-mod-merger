using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SekiroModMerger.Core.Oodle;
using SekiroModMerger.Core.Vfs;

namespace SekiroModMerger.Core.Diff;

public class MergeSessionResult {
    public bool Success { get; set; }
    public string OutputDirectory { get; set; } = "";
    public int TotalFilesProcessed { get; set; }
    public int DirectFilesCopiedModA { get; set; }
    public int DirectFilesCopiedModB { get; set; }
    public int ContainersMerged { get; set; }
    public List<FieldConflict> AllConflicts { get; set; } = new();
    public List<MergeChangeEntry> AllChanges { get; set; } = new();
    public HashSet<string> HealedLegacyMods { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ModNames { get; set; } = new();
    public List<string> Logs { get; set; } = new();
    public TimeSpan Duration { get; set; }
    public DateTime CompletedAt { get; set; } = DateTime.Now;
}

public class SekiroModMergerEngine {
    private readonly string _paramDefsDir;

    public SekiroModMergerEngine(string paramDefsDir) {
        _paramDefsDir = paramDefsDir;
    }

    public MergeSessionResult MergeMods(
        string vanillaDir,
        string modADir,
        string modBDir,
        string outputDir,
        ConflictPolicy policy = ConflictPolicy.PreferModB,
        Action<string>? logCallback = null,
        bool paramOnly = false,
        string modAName = "Mod A",
        string modBName = "Mod B",
        CategoryMergeContext? categoryContext = null,
        StepManualOverrideContext? manualOverrides = null) {

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new MergeSessionResult { OutputDirectory = outputDir };

        void EmitLog(string msg) {
            result.Logs.Add(msg);
            logCallback?.Invoke(msg);
        }

        OodleCompressor.EnsureLoaded(vanillaDir);
        EnglishNameResolver.EnsureInitialized(vanillaDir);

        EmitLog($"[1/5] Crawling Mod directories{(paramOnly ? " (Param-Only Mode)" : "")}...");
        var filesA = FolderCrawler.Crawl(modADir)
            .Where(f => !paramOnly || f.Type == ModFileType.GameParam)
            .GroupBy(f => f.RelativeNormalizedPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var filesB = FolderCrawler.Crawl(modBDir)
            .Where(f => !paramOnly || f.Type == ModFileType.GameParam)
            .GroupBy(f => f.RelativeNormalizedPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        EmitLog($"  + Mod A has {filesA.Count} files");
        EmitLog($"  + Mod B has {filesB.Count} files");

        Directory.CreateDirectory(outputDir);

        var allRelPaths = filesA.Keys.Union(filesB.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        var paramMerger = new ParamMerger(_paramDefsDir);

        EmitLog($"[2/5] Categorizing and merging files...");

        foreach (var relPath in allRelPaths) {
            bool inA = filesA.TryGetValue(relPath, out var entryA);
            bool inB = filesB.TryGetValue(relPath, out var entryB);

            string outFilePath = Path.Combine(outputDir, relPath.Replace('/', '\\'));
            Directory.CreateDirectory(Path.GetDirectoryName(outFilePath)!);

            // Case 1: Exclusive to Mod A
            if (inA && !inB) {
                if (entryA!.Type == ModFileType.GameParam) {
                    byte[] aBytes = File.ReadAllBytes(entryA.PhysicalFullPath);
                    byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);
                    bool needsHeal = vBytes != null && ParamMerger.InspectLegacyGameParam(aBytes, vBytes).IsLegacyPre106;
                    bool hasVanillaOverride = manualOverrides != null && manualOverrides.ParamFieldChoices.Values.Any(v => v.Choice == ManualOverrideChoice.UseVanilla);
                    if (vBytes != null && (needsHeal || hasVanillaOverride)) {
                        EmitLog($"  -> Auto-Healing / Applying Vanilla overrides on exclusive param: {relPath} ({modAName})");
                        var (healedBytes, pReport) = paramMerger.MergeGameParams(vBytes, aBytes, vBytes, ConflictPolicy.PreferModA, modAName, "Vanilla", null, manualOverrides);
                        File.WriteAllBytes(outFilePath, healedBytes);
                        result.AllChanges.AddRange(pReport.Changes);
                        foreach (var h in pReport.HealedLegacyMods) result.HealedLegacyMods.Add(h);
                        foreach (var warn in pReport.Warnings) EmitLog($"     [Notice] {warn}");
                        result.DirectFilesCopiedModA++;
                        continue;
                    }
                }
                File.Copy(entryA.PhysicalFullPath, outFilePath, true);
                result.DirectFilesCopiedModA++;
                continue;
            }

            // Case 2: Exclusive to Mod B
            if (inB && !inA) {
                bool isSingleModInspect = modAName.Equals("Vanilla", StringComparison.OrdinalIgnoreCase);

                if (entryB!.Type == ModFileType.GameParam) {
                    byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);
                    byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);
                    bool needsHeal = vBytes != null && ParamMerger.InspectLegacyGameParam(bBytes, vBytes).IsLegacyPre106;
                    bool hasVanillaOverride = manualOverrides != null && manualOverrides.ParamFieldChoices.Values.Any(v => v.Choice == ManualOverrideChoice.UseVanilla);
                    if (vBytes != null && (needsHeal || hasVanillaOverride || isSingleModInspect)) {
                        EmitLog($"  -> Auto-Healing / Inspecting exclusive param: {relPath} ({modBName})");
                        var (healedBytes, pReport) = paramMerger.MergeGameParams(vBytes, vBytes, bBytes, ConflictPolicy.PreferModB, "Vanilla", modBName, null, manualOverrides);
                        File.WriteAllBytes(outFilePath, healedBytes);
                        result.AllChanges.AddRange(pReport.Changes);
                        foreach (var h in pReport.HealedLegacyMods) result.HealedLegacyMods.Add(h);
                        foreach (var warn in pReport.Warnings) EmitLog($"     [Notice] {warn}");
                        result.DirectFilesCopiedModB++;
                        continue;
                    }
                } else if (isSingleModInspect && entryB.Type == ModFileType.EventScript) {
                    byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);
                    if (vBytes != null) {
                        try {
                            byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);
                            var (inspectedBytes, evReport) = EmevdMerger.MergeEmevd(vBytes, vBytes, bBytes, relPath, ConflictPolicy.PreferModB, "Vanilla", modBName, manualOverrides);
                            File.WriteAllBytes(outFilePath, inspectedBytes);
                            result.AllChanges.AddRange(evReport.Changes);
                            result.DirectFilesCopiedModB++;
                            continue;
                        } catch { }
                    }
                } else if (isSingleModInspect && entryB.Type == ModFileType.Animation) {
                    byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);
                    if (vBytes != null) {
                        try {
                            byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);
                            var (inspectedBytes, animReport) = AnibndTaeMerger.MergeAnibnd(vBytes, vBytes, bBytes, relPath, ConflictPolicy.PreferModB, "Vanilla", modBName, manualOverrides);
                            File.WriteAllBytes(outFilePath, inspectedBytes);
                            result.AllChanges.AddRange(animReport.Changes);
                            result.DirectFilesCopiedModB++;
                            continue;
                        } catch { }
                    }
                }
                File.Copy(entryB.PhysicalFullPath, outFilePath, true);
                result.DirectFilesCopiedModB++;
                continue;
            }

            // Case 3: Present in BOTH Mod A and Mod B (Shared Container or Collision!)
            result.ContainersMerged++;
            var fileType = entryB!.Type;

            if (fileType == ModFileType.GameParam) {
                EmitLog($"  -> 3-Way Merging: {relPath} ({modAName} + {modBName})");
                byte[] vBytes = ResolveVanillaFile(vanillaDir, relPath, entryB.PhysicalFullPath);
                byte[] aBytes = File.ReadAllBytes(entryA!.PhysicalFullPath);
                byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);

                var (mergedBytes, pReport) = paramMerger.MergeGameParams(vBytes, aBytes, bBytes, policy, modAName, modBName, categoryContext, manualOverrides);
                File.WriteAllBytes(outFilePath, mergedBytes);

                result.AllConflicts.AddRange(pReport.Conflicts);
                result.AllChanges.AddRange(pReport.Changes);
                foreach (var h in pReport.HealedLegacyMods) result.HealedLegacyMods.Add(h);
                int addedRows = pReport.TotalAddedRowsModA + pReport.TotalAddedRowsModB;
                EmitLog($"     Clean field merges: {pReport.TotalModifiedFieldsClean}, Added rows: {addedRows}, Conflicts: {pReport.Conflicts.Count}");
                foreach (var warn in pReport.Warnings) {
                    EmitLog($"     [Notice] {warn}");
                }
            }
            else if (fileType == ModFileType.MsgText) {
                EmitLog($"  -> 3-Way Merging Texts: {relPath}");
                byte[] vBytes = ResolveVanillaFile(vanillaDir, relPath, entryB.PhysicalFullPath);
                byte[] aBytes = File.ReadAllBytes(entryA!.PhysicalFullPath);
                byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);

                var (mergedBytes, mReport) = MsgMerger.MergeMsgBnd(vBytes, aBytes, bBytes, policy);
                File.WriteAllBytes(outFilePath, mergedBytes);

                result.AllConflicts.AddRange(mReport.Conflicts);
                EmitLog($"     Text modifications: {mReport.TotalModifiedFieldsClean}, Text conflicts: {mReport.Conflicts.Count}");
                foreach (var warn in mReport.Warnings) {
                    EmitLog($"     [Notice] {warn}");
                }
            }
            else if (fileType == ModFileType.TalkEsd) {
                EmitLog($"  -> 3-Way Merging Talk ESD Scripts: {relPath}");
                byte[] aBytes = File.ReadAllBytes(entryA!.PhysicalFullPath);
                byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);
                byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);

                try {
                    var (mergedBytes, tReport) = TalkEsdMerger.MergeTalkEsdBnd(vBytes, aBytes, bBytes, relPath, policy);
                    File.WriteAllBytes(outFilePath, mergedBytes);
                    result.AllConflicts.AddRange(tReport.Conflicts);
                    EmitLog($"     Talk ESD merged: {tReport.TotalModifiedFieldsClean} clean scripts, {tReport.Conflicts.Count} collisions resolved.");
                } catch (Exception ex) {
                    var chosen = (policy == ConflictPolicy.PreferModB) ? entryB : entryA!;
                    File.Copy(chosen.PhysicalFullPath, outFilePath, true);
                    EmitLog($"     [Fallback] Preserved talkesdbnd from {(policy == ConflictPolicy.PreferModB ? modBName : modAName)} ({ex.Message})");
                }
            }
            else if (fileType == ModFileType.TextureTpf) {
                EmitLog($"  -> 3-Way Merging Texture Container: {relPath}");
                byte[] aBytes = File.ReadAllBytes(entryA!.PhysicalFullPath);
                byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);
                byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);

                try {
                    var (mergedBytes, texReport) = TpfMerger.MergeTpf(vBytes, aBytes, bBytes, relPath, policy);
                    File.WriteAllBytes(outFilePath, mergedBytes);
                    result.AllConflicts.AddRange(texReport.Conflicts);
                    EmitLog($"     Textures merged: {texReport.TotalModifiedFieldsClean} clean textures, {texReport.Conflicts.Count} collisions resolved.");
                } catch (Exception ex) {
                    var chosen = (policy == ConflictPolicy.PreferModB) ? entryB : entryA!;
                    File.Copy(chosen.PhysicalFullPath, outFilePath, true);
                    EmitLog($"     [Fallback] Preserved TPF from {(policy == ConflictPolicy.PreferModB ? modBName : modAName)} ({ex.Message})");
                }
            }
            else if (fileType == ModFileType.TextureBinder) {
                EmitLog($"  -> 3-Way Merging Character/Weapon Texture Binder: {relPath}");
                byte[] aBytes = File.ReadAllBytes(entryA!.PhysicalFullPath);
                byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);
                byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);

                try {
                    var (mergedBytes, binderReport) = MergeTextureBinder(vBytes, aBytes, bBytes, relPath, policy);
                    File.WriteAllBytes(outFilePath, mergedBytes);
                    result.AllConflicts.AddRange(binderReport.Conflicts);
                    EmitLog($"     Texture Binder merged: {binderReport.TotalModifiedFieldsClean} sub-textures blended.");
                } catch (Exception ex) {
                    var chosen = (policy == ConflictPolicy.PreferModB) ? entryB : entryA!;
                    File.Copy(chosen.PhysicalFullPath, outFilePath, true);
                    EmitLog($"     [Fallback] Preserved TextureBinder from {(policy == ConflictPolicy.PreferModB ? modBName : modAName)} ({ex.Message})");
                }
            }
            else if (fileType == ModFileType.MapData) {
                EmitLog($"  -> 3-Way Merging Map Studio 3D World Data: {relPath}");
                byte[] aBytes = File.ReadAllBytes(entryA!.PhysicalFullPath);
                byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);
                byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);

                try {
                    var (mergedBytes, msbReport) = MsbMerger.MergeMsb(vBytes, aBytes, bBytes, relPath, policy);
                    File.WriteAllBytes(outFilePath, mergedBytes);
                    result.AllConflicts.AddRange(msbReport.Conflicts);
                    EmitLog($"     Map merged: {msbReport.TotalModifiedFieldsClean} world entities/triggers preserved.");
                    foreach (var warn in msbReport.Warnings) {
                        EmitLog($"     [Notice] {warn}");
                    }
                } catch (Exception ex) {
                    var chosen = (policy == ConflictPolicy.PreferModB) ? entryB : entryA!;
                    File.Copy(chosen.PhysicalFullPath, outFilePath, true);
                    EmitLog($"     [Fallback] Preserved MSB from {(policy == ConflictPolicy.PreferModB ? modBName : modAName)} ({ex.Message})");
                }
            }
            else if (fileType == ModFileType.EventScript) {
                EmitLog($"  -> 3-Way Merging Level Event Scripts (EMEVD): {relPath}");
                byte[] aBytes = File.ReadAllBytes(entryA!.PhysicalFullPath);
                byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);
                byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);

                try {
                    var (mergedBytes, emevdReport) = EmevdMerger.MergeEmevd(vBytes, aBytes, bBytes, relPath, policy, modAName, modBName, manualOverrides);
                    File.WriteAllBytes(outFilePath, mergedBytes);
                    result.AllConflicts.AddRange(emevdReport.Conflicts);
                    result.AllChanges.AddRange(emevdReport.Changes);
                    EmitLog($"     EMEVD merged ({(vBytes != null ? "3-Way" : "2-Way")}): {emevdReport.TotalModifiedFieldsClean} events integrated, {emevdReport.Conflicts.Count} conflicts.");
                    foreach (var warn in emevdReport.Warnings) {
                        EmitLog($"     [Notice] {warn}");
                    }
                } catch (Exception ex) {
                    var chosen = (policy == ConflictPolicy.PreferModB) ? entryB : entryA!;
                    File.Copy(chosen.PhysicalFullPath, outFilePath, true);
                    EmitLog($"     [Fallback] Preserved EMEVD from {(policy == ConflictPolicy.PreferModB ? modBName : modAName)} ({ex.Message})");
                }
            }
            else if (fileType == ModFileType.Animation) {
                EmitLog($"  -> 3-Way Merging Animation & TAE Binder (ANIBND): {relPath}");
                byte[] aBytes = File.ReadAllBytes(entryA!.PhysicalFullPath);
                byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);
                byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);

                try {
                    var (mergedBytes, animReport) = AnibndTaeMerger.MergeAnibnd(vBytes, aBytes, bBytes, relPath, policy, modAName, modBName, manualOverrides);
                    File.WriteAllBytes(outFilePath, mergedBytes);
                    result.AllConflicts.AddRange(animReport.Conflicts);
                    result.AllChanges.AddRange(animReport.Changes);
                    EmitLog($"     ANIBND/TAE merged ({(vBytes != null ? "3-Way" : "2-Way")}): {animReport.TotalModifiedFieldsClean + animReport.TotalAddedRowsModA + animReport.TotalAddedRowsModB} clips/tracks integrated, {animReport.Conflicts.Count} conflicts.");
                    foreach (var warn in animReport.Warnings) {
                        EmitLog($"     [Notice] {warn}");
                    }
                } catch (Exception ex) {
                    var chosen = (policy == ConflictPolicy.PreferModB) ? entryB : entryA!;
                    File.Copy(chosen.PhysicalFullPath, outFilePath, true);
                    EmitLog($"     [Fallback] Preserved ANIBND from {(policy == ConflictPolicy.PreferModB ? modBName : modAName)} ({ex.Message})");
                }
            }
            else if (fileType == ModFileType.ActionIdTable) {
                EmitLog($"  -> 3-Way Merging Action ID Table: {relPath}");
                byte[] aBytes = File.ReadAllBytes(entryA!.PhysicalFullPath);
                byte[] bBytes = File.ReadAllBytes(entryB.PhysicalFullPath);
                byte[]? vBytes = ResolveVanillaFileOptional(vanillaDir, relPath);

                try {
                    var (mergedBytes, actReport) = ActionIdTableMerger.MergeActionIdTable(vBytes, aBytes, bBytes, relPath, policy, modAName, modBName);
                    File.WriteAllBytes(outFilePath, mergedBytes);
                    result.AllConflicts.AddRange(actReport.Conflicts);
                    result.AllChanges.AddRange(actReport.Changes);
                    EmitLog($"     Action ID table merged ({(vBytes != null ? "3-Way" : "2-Way")}): {actReport.TotalModifiedFieldsClean + actReport.TotalAddedRowsModA + actReport.TotalAddedRowsModB} entries integrated, {actReport.Conflicts.Count} conflicts.");
                } catch (Exception ex) {
                    var chosen = (policy == ConflictPolicy.PreferModB) ? entryB : entryA!;
                    File.Copy(chosen.PhysicalFullPath, outFilePath, true);
                    EmitLog($"     [Fallback] Preserved Action ID table from {(policy == ConflictPolicy.PreferModB ? modBName : modAName)} ({ex.Message})");
                }
            }
            else {
                // Non-container file collision (e.g. 3D Model, sound, raw texture, c0000.hks, DLL)
                var (fileManual, fileManualLabel) = manualOverrides != null
                    ? manualOverrides.TryGetFile(relPath)
                    : (ManualOverrideChoice.None, "");

                bool pickB = fileManual switch {
                    ManualOverrideChoice.UseModA => false,
                    ManualOverrideChoice.UseModB => true,
                    _ => policy == ConflictPolicy.PreferModB
                };
                bool isManual = fileManual == ManualOverrideChoice.UseModA || fileManual == ManualOverrideChoice.UseModB;

                var chosen = pickB ? entryB : entryA!;
                string winnerName = pickB ? modBName : modAName;
                File.Copy(chosen.PhysicalFullPath, outFilePath, true);

                string fileKey = ManualOverrideSet.MakeFileKey(relPath);
                long sizeA = new FileInfo(entryA!.PhysicalFullPath).Length;
                long sizeB = new FileInfo(entryB.PhysicalFullPath).Length;
                string nowStr = DateTime.Now.ToString("HH:mm:ss.fff");

                result.AllConflicts.Add(new FieldConflict {
                    Domain = ChangeDomain.WholeFile,
                    ParamName = relPath,
                    FieldName = "<Whole File Collision>",
                    OverrideKey = fileKey,
                    ResolvedByManualOverride = isManual,
                    RowID = 0,
                    RowName = Path.GetFileName(relPath),
                    ModAValue = $"{sizeA:N0} B",
                    ModBValue = $"{sizeB:N0} B",
                    ResolvedValue = $"{winnerName} ({new FileInfo(chosen.PhysicalFullPath).Length:N0} B)",
                    ChosenSource = winnerName
                });
                result.AllChanges.Add(new MergeChangeEntry {
                    Kind = ChangeKind.ConflictResolved,
                    Domain = ChangeDomain.WholeFile,
                    TableName = Path.GetDirectoryName(relPath)?.Replace('\\', '/') ?? "root",
                    RowID = 0,
                    RowName = Path.GetFileName(relPath),
                    FieldName = relPath,
                    OverrideKey = fileKey,
                    ResolvedByManualOverride = isManual,
                    VanillaValue = "(File)",
                    ModAValue = $"{sizeA:N0} B",
                    ModBValue = $"{sizeB:N0} B",
                    FinalValue = $"{winnerName} ({new FileInfo(chosen.PhysicalFullPath).Length:N0} B)",
                    SourceMod = winnerName,
                    Reason = isManual
                        ? $"Manual Override: {fileManualLabel} chosen for {relPath}"
                        : $"Whole-file collision on {relPath}; resolved in favor of {winnerName}",
                    Timestamp = nowStr
                });
                EmitLog($"  [File Collision] {relPath} -> {winnerName}{(isManual ? " (Manual Override)" : "")}");
            }
        }

        // Cross-Container Healing: Ensure newly added goods/weapons have FMG names in msgbnd
        HealMissingFmgNames(outputDir, _paramDefsDir, EmitLog);

        sw.Stop();
        result.Duration = sw.Elapsed;
        result.TotalFilesProcessed = allRelPaths.Count;
        result.Success = true;
        EmitLog($"\n[SUCCESS] Merge completed in {result.Duration.TotalSeconds:F2} seconds!");

        return result;
    }

    private static (byte[] MergedBytes, ConflictReport Report) MergeTextureBinder(
        byte[]? vanillaBytes,
        byte[] modABytes,
        byte[] modBBytes,
        string relPath,
        ConflictPolicy policy) {

        var report = new ConflictReport();
        var bndA = SoulsFormats.BND4.Read(modABytes);
        var bndB = SoulsFormats.BND4.Read(modBBytes);
        var bndV = vanillaBytes != null ? SoulsFormats.BND4.Read(vanillaBytes) : null;

        var resultBnd = (policy == ConflictPolicy.PreferModB) ? SoulsFormats.BND4.Read(modBBytes) : SoulsFormats.BND4.Read(modABytes);

        var filesA = bndA.Files.ToDictionary(f => Path.GetFileName(f.Name).ToLowerInvariant(), f => f);
        var filesB = bndB.Files.ToDictionary(f => Path.GetFileName(f.Name).ToLowerInvariant(), f => f);
        var filesV = bndV != null ? bndV.Files.ToDictionary(f => Path.GetFileName(f.Name).ToLowerInvariant(), f => f) : new();

        var allFileNames = filesA.Keys.Union(filesB.Keys, StringComparer.OrdinalIgnoreCase).Distinct();

        foreach (var fileName in allFileNames) {
            bool inA = filesA.TryGetValue(fileName, out var fileA);
            bool inB = filesB.TryGetValue(fileName, out var fileB);
            bool inV = filesV.TryGetValue(fileName, out var fileV);

            if (inA && !inB) {
                if (!resultBnd.Files.Any(f => Path.GetFileName(f.Name).Equals(fileName, StringComparison.OrdinalIgnoreCase))) {
                    resultBnd.Files.Add(fileA!);
                    report.TotalAddedRowsModA++;
                }
            } else if (inB && !inA) {
                if (!resultBnd.Files.Any(f => Path.GetFileName(f.Name).Equals(fileName, StringComparison.OrdinalIgnoreCase))) {
                    resultBnd.Files.Add(fileB!);
                    report.TotalAddedRowsModB++;
                }
            } else if (inA && inB) {
                if (fileName.EndsWith(".tpf") || fileName.EndsWith(".tpf.dcx")) {
                    var (mergedTpf, tReport) = TpfMerger.MergeTpf(fileV?.Bytes, fileA!.Bytes, fileB!.Bytes, $"{relPath}/{fileName}", policy);
                    var destFile = resultBnd.Files.First(f => Path.GetFileName(f.Name).Equals(fileName, StringComparison.OrdinalIgnoreCase));
                    destFile.Bytes = mergedTpf;
                    report.TotalModifiedFieldsClean += tReport.TotalModifiedFieldsClean;
                    report.Conflicts.AddRange(tReport.Conflicts);
                }
            }
        }

        return (resultBnd.Write(), report);
    }

    private static void HealMissingFmgNames(string outputDir, string paramDefsDir, Action<string> emitLog) {
        try {
            string paramBndPath = Path.Combine(outputDir, @"param\gameparam\gameparam.parambnd.dcx");
            if (!File.Exists(paramBndPath)) return;

            string msgDir = Path.Combine(outputDir, "msg");
            if (!Directory.Exists(msgDir)) return;

            var itemBnds = Directory.GetFiles(msgDir, "item.msgbnd.dcx", SearchOption.AllDirectories);
            if (itemBnds.Length == 0) return;

            var pBnd = SoulsFormats.BND4.Read(paramBndPath);

            // Read Goods Param
            SoulsFormats.PARAM? goodsParam = null;
            var goodsFile = pBnd.Files.FirstOrDefault(f => f.Name.EndsWith("EquipParamGoods.param"));
            string goodsDefPath = Path.Combine(paramDefsDir, "EquipParamGoods.xml");
            if (goodsFile != null && File.Exists(goodsDefPath)) {
                var def = SoulsFormats.PARAMDEF.XmlDeserialize(goodsDefPath);
                goodsParam = SoulsFormats.PARAM.Read(goodsFile.Bytes);
                goodsParam.ApplyParamdef(def);
            }

            // Read Weapon Param
            SoulsFormats.PARAM? weaponParam = null;
            var weaponFile = pBnd.Files.FirstOrDefault(f => f.Name.EndsWith("EquipParamWeapon.param"));
            string weaponDefPath = Path.Combine(paramDefsDir, "EquipParamWeapon.xml");
            if (weaponFile != null && File.Exists(weaponDefPath)) {
                var wDef = SoulsFormats.PARAMDEF.XmlDeserialize(weaponDefPath);
                weaponParam = SoulsFormats.PARAM.Read(weaponFile.Bytes);
                weaponParam.ApplyParamdef(wDef);
            }

            foreach (var itemBndPath in itemBnds) {
                var mBnd = SoulsFormats.BND4.Read(itemBndPath);
                bool modified = false;

                // 1. Heal Goods Names (FMG 10)
                if (goodsParam != null) {
                    var nameFmgFile = mBnd.Files.FirstOrDefault(f => f.Name.Contains("アイテム名") || f.Name.Contains("Item_name") || f.ID == 10);
                    if (nameFmgFile != null) {
                        var fmg = SoulsFormats.FMG.Read(nameFmgFile.Bytes);
                        var existingFmgIds = new HashSet<int>(fmg.Entries.Select(e => e.ID));
                        int healedCount = 0;

                        foreach (var row in goodsParam.Rows) {
                            if (!string.IsNullOrWhiteSpace(row.Name) && !existingFmgIds.Contains(row.ID)) {
                                fmg.Entries.Add(new SoulsFormats.FMG.Entry(row.ID, row.Name));
                                existingFmgIds.Add(row.ID);
                                healedCount++;
                            }
                        }

                        if (healedCount > 0) {
                            nameFmgFile.Bytes = fmg.Write();
                            modified = true;
                            emitLog($"  [Text Healer] Synthesized {healedCount} missing item names in {Path.GetFileName(itemBndPath)}.");
                        }
                    }
                }

                // 2. Heal Weapon Names (FMG 11)
                if (weaponParam != null) {
                    var wepFmgFile = mBnd.Files.FirstOrDefault(f => f.Name.Contains("武器名") || f.Name.Contains("Weapon_name") || f.ID == 11);
                    if (wepFmgFile != null) {
                        var wepFmg = SoulsFormats.FMG.Read(wepFmgFile.Bytes);
                        var existingWepIds = new HashSet<int>(wepFmg.Entries.Select(e => e.ID));
                        int wepHealed = 0;

                        foreach (var row in weaponParam.Rows) {
                            if (!string.IsNullOrWhiteSpace(row.Name) && !existingWepIds.Contains(row.ID)) {
                                wepFmg.Entries.Add(new SoulsFormats.FMG.Entry(row.ID, row.Name));
                                existingWepIds.Add(row.ID);
                                wepHealed++;
                            }
                        }

                        if (wepHealed > 0) {
                            wepFmgFile.Bytes = wepFmg.Write();
                            modified = true;
                            emitLog($"  [Text Healer] Synthesized {wepHealed} missing weapon names in {Path.GetFileName(itemBndPath)}.");
                        }
                    }
                }

                if (modified) {
                    File.WriteAllBytes(itemBndPath, mBnd.Write());
                }
            }
        } catch { }
    }

    public static byte[]? ResolveVanillaFileOptional(string vanillaDir, string relPath) {
        if (!string.IsNullOrWhiteSpace(vanillaDir)) {
            string standardPath = Path.Combine(vanillaDir, relPath.Replace('/', '\\'));
            if (File.Exists(standardPath)) return File.ReadAllBytes(standardPath);

            // Zero-UXM on-demand read directly from Sekiro's installed Data1..Data5.bdt archives!
            byte[]? fromBdt = BdtVanillaProvider.TryReadVanillaFile(vanillaDir, relPath);
            if (fromBdt != null) return fromBdt;
        }

        string bundledPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "vanilla", relPath.Replace('/', '\\'));
        if (File.Exists(bundledPath)) return File.ReadAllBytes(bundledPath);

        return null;
    }

    private static byte[] ResolveVanillaFile(string vanillaDir, string relPath, string fallbackFullPath) {
        return ResolveVanillaFileOptional(vanillaDir, relPath) ?? File.ReadAllBytes(fallbackFullPath);
    }
}
