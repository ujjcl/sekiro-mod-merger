namespace SekiroModMerger.Core.Vfs;

public enum ModFileType {
    GameParam,       // gameparam.parambnd.dcx
    MsgText,         // *.msgbnd.dcx (FMG containers)
    TextureTpf,      // *.tpf.dcx (UI, icons, materials)
    TextureBinder,   // *.texbnd.dcx / *.partsbnd.dcx (Character & Weapon texture binders)
    TalkEsd,         // *.talkesdbnd.dcx (NPC dialogues, shops, idol menus)
    EventScript,     // *.emevd.dcx (Level events, triggers)
    MapData,         // *.msb.dcx (Enemy placements, objects)
    CharacterModel,  // chr/*.chrbnd.dcx
    Animation,       // chr/*.anibnd.dcx
    ActionIdTable,
    SoundAudio,      // sound/*.fev, *.fsb
    LooseAsset,      // other files (.dds, .png, etc.)
    Unknown
}

public class ModFileEntry {
    public string PhysicalFullPath { get; set; } = "";
    public string RelativeNormalizedPath { get; set; } = "";
    public ModFileType Type { get; set; } = ModFileType.Unknown;
    public long FileSizeBytes { get; set; }
}
