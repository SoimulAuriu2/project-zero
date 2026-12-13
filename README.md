<div align="center">

<img src="docs/assets/logo.svg" alt="Project Zero" width="68" height="68" />

# PROJECT ZERO

**Windows, without the unnecessary.**

An approval-based Windows 11 Pro x64 customization and ISO builder built on native Microsoft servicing, paired with a clean two-stage installer.

<p>
  <img src="https://img.shields.io/badge/Target-Windows_11_Pro_x64-18181B?style=flat-square&labelColor=111116" alt="Windows 11 Pro x64" />
  <img src="https://img.shields.io/badge/Stack-.NET_10_%C2%B7_C%2B%2B20-5B46D9?style=flat-square&labelColor=111116" alt=".NET 10 and C++20" />
  <img src="https://img.shields.io/badge/Protected-Defender_%C2%B7_Update_%C2%B7_Store-1F6F50?style=flat-square&labelColor=111116" alt="Defender, Update, Store Protected" />
</p>

<p>
  <a href="#screenshots">Screenshots</a> &nbsp;&middot;&nbsp;
  <a href="#philosophy--protections">Safety &amp; Protections</a> &nbsp;&middot;&nbsp;
  <a href="#how-it-works">How It Works</a> &nbsp;&middot;&nbsp;
  <a href="#quick-start">Quick Start</a> &nbsp;&middot;&nbsp;
  <a href="#building-from-source">Build from Source</a> &nbsp;&middot;&nbsp;
  <a href="#known-scope--limitations">Limitations</a>
</p>

</div>

---

Zero Builder inspects an official Windows 11 ISO without altering the original file, presents every removable app and policy toggle with its risks and reversibility, builds a bootable UEFI ISO in minutes, and replaces the stock setup screens with a cohesive dark-to-daylight install flow.

## Screenshots

<p align="center">
  <img src="docs/screenshots/zerobuilder-review.png" alt="Zero Builder Review and Build" width="880" />
</p>

<table>
  <tr>
    <td width="50%">
      <img src="docs/screenshots/zerobuilder-style.png" alt="Zero Builder Style and Account Defaults" />
      <br />
      <sub><strong>Style &amp; Account Defaults</strong> &mdash; Out-of-the-box theme, 4K wallpapers, taskbar layout, and Carbon icon pack.</sub>
    </td>
    <td width="50%">
      <img src="docs/screenshots/winpe-drive.png" alt="Project Zero WinPE Drive Installer" />
      <br />
      <sub><strong>Stage 1: Boot Installer (WinPE)</strong> &mdash; Native C++20 installer with automatic UEFI GPT partitioning (EFI, Windows, Recovery).</sub>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/screenshots/setup-region.png" alt="Project Zero First-Boot Region Setup" />
      <br />
      <sub><strong>Stage 2: First-Boot Setup</strong> &mdash; Compiled WPF OOBE for region, timezone, and physical keyboard layout.</sub>
    </td>
    <td width="50%">
      <img src="docs/screenshots/setup-account.png" alt="Project Zero Local Account Creation" />
      <br />
      <sub><strong>Local Account &amp; PC Name</strong> &mdash; Create an offline administrator account and set your device name without a Microsoft login.</sub>
    </td>
  </tr>
</table>

---

## Philosophy & Protections

Project Zero prioritizes compatibility, security, and stability ahead of cosmetic minimalism. Modifications are grouped declaratively in `catalog/modifications/` and require explicit approval before anything enters a build.

| Category | Scope | Behavior |
| :--- | :--- | :--- |
| **Protected (Category C)** | Microsoft Defender, Windows Update, Microsoft Store, Windows Security, WinRE Recovery, Networking, Audio/USB, DirectX, .NET / VC++ runtimes | **Hard-locked.** Cannot be unchecked or stripped during build or setup. |
| **Safe Candidates (Category A)** | Consumer promo apps (Clipchamp, News, Solitaire, Teams consumer, Outlook PWA, Xbox optional overlays) | **User-approved.** Individually toggleable with expected impact noted. |
| **Optional Policies (Category B)** | Diagnostic level (`Required`), Advertising ID, Game DVR background capture, Windows Consumer Features, Widgets/Chat buttons | **Off by default** or preset-driven; reversible inside Windows Settings. |
| **Style & Setup Options** | Dark theme, 4K wallpapers, 29-icon Carbon pack (including Settings), Clipboard History, daily Storage Sense, single-edition ISO trim, `LabConfig` hardware bypass | Applied deterministically on first sign-in without breaking servicing. |

---

## How It Works

1. **Inspect (`ZeroBuilder.exe`)**: Mounts the official Microsoft Windows 11 ISO read-only (and computes SHA-256) to enumerate all `install.wim` / `install.esd` editions, build number, and provisioned packages.
2. **Customize & Approve**: Review apps, privacy policies, out-of-the-box appearance, optional single-edition trim (`/Compress:max`), and optional Rufus/Tiny11-style `LabConfig` checks (`TPM`, `Secure Boot`, `RAM`, `CPU`, `Storage`).
3. **Service & Package**:
   - **Fast ISO (~1&ndash;2 min, ~15 MB temp)**: Generates `autounattend.xml` + `setup-plan.json`, injects `ProjectZeroWinPE.exe` into `boot.wim`, stages `ProjectZeroSetup.exe` under `sources\$OEM$`, and streams a clean UDF 1.02 UEFI ISO via 64-bit Win32 `SHCreateStreamOnFileEx` + `IMAPI2FS` (supports WIM files > 4 GB without truncation).
   - **Full Offline WIM + ISO**: Performs full offline DISM package removal before writing the output ISO alongside `build-manifest.json` and SHA-256 checksum.
4. **Stage 1 &mdash; USB Boot (`ProjectZeroWinPE.exe`)**: Pure Win32 + GDI+ binary statically linked (`/MT`) against inbox WinPE DLLs only. Supports edition selection, inline partition sizing (`EFI 260 MB + MSR 16 MB + Windows + Recovery 700 MB`), `Load driver` (`drvload.exe`), `dism.exe` image deployment, `bcdboot`, and `Standard Setup` fallback.
5. **Stage 2 &mdash; First Boot (`ProjectZeroSetup.exe`)**: Lightweight `.NET Framework 4.7.2` WPF flow triggered via `<FirstLogonCommands>` for region, keyboard, local account & PC name (`ProjectZero` default), everyday productivity defaults, wallpaper, and icon pack application.

---

## Quick Start

### Using the Portable Release (`ZeroBuilder/`)

1. Download or prepare an **official Microsoft Windows 11 x64 ISO**.
2. Extract or open the `ZeroBuilder\` folder and launch `ZeroBuilder.exe` (accept the UAC Administrator prompt required for DISM and ISO mounting).
3. Select your ISO, pick **Windows 11 Pro**, choose your apps/privacy/style preferences, and click **Build custom ISO**.
4. Flash the generated `ProjectZero_*.iso` to a USB drive or test it in VirtualBox / Hyper-V. The original source ISO is never modified.

> **Requirements:** Windows 11 x64 host, Administrator privileges during build, and enough free disk space for the output ISO (~6&ndash;8 GB with single-edition trim, or more in Full Offline WIM mode). Windows ADK is optional; UEFI ISO generation uses built-in Windows IMAPI2 out of the box.

---

## Building from Source

**Prerequisites**
- [.NET 10 SDK](https://dotnet.microsoft.com/) (Desktop Runtime / WPF)
- Visual Studio 2022+ Build Tools with **Desktop development with C++** (required only to recompile `ProjectZeroWinPE.exe`)
- **.NET Framework 4.7.2 Targeting Pack** (required only to recompile `ProjectZeroSetup.exe`)

```powershell
# Run the test suite
dotnet test "src\ZeroBuilder.sln" -c Release --nologo

# Build the portable ZeroBuilder app
dotnet publish "src\ZeroBuilder.UI\ZeroBuilder.UI.csproj" -c Release -o "ZeroBuilder"

# Recompile Stage 2 First-Boot Setup (.NET Framework 4.7.2)
dotnet build "src\ZeroBuilder.Setup\ZeroBuilder.Setup.csproj" -c Release --nologo
```

To recompile the native WinPE installer from a Developer Command Prompt (x64):

```bat
cl /nologo /std:c++20 /O2 /MT /DUNICODE /D_UNICODE /EHsc ^
  src\ZeroBuilder.WinPE\src\main.cpp ^
  src\ZeroBuilder.WinPE\src\WinPEBackend.cpp ^
  src\ZeroBuilder.WinPE\src\WinPEUi.cpp ^
  /link /SUBSYSTEM:WINDOWS /OUT:Assets\Setup\ProjectZeroWinPE.exe ^
  user32.lib gdi32.lib gdiplus.lib comdlg32.lib shell32.lib ole32.lib
```

### Repository Structure

```text
Project Zero/
├── Assets/Setup/        # Compiled WinPE + Setup binaries and studio 3D artworks
├── catalog/             # Declarative release metadata & modification definitions (JSON)
├── CustomIcons/pack/    # 29 Carbon system icons (.ico) including Settings
├── docs/screenshots/    # Verified application and installer screenshots
├── src/
│   ├── ZeroBuilder.Core/            # Domain models and contracts
│   ├── ZeroBuilder.Infrastructure/  # DISM, IMAPI2/oscdimg, WIM servicing, logging
│   ├── ZeroBuilder.Application/     # Orchestration, inspection, manifest generation
│   ├── ZeroBuilder.UI/              # .NET 10 WPF desktop interface
│   ├── ZeroBuilder.WinPE/           # Native C++20 Win32 + GDI+ boot installer
│   └── ZeroBuilder.Setup/           # .NET 4.7.2 WPF first-boot setup
├── tests/ZeroBuilder.Tests/         # xUnit automated test suite (35 tests)
└── wallpapers/                      # 4K default wallpapers
```

---

## Known Scope & Limitations

- **Virtual machine vs hardware compatibility**: Successful VM validation does not guarantee compatibility with every motherboard, storage controller, or anti-cheat driver. Test custom ISOs in a VM before deploying to a primary machine.
- **Telemetry transparency**: Windows 11 Pro enforces baseline servicing and security telemetry (`DiagnosticData = Required`). Project Zero documents what is configurable instead of claiming "zero telemetry."
- **Licensing & binaries**: Zero Builder requires user-supplied official Microsoft media, never bypasses Windows activation, and never redistributes Microsoft binaries independently.
- **Working name**: *Project Zero* is the working project name; note the existing [Google Project Zero](https://googleprojectzero.blogspot.com/) security research team before any public brand distribution.
