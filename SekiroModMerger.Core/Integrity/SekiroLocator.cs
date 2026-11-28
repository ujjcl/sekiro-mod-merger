using System;
using System.IO;
using Microsoft.Win32;

namespace SekiroModMerger.Core.Integrity;

public static class SekiroLocator {
    public static string? DetectSekiroPath() {
        // 1. Check Steam Registry for Sekiro AppID 814380
        if (OperatingSystem.IsWindows()) {
            try {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 814380");
                if (key != null) {
                    var installLoc = key.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrEmpty(installLoc) && Directory.Exists(installLoc) && File.Exists(Path.Combine(installLoc, "sekiro.exe"))) {
                        return installLoc;
                    }
                }
            } catch { }
        }

        // 2. Common Steam Default Library Paths
        string[] candidates = new[] {
            @"C:\Program Files (x86)\Steam\steamapps\common\Sekiro",
            @"C:\SteamLibrary\steamapps\common\Sekiro",
            @"D:\Steam\steamapps\common\Sekiro",
            @"D:\SteamLibrary\steamapps\common\Sekiro",
            @"E:\Steam\steamapps\common\Sekiro",
            @"E:\SteamLibrary\steamapps\common\Sekiro",
            @"F:\SteamLibrary\steamapps\common\Sekiro"
        };

        foreach (var p in candidates) {
            if (Directory.Exists(p) && (File.Exists(Path.Combine(p, "sekiro.exe")) || File.Exists(Path.Combine(p, @"param\gameparam\gameparam.parambnd.dcx")))) {
                return p;
            }
        }

        return null;
    }

    public static string? DetectParamDefsPath() {
        string[] candidates = new[] {
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"Defs"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"Paramdex\SDT\Defs")
        };

        foreach (var p in candidates) {
            if (Directory.Exists(p) && Directory.GetFiles(p, "*.xml").Length > 0) {
                return p;
            }
        }

        return null;
    }
}
