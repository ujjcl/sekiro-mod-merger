# Sekiro Mod Merger (v2.0)

A Windows desktop tool (.NET 8 / WPF) for 3-way merging of *Sekiro: Shadows Die Twice* (v1.06 GOTY) mods, covering Params, Graphics Config, Events (`EMEVD`), Animations (`ANIBND/TAE`), Text (`MSGBND`), Maps (`MSB`), Dialogue (`TalkESD`), and Textures (`TPF`).

- **Pre-built Download:** [Nexus Mods](https://www.nexusmods.com/sekiro/mods/2975)

![Main Window](docs/screenshots/01_Main_Window_v2_Studio.png)

## Features

- **Direct Vanilla Archive Reading (`BdtVanillaProvider`):** Reads baseline files on demand from Sekiro's installed `Data1..Data5.bhd/bdt` archives without unpacking the game with UXM.
- **3-Way Param & Legacy 1.06 Migration (`ParamMerger`):** Compares modded params against the Sekiro 1.06 baseline (138 tables) and maps edits from older pre-1.06 mods onto 1.06 structures.
- **3-Way `ANIBND / TAE` Merging (`AnibndTaeMerger`):** Merges individual `.hkx` clips and `TAE.Animation` entries inside `*.anibnd.dcx` binders with per-animation conflict selection.
- **3-Way `EMEVD` Event Merging (`EmevdMerger`):** Diffs events against vanilla `EMEVD` files and updates `Event 0` / `Event 50` initialization calls.
- **Layered Conflict Resolution:** Supports manual per-entry overrides (Conflict Window), gameplay category rules (`12` categories), and load-order priority (`Bottom wins` / `Top wins`).
- **Pre-Flight Check & Single-Mod Inspector:** Compares a single mod against vanilla 1.06, detects competing DLLs, lists differing Lua functions in `c0000.hks`, and reads custom override targets from `modengine.ini`.
- **Direct Archive & Folder Input (`ArchiveStager`):** Accepts mod folders as well as `.zip`, `.7z`, and `.rar` archives directly without manual extraction.
- **Profiles, Backups & `me3` Export:** Saves profiles under `%LocalAppData%\SekiroParamMerger\profiles` (or locally when `portable.flag` is present), creates `smm_backups` before in-place merges, and exports Mod Engine 3 (`me3`) packages (`sekiro_merged.me3`).

## Screenshots

| Conflict Resolution | Pre-Flight Check |
| :---: | :---: |
| ![Conflict Studio](docs/screenshots/02_Interactive_Conflict_Studio.png) | ![Health Check](docs/screenshots/04_PreFlight_Health_Check.png) |

## Repository Structure

```text
sekiro-mod-merger/
├── SekiroModMerger.sln
├── SekiroModMerger.Core/       # BDT reader, 3-way mergers, health scanner, profiles
├── SekiroModMerger.Gui/        # WPF (.NET 8) desktop interface
├── libs/                       # SoulsFormats, ZstdNet, DrSwizzler
├── Defs/                       # Sekiro 1.06 ParamDef XML definitions
└── docs/                       # User Guide (PDF), Nexus BBCode, screenshots
```

## Requirements & Building from Source

### Prerequisites
- Windows 10 / 11 (x64)
- [.NET 8.0 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)
- A local PC installation of *Sekiro: Shadows Die Twice* (v1.06)

> **Note on game assets & Oodle:** This repository does not redistribute copyrighted Sekiro game files (`vanilla/`) or RAD Game Tools' `oo2core_6_win64.dll`. At runtime, the tool automatically loads `oo2core_6_win64.dll` and baseline vanilla files directly from your installed Sekiro directory.

### Build

```powershell
dotnet build SekiroModMerger.sln -c Release
```

The build output is placed in `SekiroModMerger.Gui\bin\Release\net8.0-windows\` with the required DLLs and `Defs` copied automatically.

## Documentation

- User Guide (PDF): [docs/Sekiro_Mod_Merger_v2.0_User_Guide.pdf](docs/Sekiro_Mod_Merger_v2.0_User_Guide.pdf)

## Credits & Third-Party Libraries

- [SoulsFormats](https://github.com/JKAnderson/SoulsFormats) - FromSoftware file format parsing and serialization
- [DSMapStudio / Paramdex](https://github.com/soulsmods/DSMapStudio) - Sekiro 1.06 ParamDef XML schemas (`Defs/`)
- [ZstdNet](https://github.com/skbkontur/ZstdNet) & DrSwizzler - Compression and texture swizzling support

## License

Code in this repository is licensed under the [MIT License](LICENSE). Third-party libraries and ParamDef schemas remain under their respective licenses.
