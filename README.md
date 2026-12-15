<div align="center">

<img src="docs/assets/logo.svg" alt="Project Zero" width="68" height="68" />

# Project Zero: Windows 11 ISO Customizer

Windows, without the unnecessary.

An approval-based Windows 11 Pro x64 ISO builder paired with a clean two-stage installer, with zero ADK required.

<p>
  <img src="https://img.shields.io/badge/Target-Windows_11_Pro_x64-18181B?style=flat-square&labelColor=111116" alt="Windows 11 Pro x64" />
  <img src="https://img.shields.io/badge/Stack-.NET_10_%C2%B7_C%2B%2B20-5B46D9?style=flat-square&labelColor=111116" alt=".NET 10 and C++20" />
  <img src="https://img.shields.io/badge/Protected-Defender_%C2%B7_Update_%C2%B7_Store-1F6F50?style=flat-square&labelColor=111116" alt="Defender, Update, Store Protected" />
  <img src="https://img.shields.io/badge/License-GPL--3.0-2B2B36?style=flat-square&labelColor=111116" alt="GPL-3.0 License" />
</p>

<p>
  <a href="#screenshots">Screenshots</a> &nbsp;&middot;&nbsp;
  <a href="#safety-and-protections">Safety</a> &nbsp;&middot;&nbsp;
  <a href="#how-it-works">How it works</a> &nbsp;&middot;&nbsp;
  <a href="#quick-start">Quick start</a> &nbsp;&middot;&nbsp;
  <a href="#building-from-source">Build</a> &nbsp;&middot;&nbsp;
  <a href="#limitations-and-legal-notice">Legal &amp; scope</a>
</p>

</div>

---

Most Windows debloaters make two awkward demands: either download a multi-gigabyte Windows ADK first, or let a script silently delete components until Microsoft Store, Windows Update, or Xbox services stop working.

Zero Builder works from an official Microsoft Windows 11 ISO you provide locally, leaves your source ISO untouched, lets you review every app and policy change before building, and writes a bootable UEFI ISO using Windows' built-in IMAPI2 engine. No Windows ADK download or third-party ISO packager is needed.

## Screenshots

<p align="center">
  <img src="docs/screenshots/zerobuilder-review.png" alt="Zero Builder Review and Build" width="880" />
</p>

<table>
  <tr>
    <td width="50%">
      <img src="docs/screenshots/zerobuilder-style.png" alt="Zero Builder Style and Account Defaults" />
      <br />
      <sub><strong>Style and account defaults.</strong> Configure dark mode, 4K wallpapers, taskbar layout, and the Titanium-Slate icon pack before building.</sub>
    </td>
    <td width="50%">
      <img src="docs/screenshots/winpe-drive.png" alt="Project Zero WinPE Drive Installer" />
      <br />
      <sub><strong>Stage 1: Boot installer (WinPE).</strong> Native C++20 setup with inline partition sizing and automatic UEFI GPT layout (EFI, Windows, Recovery).</sub>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/screenshots/setup-region.png" alt="Project Zero First-Boot Region Setup" />
      <br />
      <sub><strong>Stage 2: First-boot setup.</strong> Compiled WPF setup for region, timezone, and keyboard layout without Microsoft's default OOBE prompts.</sub>
    </td>
    <td width="50%">
      <img src="docs/screenshots/setup-account.png" alt="Project Zero Local Account Creation" />
      <br />
      <sub><strong>Local account and PC name.</strong> Set up an offline administrator account and computer name on first boot.</sub>
    </td>
  </tr>
</table>

<p align="center">
  <img src="docs/screenshots/icons-titanium-slate.png" alt="45 Custom Titanium-Slate System Icons" width="820" />
  <br />
  <sub><strong>45 Titanium-Slate system icons.</strong> High-contrast taskbar File Explorer, Home, Gallery, UAC and Shortcut overlays, Printer, hardware dial Control Panel, drives, and file types embedded at 16, 24, 32, 48, 64, 128, and 256 px.</sub>
</p>

---

## Safety and protections

Modifications live in declarative JSON files under `catalog/modifications/` and require approval before entering a build.

| Category | Scope | Behavior |
| :--- | :--- | :--- |
| **Protected (Category C)** | Microsoft Defender, Windows Update, Microsoft Store, Windows Security, WinRE recovery, networking, audio/USB, DirectX, .NET and VC++ runtimes | Hard-locked. Cannot be unchecked or removed during build or setup. |
| **Safe candidates (Category A)** | Consumer promo apps (Clipchamp, News, Solitaire, consumer Teams, Outlook web app, Copilot, OneDrive) | User-approved. Each item lists expected impact and how to reinstall it later. |
| **Optional policies (Category B)** | Diagnostic level (`Required`), Advertising ID, Edge background/startup boost off, Game DVR capture, Consumer Features, Widgets and Chat buttons | Disabled by default or applied via presets; reversible inside Windows Settings. |
| **Style and setup options** | Dark theme, 4K wallpapers, 45-icon Titanium-Slate pack (Taskbar File Explorer, Explorer sidebar, Overlays, Control Panel, Settings, Drives, PDF/Web/Media/Script ProgIDs), Clipboard History, daily Storage Sense, single-edition ISO trim, `LabConfig` hardware bypass | Applied non-destructively on first sign-in. |

### Non-destructive icon pack and one-click restore

The 45 original Titanium-Slate `.ico` assets under `CustomIcons/pack/` are applied via Explorer CLSID registry overrides, `Shell Icons`, `ms-settings\DefaultIcon`, `File Explorer.lnk` shortcut updates, `desktop.ini` files, and safe file-type ProgIDs. Core Windows binaries such as `imageres.dll` and `shell32.dll` are never patched on disk, so running `sfc /scannow` or installing cumulative Windows Updates will not corrupt system files. Every built system also includes `C:\Windows\Setup\ProjectZero\Restore-Defaults.ps1` to revert icons or optional policies back to stock Windows 11 in one click.

---

## How it works

1. **Inspect (`ZeroBuilder.exe`)**: Mounts your official Microsoft Windows 11 ISO read-only and reads `install.wim` or `install.esd` edition indexes, build metadata, and provisioned packages.
2. **Select and approve**: Pick Windows 11 Pro (or another edition), toggle apps and privacy policies, choose out-of-the-box style options, and optionally enable single-edition trimming (`/Compress:max`) or `LabConfig` checks (`TPM`, `Secure Boot`, `RAM`, `CPU`, `Storage`).
3. **Build the ISO (~15 MB temp)**: Generates `autounattend.xml` and `setup-plan.json`, injects `ProjectZeroWinPE.exe` into `boot.wim`, copies `ProjectZeroSetup.exe` under `sources\$OEM$`, and streams a UDF 1.02 UEFI ISO directly with Windows' built-in `IMAPI2FS` COM API and 64-bit `SHCreateStreamOnFileEx` (no third-party `fastiso` binaries needed; handles WIM files above 4 GB without truncation).
4. **Stage 1, USB boot (`ProjectZeroWinPE.exe`)**: Pure C++20 Win32 and GDI+ binary statically linked (`/MT`) against inbox WinPE DLLs (`user32`, `gdi32`, `gdiplus`, `comdlg32`, `advapi32`, `shell32`, `ole32`). Handles edition selection, partitioning, `Load driver` (`drvload.exe`), `dism.exe` deployment, offline AppX cleanup, `bcdboot`, and includes a one-click `Standard Setup` (`X:\sources\setup.exe`) fallback.
5. **Stage 2, First boot (`ProjectZeroSetup.exe`)**: Native 64-bit `.NET Framework 4.7.2` WPF app rendered in software mode (`RenderMode.SoftwareOnly`) so it runs reliably on virtual machines and fresh installs before GPU drivers load.

---

## Quick start

No compilation is needed to use Zero Builder.

1. Download `ZeroBuilder-win-x64.zip` from the latest [GitHub Release](https://github.com/SoimulAuriu2/project-zero/releases) and extract it anywhere (self-contained build, no separate `.NET` or Windows ADK download required).
2. Download an official Microsoft Windows 11 x64 ISO from Microsoft.
3. Right-click `ZeroBuilder.exe` and choose **Run as administrator** (elevation is required by Windows DISM and ISO mounting).
4. Pick your ISO, review apps and preferences, and click **Build custom ISO**.
5. Flash the output ISO to USB (for example with Rufus) or attach it to a VM. Your original ISO stays untouched.

> Requires Windows 11 x64, Administrator rights, and ~6 to 8 GB of free space for the output ISO (more when keeping all 11 editions in Full Offline WIM mode).

---

## Building from source

**Prerequisites**
- [.NET 10 SDK](https://dotnet.microsoft.com/) (Windows Desktop Runtime / WPF)
- Visual Studio 2022+ Build Tools with Desktop C++ (only needed to recompile `ProjectZeroWinPE.exe`)
- .NET Framework 4.7.2 Targeting Pack (only needed to recompile `ProjectZeroSetup.exe`)

```powershell
# Run the automated test suite
dotnet test "src\ZeroBuilder.sln" -c Release --nologo

# Recompile Stage 2 First-Boot Setup (native x64 .NET Framework 4.7.2)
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
  user32.lib gdi32.lib gdiplus.lib comdlg32.lib shell32.lib ole32.lib
```

### Repository layout

```text
Project Zero/
├── .github/workflows/   # Public CI build, test & tagged ZIP release workflow
├── Assets/Setup/        # Compiled WinPE + Setup executables and 3D artwork
├── catalog/             # Declarative release metadata & modification definitions (JSON)
├── CustomIcons/pack/    # 45 Titanium-Slate system icons (.ico) across Shell, Explorer, Overlays & File Types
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

## Limitations and legal notice

- **Independent project disclaimer**: Project Zero is an independent, open-source project and is not affiliated with, sponsored by, or endorsed by Microsoft Corporation. Windows, Windows 11, Microsoft Store, and Microsoft Defender are trademarks of Microsoft Corporation. Users modify and install their own Windows images at their own risk.
- **No Microsoft binaries or activation bypasses**: This repository contains source code, JSON definitions, original wallpapers, and original icons only. It does not distribute Windows ISOs, `boot.wim`, `install.wim`, Windows ADK files (`oscdimg.exe`, `imagex.exe`), or licensing/activation bypass tools.
- **Compatibility scope**: Passing tests in VirtualBox or Hyper-V does not guarantee compatibility with every storage controller, OEM firmware, or third-party kernel anti-cheat driver. Test generated media in a VM first.
- **Telemetry behavior**: Windows 11 Pro enforces baseline servicing and security telemetry (`DiagnosticData = Required`). Project Zero documents configurable settings rather than claiming zero telemetry.
- **Working name note**: *Project Zero* is also the name of Google's security research team ([googleprojectzero.blogspot.com](https://googleprojectzero.blogspot.com/)); keep the full subtitle (*Project Zero: Windows 11 ISO Customizer*) clear in public listings.

---

<div align="center">
  <sub>Made by <strong>SoimulAuriu</strong> &middot; <a href="https://github.com/SoimulAuriu2/project-zero">github.com/SoimulAuriu2/project-zero</a> &middot; Released under <a href="LICENSE">GPL-3.0</a></sub>
</div>
