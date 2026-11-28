using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SekiroModMerger.Core.Diff;
using SekiroModMerger.Core.Vfs;

namespace SekiroModMerger.Core.Diff;

public class MultiModMerger {
    private readonly SekiroModMergerEngine _engine;
    private readonly string _paramDefsDir;

    public MultiModMerger(string paramDefsDir) {
        _paramDefsDir = paramDefsDir;
        _engine = new SekiroModMergerEngine(paramDefsDir);
    }

    public static string GetCleanModDisplayName(string srcPath) {
        string name = Path.GetFileNameWithoutExtension(srcPath);
        if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(srcPath);
        if (string.IsNullOrWhiteSpace(name) || name.Equals("mods", StringComparison.OrdinalIgnoreCase)) {
            var parent = Directory.GetParent(srcPath);
            if (parent != null && !string.IsNullOrWhiteSpace(parent.Name)) {
                name = parent.Name;
            }
        }
        return string.IsNullOrWhiteSpace(name) ? "Mod" : name;
    }

    private static bool PathsOverlap(string dirA, string dirB) {
        try {
            string fullA = Path.GetFullPath(dirA).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullB = Path.GetFullPath(dirB).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (fullA.Equals(fullB, StringComparison.OrdinalIgnoreCase)) return true;
            if (fullA.StartsWith(fullB + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
            if (fullB.StartsWith(fullA + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        } catch {
            return false;
        }
    }

    private static Dictionary<GameplayCategory, int> ResolveWinnerIndices(
        CategoryRuleSet? rules,
        IList<string> displayNames,
        IList<string> rawSources) {

        var result = new Dictionary<GameplayCategory, int>();
        if (rules == null || !rules.HasActiveRules) return result;

        foreach (var kv in rules.WinnerByCategory) {
            if (string.IsNullOrWhiteSpace(kv.Value)) continue;
            int idx = -1;
            for (int i = 0; i < displayNames.Count; i++) {
                if (displayNames[i].Equals(kv.Value, StringComparison.OrdinalIgnoreCase)) {
                    idx = i;
                    break;
                }
            }
            if (idx < 0) {
                for (int i = 0; i < rawSources.Count; i++) {
                    string rawName = Path.GetFileName(rawSources[i].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (rawName.Equals(kv.Value, StringComparison.OrdinalIgnoreCase) ||
                        rawSources[i].Equals(kv.Value, StringComparison.OrdinalIgnoreCase)) {
                        idx = i;
                        break;
                    }
                }
            }
            if (idx >= 0) {
                result[kv.Key] = idx;
            }
        }
        return result;
    }

    private static CategoryMergeContext? BuildStepContext(
        int stepModBIndex,
        bool isFirstPair,
        Dictionary<GameplayCategory, int> winnerIndices,
        IList<string> displayNames,
        Dictionary<GameplayCategory, HashSet<string>> precomputedWinnerKeys) {

        if (winnerIndices.Count == 0) return null;

        var ctx = new CategoryMergeContext();

        foreach (var kv in winnerIndices) {
            var cat = kv.Key;
            int wIdx = kv.Value;
            ctx.CategoryWinnerLabels[cat] = displayNames[wIdx];

            if (isFirstPair) {
                // Merging Mod[0] (ModA) vs Mod[1] (ModB)
                if (wIdx == 0) {
                    ctx.CategoryPolicies[cat] = ConflictPolicy.PreferModA;
                } else if (wIdx == 1) {
                    ctx.CategoryPolicies[cat] = ConflictPolicy.PreferModB;
                }
            } else {
                // Merging Accumulated(0..stepModBIndex-1) (ModA) vs Mod[stepModBIndex] (ModB)
                if (wIdx == stepModBIndex) {
                    ctx.CategoryPolicies[cat] = ConflictPolicy.PreferModB;
                } else if (wIdx < stepModBIndex && precomputedWinnerKeys.TryGetValue(cat, out var lockedSet)) {
                    // Mod[wIdx] is already inside Accumulated (ModA) — lock ONLY the exact fields edited by Mod[wIdx]!
                    ctx.IncomingLockedKeys[cat] = lockedSet;
                }
            }
        }

        return ctx;
    }

    public MergeSessionResult MergeModChain(
        string vanillaDir,
        IList<string> modSources,
        string finalOutputDir,
        ConflictPolicy policy = ConflictPolicy.PreferModB,
        Action<string>? logCallback = null,
        bool paramOnly = false,
        CategoryRuleSet? categoryRules = null,
        ManualOverrideSet? manualOverrides = null) {

        var totalSw = System.Diagnostics.Stopwatch.StartNew();

        if (modSources.Count == 0) {
            throw new ArgumentException("No mods were specified for merging.");
        }

        var allLogs = new List<string>();
        void LogBoth(string msg) {
            allLogs.Add(msg);
            logCallback?.Invoke(msg);
        }

        if (BdtVanillaProvider.HasArchives(vanillaDir)) {
            var (archCount, fileCount) = BdtVanillaProvider.GetIndexStats(vanillaDir);
            if (archCount > 0) {
                LogBoth($"[Zero-UXM Vanilla Provider] Indexed {fileCount:N0} vanilla files across {archCount} Sekiro archive(s).");
            }
        }

        LogBoth($"Preparing {modSources.Count} mod source(s)...");
        var preparedFolders = new List<string>();
        var displayNames = new List<string>();

        foreach (var src in modSources) {
            string prepared = ArchiveStager.PrepareModDirectory(src);
            string dispName = GetCleanModDisplayName(src);

            // Safe In-Place Merge: if an input directory overlaps with finalOutputDir, snapshot it to staging first!
            if (Directory.Exists(prepared) && PathsOverlap(prepared, finalOutputDir)) {
                LogBoth($"  [Safe In-Place] Snapshotting '{dispName}' before writing to output folder...");
                prepared = ArchiveStager.StageDirectorySnapshot(prepared);
            }

            preparedFolders.Add(prepared);
            displayNames.Add(dispName);
            LogBoth($"  + Ready: {dispName}");
        }

        var winnerIndices = ResolveWinnerIndices(categoryRules, displayNames, modSources);
        if (winnerIndices.Count > 0) {
            LogBoth($"Active Category Priority Rules ({winnerIndices.Count}):");
            foreach (var kv in winnerIndices) {
                LogBoth($"  * {GameplayCategoryClassifier.GetMetadata(kv.Key).DisplayName} -> {displayNames[kv.Value]}");
            }
        }
        if (manualOverrides != null && manualOverrides.HasAnyOverrides) {
            LogBoth($"Active Surgical Manual Overrides ({manualOverrides.TotalCount}): Param={manualOverrides.ParamFieldOverrides.Count}, Event={manualOverrides.EventOverrides.Count}, Anim={manualOverrides.AnimationOverrides.Count}, File={manualOverrides.FileOverrides.Count}");
        }

        if (preparedFolders.Count == 1) {
            LogBoth($"Inspecting and deploying single mod ({displayNames[0]})...");
            // CRITICAL: Always use an empty temp dir as modADir (NEVER the Sekiro game root!)
            // Case 2 in SekiroModMergerEngine diffs only the mod's actual files against Vanilla 1.06 (via BDT or bundled vanilla/).
            string emptyVanillaAnchor = Path.Combine(Path.GetTempPath(), "SMM_EmptyBase_" + Guid.NewGuid().ToString()[..8]);
            Directory.CreateDirectory(emptyVanillaAnchor);
            try {
                var singleOverrides = StepManualOverrideContext.BuildForStep(manualOverrides, 1, true, new[] { "Vanilla", displayNames[0] });
                var singleRes = _engine.MergeMods(vanillaDir, emptyVanillaAnchor, preparedFolders[0], finalOutputDir, ConflictPolicy.PreferModB, LogBoth, paramOnly, "Vanilla", displayNames[0], null, singleOverrides);
                foreach (var c in singleRes.AllChanges) {
                    c.PerModValues = new List<string> { c.ModBValue };
                }
                ArchiveStager.CleanStaging();
                totalSw.Stop();
                singleRes.ModNames = displayNames;
                singleRes.Duration = totalSw.Elapsed;
                singleRes.CompletedAt = DateTime.Now;
                singleRes.Logs = allLogs;
                return singleRes;
            } finally {
                try { Directory.Delete(emptyVanillaAnchor, true); } catch { }
            }
        }

        var precomputedWinnerKeys = new Dictionary<GameplayCategory, HashSet<string>>();
        if (winnerIndices.Count > 0 && preparedFolders.Count >= 3) {
            foreach (var kv in winnerIndices) {
                if (kv.Value < preparedFolders.Count - 1) {
                    precomputedWinnerKeys[kv.Key] = ConflictScanner.CollectModEditedKeysForCategory(
                        vanillaDir, _paramDefsDir, preparedFolders[kv.Value], kv.Key);
                }
            }
        }

        // Two mods direct merge
        if (preparedFolders.Count == 2) {
            LogBoth($"Performing 3-Way Merge: [{displayNames[0]}] + [{displayNames[1]}]...");
            var ctx = BuildStepContext(1, true, winnerIndices, displayNames, precomputedWinnerKeys);
            var mCtx = StepManualOverrideContext.BuildForStep(manualOverrides, 1, true, displayNames);
            var res = _engine.MergeMods(vanillaDir, preparedFolders[0], preparedFolders[1], finalOutputDir, policy, LogBoth, paramOnly, displayNames[0], displayNames[1], ctx, mCtx);
            foreach (var c in res.AllChanges) {
                c.PerModValues = new List<string> { c.ModAValue, c.ModBValue };
            }
            ArchiveStager.CleanStaging();
            totalSw.Stop();
            res.ModNames = displayNames;
            res.Duration = totalSw.Elapsed;
            res.CompletedAt = DateTime.Now;
            res.Logs = allLogs;
            return res;
        }

        // 3+ mods chain merge
        LogBoth($"Starting sequential chain merge for {preparedFolders.Count} mods...");
        string tempChainBase = Path.Combine(Path.GetTempPath(), "SMM_ChainMerge_" + Guid.NewGuid().ToString()[..8]);
        Directory.CreateDirectory(tempChainBase);

        string currentBase = Path.Combine(tempChainBase, "Step_0");
        var firstCtx = BuildStepContext(1, true, winnerIndices, displayNames, precomputedWinnerKeys);
        var firstManual = StepManualOverrideContext.BuildForStep(manualOverrides, 1, true, displayNames);
        var firstResult = _engine.MergeMods(vanillaDir, preparedFolders[0], preparedFolders[1], currentBase, policy, LogBoth, paramOnly, displayNames[0], displayNames[1], firstCtx, firstManual);

        foreach (var c in firstResult.AllChanges) {
            c.PerModValues = new List<string> { c.ModAValue, c.ModBValue };
        }
        var aggregatedConflicts = new List<FieldConflict>(firstResult.AllConflicts);
        var aggregatedChanges = new List<MergeChangeEntry>(firstResult.AllChanges);
        var aggregatedHealed = new HashSet<string>(firstResult.HealedLegacyMods, StringComparer.OrdinalIgnoreCase);

        // Track which mod originally supplied each relative file path in the accumulated base
        // so step >= 2 collisions never show raw "Merged(1..N)" as the winning/competing mod name!
        var fileOwnerMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void RecordFilesFrom(string modFolder, string modDisplay) {
            foreach (var f in FolderCrawler.Crawl(modFolder)) {
                fileOwnerMap[f.RelativeNormalizedPath] = modDisplay;
                fileOwnerMap[Path.GetFileName(f.RelativeNormalizedPath)] = modDisplay;
            }
        }
        RecordFilesFrom(preparedFolders[0], displayNames[0]);
        RecordFilesFrom(preparedFolders[1], displayNames[1]);

        static string ChangeKey(MergeChangeEntry e) => $"{e.Domain}:{e.TableName}:{e.RowID}:{e.FieldName}";

        for (int i = 2; i < preparedFolders.Count; i++) {
            string nextTarget = (i == preparedFolders.Count - 1) ? finalOutputDir : Path.Combine(tempChainBase, $"Step_{i - 1}");
            string prevChainLabel = $"Merged(1..{i})";
            LogBoth($"Layering Mod {i + 1}/{preparedFolders.Count} ({displayNames[i]})...");

            var stepCtx = BuildStepContext(i, false, winnerIndices, displayNames, precomputedWinnerKeys);
            var stepManual = StepManualOverrideContext.BuildForStep(manualOverrides, i, false, displayNames);
            var stepRes = _engine.MergeMods(vanillaDir, currentBase, preparedFolders[i], nextTarget, policy, LogBoth, paramOnly, prevChainLabel, displayNames[i], stepCtx, stepManual);

            // Resolve any raw prevChainLabel in conflicts to the real owning mod name
            foreach (var conf in stepRes.AllConflicts) {
                if (conf.ChosenSource == prevChainLabel) {
                    if (fileOwnerMap.TryGetValue(conf.ParamName, out var realOwner)) {
                        conf.ChosenSource = realOwner;
                    } else if (conf.ParamName.Contains('/') && fileOwnerMap.TryGetValue(conf.ParamName.Split('/')[0], out var splitOwner)) {
                        conf.ChosenSource = splitOwner;
                    } else if (conf.Domain == ChangeDomain.Param && fileOwnerMap.TryGetValue("gameparam.parambnd.dcx", out var gpOwner)) {
                        conf.ChosenSource = gpOwner;
                    } else {
                        conf.ChosenSource = displayNames[0];
                    }
                }
            }
            aggregatedConflicts.AddRange(stepRes.AllConflicts);
            foreach (var h in stepRes.HealedLegacyMods) aggregatedHealed.Add(h);

            var prevMap = aggregatedChanges.GroupBy(ChangeKey)
                                           .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nextAggregated = new List<MergeChangeEntry>();
            foreach (var sc in stepRes.AllChanges) {
                string key = ChangeKey(sc);
                seenKeys.Add(key);
                if (prevMap.TryGetValue(key, out var earlierEntry)) {
                    var perMod = new List<string>(earlierEntry.PerModValues);
                    while (perMod.Count < i) perMod.Add(sc.VanillaValue);
                    perMod.Add(sc.ModBValue);

                    if (sc.SourceMod == prevChainLabel) {
                        earlierEntry.PerModValues = perMod;
                        earlierEntry.FinalValue = sc.FinalValue;
                        if (sc.ResolvedByManualOverride) {
                            earlierEntry.ResolvedByManualOverride = true;
                            earlierEntry.Kind = ChangeKind.ConflictResolved;
                            earlierEntry.Reason = sc.Reason.Replace(prevChainLabel, earlierEntry.SourceMod);
                        } else if (sc.ResolvedByCategoryRule) {
                            earlierEntry.ResolvedByCategoryRule = true;
                            earlierEntry.Reason = sc.Reason.Replace(prevChainLabel, earlierEntry.SourceMod);
                        }
                        nextAggregated.Add(earlierEntry);
                    } else if (sc.SourceMod == "Both (Identical)" && earlierEntry.Kind == ChangeKind.ConflictResolved) {
                        earlierEntry.PerModValues = perMod;
                        earlierEntry.FinalValue = sc.FinalValue;
                        nextAggregated.Add(earlierEntry);
                    } else {
                        sc.PerModValues = perMod;
                        sc.Reason = sc.Reason.Replace(prevChainLabel, earlierEntry.SourceMod);
                        if (sc.SourceMod == prevChainLabel) sc.SourceMod = earlierEntry.SourceMod;
                        nextAggregated.Add(sc);
                    }
                } else {
                    string resolvedEarlierOwner = prevChainLabel;
                    if (fileOwnerMap.TryGetValue(sc.FieldName, out var fo1)) resolvedEarlierOwner = fo1;
                    else if (fileOwnerMap.TryGetValue(sc.TableName, out var fo2)) resolvedEarlierOwner = fo2;
                    else if (sc.TableName.Contains('/') && fileOwnerMap.TryGetValue(sc.TableName.Split('/')[0], out var fo3)) resolvedEarlierOwner = fo3;
                    else if (sc.Domain == ChangeDomain.Param && fileOwnerMap.TryGetValue("gameparam.parambnd.dcx", out var foGp)) resolvedEarlierOwner = foGp;
                    else resolvedEarlierOwner = displayNames[0];

                    var perMod = new List<string>();
                    for (int k = 0; k < i; k++) {
                        perMod.Add(displayNames[k].Equals(resolvedEarlierOwner, StringComparison.OrdinalIgnoreCase) ? sc.ModAValue : sc.VanillaValue);
                    }
                    perMod.Add(sc.ModBValue);
                    sc.PerModValues = perMod;
                    if (sc.SourceMod == prevChainLabel) sc.SourceMod = resolvedEarlierOwner;
                    sc.Reason = sc.Reason.Replace(prevChainLabel, resolvedEarlierOwner);
                    nextAggregated.Add(sc);
                }
            }

            RecordFilesFrom(preparedFolders[i], displayNames[i]);

            foreach (var earlier in aggregatedChanges) {
                string key = ChangeKey(earlier);
                if (!seenKeys.Contains(key)) {
                    var perMod = new List<string>(earlier.PerModValues);
                    while (perMod.Count < i + 1) perMod.Add(earlier.VanillaValue);
                    earlier.PerModValues = perMod;
                    nextAggregated.Add(earlier);
                }
            }

            aggregatedChanges = nextAggregated;

            currentBase = nextTarget;
        }

        try {
            Directory.Delete(tempChainBase, true);
        } catch { }

        ArchiveStager.CleanStaging();
        totalSw.Stop();

        return new MergeSessionResult {
            Success = true,
            OutputDirectory = finalOutputDir,
            AllConflicts = aggregatedConflicts,
            AllChanges = aggregatedChanges,
            HealedLegacyMods = aggregatedHealed,
            ModNames = displayNames,
            Logs = allLogs,
            Duration = totalSw.Elapsed,
            CompletedAt = DateTime.Now,
            TotalFilesProcessed = Directory.GetFiles(finalOutputDir, "*.*", SearchOption.AllDirectories).Length
        };
    }

    /// <summary>
    /// Mod X-Ray Inspector: Non-destructively diffs a single mod against Vanilla 1.06 GOTY
    /// without touching the user's game/mods folder, returning every Param/Event/Anim change.
    /// </summary>
    public MergeSessionResult InspectSingleModXRay(string vanillaDir, string modSource, Action<string>? logCallback = null) {
        string tempOut = Path.Combine(Path.GetTempPath(), "SMM_XRay_" + Guid.NewGuid().ToString()[..8]);
        try {
            return MergeModChain(vanillaDir, new[] { modSource }, tempOut, ConflictPolicy.PreferModB, logCallback, paramOnly: false);
        } finally {
            try { if (Directory.Exists(tempOut)) Directory.Delete(tempOut, true); } catch { }
        }
    }
}
