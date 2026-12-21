# Changelog

## [1.4.6] - 2026-12-21

### Fixed
- Fixed "Windows 11 default" system icon preview displaying cyan/custom Project Zero icons on PCs where custom icons are already installed. `NativeWindowsIconsHelper` now extracts stock Windows 11 Fluent icons directly from `%SystemRoot%\System32\imageres.dll` via `PrivateExtractIconsW` (64x64), bypassing `HKLM\...\Explorer\Shell Icons` overrides.
- Fixed Deep Component Scan appearing to resume after clicking Cancel. Unsubscribed and silenced DISM progress reporting during `finally` unmount/discard, added entry cancellation checks and a brief `WaitForExit` after process-tree kill in `DismRunner`, deleted partial cached ESD-to-WIM exports on cancel, and added a `_isCanceling` UI guard in `MainViewModel`.
- Fixed Zero Builder overflowing smaller/high-DPI screens (such as 1080p TVs at 150% scaling or 1366x768 laptops) and added an `F11` fullscreen/restore toggle that shrinks and centers the window safely inside `SystemParameters.WorkArea` so titlebar controls remain reachable.
- Fixed missing taskbar/Alt-Tab icons on some Windows setups by rebuilding `zero-builder.ico` with uncompressed 32-bit BGRA BMP DIB frames (`16, 24, 32, 48, 64`) plus `256` PNG and explicitly binding `WM_SETICON` (`ICON_BIG`/`ICON_SMALL`) in `WindowNativeHelper`.
- Upgraded all 46 `CustomIcons/pack/*.ico` mipmaps (`16, 24, 32, 48, 64, 128`) from their untouched `256x256` PNG masters using linear-light premultiplied-alpha Mitchell-Netravali bicubic resampling and Paeth PNG encoding, switched WPF previews to the `128x128` frame with layout rounding, and synced `docs/assets/icons-46-sprite.png` and `icons-46-sprite.js`.
- Suppressed the passive Windows 11 "Get Started" / Welcome Experience shortcut (`MicrosoftWindows.Client.CBS!WebExperienceHost`) in `cat-b-privacy-consumer-features` (Balanced, Gaming, and Maximum Clean) via `SubscribedContent-310093Enabled`, `ScoobeSystemSettingEnabled`, and `Start_IrisRecommendations` without touching the protected CBS shell package, with symmetric rollback in `Restore-Defaults.ps1`.

## [1.4.5] - 2026-12-21

### Fixed
- Fixed Windows Reserved Storage remaining enabled after install when `DisableReservedStorage` was checked. `DISM /Set-ReservedStorageState` only supports online targets (`/Online`), so `WinPEBackend` no longer runs the silent failing offline `/Image:` command. Instead, `ProjectZero-Specialize.ps1` sets `ReserveManager\ShippedWithReserves = 0`, `setup-plan.json` persists `DisableReservedStorage`, and `ProjectZeroSetup.exe` runs `dism.exe /Online /Set-ReservedStorageState /State:Disabled` on first boot.
- Fixed a `Set-RegDword` `OverflowException` in `ProjectZero-Specialize.ps1` when applying signed negative DWM accent color DWORD values (`AccentColor`, `ColorizationColor`, `ColorizationAfterglow`, `AccentColorMenu`, `StartColorMenu`). `Set-RegDword` now accepts both signed `int32` and unsigned `uint32` values cleanly, and the script emits unsigned DWORD values.
- Upgraded built-in zero-ADK Windows IMAPI2 ISO generation to write dual BIOS (`boot\etfsboot.com`, `PlatformId = 0x00`) and UEFI (`efi\microsoft\boot\efisys.bin`, `PlatformId = 0xEF`) El Torito boot entries via `BootImageOptionsArray` on UDF 1.02 when both boot images are present, with automatic UEFI-only fallback if a host rejects multi-boot. Direct Legacy BIOS VM/optical ISO boot now works without Windows ADK `oscdimg.exe`.
- Fixed the WinPE completion screen freezing on `Restart now (1s)` by adding a `RebootTriggered` re-entry guard, killing timer 2, switching the button to `Restarting...`, and calling `UpdateWindow` synchronously before `RebootNow()`.
- Guarded `OneDriveSetup.exe /uninstall` inside `ProjectZeroSetup.exe` with an Administrator role check so manual non-elevated launches never trigger unexpected UAC prompts while keeping `app.manifest` at `asInvoker` for reliable `RunOnce` execution.

## [1.4.4] - 2026-12-20

### Fixed
- Fixed the post-WinPE black screen with frozen arrow cursor by waiting synchronously on `wpeutil.exe reboot` (`WaitForSingleObject`) and adding an `SE_SHUTDOWN_NAME` + `ExitWindowsEx(EWX_REBOOT | EWX_FORCE)` fallback before exiting `ProjectZeroWinPE.exe`. Also wired `Enter` on the final WinPE completion screen.
- Fixed a live Windows 11 26H2 privacy bug caught during `Pro OOBE` VM testing: `TaskbarDa` throws `UnauthorizedAccessException` under OS protection, which previously aborted subsequent writes in `ApplyUserPreferences` and `ApplyUserPrivacySettingsToCurrentUser` (skipping `GlobalUserDisabled`, `ShowCopilotButton`, and `ConsentStore` overrides). Isolated every write with per-key error handling and added `CurrentVersion\Policies\DataCollection` + `LocationAndSensors\DisableLocation` enforcement.
- Hardened Online OOBE first-logon shell handoff by waiting for `Shell_TrayWnd` and clearing stale `%APPDATA%\Microsoft\Windows\Themes\TranscodedWallpaper` before refreshing theme, wallpaper, and privacy settings.

## [1.4.3] - 2026-12-20

### Added and Fixed
- Added all-edition Windows 11 privacy enforcement across Home, Home N, Pro, Pro N, Education, Enterprise, and Workstation: every privacy and permission toggle now writes both `HKLM` policies and native `Default\NTUSER.DAT` + live `HKEY_CURRENT_USER` keys (`AdvertisingInfo`, `ContentDeliveryManager`, `Privacy`, `Search`, `SearchSettings`, `GameDVR`, `BackgroundAccessApplications`, `ConsentStore`) during offline WIM servicing, `specialize`, and Stage 2 first sign-in so settings stick even on Windows 11 Home and after Microsoft Online OOBE profile creation.
- Updated `Restore-Defaults.ps1` to cleanly revert the new `HKCU` and `ConsentStore` privacy overrides back to stock Windows defaults when `-IconsOnly` is omitted.
- Updated `ReleaseEvaluator` non-Pro edition notice wording to clarify that user-level privacy, theme, icon, and app changes apply across all Windows 11 editions.
- Verified Windows 11 Home 26H2 + Microsoft Online OOBE end-to-end in VirtualBox.

## [1.4.2] - 2026-12-20

### Added
- Microsoft Online OOBE support alongside Project Zero Setup: keeps Windows Online OOBE network, timezone, keyboard, and Microsoft Account sign-in intact while launching Stage 2 directly on updates, Winget starter apps, theme, and icons after sign-in.
- Removed the redundant Fixed local account option from Zero Builder UI while keeping backward compatibility when loading older JSON profiles.
- Added a 22-second 25 fps product demo animation and updated README legal notices.

### Fixed
- Hibernation off (`cat-b-perf-hibernation-off`) now sets `HibernateEnabled`, `HibernateEnabledDefault`, and `HiberbootEnabled` to `0`, clears AC/DC `HIBERNATEIDLE` and `hibernate-timeout` power plan timers, and runs `powercfg.exe /hibernate off` during both `specialize` and live first-boot setup so Windows does not enter standby hibernation after 3 hours.
- Full Offline WIM mode no longer references `ProjectZero-Specialize.ps1` inside `autounattend.xml`.
- Synchronized version reporting (`BuilderVersion`) to `1.4.2`, added `Assets/Setup/*.pdb` to `.gitignore`, and removed leftover temporary image/symbol files from git tracking.

## [1.4.1] - 2026-12-20

### Fixed
- Prevented duplicate Winget starter app installs across reboots or repeated queues and guarded with pre-install `winget list` checks and immediate queue removal.
- Removed boot-time PowerShell WMI task scans in favor of direct `schtasks.exe` calls to avoid idle CPU spikes on low-power CPUs.
- Improved virtual ISO mount/dismount retry handling after ISO generation.

## [1.4.0] - 2026-12-20

### Added
- Offline `.inf` hardware driver folder injection for both Windows Setup boot media (`boot.wim`) and offline DISM servicing (`install.wim`), plus one-click host driver export.
- Optional 12-app Winget starter app picker (0 selected by default) with a detached, minimizable, cancellable desktop progress window.
- Defender low-CPU scan ceiling (`cat-b-perf-defender-low-cpu`, `AvgCPULoadFactor=25`) enabled in Gaming and Max clean presets.
- Structured GitHub Issue templates (`.github/ISSUE_TEMPLATE/`).

## [1.0.0] - [1.3.4] - 2026-12-13 to 2026-12-20

### Added and Fixed
- Native C++20 WinPE GPT/MBR boot installer (`ProjectZeroWinPE.exe`) and `.NET Framework 4.7.2` Stage 2 setup (`ProjectZeroSetup.exe`) with first-boot Defender, driver, and patch update step.
- 46-icon Titanium-Slate system icon pack with live spectrum/saturation tinting, Registry/CLSID/`desktop.ini` application, and one-click `Restore-Defaults` recovery.
- Bundled 4K wallpapers (`Obsidian Bloom`, `Graphite Wave`), optional GitHub wallpaper gallery, CompactOS and Reserved Storage toggles, and single-edition ISO trimming.

## [0.3.0] - 2026-12-13 (Milestone 3 - Zero-ADK Bootable ISO, Fast Light Mode & Fluid Blue System Icons)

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

## [0.2.0] - 2026-12-12 (Milestone 2 - Optimization Engine & UI/UX Polish)

### Added
- **Milestone 2 Offline Optimization Engine (`OfflineOptimizationEngine`, `OfflineRegistryServicer`, `DependencyChecker`, `ProfilePresetService`):**
  - Profile presets (`Minimal safe`, `Balanced privacy`, `Gaming clean`) with Category C protection locked.
  - Dependency validation before servicing (warns on legacy WMP removal or low-res placeholder wallpapers; hard-blocks any protected Category C tamper).
  - Safe Dry-Run simulation exporting Markdown + JSON servicing plans without requiring elevation or modifying files.
  - Live elevated offline servicing into an isolated working `install.wim` (AppX removal, optional capability removal, allowlisted `reg.exe` offline hive policies with verification + guaranteed `reg unload`, optional dark theme & wallpaper staging, post-servicing Store/Defender integrity check before `/Commit`).
- **UI/UX, Brand Icon & Performance Optimization:**
  - Custom multi-resolution Zero Builder icon (`Assets\zero-builder.ico` 16-256px) and matching geometric `Ø` brand mark.
  - Frozen brushes (`po:Freeze="True"`), virtualized recycling lists/grids, and GPU-composited `Opacity` + `TranslateTransform` view transitions gated by `SystemParameters.ClientAreaAnimation`.

## [0.1.0] - 2026-12-12 (Milestone 1 - Zero Builder v0.1)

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
