using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SekiroModMerger.Core.Integrity;

public class ModEngineStatus {
    public bool HasDinput8Dll { get; set; }
    public bool HasModEngineIni { get; set; }
    public bool UseModOverrideDirectory { get; set; }
    public string RawOverrideDirectory { get; set; } = @"\mods";
    public string ResolvedModsFolder { get; set; } = "";
    public string ActiveOverhaulLabel { get; set; } = "";
    public bool IsCustomOverrideFolder => !string.Equals(
        RawOverrideDirectory.Trim().Trim('\\', '/'),
        "mods",
        StringComparison.OrdinalIgnoreCase);
}

public class OverhaulDetectionInfo {
    public bool IsOverhaul { get; set; }
    public string OverhaulName { get; set; } = "";
    public string BadgeText { get; set; } = "OVERHAUL";
    public string Note { get; set; } = "";
}

/// <summary>
/// Strictly read-only inspector for Sekiro Mod Engine 1 (modengine.ini / dinput8.dll)
/// and major community overhauls (Malevolence, Resurrection, LMTSR, For The Sake of Ashina, Elden Arts, etc.).
/// Never modifies external game INI files or registry keys (keeps VirusTotal/SmartScreen spotless).
/// </summary>
public static class ModEngineInspector {
    public static ModEngineStatus Inspect(string? sekiroDir) {
        var status = new ModEngineStatus();
        if (string.IsNullOrWhiteSpace(sekiroDir) || !Directory.Exists(sekiroDir)) {
            return status;
        }

        status.HasDinput8Dll = File.Exists(Path.Combine(sekiroDir, "dinput8.dll"));
        string iniPath = Path.Combine(sekiroDir, "modengine.ini");
        status.HasModEngineIni = File.Exists(iniPath);
        status.ResolvedModsFolder = Path.Combine(sekiroDir, "mods");

        if (!status.HasModEngineIni) {
            return status;
        }

        try {
            string[] lines = File.ReadAllLines(iniPath);
            bool inFilesSection = false;
            bool sawFilesSection = false;

            foreach (var rawLine in lines) {
                string line = StripIniComment(rawLine).Trim();
                if (string.IsNullOrWhiteSpace(line)) continue;

                if (line.StartsWith('[') && line.EndsWith(']')) {
                    string section = line[1..^1].Trim();
                    inFilesSection = section.Equals("files", StringComparison.OrdinalIgnoreCase);
                    if (inFilesSection) sawFilesSection = true;
                    continue;
                }

                // Parse both [files] section or global keys if no [files] header was seen yet
                if (!inFilesSection && sawFilesSection) continue;

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;

                string key = line[..eq].Trim();
                string val = line[(eq + 1)..].Trim().Trim('"', '\'');

                if (key.Equals("useModOverrideDirectory", StringComparison.OrdinalIgnoreCase)) {
                    status.UseModOverrideDirectory = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                } else if (key.Equals("modOverrideDirectory", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(val)) {
                    status.RawOverrideDirectory = val;
                    string cleaned = val.Trim().TrimStart('\\', '/');
                    if (Path.IsPathRooted(val) && !val.StartsWith('\\') && !val.StartsWith('/')) {
                        status.ResolvedModsFolder = val;
                    } else if (!string.IsNullOrWhiteSpace(cleaned)) {
                        status.ResolvedModsFolder = Path.Combine(sekiroDir, cleaned.Replace('/', '\\'));
                    }
                }
            }

            string folderName = Path.GetFileName(status.ResolvedModsFolder.TrimEnd('\\', '/'));
            var detected = DetectOverhaulByName(folderName);
            if (detected.IsOverhaul) {
                status.ActiveOverhaulLabel = detected.OverhaulName;
            }
        } catch {
            // Fall back safely to Sekiro\mods
        }

        return status;
    }

    public static OverhaulDetectionInfo DetectOverhaulByName(string? nameOrPath) {
        var info = new OverhaulDetectionInfo();
        if (string.IsNullOrWhiteSpace(nameOrPath)) return info;

        string lower = Path.GetFileName(nameOrPath.TrimEnd('\\', '/')).ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(lower)) lower = nameOrPath.ToLowerInvariant();

        if (lower.Contains("malevolence")) {
            info.IsOverhaul = true;
            info.OverhaulName = "Sekiro Malevolence";
            info.Note = "Major combat & progression overhaul. Recommended as your base layer (top of load order).";
        } else if (lower.Contains("resurrection")) {
            info.IsOverhaul = true;
            info.OverhaulName = "Sekiro Resurrection";
            info.Note = "Major overhaul. Recommended as your base layer (top of load order).";
        } else if (lower.Contains("lmtsr") || lower.Contains("long may the shadows reflect")) {
            info.IsOverhaul = true;
            info.OverhaulName = "Long May The Shadows Reflect";
            info.Note = "Major overhaul. Recommended as your base layer (top of load order).";
        } else if (lower.Contains("ftsoa") || lower.Contains("for the sake of ashina")) {
            info.IsOverhaul = true;
            info.OverhaulName = "For The Sake of Ashina";
            info.Note = "Major combat overhaul. Recommended as your base layer (top of load order).";
        } else if (lower.Contains("jiubei") || lower.Contains("elden arts") || lower.Contains("eldenarts")) {
            info.IsOverhaul = true;
            info.OverhaulName = lower.Contains("elden") ? "Elden Arts" : "Major Combat Overhaul";
            info.Note = "Major combat & moveset mod (modifies c0000.anibnd / params).";
        } else if (lower.Contains("weapon wheel") || lower.Contains("weaponwheel")) {
            info.IsOverhaul = false;
            info.OverhaulName = "Sekiro Weapon Wheel";
            info.BadgeText = "DLL MOD";
            info.Note = "Includes native DLL plugin; check Pre-Flight Health if combining with other DLL loaders.";
        } else if (lower.Contains("randomizer")) {
            info.IsOverhaul = true;
            info.OverhaulName = "Sekiro Randomizer";
            info.Note = "Randomizes items/enemies across params & maps.";
        }

        return info;
    }

    private static string StripIniComment(string line) {
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++) {
            char c = line[i];
            if (c == '"') inQuotes = !inQuotes;
            else if (!inQuotes && (c == ';' || c == '#')) {
                return line[..i];
            }
        }
        return line;
    }
}
