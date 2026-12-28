# Changelog

All notable changes to **Project Zero (Zero Builder)** are documented in this file. Every released version is listed individually from newest to oldest.

## [1.6.3] - 2026-12-28

### Fixed
- **Recycle Bin Storage Sense default:** Fixed the Recycle Bin Storage Sense default setting in Stage 2 / offline setup.
- **Restore-Defaults policy cleanup:** Narrowed Restore-Defaults policy cleanup in `SetupScriptGenerator.cs` so unrelated policies are left intact.
- **Bundled Control app:** Bundles `project-zero-control` `v1.6.1` (startup crash handling, self-update safety, and registry restore fixes).
- Synchronized `BuilderVersion`, `ZeroBuilder.UI.csproj`, `ProjectZeroSetup`, and fallback UI/diff labels to `1.6.3`.

## [1.6.2] - 2026-12-28

### Fixed
- **WinPE disk safety:** Refuse install, format, and delete operations on the installation media disk, abort on failed `diskpart` queries, exclude the media disk from cross-disk EFI searches, and surface storage driver injection errors.
- **Offline servicing & integrity:** Fixed WinSxS hard-link corruption on Default Start Menu `.lnk` shortcuts (`sfc /scannow` and `DISM /ScanHealth` clean), scoped work/cache cleanup to a verified `ProjectZeroWork` folder, fixed Fast ISO `boot.tmp.wim` commit and WIM mount discard safety, fixed ISO unmount on cancel/error, and enforced `.cat` hash matching for driver audits.
- **Setup wizard:** Added account-creation retry flow and fixed update-cancel button state.
- **Tests / CI:** Fixed DriverStore candidate selection in `V15FeaturesTests` and replaced `Get-FileHash` with C# `SHA256.HashData` in `ShortcutHardLinkSafetyTests` for `pwsh` -> `powershell.exe` 5.1 runner compatibility.
- Synchronized `BuilderVersion`, `ZeroBuilder.UI.csproj`, `ProjectZeroSetup`, and fallback UI/diff labels to `1.6.2`.

## [1.6.1] - 2026-12-27

### Added
- **Optional ZERO AURA toggle in Stage 2 Setup**: Added an opt-in **Install ZERO AURA (optional)** switch under **Everyday defaults** (right below Classic right-click menu). When enabled, first sign-in downloads `ZeroAura-win-x64.zip` from `SoimulAuriu2/project-zero-aura` latest release over HTTPS (with strict GitHub host allowlist and per-hop redirect checks), verifies its hash against `SHA256SUMS.txt`, extracts safely with Zip Slip path guards to `%LocalAppData%\Programs\ZeroAura`, creates a Start Menu shortcut, and launches it without bloating any ISO.
- Offline or cancelled downloads skip cleanly and drop a `Download ZERO AURA.url` shortcut on the Desktop instead of blocking setup.
- Synchronized `BuilderVersion` and fallback UI/diff labels to `1.6.1`.

## [1.6] - 2026-12-27

### Changed
- **Single-repo separation for Project Zero Control**: Removed duplicate `src/ZeroBuilder.Control/` source from this repository. Control now lives exclusively in [`SoimulAuriu2/project-zero-control`](https://github.com/SoimulAuriu2/project-zero-control); CI downloads `ProjectZeroControl.exe` from the matching Control release and verifies it against `SHA256SUMS.txt` before packaging `ProjectZero-UpdatePack-win-x64.zip`.
- **Ecosystem v1.6 release**: Synchronized `BuilderVersion`, setup defaults, pre-build diff header, and landing page preview labels to `1.6` alongside Project Zero Control `v1.6` and ZERO AURA `v1.6`.
- **Landing page & docs**: Added the **ZERO AURA** interactive section (`#aura`) and `v1.6` Liquid Glass Start Menu screenshot, hardened the primary download CTA filter to match `zerobuilder-*.zip` strictly, added the trust/verification note and `showoff.build` backlink, wrapped Aura preview tabs into a 2x2 grid on mobile, and added the unified **Project Zero Ecosystem** table and footer links across all three repositories.

## [1.5.15] - 2026-12-27

### Fixed
- **Winget corner progress stuck at `10%` until completion**: Added live `StandardOutput` streaming (`\r`/`\n`) with real Winget byte-ratio download parsing (`14.2 MB / 85.4 MB` -> exact `%` and MB label), monotonic progress, quiet silent-install heartbeat ticks (up to `95%`), and instant `taskkill` cancellation in **both** `ProjectZeroControl` (`ControlEngine.cs`) and `ProjectZeroSetup` (`SetupExecutor.cs`).
- Synchronized `BuilderVersion` and landing page preview labels to `1.5.15`.

## [1.5.14] - 2026-12-27

### Fixed
- **First-boot Winget corner card not appearing after fresh install (regression since `v1.5.7`)**: In `WingetInstallWindow.xaml`, `{DynamicResource AccentTextBrush}` and `{DynamicResource InkPrimaryBrush}` were placed inside `<Button.Foreground>...</Button.Foreground>` element text instead of XML attributes. WPF threw `XamlParseException` on every `--install-apps` launch and exited silently with code `1`. Moved both `Foreground` assignments onto the `<Button>` attributes and added an automated XAML regression test scanning all `*.xaml` files in `src/`.
- Synchronized `BuilderVersion` and landing page preview labels to `1.5.14`.

## [1.5.13] - 2026-12-27

### Fixed
- **Unguarded `TaskbarDa` write aborting `Default\NTUSER.DAT` defaults in Stage 2 (`26H2`)**: Wrapped `TaskbarDa` in `try {} catch {}` inside `SetupExecutor.ApplyWallpaperIconsAndDefaults` so an `UnauthorizedAccessException` on Windows 11 `26H2` never skips `HideFileExt`, `LaunchTo`, `AccentColor`, `WallPaper`, or the Classic Right-Click Menu toggle for newly created user accounts.
- **Stage 2 cleanup timeout on slower PCs**: Raised `ApplyRemainingAppxAndFeatures` timeout in `SetupExecutor.cs` from `45s` to `180s` so AppX/capability/feature removal and `OneDriveSetup.exe /uninstall` don't get cut off mid-run on lower-power mini PCs.
- Synchronized `BuilderVersion` and landing page preview labels to `1.5.13`.

## [1.5.12] - 2026-12-27

### Fixed
- **Stage 2 black screen crash (`0xc0000409` in `ucrtbase.dll`) during Windows Updates**: Replaced in-process async WUA COM (`BeginSearch`/`BeginDownload`/`BeginInstall` with `AutoDispatch` callback and `FinalReleaseComObject` in progress loops) with an isolated child worker process (`--run-updates-worker`) running synchronous per-update WUA calls on a dedicated STA thread. Eliminates native `__fastfail` crashes in `ProjectZeroSetup.exe` and allows instant cancellation via `Skip for now`/`Back`.
- **Windows Update `0x80240016` (`WU_E_INSTALL_NOT_ALLOWED`) collisions**: Removed the blocking `MpCmdRun.exe -SignatureUpdate` call inside Stage 2 Updates (which could trigger `AM_Delta.exe` concurrently), polls `installer.IsBusy` before each install, checks `RebootRequiredBeforeInstallation` and per-update `RebootRequired`, handles `0x80240016` cleanly by deferring remaining updates until after restart, and ignores harmless `sc start wuauserv` exit code `1056` (already running).
- **Crash-proof Explorer recovery watchdog & Stage 2 single-instance mutex**: Added a zero-CPU detached `--shell-guard=<pid>` child process that restores `AutoRestartShell=1` and restarts `explorer.exe` if `ProjectZeroSetup.exe` ever exits unexpectedly before completion (skipping normal `.rebooting` restarts). Added `Global\ProjectZero_Stage2Setup` single-instance mutex plus `AppDomain.CurrentDomain.UnhandledException` and `TaskScheduler.UnobservedTaskException` handlers.
- **Noisy `TaskbarDa` warning in `ProjectZero-Apply.log`**: Suppressed expected `UnauthorizedAccessException` log noise for `TaskbarDa` under `Default\NTUSER.DAT` on Windows 11 `26H2` (`Dsh\AllowNewsAndInterests=0` handles hiding Widgets cleanly).
- Synchronized `BuilderVersion` and landing page preview labels to `1.5.12`.

## [1.5.11] - 2026-12-27

### Fixed
- **Windows Tips / Get Started (`cat-a-getstarted`) always showing "Not detected" and staying active on Windows 11 `24H2`/`25H2`/`26H2`**: Microsoft removed the standalone `Microsoft.Getstarted` Appx package on `24H2+` and embedded Get Started inside the signed `MicrosoftWindows.Client.CBS` (`WebExperienceHost`) package.
  - Added a `ModificationMatcher` fallback match (`Windows Get Started (24H2+ CloudContent policy)`) matching the existing `cat-a-onedrive` pattern so deep scans keep `cat-a-getstarted` detected and approved instead of skipping it.
  - Wired `cat-a-getstarted` through `OfflineRegistryServicer`, `OfflineOptimizationEngine`, `SetupScriptGenerator`, `FirstBootSetupGenerator`, `SetupExecutor`, and `ControlEngine` to apply Microsoft's official `CloudContent\DisableGetStarted=1`, `DisableSoftLanding=1`, and welcome-experience policies (leaving signed `MicrosoftWindows.Client.CBS` intact so Start, Taskbar, `sfc /scannow`, and Windows Update remain undamaged).
  - Added `Disable Windows Tips / Get Started` toggle and revert cleanup in **Project Zero Control** and `Restore-Defaults.ps1`.
- Synchronized `BuilderVersion` and landing page preview labels to `1.5.11`.

## [1.5.10] - 2026-12-27

### Fixed
- **`Settings & diagnostics` footer overlap**: Converted the footer credits container in `ZeroBuilder.UI/MainWindow.xaml` to a 2-column `Grid` (`*` / `Auto`) with `TextTrimming="CharacterEllipsis"` and right margin so the version/license text never overlaps the `Wallpapers · ilyamiro/shell-wallpapers` button.
- **Windows 11 `26H2` `Dsh` / `DataCollection` value cleanup**: Updated `ControlEngine.ApplyTweak` (`hide-widgets`, `disable-telemetry`), `ControlEngine.RestoreAllDefaults`, and `SetupScriptGenerator.GenerateRestoreDefaultsScript` (`Restore-Defaults.ps1`) to explicitly delete `AllowNewsAndInterests` and `AllowTelemetry` values before attempting best-effort `DeleteSubKeyTree`, since Windows 11 `26H2` blocks deleting the `Dsh` subkey directly.
- Synchronized `BuilderVersion` and landing page preview labels to `1.5.10`.

## [1.5.9] - 2026-12-26

### Fixed
- **Winget corner installer cross-thread `IsLoaded` crash (caught in live VM testing)**: In `WingetCornerWindow.xaml.cs`, accessing WPF's `IsLoaded` inside `ControlEngine.InstallWingetAppsAsync`'s background `reportProgress` callback threw `InvalidOperationException` before `Dispatcher.BeginInvoke`, leaving the floating corner installer card stuck at `0%`. Marked `_closing` as `volatile`, moved the `IsLoaded` guard strictly inside `Dispatcher.BeginInvoke` on the UI thread, and surfaced errors directly in `TxtHeadline`/`TxtDetail`.
- Synchronized `BuilderVersion` and landing page preview labels to `1.5.9`.

## [1.5.8] - 2026-12-26

### Security
- **Hardened Winget version pinning & preset imports**: Added strict `WingetAppCatalog.SanitizeVersion` (`^[A-Za-z0-9._+-]{1,64}$`) and `SanitizePinnedVersions` across Core, Application, Pre-Build Diff, First-Boot generator, and Setup. Imported presets now strip local `DriverFolderPath` and `CustomWallpaperPath` (resetting `WallpaperChoice.Custom` to `Wallpaper1`), and `LoadConfigJsonAsync` rejects UNC paths (`\\...`/`//...`).
- **Hardened `ProjectZeroControl` self-updater & token hygiene**: Replaced ad-hoc JSON parsing with `DataContractJsonSerializer`, enforced HTTPS repo-scoped URL and per-hop redirect validation, anchored `SHA256SUMS.txt` matching, staged updates in an admin-only subfolder under `InstallDir`, extracted directly from memory to eliminate disk TOCTOU, and added automatic rollback on copy failure.
- **Medium-IL File Explorer relaunch**: `ClearAndRefreshIconCache` now duplicates an existing Explorer primary token (`CreateProcessWithTokenW`) so restarted `explorer.exe` stays at Medium Integrity Level instead of inheriting administrator elevation.
- **Installer credential & task XML safety**: `ZeroBuilder.Setup` passes the new local account password via child environment variable (`PZ_USER_PWD`) instead of writing it into `.ps1` or CLI args, uses `Guid`-named task XML files in protected folders, and rejects reserved account names or trailing dots.
- **ISO tool & driver audit hardening**: Removed `PATH` lookup from `FindOscdimgPath`, implemented real Authenticode PE hashing via `CryptCATAdminCalcHashFromFileHandle2` + same-directory `.cat` matching for `.inf` files in `DriverInspectorService`, and fixed `ConvertTo-Json` single-object parsing.

### Fixed
- **Zero Builder & Infrastructure**: Fixed `cat-b-perf-defender-low-cpu` reload lock in `LoadConfigJsonAsync`; bounded `26H2` detection to `< 26400` and stopped duplicating `"Build "` for future builds; enforced strict ASCII computer names; moved `ClassicMenu`, `ClipboardHistory`, and `StorageSense1d` into `PreBuildDiffGenerator` regardless of `ApplyCustomStyle`; drained stdout/stderr EOF properly in `DismRunner`; set `mounted = true` before mount in `BootWimServicer`; guarded `edgeupdate` keys and killed `reg.exe` trees on cancel in `OfflineRegistryServicer`; moved `DisableCloudOptimizedContent` inside `cat-b-privacy-consumer-features`; cleaned `C:\Users\Default\NTUSER.DAT`, `AppPrivacy`, `LocationAndSensors`, `ConfigureStartPins`, and restored `edgeupdate` `Start = 2` in `GenerateRestoreDefaultsScript`; added `boot-mount` cleanup and ESD-split plan re-staging in `OfflineOptimizationEngine`; deleted partial ISOs on cancel/failure in `IsoGeneratorService`; guarded drag-and-drop and CTS races in `MainWindow`/`MainViewModel`.
- **ZeroBuilder.Setup**: Added `ReleaseComObjectSafe(prog)` in WUA progress polling, fixed cancellation handling during the Winget online check, fixed `CancelPendingUpdates()` cleanup, blocked premature window close during live setup, and added Explorer restart fallback on exit.
- **WinPE C++20 Installer (`ProjectZeroWinPE.exe`)**: Rebuilt with MSVC after adding `microsoft.gamingapp`/`gamingservices` protection, proper `*`/`?` glob matching, `list disk` `No Media`/GPT column parsing, multi-word `list partition` type parsing, MBR guard and conditional Recovery partition creation in `CreateNewPartition`, removal of silent `useWholeDiskClean` flip, `targetIsGpt` check for cross-disk UEFI dual-boot, checked `CopyTreeRecursive`/`CopyFileW` returns, extra loaded `.inf` driver injection before `bcdboot`, `std::shared_ptr<AppState>` thread safety, live `WM_CLOSE` guard, first-installable drive default selection, and `DriveScrollY` keyboard auto-scroll.
- **Project Zero Control**: Symmetric companion-key cleanup when toggling tweaks OFF and in `RestoreAllDefaults`, 32-bit overflow guard in `TintIcoBytes`, `Kill()` on timed-out helper processes, `Marshal.FinalReleaseComObject` for `WScript.Shell`, nav lock while `Review & apply` runs, and `WingetCornerWindow` disposal guard.
- **Landing page mobile layout**: Fixed `.hero-scene-bar` clipping `Updates + Apps` at `390x844` by switching it to an evenly distributed 3-column grid on mobile viewports, and bumped preview labels to `v1.5.8`.

## [1.5.7] - 2026-12-26

### Fixed
- **Invalid `winget source update` flag (`0x8A150002`)**: Removed the unsupported `--accept-source-agreements` flag from `winget source update` in both `ProjectZeroSetup.exe` (`RunWingetSourceUpdate`) and `ProjectZeroControl.exe` (`InstallWingetAppsAsync`).
- **Stage 2 Winget corner card theme mismatch**: Updated `WingetInstallWindow` to read `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme` on launch, rendering in the Obsidian Graphite dark palette on dark desktops (matching `ProjectZeroControl`) and crisp light mode on light desktops.
- **First-logon PowerShell timeouts**: Increased `RunFinishFirstLogon` timeouts for `BuildInternationalSettingsPowerShell` (`20s` -> `60s`) and `ms-screenclip` re-registration (`15s` -> `30s`) so low-power CPUs and VMs do not prematurely terminate them.
- **Stale version constants**: Synchronized `BuilderVersion` in `ReportAndConfigExporter.cs`, `FirstBootSetupGenerator.cs`, `SetupModels.cs`, `SetupExecutor.cs`, `MainWindow.xaml` fallback labels, and `index.html` preview pills to `1.5.7`.

### Changed
- **Windows 11 `22H2` and future `27H2+` support metadata**: Added Windows 11 `22H2` (build `22621`, flagged as End of Servicing for Home/Pro) to `catalog/releases/windows11-releases.json`, updated `lastVerifiedDate` to `2026-12-26`, and clarified `ReleaseEvaluator` messaging for unlisted future builds (`27H2+`) so users know dynamic DISM/registry inspection continues to work.
- Added unit tests covering `22H2` (`22621`) and an unlisted future build (`26400`) in `ReleaseEvaluatorTests`.
- Updated `README.md` with a **Supported Windows 11 versions** table, added the VirtualBox UEFI 26H2 Pro (`26300`) verification entry under **Tested configurations**, and linked `CHANGELOG.md` from the header navigation.

## [1.5.6] - 2026-12-26

### Fixed
- **Read-only UDF ISO file attribute bug caught in live VM testing**: Files copied off the read-only UDF ISO (`$OEM$`) kept `FileAttributes.ReadOnly` (`A R`), which caused `ProjectZeroControl` in-place updates and icon tinting to fail with `Access to the path 'C:\Windows\Web\ProjectZero\Icons\app-default.ico' is denied`. Added a `ClearReadOnly` helper before and after every write/copy/move/delete in `ControlEngine.cs` (both repos).
- **Future ISO permissions**: Added a `ReadOnly` attribute cleanup loop during the Specialize pass in `SetupScriptGenerator.cs` covering `C:\Windows\Web\ProjectZero`, `C:\Program Files\Project Zero`, and `C:\Windows\Setup\ProjectZero`.
- **Duplicate resume guard cleanup**: Removed an accidental duplicate `ClearStage2ResumeGuard()` call inside `LoadPinnedWingetVersions()` in `SetupExecutor.cs`.
- **Repository media separation**: Kept Zero Builder's 1080p 5-step walkthrough `docs/assets/demo.gif` in `project-zero` and removed `control-demo.gif` (which now lives exclusively in `project-zero-control`).

## [1.5.5] - 2026-12-26

### Changed
- **Cleaner Winget starter app grid**: Removed the inline version-pin text box from the starter apps grid and moved optional version pinning into a collapsible drawer so the grid stays compact and aligned.
- Updated interactive **Project Zero Control** web preview on GitHub Pages to match the v1.5.5 UI and refined `Review & apply` sidebar counter styling.
- Hardened icon pack restoration, Stage 2 resume recovery (`RunOnce\ProjectZeroStage2Resume`), and preset import guards (`cat-b-perf-defender-low-cpu`) plus logger locking.
- Rebuilt 1080p 5-step `docs/assets/demo.gif` in matching studio style.

## [1.5.4] - 2026-12-26

### Fixed
- **CloudContent tweak conflict**: Resolved a conflict between overlapping `CloudContent` registry keys in `ControlEngine` and live tweak detection.
- **Everything app detection**: Tightened `voidtools.Everything` installed-app detection paths so it matches reliably across Program Files installs.
- **Self-update restart flow**: Added an explicit **Restart Control now** button after in-place updates complete so users can immediately reload the updated binary.
- **ProgID `DefaultIcon` registry value type**: Switched `DefaultIcon` overrides to `REG_EXPAND_SZ` so `%SystemRoot%` paths expand reliably across Explorer and shell components.

## [1.5.3] - 2026-12-26

### Added
- **Full stock Windows 11 icon restoration**: Expanded `RestoreStockIcons` coverage to restore stock `HKLM` ProgID `DefaultIcon` values altered by older builds.
- **Live anodized icon tint preview**: Compare `Current` vs `Preview` across 8 icons live before staging and applying tint changes.
- **Installed starter app detection & floating Winget corner card**: Detects already-installed Winget apps (locking them as `Installed`) and shows a dark bottom-right corner progress card during installs.
- **30 live reversible tweaks** and automatic GitHub update check on Control startup.

### Changed
- **ZIP-only main releases**: Dropped redundant standalone `.exe` release assets from `project-zero` releases (keeping `ZeroBuilder-win-x64.zip`, `ProjectZero-UpdatePack-win-x64.zip`, and `SHA256SUMS.txt`).

## [1.5.2] - 2026-12-26

### Added
- Added **Google Chrome**, **OBS Studio**, and **WinRAR** to the curated Microsoft Winget starter apps catalog (15 apps total).
- Made the **Pre-build diff** preview collapsible (compact by default, expandable and scrollable when opened).

### Fixed
- Resolved a `CS8600` nullable reference compiler warning so `-p:TreatWarningsAsErrors=true` stays clean.

## [1.5.1] - 2026-12-26

### Added
- **`Review & apply` tab in Project Zero Control**: Stages tweak toggles, icon finish changes, sync task changes, and Winget apps with `From -> To` diffs before writing to the system.
- Redesigned Project Zero Control with the **Obsidian Graphite** UI palette and GPU-composited transitions.
- Added the interactive Project Zero Control section to `index.html` and added `SECURITY.md`.
- Displayed the running app version (`v1.5.x`) in Zero Builder's Settings and diagnostics view.

### Fixed
- Hardened `ControlEngine` update host allowlisting, Zip Slip extraction checks, and async UI responsiveness; fixed the Updates navigation icon.

## [1.5.0] - 2026-12-26

### Added
- **Project Zero Control & Updater (`ProjectZeroControl.exe`)**: Companion Windows app (installed to `C:\Program Files\Project Zero` with a Start Menu shortcut under `Project Zero`) that detects installed builds (including legacy v1.4.0-v1.4.7 installs), downloads SHA-256-verified `ProjectZero-UpdatePack-win-x64.zip` updates from GitHub without touching user files or installed apps, provides one-click reversible toggles, repairs the Settings app, installs Winget starter apps anytime, and runs a silent update-resilient icon sync task (`ProjectZeroIconSync`).
- **Shareable JSON Presets (`v1.5`)**: Import/Export portable JSON presets from the sidebar anytime (even before selecting an ISO). Strips local driver/wallpaper paths on export, preserves toggles, icon tint, Winget pinned versions, and the FAT32 split-image flag, supports legacy v1.0 configs, and enforces Category C protection locks on import.
- **Plain-Text Pre-Build Diff**: Live scrollable diff preview on Review & build with Copy and Export `.txt` actions listing every package removed, capability/feature touched, registry policy, unattend/style setting, audited driver, Winget starter app, and protected component.
- **Pre-Build Driver Signature & `.sys` Audit**: Checks Authenticode signatures on `.inf`, `.cat`, and `.sys` files and verifies whether each `.sys` kernel driver digest appears inside a valid signed `.cat`, warning about Secure Boot and Memory Integrity risks before building.
- **Optional FAT32 Split-Image (`install.swm`)**: New toggle using built-in `DISM /Split-Image` (3800 MB chunks, no ADK required) with full `install.swm` support in `IsoGeneratorService` and `ProjectZeroWinPE.exe`.
- **Winget Version Pinning with Fallback**: Optional per-app exact version input on Review & build. Tries `--version` first, logs a warning and falls back to latest if unavailable, and writes retry scripts to Desktop, Start Menu, `C:\Program Files\Project Zero`, and `C:\Windows\Setup\ProjectZero` when offline or when a package fails.
- **Honest Capability & Feature State Logging**: Full offline WIM servicing and Stage 2 record DISM exit codes plus before/after states for capabilities and optional features, reporting `UnchangedByDependency` if DISM exits 0 while a dependency holds the state unchanged.

### Fixed
- **Icon consistency after Windows Updates and restarts**: Added `Shell Icons` index `5`, `Classes\Folder`, `Directory`, and `Drive` `DefaultIcon` overrides across `HKLM` and `HKCU`, missing KnownFolder CLSIDs (Favorites, Links, Contacts, Saved Games, Searches, 3D Objects), `Favorites` `desktop.ini` with `PathMakeSystemFolderW`, `:Zone.Identifier` stripping on local `.ico` files, and the `ProjectZeroIconSync` scheduled task triggered at logon and after Windows Update Event ID 19.
- **Settings app unresponsiveness during Windows Updates**: Removed machine-wide `HKLM\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy\LetAppsRunInBackground = 2` (using safe per-user keys instead) and released WUA COM objects cleanly after Stage 2 update scans.
- **Edge update behavior**: Added `HideFirstRunExperience = 1`, `AutoImportAtFirstRun = 4`, `ShowRecommendationsEnabled = 0`, and `PromotionalTabsEnabled = 0` to `cat-b-edge-background-off` alongside `HKCU\Software\Classes\MSEdgeHTM` / `MSEdgePDF` icon overrides.
- **Offline Winget window auto-closing**: `WingetInstallWindow` now stays open with an `Open folder` button whenever offline or when any app fails so users always find the retry script.
- **Cross-disk UEFI dual-boot in WinPE**: `ProjectZeroWinPE.exe` now scans other GPT disks for an existing EFI System partition when installing onto a partition of a secondary disk.

## [1.4.7] - 2026-12-21

### Added
- **Automated SHA-256 release verification**: GitHub Actions now computes and uploads `SHA256SUMS.txt` alongside every release ZIP and appends the hash block directly to the release notes.
- **README verification & tested hardware**: Added "Verify Download (SHA-256)" PowerShell instructions, clarified native Windows IMAPI2 ISO authoring (no Windows ADK or third-party `oscdimg.exe`), and added the Celeron J1900 Legacy BIOS (MBR) tested configuration table with full-width screenshots.

### Fixed
- Restored proper UTF-8 (no BOM) encoding across `README.md` to eliminate mojibake characters.
- Updated GitHub Pages with square PNG/ICO favicons, `apple-touch-icon`, `WebSite` JSON-LD structured data, `og:site_name`, `sitemap.xml`, `robots.txt`, and dynamic latest-release download links.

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

## [1.3.4] - 2026-12-20

### Fixed
- Fixed Control Panel and shell icon mappings across Windows Explorer.
- Added Hibernation off to the Gaming preset and capped Defender background scan CPU at 25%.
- Stabilized `Progress<double>` timing in the IMAPI2 ISO automated test.

## [1.3.3] - 2026-12-20

### Fixed
- Fixed Windows Update Agent (`BeginSearch`) COM `TypeMismatch` error and eliminated software-rendering stutter during Stage 2 Setup.
- Removed square progress-bar caps and stopped the Project Zero icon from leaking onto generic `.exe` files.
- Added low-footprint optimizations verified on a Celeron J1900 mini PC.

## [1.3.1] - 2026-12-17

### Added and Fixed
- Fixed Legacy BIOS MBR `bcdboot` configuration so non-UEFI machines boot cleanly.
- Added adaptive UI scaling across `800x600` to `4K` and automatic best-resolution switching for WinPE and Setup cards.
- Auto-incremented output ISO filenames to prevent overwriting existing ISOs and stripped PowerShell CLIXML noise from IMAPI2 errors.
- Removed accidental MSVC `.obj` build artifacts from the repository root and updated README documentation for GPT/MBR, BitLocker opt-out, and WinPE link libraries.

## [1.3.0] - 2026-12-17

### Added
- **First-boot System & Driver Updates step**: Optional Defender, hardware driver, and cumulative Windows Update installer during Stage 2 setup (`ProjectZeroSetup.exe`).
- **Silent BitLocker auto-encryption opt-out**: Sets `PreventDeviceEncryption = 1` on custom installs.
- **`Restore-Defaults.cmd`**: One-click launcher for reverting icons and optional policies.
- Smooth ease-out Stage 2 transitions with `BitmapCache`, headless `specialize` execution, and Ko-fi sponsorship badges.

## [1.2.0] - 2026-12-16

### Added and Fixed
- Added a sculpted Titanium-Slate Microsoft Edge wave shortcut icon (bringing the icon pack to 46 `.ico` files).
- Persisted selected Region and Keyboard layout across user switching during Setup.
- Fixed IMAPI2 self-contained `System.dll` collision, `shell-wallpapers` master branch URL, modal header alignment, and Windows 11 `AccentPalette` generation.
- Improved temporary setup user cleanup, Quick Access icons, CompactOS/Reserved Storage toggles, and removed local machine paths and the dry-run button.

## [1.1.0] - 2026-12-16

### Added and Fixed
- Added live anodized icon color spectrum customizer and visual wallpaper gallery with local folder browser.
- Fixed `SapphireColor` XAML crash, hardened security and CI least-privilege permissions, and optimized live icon and wallpaper preview performance.

## [1.0.0] - 2026-12-15

### Added
- First public portable release (`ZeroBuilder-win-x64.zip`) including `LICENSE`, `README.md`, native C++20 WinPE GPT/MBR installer (`ProjectZeroWinPE.exe`), `.NET Framework 4.7.2` Stage 2 setup (`ProjectZeroSetup.exe`), 45-icon Titanium-Slate pack, and 4K default wallpapers (`Obsidian Bloom`, `Graphite Wave`).

## [0.3.0] - 2026-12-13 (Milestone 3 - Zero-ADK Bootable ISO, Fast Light Mode & Fluid Blue System Icons)

### Added
- **Zero-ADK Bootable UEFI ISO Creation (`IsoGeneratorService`)**: Automatically uses built-in Windows `IMAPI2` COM API (`IMAPI2FS.MsftFileSystemImage` with UDF `0x102` and UEFI El Torito `PlatformId = 0xEF`) without requiring Windows ADK `oscdimg.exe`.
- **Fast Light ISO Mode (`OfflineOptimizationEngine`, `SetupScriptGenerator`, `UnattendGenerator`)**: Builds a bootable customized Windows 11 ISO without unpacking a 25 GB `install.wim` mount (~15 MB overlay staging + output ISO).
- **Expanded Fluid Luminous Blue Icon Pack (`CustomIcons\pack\`)**: 13 cohesive transparent multi-resolution (`16, 32, 48, 64, 256`) `.ico` icons applied via `HKLM\...\Explorer\Shell Icons` and `CLSID\DefaultIcon` with zero system DLL patching.
- Additional Category B options (`gamedvr`, `start-websearch`, `lockscreen-tips`, `delivery-opt`, `remote-assist`, `xps`, `workfolders`) plus `ShowHiddenFiles` and `EnableTaskbarEndTask`.

## [0.2.0] - 2026-12-12 (Milestone 2 - Optimization Engine & UI/UX Polish)

### Added
- **Offline Optimization Engine**: Profile presets (`Minimal safe`, `Balanced privacy`, `Gaming clean`), dependency validation, safe Dry-Run simulation, and elevated offline WIM servicing with guaranteed `reg unload` and Store/Defender integrity checks.
- Custom multi-resolution Zero Builder icon (`Assets\zero-builder.ico` 16-256px), frozen brushes, virtualized lists/grids, and GPU-composited transitions.

## [0.1.0] - 2026-12-12 (Milestone 1 - Zero Builder v0.1)

### Added
- Solution structure (`ZeroBuilder.Core`, `ZeroBuilder.Infrastructure`, `ZeroBuilder.Application`, `ZeroBuilder.UI`, `ZeroBuilder.Tests`) targeting `.NET 10`.
- Portable path resolution, declarative JSON catalogs under `catalog\releases\` and `catalog\modifications\`, `ProtectedComponentGuard`, read-only ISO mounting, streaming SHA-256 verification, `/English` DISM parsers, ESD-to-WIM caching, structured `.log`/`.jsonl` logging, WPF desktop UI, and xUnit unit tests.
