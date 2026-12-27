<div align="center">

<img src="docs/assets/logo.svg" alt="Project Zero" width="68" height="68" />

# Project Zero: Windows 11 ISO Customizer

Windows, without the unnecessary.

A desktop app that builds a cleaner, bootable Windows 11 ISO from official Microsoft media, without breaking Windows Update, Microsoft Defender, or Microsoft Store.

<p>
  <img src="https://img.shields.io/badge/Target-Windows_11_Pro_x64-18181B?style=flat-square&labelColor=111116" alt="Windows 11 Pro x64" />
  <img src="https://img.shields.io/badge/Stack-.NET_10_%C2%B7_C%2B%2B20-5B46D9?style=flat-square&labelColor=111116" alt=".NET 10 and C++20" />
  <img src="https://img.shields.io/badge/Protected-Defender_%C2%B7_Update_%C2%B7_Store-1F6F50?style=flat-square&labelColor=111116" alt="Defender, Update, Store Protected" />
  <img src="https://img.shields.io/badge/License-GPL--3.0-2B2B36?style=flat-square&labelColor=111116" alt="GPL-3.0 License" />
</p>

<p>
  <a href="https://ko-fi.com/soimulauriu"><img src="docs/assets/kofi-button.png" alt="Support me on Ko-fi" height="36" /></a>
</p>

<p>
  <a href="#how-to-install-and-use">How to use</a> &nbsp;&middot;&nbsp;
  <a href="#supported-windows-11-versions">Windows versions</a> &nbsp;&middot;&nbsp;
  <a href="#screenshots">Screenshots</a> &nbsp;&middot;&nbsp;
  <a href="#what-stays-safe-and-what-you-can-change">What changes</a> &nbsp;&middot;&nbsp;
  <a href="#undoing-changes-with-restore-defaults">Undo changes</a> &nbsp;&middot;&nbsp;
  <a href="CHANGELOG.md">Changelog</a> &nbsp;&middot;&nbsp;
  <a href="#building-from-source">Build from source</a> &nbsp;&middot;&nbsp;
  <a href="#credits-and-legal-notice">Credits and legal</a>
</p>

</div>

---

Most Windows debloaters either ask you to download a multi-gigabyte Windows ADK first, or they let a script delete core components until Windows Update or the Microsoft Store breaks.

Zero Builder works differently. You give it an official Windows 11 ISO that you already downloaded from Microsoft. Your original ISO is never touched. You pick which unwanted apps to remove, which privacy settings to change, and which wallpaper or icon style you want. Zero Builder then writes a brand-new bootable ISO in about two minutes using Windows' built-in IMAPI2 disc authoring engine natively. No separate `.NET` runtime, no Windows ADK, and no third-party or standalone `oscdimg.exe` download is needed.

## Project Zero Ecosystem

| Repository | Role |
| :--- | :--- |
| **[Project Zero (Zero Builder)](https://github.com/SoimulAuriu2/project-zero)** | Builds clean, bootable Windows 11 x64 ISOs from official Microsoft media without the ADK, with a native WinPE installer and first-boot setup. |
| **[Project Zero Control](https://github.com/SoimulAuriu2/project-zero-control)** | Portable post-install companion for SHA-256 in-place updates, update-safe icon syncing/tinting, reversible system tweaks, and Winget starter apps. |
| **[ZERO AURA](https://github.com/SoimulAuriu2/project-zero-aura)** | Optional, per-user desktop companion with zero `explorer.exe` DLL injection, adding a frosted Floating Dock, optional Custom Start Menu, 9 widgets, and snapshot rollback. |

---

## How to install and use

You do not need any coding tools or scripts to build your own ISO.

1. Download `ZeroBuilder-win-x64.zip` from the [GitHub Releases](https://github.com/SoimulAuriu2/project-zero/releases) page and extract the folder anywhere on your PC.
2. Download an official Microsoft Windows 11 x64 ISO from Microsoft's website if you do not already have one.
3. Right-click `ZeroBuilder.exe` and choose "Run as administrator" (Windows requires administrator permissions to inspect WIM images and mount ISOs).
4. Pick your Windows 11 ISO. Once Zero Builder loads its editions and components, choose Windows 11 Pro (or another edition).
5. Pick a preset or toggle individual apps, privacy rules, wallpapers, taskbar layout, and the 46-icon Titanium-Slate pack.
6. Open the Review and build tab. Optionally point Zero Builder at a `.inf` hardware driver folder (or export this PC's drivers), preselect Winget starter apps, and toggle CompactOS, Reserved Storage, single-edition ISO trimming, or `LabConfig` hardware bypasses.
7. Click Build custom ISO. When it finishes, write the new ISO file to a USB drive with Rufus (or mount it in VirtualBox or Hyper-V) and boot from it to install Windows.

During installation, the built-in Project Zero installer automatically detects UEFI (GPT) or Legacy BIOS (MBR) firmware, partitions your drive, and injects any staged `.inf` drivers offline. On first boot, Stage 2 launches **Project Zero Setup** (pick your region, keyboard layout, local account name, and PC name offline without a Microsoft account) or runs automatically after **Microsoft Online OOBE** if you choose to sign in with a Microsoft account, letting you install optional Defender/driver/Windows updates and starter apps via Microsoft Winget.

You need a Windows 11 x64 PC with administrator rights and about 6 to 8 GB of free disk space for the output ISO (or more if you choose Full Offline WIM mode with all editions kept).

---

## Supported Windows 11 versions

Zero Builder inspects packages, capabilities, optional features, and editions dynamically from your source ISO via DISM, builds bootable media with Windows' built-in IMAPI2 engine, and applies reversible policies and icons without patching system DLLs. That lets it handle current, legacy, and upcoming Windows 11 feature updates:

| Windows 11 release | OS build | Status | Notes |
| :--- | :--- | :--- | :--- |
| **22H2** | 22621 | Works (EOS warning) | Supported for building. Home/Pro reached Microsoft end of servicing; upgrading to a supported release is recommended. |
| **23H2** | 22631 | Works (EOS warning) | Supported for building. Home/Pro reached Microsoft end of servicing; upgrading to a supported release is recommended. |
| **24H2** | 26100 | Supported | General Availability / LTSC channel. Get Started lives inside `MicrosoftWindows.Client.CBS`, so Zero Builder suppresses it safely via policy instead of removing the shell package. |
| **25H2** | 26200 | Supported | General Availability release. |
| **26H2** | 26300 | Supported & tested | Verified end-to-end on both physical Legacy BIOS (MBR) hardware and VirtualBox UEFI (GPT). |
| **27H2+ (future)** | 26400+ | Forward-compatible | Unlisted Windows 11 builds (`>= 22000`) can still be built with an informational notice. If Microsoft renames an inbox AppX package or changes a Group Policy key in a future release, that specific entry skips harmlessly and can be updated in `catalog/modifications/`. |

---

## Unsigned build and SmartScreen

Release builds are not code-signed yet, so Windows SmartScreen may show "Windows protected your PC" on first run. Click **More info**, then **Run anyway**, only if you downloaded the file from this repository's Releases page.

### Verify Download (SHA-256)

`SHA256SUMS.txt` is published with every GitHub Release (and repeated in the release notes). Compare it with the hash of your download:

```powershell
Get-FileHash .\ZeroBuilder-win-x64.zip -Algorithm SHA256
```

---

## Screenshots

<p align="center">
  <img src="docs/assets/demo.gif" alt="Zero Builder 1080p walkthrough from Source ISO through Apps, Privacy, Style, and Review and Build" width="880" />
</p>

<p align="center">
  <img src="docs/screenshots/zerobuilder-review.png" alt="Zero Builder Review and Build" width="880" />
</p>

<table>
  <tr>
    <td width="50%">
      <img src="docs/screenshots/zerobuilder-style.png" alt="Zero Builder Style and Account Defaults" />
      <br />
      <sub>Configure dark mode, 4K wallpapers, taskbar alignment, and system icons before building.</sub>
    </td>
    <td width="50%">
      <img src="docs/screenshots/winpe-drive.png" alt="Project Zero WinPE Drive Installer" />
      <br />
      <sub>Stage 1 boot installer in WinPE with custom partition sizing and automatic UEFI (GPT) or Legacy BIOS (MBR) setup.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/screenshots/setup-region.png" alt="Project Zero First-Boot Region Setup" />
      <br />
      <sub>Stage 2 first-boot setup for picking your country, time zone, and keyboard layout offline.</sub>
    </td>
    <td width="50%">
      <img src="docs/screenshots/setup-account.png" alt="Project Zero Local Account Creation" />
      <br />
      <sub>Create a local administrator account and set your PC name on first boot without a Microsoft login.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/screenshots/setup-updates.png" alt="Project Zero First-Boot System and Driver Updates" />
      <br />
      <sub>Stage 2 optional Defender, hardware driver, and Windows Update installer before reaching the desktop.</sub>
    </td>
    <td width="50%">
      <img src="docs/screenshots/setup-apps.png" alt="Project Zero First-Boot Starter Apps via Winget" />
      <br />
      <sub>Stage 2 optional Winget starter apps picker (0 selected by default; installs quietly after desktop sign-in).</sub>
    </td>
  </tr>
</table>

<p align="center">
  <img src="docs/screenshots/icons-titanium-slate.png" alt="46 Custom Titanium-Slate System Icons" width="880" />
  <br />
  <sub>The 46 Titanium-Slate icons covering File Explorer, Microsoft Edge shortcuts, Home, Gallery, Control Panel, drives, and common file types at 16 to 256 px.</sub>
</p>

---

## What stays safe and what you can change

All modifications are stored as JSON definitions under `catalog/modifications/` and require your review before anything enters a build.

| Group | What it covers | What happens |
| :--- | :--- | :--- |
| Protected essentials | Microsoft Defender, Windows Update, Microsoft Store, Windows Security, WinRE recovery, networking, audio, USB, DirectX, .NET and VC++ runtimes | Locked on. Zero Builder cannot disable or remove them. |
| Consumer apps | Promotional and optional inbox apps such as Clipchamp, News, Solitaire, consumer Teams, Outlook web app, Copilot, and OneDrive | Removed only when checked or selected by a preset. Each lists what it does and how to get it back. |
| Privacy and background options | Required diagnostic level, Advertising ID, Edge background and startup boost off, Game DVR capture, Consumer Features, Widgets, and Chat | Optional policies and Edge defaults. Everything remains reversible in Windows or with the restore script. |
| Appearance and setup defaults | Dark mode, bundled 4K wallpapers plus an opt-in online wallpaper browser, 46-icon Titanium-Slate pack with live color spectrum tinting, Clipboard History, daily Storage Sense, CompactOS and Reserved Storage toggles, single-edition ISO trimming, silent BitLocker auto-encryption opt-out, and `LabConfig` hardware bypass | Applied during install or on first sign-in without touching your original ISO. |
| Drivers and starter apps | Optional `.inf` hardware driver folder injection (with pre-build Authenticode `.inf`/`.cat`/`.sys` audit, WinPE boot media, and host driver export) plus 15 curated Microsoft Winget starter apps (0 selected by default, optional version pinning with automatic fallback to latest) | Drivers apply offline via `dism /Add-Driver /Recurse` (never `/ForceUnsigned`); chosen Winget apps install silently inside your real desktop session. |
| Presets, diff, and Control app | Shareable v1.5 JSON presets, plain-text pre-build diff, optional FAT32 `install.swm` splitting (`DISM /Split-Image`), and **Project Zero Control** (`ProjectZeroControl.exe`, 267 KB) for in-place GitHub updates, live icon tint previews, 30 reversible tweaks, and update-resilient icon syncing | Existing `v1.4.0`–`v1.4.7` installs can upgrade in place via `ProjectZeroControl.exe` without losing files, apps, or drivers. |

---

## Tested configurations

| CPU | RAM | Firmware | Windows | Result |
| :--- | :--- | :--- | :--- | :--- |
| Intel Celeron J1900 (4 cores, 1.99 GHz) | 3.7 GB usable DDR3 | Legacy BIOS (MBR) | Windows 11 Pro 26H2 (build 26300) | Installed on a 59.5 GB SATA SSD. At idle: about 2.0 GB RAM in use, 5% CPU, 1% disk (129 processes). 25.1 GB used on C: after setup. |
| VirtualBox 7.2 VM (`piix3`, 2 vCPUs, hyperv paravirt) | 4.0 GB | UEFI (GPT) | Windows 11 Pro 26H2 (build 26300) | Stage 1 WinPE (`CompactOS` + Reserved Storage off), Specialize, Stage 2 (6 screens), and first boot succeeded. Defender, Windows Update, and Store active; BitLocker auto-encryption off; OneDrive & Get Started removed; `VLC` installed silently via Winget; live `ProjectZeroControl` upgrade (`v1.5.4` -> `v1.5.6`), icon tint (`#8B5CF6`) and revert verified. |

<p align="center">
  <img src="docs/assets/tested/mini-pc-idle.webp" alt="Task Manager on the Celeron J1900 mini PC at idle" width="880" />
  <br />
  <sub>Task Manager on the Celeron J1900 mini PC, idle after first boot.</sub>
</p>

<p align="center">
  <img src="docs/assets/tested/mini-pc-disk.webp" alt="C: drive properties on the Celeron J1900 mini PC" width="880" />
  <br />
  <sub>C: drive properties after setup: 25.1 GB used of 59.5 GB.</sub>
</p>

Results on other hardware will vary. Test generated ISOs in a virtual machine before wiping your main PC.

---
## Project Zero Control and Updater

Starting with v1.5.0, every ISO installs **Project Zero Control** (`C:\Program Files\Project Zero\ProjectZeroControl.exe`) with shortcuts in **Start Menu -> Project Zero**. The standalone `ProjectZeroControl.exe` download lives in its own repository at [SoimulAuriu2/project-zero-control Releases](https://github.com/SoimulAuriu2/project-zero-control/releases/latest) so existing v1.4.x installs can upgrade in place to the latest version without reinstalling Windows or losing personal data and apps.

- **In-place updates**: Downloads `ProjectZero-UpdatePack-win-x64.zip` from GitHub Releases, verifies it against `SHA256SUMS.txt`, updates icons and recovery scripts, removes the legacy `AppPrivacy\LetAppsRunInBackground=2` policy that could freeze Settings during updates, and stamps the new version.
- **Update-resilient icons**: Registers `ProjectZeroIconSync` to run silently at sign-in and after Windows Update installs (Event ID 19) to restore any reverted folder, drive, or Edge ProgID icons.
- **One-click reversible tweaks**: Reads live system state across 30 appearance, Explorer, privacy, Edge, power, and storage toggles so you can turn them on or off anytime.
- **Recovery and starter apps**: Install queued or newly picked Winget apps anytime, repair the Windows Settings app, or restore stock icons and policies in one click.

---

## Undoing changes with Restore-Defaults

Every Windows installation built with Project Zero includes a recovery launcher and script in `C:\Windows\Setup\ProjectZero\`:

- `Restore-Defaults.cmd` (right-click and choose **Run as administrator** for one-click recovery)
- `Restore-Defaults.ps1` (the underlying PowerShell script)

Running this cleanly reverts the custom look and optional policies back to stock Windows 11 defaults. It removes Project Zero's `Shell Icons`, Explorer sidebar CLSID icons, desktop folder `desktop.ini` icon overrides, file-type ProgID icons, restores the default Explorer icon cache size, and restores `File Explorer.lnk` back to `%SystemRoot%\explorer.exe,0`. Unless you pass `-IconsOnly`, it also clears the optional telemetry, Edge, Game DVR, and Consumer Features policies Project Zero applied.

Your personal files, installed apps, Windows Defender, Windows Update, and Microsoft Store are never touched.

```powershell
# Because Windows defaults to a Restricted PowerShell execution policy, pass -ExecutionPolicy Bypass (or right-click Restore-Defaults.cmd -> Run as administrator):
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Windows\Setup\ProjectZero\Restore-Defaults.ps1"

# Or revert only the 46 Titanium-Slate icons back to standard Windows 11 icons:
powershell -NoProfile -ExecutionPolicy Bypass -File "C:\Windows\Setup\ProjectZero\Restore-Defaults.ps1" -IconsOnly
```

Because custom icons are applied strictly through registry keys, shortcuts, and `desktop.ini` rather than modifying system DLLs (`imageres.dll` or `shell32.dll`), running `sfc /scannow` or installing Windows Updates will not report corrupted files.

---

## Under the hood

Zero Builder mounts your source ISO read-only to read edition metadata and provisioned apps from `install.wim` or `install.esd`. In the default Fast ISO mode, it uses roughly 15 MB of temporary space, generates `autounattend.xml` and `setup-plan.json`, injects the C++20 installer (`ProjectZeroWinPE.exe`) into `boot.wim`, stages `ProjectZeroSetup.exe` under `sources\$OEM$`, and streams a UDF 1.02 ISO directly with Windows' `IMAPI2FS` COM API and 64-bit `SHCreateStreamOnFileEx` so WIM files over 4 GB write cleanly without `oscdimg.exe` or external binaries. Built-in IMAPI2 writes dual BIOS (`etfsboot.com`) and UEFI (`efisys.bin`) El Torito boot entries when both boot files are present on the source ISO, supporting both Rufus USB flash drives and direct UEFI or Legacy BIOS optical and VM boot without requiring Windows ADK.

On boot, `ProjectZeroWinPE.exe` is statically linked (`/MT`) against inbox WinPE libraries (`user32`, `gdi32`, `gdiplus`, `comdlg32`, `advapi32`, `shell32`, `ole32`), automatically detects UEFI vs Legacy BIOS firmware (`IsUefiFirmware`), partitions GPT or MBR accordingly (handling clean installs, existing MBR System partitions, and dual-boot/multi-boot installations by reusing an existing EFI System partition on the same or another GPT disk), supports split `install.swm` images for FAT32 USB sticks, configures `bcdboot` (`/f UEFI` or `/f BIOS`), supports `drvload.exe` driver loading, applies Windows with `dism.exe`, scales cleanly from `800x600` to `4K`, switches to the highest supported firmware display mode, and offers a one-click Standard Setup (`X:\sources\setup.exe`) fallback. On first boot, the 64-bit `.NET Framework 4.7.2` setup app (`ProjectZeroSetup.exe`) runs in software rendering mode (`RenderMode.SoftwareOnly`) so it works cleanly before GPU drivers load.

---

## Building from source

To compile Project Zero yourself, you need the [.NET 10 SDK](https://dotnet.microsoft.com/) for Windows Desktop, Visual Studio 2022+ Build Tools with Desktop C++ (only if recompiling `ProjectZeroWinPE.exe`), and the .NET Framework 4.7.2 Targeting Pack (only if recompiling `ProjectZeroSetup.exe`).

```powershell
# Run all automated tests
dotnet test "src\ZeroBuilder.sln" -c Release --nologo

# Rebuild Stage 2 first-boot setup (native x64 .NET Framework 4.7.2)
dotnet build "src\ZeroBuilder.Setup\ZeroBuilder.Setup.csproj" -c Release --nologo

# Publish the portable ZeroBuilder folder
dotnet publish "src\ZeroBuilder.UI\ZeroBuilder.UI.csproj" -c Release -r win-x64 --self-contained false -o "ZeroBuilder"
```

From an x64 Native Tools Command Prompt for Visual Studio, recompile the WinPE installer with:

```bat
cl /nologo /std:c++20 /O2 /MT /DUNICODE /D_UNICODE /EHsc ^
  src\ZeroBuilder.WinPE\main.cpp ^
  src\ZeroBuilder.WinPE\WinPEBackend.cpp ^
  src\ZeroBuilder.WinPE\WinPEUi.cpp ^
  /link /SUBSYSTEM:WINDOWS /OUT:Assets\Setup\ProjectZeroWinPE.exe ^
  user32.lib gdi32.lib gdiplus.lib comdlg32.lib advapi32.lib shell32.lib ole32.lib
```

### Repository layout

```text
Project Zero/
├── .github/workflows/   # Public CI build, test & tagged ZIP release workflow
├── Assets/Setup/        # Compiled WinPE + Setup executables and 3D artwork
├── catalog/             # Declarative release metadata & modification definitions (JSON)
├── CustomIcons/pack/    # 46 Titanium-Slate system icons (.ico) across Shell, Explorer, Edge shortcuts, Overlays & File Types
├── docs/screenshots/    # Verified application and installer screenshots
├── src/
│   ├── ZeroBuilder.Core/            # Domain models, rules, presets
│   ├── ZeroBuilder.Infrastructure/  # DISM, IMAPI2/oscdimg, WIM servicing, logging
│   ├── ZeroBuilder.Application/     # Orchestration, inspection, manifest export
│   ├── ZeroBuilder.UI/              # .NET 10 WPF desktop app
│   ├── ZeroBuilder.WinPE/           # Native C++20 Win32 + GDI+ boot installer
│   └── ZeroBuilder.Setup/           # .NET 4.7.2 WPF first-boot setup
├── tests/ZeroBuilder.Tests/         # xUnit test suite
├── wallpapers/                      # 4K default wallpapers
└── LICENSE                          # GNU General Public License v3.0
```

---

## Credits and legal notice

- Wallpapers in the optional online browser come from [ilyamiro/shell-wallpapers](https://github.com/ilyamiro/shell-wallpapers). Zero Builder fetches them on demand directly from GitHub only when you click the online collection option, and caches your selection locally for the ISO build.
- Project Zero is an independent open-source tool and is not affiliated with, sponsored by, or endorsed by Microsoft Corporation. Windows, Windows 11, Microsoft Store, and Microsoft Defender are trademarks of Microsoft Corporation. Users modify and install their own Windows media at their own risk.
- This repository contains source code, JSON definitions, original wallpapers, and original icons only. It does not distribute Windows ISOs, `boot.wim`, `install.wim`, Windows ADK binaries (`oscdimg.exe`, `imagex.exe`), or activation/licensing bypasses.
- Passing tests inside VirtualBox or Hyper-V does not guarantee compatibility with every laptop storage controller, firmware setup, or third-party kernel anti-cheat driver. Test generated ISOs in a virtual machine before wiping your main PC.
- Windows 11 Pro always retains baseline servicing and security telemetry (`DiagnosticData = Required`). Project Zero makes optional diagnostic settings transparent rather than claiming zero telemetry.
- This project is not affiliated with Google's security research team ([googleprojectzero.blogspot.com](https://googleprojectzero.blogspot.com/)).

---

<div align="center">
  <a href="https://ko-fi.com/soimulauriu">
    <img src="docs/assets/kofi-banner.jpg" alt="Support me on Ko-fi" width="320" />
  </a>
  <br /><br />
  <sub>Made by <strong>SoimulAuriu</strong> &middot; <a href="https://github.com/SoimulAuriu2/project-zero">Project Zero</a> &middot; <a href="https://github.com/SoimulAuriu2/project-zero-control">Project Zero Control</a> &middot; <a href="https://github.com/SoimulAuriu2/project-zero-aura">ZERO AURA</a> &middot; <a href="https://ko-fi.com/soimulauriu">Support on Ko-fi</a> &middot; Released under <a href="LICENSE">GPL-3.0</a></sub>
</div>
