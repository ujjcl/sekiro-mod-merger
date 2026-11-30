using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;

namespace SekiroModMerger.Core.Vfs;

public static class ArchiveStager {
    private static readonly string StagingBaseDir = Path.Combine(Path.GetTempPath(), "SekiroModMerger_Staging");

    public static string PrepareModDirectory(string inputPath) {
        if (Directory.Exists(inputPath)) {
            return inputPath;
        }

        if (!File.Exists(inputPath)) {
            throw new FileNotFoundException($"Mod source not found: {inputPath}");
        }

        string ext = Path.GetExtension(inputPath).ToLowerInvariant();
        string modName = Path.GetFileNameWithoutExtension(inputPath);
        string uniqueTarget = Path.Combine(StagingBaseDir, $"{modName}_{Guid.NewGuid().ToString()[..8]}");
        Directory.CreateDirectory(uniqueTarget);

        if (ext == ".zip") {
            try {
                ZipFile.ExtractToDirectory(inputPath, uniqueTarget, true);
                if (Directory.GetFileSystemEntries(uniqueTarget).Length > 0) {
                    return uniqueTarget;
                }
            } catch {
                // Fallback to external tool
            }
        }

        ExtractArchive(inputPath, uniqueTarget, ext);
        return uniqueTarget;
    }

    private static void ExtractArchive(string archivePath, string destinationDir, string ext) {
        // Priority for .7z and .tar: Windows native tar.exe first!
        if (ext == ".7z" || ext == ".tar" || ext == ".gz") {
            if (TryExtractWithTar(archivePath, destinationDir)) return;
        }

        // Potential 7-Zip or WinRAR extractors
        string[] potentialExtractors = new[] {
            @"C:\Program Files\7-Zip\7z.exe",
            @"C:\Program Files (x86)\7-Zip\7z.exe",
            @"C:\Program Files\WinRAR\WinRAR.exe",
            @"C:\Program Files\WinRAR\UnRAR.exe"
        };

        foreach (var exe in potentialExtractors) {
            if (File.Exists(exe)) {
                // If it's UnRAR.exe and the file is .7z, skip since UnRAR only supports RAR
                if (exe.EndsWith("UnRAR.exe", StringComparison.OrdinalIgnoreCase) && ext == ".7z") {
                    continue;
                }

                bool is7z = Path.GetFileName(exe).Equals("7z.exe", StringComparison.OrdinalIgnoreCase);
                string args = is7z
                    ? $"x -y \"{archivePath}\" -o\"{destinationDir}\""
                    : $"x -y \"{archivePath}\" \"{destinationDir}\\\"";

                var psi = new ProcessStartInfo {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi);
                proc?.WaitForExit(60000);
                if (Directory.GetFileSystemEntries(destinationDir).Length > 0) {
                    return;
                }
            }
        }

        // Final fallback: try tar.exe for any format
        if (TryExtractWithTar(archivePath, destinationDir)) {
            return;
        }

        throw new InvalidOperationException($"Could not extract {Path.GetFileName(archivePath)}. Please install 7-Zip or WinRAR.");
    }

    private static bool TryExtractWithTar(string archivePath, string destinationDir) {
        try {
            string tarPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            if (!File.Exists(tarPath)) {
                tarPath = "tar.exe";
            }

            var psi = new ProcessStartInfo {
                FileName = tarPath,
                Arguments = $"-xf \"{archivePath}\" -C \"{destinationDir}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(60000);
            return Directory.GetFileSystemEntries(destinationDir).Length > 0;
        } catch {
            return false;
        }
    }

    public static string StageDirectorySnapshot(string sourceDir) {
        string dirName = Path.GetFileName(sourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(dirName)) dirName = "ModDir";
        string uniqueTarget = Path.Combine(StagingBaseDir, $"{dirName}_snap_{Guid.NewGuid().ToString()[..8]}");
        CopyDirectoryRecursive(sourceDir, uniqueTarget);
        return uniqueTarget;
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir) {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.GetFiles(sourceDir)) {
            string destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, destFile, true);
        }
        foreach (var subDir in Directory.GetDirectories(sourceDir)) {
            string destSub = Path.Combine(destinationDir, Path.GetFileName(subDir));
            CopyDirectoryRecursive(subDir, destSub);
        }
    }

    public static void CleanStaging() {
        try {
            if (Directory.Exists(StagingBaseDir)) {
                Directory.Delete(StagingBaseDir, true);
            }
        } catch {
            // Best effort cleanup
        }
    }
}
