using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SekiroModMerger.Core.Integrity;
using SekiroModMerger.Core.Vfs;

namespace SekiroModMerger.Core.Diff;

public enum HealthSeverity {
    Info,
    Good,
    Warning,
    Critical
}

public class HealthFinding {
    public HealthSeverity Severity { get; set; }
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string OverrideKey { get; set; } = "";
    public List<string> InvolvedMods { get; set; } = new();
}

public class ModBadgeSummary {
    public string ModName { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public bool HasGameParam { get; set; }
    public bool HasGraphicsConfig { get; set; }
    public bool HasMsg { get; set; }
    public bool HasEmevd { get; set; }
    public bool HasAnibnd { get; set; }
    public bool HasMsb { get; set; }
    public bool HasTalkEsd { get; set; }
    public bool HasTpf { get; set; }
    public bool HasHks { get; set; }
    public bool HasDll { get; set; }
    public bool IsLegacyPre106 { get; set; }
    public bool IsOverhaul { get; set; }
    public string OverhaulName { get; set; } = "";
    public List<string> Badges { get; set; } = new();
}

public class PreFlightReport {
    public ModEngineStatus ModEngine { get; set; } = new();
    public bool HasBdtArchives { get; set; }
    public List<ModBadgeSummary> ModSummaries { get; set; } = new();
    public List<HealthFinding> Findings { get; set; } = new();
    public Dictionary<string, List<string>> WholeFileCollisions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int WarningCount => Findings.Count(f => f.Severity == HealthSeverity.Warning || f.Severity == HealthSeverity.Critical);
    public int CriticalCount => Findings.Count(f => f.Severity == HealthSeverity.Critical);
}

/// <summary>
/// Fast Pre-Merge Health & Compatibility Scanner.
/// Detects Mod Engine target folder mismatches, competing DLLs, legacy pre-1.06 mods (auto-healable!),
/// c0000.hks Lua script collisions (with changed-function summaries), ANIBND/TAE smart merges,
/// overhaul load-order tips, and whole-file non-param collisions.
/// </summary>
public static class PreFlightHealthScanner {
    private static readonly Regex LuaFunctionRegex = new(@"^\s*(?:local\s+)?function\s+([A-Za-z0-9_.:]+)\s*\(", RegexOptions.Multiline | RegexOptions.Compiled);

    public static PreFlightReport Scan(
        string? sekiroDir,
        IList<string> activeModSources,
        ConflictPolicy policy = ConflictPolicy.PreferModB,
        string? fallbackVanillaDir = null) {

        var report = new PreFlightReport {
            ModEngine = ModEngineInspector.Inspect(sekiroDir),
            HasBdtArchives = BdtVanillaProvider.HasArchives(sekiroDir)
        };

        // 1. Mod Engine health checks (read-only)
        if (!string.IsNullOrWhiteSpace(sekiroDir) && Directory.Exists(sekiroDir)) {
            if (!report.ModEngine.HasDinput8Dll) {
                report.Findings.Add(new HealthFinding {
                    Severity = HealthSeverity.Warning,
                    Code = "NO_DINPUT8",
                    Title = "Mod Engine (dinput8.dll) not detected in Sekiro folder",
                    Detail = "Mod Engine 1 needs dinput8.dll + modengine.ini in your Sekiro folder (or use Export for Mod Engine 3 / me3)."
                });
            } else if (report.ModEngine.HasModEngineIni && !report.ModEngine.UseModOverrideDirectory) {
                report.Findings.Add(new HealthFinding {
                    Severity = HealthSeverity.Warning,
                    Code = "OVERRIDE_DISABLED",
                    Title = "useModOverrideDirectory is disabled in modengine.ini",
                    Detail = "Set useModOverrideDirectory=1 in modengine.ini so Sekiro loads your merged mods."
                });
            } else if (report.ModEngine.IsCustomOverrideFolder) {
                report.Findings.Add(new HealthFinding {
                    Severity = HealthSeverity.Good,
                    Code = "CUSTOM_OVERRIDE",
                    Title = $"Auto-detected Mod Engine target: {report.ModEngine.RawOverrideDirectory}",
                    Detail = $"modengine.ini points to '{report.ModEngine.ResolvedModsFolder}'."
                });
            }

            if (report.HasBdtArchives) {
                report.Findings.Add(new HealthFinding {
                    Severity = HealthSeverity.Good,
                    Code = "BDT_READY",
                    Title = "Zero-UXM 3-Way Vanilla Archives Active (Data1..5.bdt)",
                    Detail = "True 3-Way merging is active for EMEVD, MSGBND, ANIBND/TAE, MSB, TalkESD, and TPF directly from Sekiro archives."
                });
            }
        }

        if (activeModSources.Count == 0) return report;

        byte[]? vanillaGameParamBytes = LoadVanillaGameParam(sekiroDir, fallbackVanillaDir);
        var fileOwners = new Dictionary<string, List<(string ModName, string PhysicalPath, ModFileType Type)>>(StringComparer.OrdinalIgnoreCase);

        try {
            for (int i = 0; i < activeModSources.Count; i++) {
                string src = activeModSources[i];
                string dispName = MultiModMerger.GetCleanModDisplayName(src);
                var summary = new ModBadgeSummary { ModName = dispName, SourcePath = src };

                var overhaul = ModEngineInspector.DetectOverhaulByName(src);
                summary.IsOverhaul = overhaul.IsOverhaul;
                summary.OverhaulName = overhaul.OverhaulName;

                string prepared = ArchiveStager.PrepareModDirectory(src);
                var crawled = FolderCrawler.Crawl(prepared);

                foreach (var entry in crawled) {
                    string rel = entry.RelativeNormalizedPath;
                    string lower = rel.ToLowerInvariant();

                    if (lower.Contains("gameparam.parambnd")) {
                        summary.HasGameParam = true;
                        if (vanillaGameParamBytes != null) {
                            var leg = ParamMerger.InspectLegacyGameParam(File.ReadAllBytes(entry.PhysicalFullPath), vanillaGameParamBytes);
                            if (leg.IsLegacyPre106) {
                                summary.IsLegacyPre106 = true;
                                report.Findings.Add(new HealthFinding {
                                    Severity = HealthSeverity.Info,
                                    Code = "LEGACY_106_HEAL",
                                    Title = $"Pre-1.06 mod detected: {dispName} -> Auto-Heal Ready",
                                    Detail = leg.Summary,
                                    InvolvedMods = new List<string> { dispName }
                                });
                            }
                        }
                    } else if (lower.Contains("graphicsconfig.parambnd")) {
                        summary.HasGraphicsConfig = true;
                    } else if (entry.Type == ModFileType.MsgText) {
                        summary.HasMsg = true;
                    } else if (entry.Type == ModFileType.EventScript) {
                        summary.HasEmevd = true;
                    } else if (entry.Type == ModFileType.Animation) {
                        summary.HasAnibnd = true;
                    } else if (entry.Type == ModFileType.MapData) {
                        summary.HasMsb = true;
                    } else if (entry.Type == ModFileType.TalkEsd) {
                        summary.HasTalkEsd = true;
                    } else if (entry.Type == ModFileType.TextureTpf || entry.Type == ModFileType.TextureBinder) {
                        summary.HasTpf = true;
                    } else if (lower.EndsWith(".hks")) {
                        summary.HasHks = true;
                    } else if (lower.EndsWith(".dll")) {
                        summary.HasDll = true;
                    }

                    if (!fileOwners.TryGetValue(rel, out var owners)) {
                        owners = new List<(string, string, ModFileType)>();
                        fileOwners[rel] = owners;
                    }
                    owners.Add((dispName, entry.PhysicalFullPath, entry.Type));
                }

                // Populate clean ordered badges
                if (summary.IsOverhaul) summary.Badges.Add("OVERHAUL");
                if (summary.IsLegacyPre106) summary.Badges.Add("1.06 HEAL");
                if (summary.HasGameParam) summary.Badges.Add("PARAM");
                if (summary.HasGraphicsConfig) summary.Badges.Add("GFX");
                if (summary.HasAnibnd) summary.Badges.Add("ANIBND");
                if (summary.HasEmevd) summary.Badges.Add("EVD");
                if (summary.HasMsg) summary.Badges.Add("MSG");
                if (summary.HasMsb) summary.Badges.Add("MSB");
                if (summary.HasTalkEsd) summary.Badges.Add("ESD");
                if (summary.HasTpf) summary.Badges.Add("TPF");
                if (summary.HasHks) summary.Badges.Add("HKS");
                if (summary.HasDll) summary.Badges.Add("DLL");

                report.ModSummaries.Add(summary);
            }

            // 2. Check overhaul ordering tip
            if (policy == ConflictPolicy.PreferModB && report.ModSummaries.Count >= 2) {
                for (int i = 1; i < report.ModSummaries.Count; i++) {
                    if (report.ModSummaries[i].IsOverhaul && !report.ModSummaries[0].IsOverhaul) {
                        report.Findings.Add(new HealthFinding {
                            Severity = HealthSeverity.Warning,
                            Code = "OVERHAUL_ORDER",
                            Title = $"Overhaul '{report.ModSummaries[i].ModName}' is below smaller mod '{report.ModSummaries[0].ModName}'",
                            Detail = "With 'Lower mod wins', placing major overhauls at the TOP (base layer) lets smaller QoL/tweak mods override them cleanly.",
                            InvolvedMods = new List<string> { report.ModSummaries[i].ModName, report.ModSummaries[0].ModName }
                        });
                    }
                }
            }

            // 3. Analyze shared file collisions
            foreach (var kv in fileOwners) {
                if (kv.Value.Count < 2) continue;

                string rel = kv.Key;
                string lower = rel.ToLowerInvariant();
                var modNames = kv.Value.Select(x => x.ModName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (modNames.Count < 2) continue;
                var fType = kv.Value[0].Type;

                if (lower.EndsWith(".dll")) {
                    report.Findings.Add(new HealthFinding {
                        Severity = HealthSeverity.Critical,
                        Code = "DLL_COLLISION",
                        Title = $"Competing native DLL: {Path.GetFileName(rel)}",
                        Detail = $"Both {string.Join(" and ", modNames)} ship '{rel}'. Only one DLL can load unless chained via modengine.ini.",
                        OverrideKey = ManualOverrideSet.MakeFileKey(rel),
                        InvolvedMods = modNames
                    });
                    report.WholeFileCollisions[rel] = modNames;
                } else if (lower.EndsWith(".hks")) {
                    string diffSummary = SummarizeHksDiff(kv.Value[0].PhysicalPath, kv.Value[1].PhysicalPath);
                    report.Findings.Add(new HealthFinding {
                        Severity = HealthSeverity.Warning,
                        Code = "HKS_COLLISION",
                        Title = $"Behavior script collision: {Path.GetFileName(rel)}",
                        Detail = $"Edited by {string.Join(", ", modNames)}. {diffSummary} Choose your preferred base in Conflict Studio.",
                        OverrideKey = ManualOverrideSet.MakeFileKey(rel),
                        InvolvedMods = modNames
                    });
                    report.WholeFileCollisions[rel] = modNames;
                } else if (fType == ModFileType.Animation) {
                    report.Findings.Add(new HealthFinding {
                        Severity = HealthSeverity.Good,
                        Code = "ANIBND_MERGE",
                        Title = $"Smart 3-Way ANIBND/TAE Merge ready: {Path.GetFileName(rel)}",
                        Detail = $"Shared by {string.Join(", ", modNames)}. Independent .hkx clips & TAE animations will merge automatically!",
                        InvolvedMods = modNames
                    });
                } else if (fType == ModFileType.LooseAsset || fType == ModFileType.CharacterModel || fType == ModFileType.SoundAudio) {
                    report.WholeFileCollisions[rel] = modNames;
                    report.Findings.Add(new HealthFinding {
                        Severity = HealthSeverity.Warning,
                        Code = "FILE_COLLISION",
                        Title = $"Non-param file collision: {rel}",
                        Detail = $"Present in {string.Join(", ", modNames)}. Load order decides unless you pick a winner in Conflict Studio.",
                        OverrideKey = ManualOverrideSet.MakeFileKey(rel),
                        InvolvedMods = modNames
                    });
                }
            }
        } finally {
            ArchiveStager.CleanStaging();
        }

        return report;
    }

    private static byte[]? LoadVanillaGameParam(string? sekiroDir, string? fallbackVanillaDir = null) {
        if (!string.IsNullOrWhiteSpace(sekiroDir)) {
            string unpacked = Path.Combine(sekiroDir, @"param\gameparam\gameparam.parambnd.dcx");
            if (File.Exists(unpacked)) return File.ReadAllBytes(unpacked);
            var fromBdt = BdtVanillaProvider.TryReadVanillaFile(sekiroDir, "param/gameparam/gameparam.parambnd.dcx");
            if (fromBdt != null) return fromBdt;
        }
        if (!string.IsNullOrWhiteSpace(fallbackVanillaDir)) {
            string fb = Path.Combine(fallbackVanillaDir, @"param\gameparam\gameparam.parambnd.dcx");
            if (File.Exists(fb)) return File.ReadAllBytes(fb);
        }
        string bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"vanilla\param\gameparam\gameparam.parambnd.dcx");
        if (File.Exists(bundled)) return File.ReadAllBytes(bundled);
        return null;
    }

    private static string SummarizeHksDiff(string pathA, string pathB) {
        try {
            var funcsA = ExtractLuaFunctions(File.ReadAllText(pathA));
            var funcsB = ExtractLuaFunctions(File.ReadAllText(pathB));
            var differing = new List<string>();
            foreach (var name in funcsA.Keys.Union(funcsB.Keys)) {
                funcsA.TryGetValue(name, out var bodyA);
                funcsB.TryGetValue(name, out var bodyB);
                if (!string.Equals(bodyA, bodyB, StringComparison.Ordinal)) {
                    differing.Add(name);
                }
            }
            if (differing.Count == 0) return "Files have identical Lua functions.";
            string preview = string.Join(", ", differing.Take(5));
            return differing.Count > 5
                ? $"{differing.Count} Lua functions differ (e.g. {preview}…)."
                : $"Differing Lua functions: {preview}.";
        } catch {
            return "Both mods replace this Havok Lua behavior script.";
        }
    }

    private static Dictionary<string, string> ExtractLuaFunctions(string content) {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var matches = LuaFunctionRegex.Matches(content);
        for (int i = 0; i < matches.Count; i++) {
            string name = matches[i].Groups[1].Value;
            int start = matches[i].Index;
            int end = (i + 1 < matches.Count) ? matches[i + 1].Index : content.Length;
            result[name] = content[start..end].Trim();
        }
        return result;
    }
}
