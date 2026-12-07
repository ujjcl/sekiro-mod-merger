using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SekiroModMerger.Core.Vfs;

public class FolderCrawler {
    private static readonly string[] RecognizedRoots = new[] {
        "action", "chr", "cutscene", "event", "font", "map", "material", "menu", "msg", "mtd", "obj", "other", "param", "parts", "sfx", "sound", "script"
    };

    private static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase) {
        ".txt", ".md", ".gitattributes", ".gitignore", ".url", ".lnk", ".png", ".jpg", ".jpeg", ".pdf", ".bat", ".cmd", ".zip", ".rar", ".7z"
    };

    private static readonly HashSet<string> OfficialEngineTextFiles = new(StringComparer.OrdinalIgnoreCase) {
        "eventnameid.txt", "statenameid.txt", "variablenameid.txt"
    };

    public static List<ModFileEntry> Crawl(string rootFolder) {
        var results = new List<ModFileEntry>();
        if (!Directory.Exists(rootFolder)) return results;

        var allFiles = Directory.GetFiles(rootFolder, "*.*", SearchOption.AllDirectories);

        foreach (var file in allFiles) {
            string ext = Path.GetExtension(file);
            string fileName = Path.GetFileName(file);

            // Skip non-game documentation, git files, and external metadata
            if (!OfficialEngineTextFiles.Contains(fileName) && (IgnoredExtensions.Contains(ext) || fileName.StartsWith("."))) {
                continue;
            }

            string normalizedRelPath = NormalizeVirtualPath(rootFolder, file);
            var fileType = DetectFileType(normalizedRelPath, file);

            results.Add(new ModFileEntry {
                PhysicalFullPath = Path.GetFullPath(file),
                RelativeNormalizedPath = normalizedRelPath.Replace('\\', '/'),
                Type = fileType,
                FileSizeBytes = new FileInfo(file).Length
            });
        }

        return results;
    }

    public static string NormalizeVirtualPath(string baseFolder, string fullFilePath) {
        string relative = Path.GetRelativePath(baseFolder, fullFilePath);
        var parts = relative.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);

        // Find the first index where a canonical root folder starts (e.g. "param", "msg", "event")
        int rootIndex = -1;
        for (int i = 0; i < parts.Length; i++) {
            if (RecognizedRoots.Any(r => r.Equals(parts[i], StringComparison.OrdinalIgnoreCase))) {
                rootIndex = i;
                break;
            }
        }

        if (rootIndex >= 0) {
            return string.Join('/', parts.Skip(rootIndex));
        }

        // Smart Sekiro Virtual Path Routing:
        // Many mod authors place loose files (e.g. skin partsbnd, sounds, events) directly
        // at the root of archives or inside arbitrary mod-named folders.
        // Route them automatically into Sekiro Mod Engine's canonical directory structure!
        string fileName = Path.GetFileName(fullFilePath);
        string lowerFile = fileName.ToLowerInvariant();

        if (lowerFile.EndsWith(".partsbnd.dcx") || lowerFile.EndsWith(".partsbnd")) {
            return "parts/" + fileName;
        }
        if (lowerFile.EndsWith(".chrbnd.dcx") || lowerFile.EndsWith(".chrbnd") ||
            lowerFile.EndsWith(".anibnd.dcx") || lowerFile.EndsWith(".anibnd")) {
            return "chr/" + fileName;
        }
        if (lowerFile.EndsWith(".objbnd.dcx") || lowerFile.EndsWith(".objbnd")) {
            return "obj/" + fileName;
        }
        if (lowerFile.EndsWith(".emevd.dcx") || lowerFile.EndsWith(".emevd")) {
            return "event/" + fileName;
        }
        if (lowerFile.EndsWith(".talkesdbnd.dcx") || lowerFile.EndsWith(".talkesdbnd")) {
            return "script/talk/" + fileName;
        }
        if (lowerFile.EndsWith(".msb.dcx") || lowerFile.EndsWith(".msb")) {
            return "map/mapstudio/" + fileName;
        }
        if (lowerFile.EndsWith(".msgbnd.dcx") || lowerFile.EndsWith(".msgbnd")) {
            return "msg/engus/" + fileName;
        }
        if (lowerFile.Contains("gameparam.parambnd")) {
            return "param/gameparam/" + fileName;
        }
        if (lowerFile.Contains("graphicsconfig.parambnd")) {
            return "param/graphicsconfig/" + fileName;
        }
        if (lowerFile.EndsWith(".ffxbnd.dcx") || lowerFile.EndsWith(".ffxbnd")) {
            return "sfx/" + fileName;
        }
        if (lowerFile.EndsWith(".fev") || lowerFile.EndsWith(".fsb")) {
            return "sound/" + fileName;
        }
        if (lowerFile.EndsWith(".mtd") || lowerFile.EndsWith(".matbin")) {
            return "material/" + fileName;
        }
        if (lowerFile.EndsWith(".gfx") || lowerFile.EndsWith(".swf")) {
            return "menu/" + fileName;
        }
        if (OfficialEngineTextFiles.Contains(fileName)) {
            return "action/" + fileName;
        }

        // If no recognized root or specific file signature, return relative path
        return relative.Replace('\\', '/');
    }

    public static ModFileType DetectFileType(string normalizedRelPath, string filePath) {
        string lower = normalizedRelPath.ToLowerInvariant();
        string fileName = Path.GetFileName(normalizedRelPath);

        if (OfficialEngineTextFiles.Contains(fileName)) return ModFileType.ActionIdTable;
        if (lower.Contains("gameparam.parambnd") || lower.Contains("graphicsconfig.parambnd")) return ModFileType.GameParam;
        if (lower.EndsWith(".msgbnd.dcx") || lower.EndsWith(".msgbnd")) return ModFileType.MsgText;
        if (lower.EndsWith(".tpf.dcx") || lower.EndsWith(".tpf")) return ModFileType.TextureTpf;
        if (lower.EndsWith(".texbnd.dcx") || lower.EndsWith(".texbnd") || lower.EndsWith(".partsbnd.dcx") || lower.EndsWith(".partsbnd")) return ModFileType.TextureBinder;
        if (lower.EndsWith(".talkesdbnd.dcx") || lower.EndsWith(".talkesdbnd")) return ModFileType.TalkEsd;
        if (lower.EndsWith(".emevd.dcx") || lower.EndsWith(".emevd")) return ModFileType.EventScript;
        if (lower.EndsWith(".msb.dcx") || lower.EndsWith(".msb")) return ModFileType.MapData;
        if (lower.EndsWith(".chrbnd.dcx") || lower.EndsWith(".chrbnd")) return ModFileType.CharacterModel;
        if (lower.EndsWith(".anibnd.dcx") || lower.EndsWith(".anibnd")) return ModFileType.Animation;
        if (lower.EndsWith(".fev") || lower.EndsWith(".fsb")) return ModFileType.SoundAudio;

        return ModFileType.LooseAsset;
    }
}
