using System;
using System.IO;
using System.Runtime.InteropServices;
using SekiroModMerger.Core.Integrity;

namespace SekiroModMerger.Core.Oodle;

public static class OodleCompressor {
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LoadLibrary(string lpFileName);

    private static bool _loaded = false;
    private static string? _loadedPath = null;

    public static bool EnsureLoaded(string? customSearchDir = null) {
        if (_loaded) return true;

        string? detectedSekiro = SekiroLocator.DetectSekiroPath();
        string[] potentialPaths = new[] {
            // 1. User-selected or passed Sekiro folder
            !string.IsNullOrWhiteSpace(customSearchDir) ? Path.Combine(customSearchDir, "oo2core_6_win64.dll") : "",
            // 2. Auto-detected Steam Sekiro installation
            !string.IsNullOrWhiteSpace(detectedSekiro) ? Path.Combine(detectedSekiro, "oo2core_6_win64.dll") : "",
            // 3. Current App Directory (if user copied it locally)
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "oo2core_6_win64.dll"),
            // 4. Default Steam Sekiro Directory
            @"C:\Program Files (x86)\Steam\steamapps\common\Sekiro\oo2core_6_win64.dll"
        };

        foreach (var p in potentialPaths) {
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) {
                var handle = LoadLibrary(p);
                if (handle != IntPtr.Zero) {
                    _loaded = true;
                    _loadedPath = p;
                    return true;
                }
            }
        }

        return false;
    }

    public static string? LoadedPath => _loadedPath;
}
