using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace SekiroModMerger.Core.Integrity;

public class BackupEntry {
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public long SizeBytes { get; set; }
    public int FileCount { get; set; }
    public string DateFormatted => CreatedAt.ToString("yyyy-MM-dd  HH:mm:ss");
    public string SizeFormatted => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / (1024.0 * 1024.0):F2} MB"
        : $"{Math.Max(1, SizeBytes / 1024.0):F0} KB";
}

public static class BackupManager {
    public static string ResolveTargetModsDir(string sekiroGamePath, string? explicitTargetDir = null) {
        if (!string.IsNullOrWhiteSpace(explicitTargetDir)) return explicitTargetDir;
        var me = ModEngineInspector.Inspect(sekiroGamePath);
        if (!string.IsNullOrWhiteSpace(me.ResolvedModsFolder)) return me.ResolvedModsFolder;
        return Path.Combine(sekiroGamePath, "mods");
    }

    public static string CreateBackup(string sekiroGamePath, string? explicitTargetDir = null) {
        string modsDir = ResolveTargetModsDir(sekiroGamePath, explicitTargetDir);
        string backupDir = Path.Combine(sekiroGamePath, "smm_backups");
        Directory.CreateDirectory(backupDir);

        if (!Directory.Exists(modsDir) || Directory.GetFileSystemEntries(modsDir).Length == 0) {
            return "No existing mods directory to backup.";
        }

        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string zipPath = Path.Combine(backupDir, $"backup_{timestamp}.zip");
        int suffix = 1;
        while (File.Exists(zipPath)) {
            zipPath = Path.Combine(backupDir, $"backup_{timestamp}_{suffix++}.zip");
        }

        ZipFile.CreateFromDirectory(modsDir, zipPath, CompressionLevel.Fastest, false);
        return zipPath;
    }

    public static List<BackupEntry> ListBackups(string sekiroGamePath) {
        var list = new List<BackupEntry>();
        if (string.IsNullOrWhiteSpace(sekiroGamePath)) return list;

        string backupDir = Path.Combine(sekiroGamePath, "smm_backups");
        if (!Directory.Exists(backupDir)) return list;

        foreach (var file in Directory.GetFiles(backupDir, "backup_*.zip")) {
            try {
                var fi = new FileInfo(file);
                int count = 0;
                try {
                    using var za = ZipFile.OpenRead(file);
                    count = za.Entries.Count;
                } catch { }

                list.Add(new BackupEntry {
                    FilePath = file,
                    FileName = fi.Name,
                    CreatedAt = fi.LastWriteTime,
                    SizeBytes = fi.Length,
                    FileCount = count
                });
            } catch { }
        }

        return list.OrderByDescending(b => b.CreatedAt).ToList();
    }

    public static bool RestoreBackup(string zipPath, string sekiroGamePath, string? explicitTargetDir = null) {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath)) return false;
        if (string.IsNullOrWhiteSpace(sekiroGamePath) || !Directory.Exists(sekiroGamePath)) return false;

        string modsDir = ResolveTargetModsDir(sekiroGamePath, explicitTargetDir);
        if (Directory.Exists(modsDir)) {
            Directory.Delete(modsDir, true);
        }
        Directory.CreateDirectory(modsDir);

        ZipFile.ExtractToDirectory(zipPath, modsDir, true);
        return true;
    }

    public static bool DeleteBackup(string zipPath) {
        try {
            if (!string.IsNullOrWhiteSpace(zipPath) && File.Exists(zipPath)) {
                File.Delete(zipPath);
                return true;
            }
        } catch { }
        return false;
    }

    public static bool RestoreLatestBackup(string sekiroGamePath, out string restoredFile) {
        restoredFile = "";
        var latest = ListBackups(sekiroGamePath).FirstOrDefault();
        if (latest == null) return false;

        if (RestoreBackup(latest.FilePath, sekiroGamePath)) {
            restoredFile = latest.FilePath;
            return true;
        }
        return false;
    }
}
