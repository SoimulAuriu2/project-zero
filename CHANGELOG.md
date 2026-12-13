# Changelog

## [0.3.0] - 2026-12-13 (Milestone 3 — Zero-ADK Bootable ISO, Fast Light Mode & Fluid Blue System Icons)

### Added
- **Zero-ADK Bootable UEFI ISO Creation (`IsoGeneratorService`):**
  - Automatically falls back to built-in Windows `IMAPI2` COM API (`IMAPI2FS.MsftFileSystemImage` with UDF `0x102` and UEFI El Torito `PlatformId = 0xEF`) when Windows ADK `oscdimg.exe` is not installed.
  - Supports zero-copy recursive `$OEM$` + `autounattend.xml` overlay merging directly from a mounted read-only ISO drive via `IStream`.
- **Fast Light ISO Mode (`OfflineOptimizationEngine`, `SetupScriptGenerator`, `UnattendGenerator`):**
  - Builds a bootable customized Windows 11 ISO without unpacking a 25 GB `install.wim` mount (~15 MB overlay staging + output ISO), applying approved AppX removals, Capability/Feature changes, Privacy/Gaming policies, dark/light style, Taskbar/Explorer tweaks, 4K wallpaper, and custom system icons cleanly during Windows Setup's `specialize` pass while preserving Microsoft Store, Defender, and Windows Update.
  - Keeps Full Offline DISM WIM servicing available as a selectable build mode.
- **Upgraded & Expanded Fluid Luminous Blue Icon Pack (`CustomIcons\pack\`):**
  - 13 cohesive transparent multi-resolution (`16, 32, 48, 64, 256`) `.ico` icons styled after `CustomIcons\1.jpeg` (`network`, `this-pc`, `folder`, `folder-open`, `user-folder`, `drive-os`, `drive-fixed`, `drive-usb`, `drive-optical`, `recycle-empty`, `recycle-full`, `control-panel`, `file-generic`).
  - Applied cleanly via verified `HKLM\...\Explorer\Shell Icons` (`0,3,4,7,8,9,11,15,17,18,31,32,107`) and Default User `CLSID\DefaultIcon` keys with zero system DLL patching, plus live icon strip preview in **Style & account**.
- **Additional Safe Category B Options & Style Tweaks:**
  - Added `cat-b-gaming-disable-gamedvr`, `cat-b-privacy-start-websearch`, `cat-b-privacy-lockscreen-tips`, `cat-b-privacy-delivery-opt`, `cat-b-privacy-remote-assist`, `cat-b-feat-xps`, `cat-b-feat-workfolders`, plus `ShowHiddenFiles` and `EnableTaskbarEndTask` Explorer/Taskbar settings.

## [0.2.0] - 2026-12-12 (Milestone 2 — Optimization Engine & UI/UX Polish)

### Added
- **Milestone 2 Offline Optimization Engine (`OfflineOptimizationEngine`, `OfflineRegistryServicer`, `DependencyChecker`, `ProfilePresetService`):**
  - Profile presets (`Minimal safe`, `Balanced privacy`, `Gaming clean`) with Category C protection locked.
  - Dependency validation before servicing (warns on legacy WMP removal or low-res placeholder wallpapers; hard-blocks any protected Category C tamper).
  - Safe Dry-Run simulation exporting Markdown + JSON servicing plans without requiring elevation or modifying files.
  - Live elevated offline servicing into an isolated working `install.wim` (AppX removal, optional capability removal, allowlisted `reg.exe` offline hive policies with verification + guaranteed `reg unload`, optional dark theme & wallpaper staging, post-servicing Store/Defender integrity check before `/Commit`).
- **UI/UX, Brand Icon & Performance Optimization:**
  - Custom multi-resolution Zero Builder icon (`Assets\zero-builder.ico` 16–256px) and matching geometric `Ø` brand mark.
  - Frozen brushes (`po:Freeze="True"`), virtualized recycling lists/grids, and GPU-composited `Opacity` + `TranslateTransform` view transitions gated by `SystemParameters.ClientAreaAnimation`.

## [0.1.0] - 2026-12-12 (Milestone 1 — Zero Builder v0.1)

### Added
- Solution structure (`ZeroBuilder.Core`, `ZeroBuilder.Infrastructure`, `ZeroBuilder.Application`, `ZeroBuilder.UI`, `ZeroBuilder.Tests`) targeting `.NET 10`.
- Portable path resolution (`PortablePathResolver`) supporting relative `catalog\`, `work\`, `logs\`, and `output\` directories plus same-directory export next to the source ISO with strict non-overwrite guards.
- Declarative catalogs under `catalog\releases\` and `catalog\modifications\` (Categories A, B, and C).
- `ProtectedComponentGuard` enforcing non-negotiable protection for Microsoft Defender, Windows Update, Microsoft Store, Recovery, Networking, Gaming Services, and core app frameworks.
- Read-only ISO mounting (`IsoMounter`), streaming SHA-256 verification, `/English` DISM output parsers, ESD-to-WIM caching, and `/Mount-Image /ReadOnly` + `/Unmount-Image /Discard` cleanup.
- Native WPF dark-neutral desktop UI with ISO & Preflight, Inventory Explorer, Modification Review & Approvals, Export & Build Preview, and Logs & Diagnostics views.
- Structured `.log` and `.jsonl` session logging.
- xUnit unit test suite covering DISM parsers, Category C guards, modification matching, release evaluation, catalog validation, and config export round-trips.

### Scope Boundaries
- Read-only analysis and approval configuration only; offline servicing (Milestone 2), ISO generation (Milestone 3), and VM validation (Milestone 4) are not yet executed.
