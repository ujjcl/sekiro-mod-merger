using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SekiroModMerger.Core.Diff;

namespace SekiroModMerger.Core.Integrity;

public class SavedModEntry {
    public string Path { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
}

public class MergerProfile {
    public string Name { get; set; } = "Default";
    public string GamePath { get; set; } = "";
    public string Policy { get; set; } = "Lower";
    public bool IncludeNonParam { get; set; } = true;
    public List<SavedModEntry> Mods { get; set; } = new();
    public Dictionary<string, string> CategoryRules { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public ManualOverrideSet ManualOverrides { get; set; } = new();
    public DateTime LastModifiedUtc { get; set; } = DateTime.UtcNow;

    public MergerProfile CloneAs(string newName) {
        return new MergerProfile {
            Name = newName,
            GamePath = GamePath,
            Policy = Policy,
            IncludeNonParam = IncludeNonParam,
            Mods = Mods.Select(m => new SavedModEntry { Path = m.Path, IsEnabled = m.IsEnabled }).ToList(),
            CategoryRules = new Dictionary<string, string>(CategoryRules, StringComparer.OrdinalIgnoreCase),
            ManualOverrides = ManualOverrides?.Clone() ?? new ManualOverrideSet(),
            LastModifiedUtc = DateTime.UtcNow
        };
    }
}

public class ProfileIndexFile {
    public string ActiveProfileName { get; set; } = "Default";
    public List<string> ProfileOrder { get; set; } = new();
}

/// <summary>
/// Manages persistent named mod profiles (Load Order + Category Rules + Surgical Manual Overrides).
/// Stored in %LocalAppData%\SekiroParamMerger\profiles so future tool updates never wipe user setups,
/// with automatic seamless migration from v1.3.0 session.json and optional portable.flag mode.
/// </summary>
public static class ProfileManager {
    private static readonly JsonSerializerOptions JsonOpts = new() {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string ProfilesRootDir {
        get {
            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            if (File.Exists(Path.Combine(appDir, "portable.flag"))) {
                return Path.Combine(appDir, "profiles");
            }
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localApp)) {
                return Path.Combine(localApp, "SekiroParamMerger", "profiles");
            }
            return Path.Combine(appDir, "profiles");
        }
    }

    private static string IndexFilePath => Path.Combine(ProfilesRootDir, "_index.json");

    private static string GetProfileFilePath(string name) {
        string trimmed = (name ?? "Profile").Trim();
        var invalid = Path.GetInvalidFileNameChars();
        string safe = new string(trimmed.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        if (string.IsNullOrWhiteSpace(safe)) safe = "Profile";
        if (!safe.Equals(trimmed, StringComparison.Ordinal)) {
            uint h = 2166136261u;
            unchecked {
                foreach (char c in trimmed.ToLowerInvariant()) h = (h ^ c) * 16777619u;
            }
            safe = $"{safe}_{h & 0xFFFF:x4}";
        }
        return Path.Combine(ProfilesRootDir, safe + ".profile.json");
    }

    public static (List<MergerProfile> Profiles, string ActiveName) LoadAll(string? legacySessionJsonPath = null) {
        try {
            Directory.CreateDirectory(ProfilesRootDir);
        } catch {
            return (new List<MergerProfile> { new MergerProfile { Name = "Default" } }, "Default");
        }

        var profiles = new List<MergerProfile>();
        ProfileIndexFile? index = null;

        try {
            if (File.Exists(IndexFilePath)) {
                index = JsonSerializer.Deserialize<ProfileIndexFile>(File.ReadAllText(IndexFilePath), JsonOpts);
            }
        } catch { }

        foreach (var file in Directory.GetFiles(ProfilesRootDir, "*.profile.json")) {
            try {
                var p = JsonSerializer.Deserialize<MergerProfile>(File.ReadAllText(file), JsonOpts);
                if (p != null && !string.IsNullOrWhiteSpace(p.Name)) {
                    p.Mods ??= new List<SavedModEntry>();
                    p.CategoryRules ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    p.ManualOverrides ??= new ManualOverrideSet();
                    profiles.Add(p);
                }
            } catch { }
        }

        // First-time seamless migration from v1.3.0 session.json!
        if (profiles.Count == 0 && !string.IsNullOrWhiteSpace(legacySessionJsonPath) && File.Exists(legacySessionJsonPath)) {
            try {
                var migrated = JsonSerializer.Deserialize<MergerProfile>(File.ReadAllText(legacySessionJsonPath), JsonOpts);
                if (migrated != null) {
                    migrated.Name = "Default";
                    migrated.Mods ??= new List<SavedModEntry>();
                    migrated.CategoryRules ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    migrated.ManualOverrides ??= new ManualOverrideSet();
                    profiles.Add(migrated);
                    SaveProfile(migrated);
                }
            } catch { }
        }

        if (profiles.Count == 0) {
            var def = new MergerProfile { Name = "Default" };
            profiles.Add(def);
            SaveProfile(def);
        }

        // Order consistently
        if (index?.ProfileOrder != null && index.ProfileOrder.Count > 0) {
            var orderMap = index.ProfileOrder
                .Select((n, idx) => (n, idx))
                .GroupBy(x => x.n, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().idx, StringComparer.OrdinalIgnoreCase);
            profiles = profiles
                .OrderBy(p => orderMap.TryGetValue(p.Name, out int idx) ? idx : int.MaxValue)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        } else {
            profiles = profiles
                .OrderBy(p => p.Name.Equals("Default", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        string activeName = index?.ActiveProfileName ?? "Default";
        if (!profiles.Any(p => p.Name.Equals(activeName, StringComparison.OrdinalIgnoreCase))) {
            activeName = profiles[0].Name;
        }

        return (profiles, activeName);
    }

    public static void SaveProfile(MergerProfile profile) {
        try {
            Directory.CreateDirectory(ProfilesRootDir);
            profile.LastModifiedUtc = DateTime.UtcNow;
            string path = GetProfileFilePath(profile.Name);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(profile, JsonOpts));
            File.Move(tmp, path, overwrite: true);
        } catch {
            // Non-fatal
        }
    }

    public static void SaveIndex(string activeProfileName, IEnumerable<string> profileOrder) {
        try {
            Directory.CreateDirectory(ProfilesRootDir);
            var idx = new ProfileIndexFile {
                ActiveProfileName = activeProfileName,
                ProfileOrder = profileOrder.ToList()
            };
            string tmp = IndexFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(idx, JsonOpts));
            File.Move(tmp, IndexFilePath, overwrite: true);
        } catch { }
    }

    public static void DeleteProfileFile(string profileName) {
        try {
            string path = GetProfileFilePath(profileName);
            if (File.Exists(path)) File.Delete(path);
        } catch { }
    }

    public static string MakeUniqueName(string desired, IEnumerable<string> existingNames) {
        string baseName = string.IsNullOrWhiteSpace(desired) ? "Profile" : desired.Trim();
        var set = new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
        if (!set.Contains(baseName)) return baseName;
        for (int i = 2; i < 1000; i++) {
            string cand = $"{baseName} ({i})";
            if (!set.Contains(cand)) return cand;
        }
        return $"{baseName} {Guid.NewGuid().ToString()[..4]}";
    }
}
