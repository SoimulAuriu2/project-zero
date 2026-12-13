# Architecture — Zero Builder v0.1

## Layer Separation

1. **`ZeroBuilder.Core`** (Pure domain, zero OS/UI dependencies)
   - Domain models (`IsoModels`, `InventoryModels`, `ModificationModels`, `ReleaseModels`, `BuildConfigModels`).
   - `ProtectedComponentGuard`: Hard-blocks Category C and essential Windows identifiers from approval regardless of catalog or user config tampering.
   - `ModificationMatcher`: Matches live DISM inventory against declarative JSON rules, surfaces unclassified AppX packages honestly, and leaves experimental/offline policies unapproved by default.
   - `ReleaseEvaluator`: Evaluates Windows 11 edition/architecture (`Pro x64`) and build servicing status.

2. **`ZeroBuilder.Infrastructure`** (OS & I/O adapters)
   - `PortablePathResolver`: Locates `AppRoot` dynamically (deployed folder or source repository root) and resolves output targets safely without overwriting the source ISO.
   - `IsoMounter`: Mounts/dismounts ISOs read-only via PowerShell `Mount-DiskImage` using `-EncodedCommand` for path-with-spaces safety.
   - `DismRunner` & `DismOutputParser`: Runs `C:\Windows\System32\Dism.exe /English`, detects exit code `740` (elevation required), exports `install.esd` to cached `install.wim` when needed, mounts `/ReadOnly`, and guarantees `/Unmount-Image /Discard` on cleanup.
   - `HostPreflightInspector`: Checks elevation, free disk space on the work drive, host physical/available RAM, DISM availability, ADK `oscdimg.exe` availability, and orphaned WIM mounts.
   - `StructuredLogger`: Writes timestamped `.log` and `.jsonl` logs and broadcasts events to the UI.

3. **`ZeroBuilder.Application`** (Use-case orchestration)
   - `InspectionOrchestrator`: Coordinates preflight checks, 2-stage ISO metadata inspection, and elevated read-only deep inventory.
   - `ReportAndConfigExporter`: Produces reproducible `build-config.json` profiles (re-applying `ProtectedComponentGuard` on load) and Markdown + JSON modification reports.

4. **`ZeroBuilder.UI`** (WPF MVVM Desktop Application)
   - Pure native dark neutral theme (`Themes/DarkTheme.xaml`), no third-party UI dependencies.
   - Preserves the selected ISO path across UAC self-elevation via `--iso "<path>"`.

## Two-Stage Read-Only Inspection Pipeline

1. **Stage 1 (ISO Metadata):** Computes optional SHA-256, mounts the ISO read-only, detects `sources\install.wim` or `sources\install.esd` plus BIOS/UEFI boot files, and queries `DISM /Get-WimInfo`.
2. **Stage 2 (Deep Inventory — Elevated):** If the source is `install.esd`, exports only the selected edition index to `<WorkDir>\cache\<hashOrSize>_idx<N>\install.wim` (`/Compress:fast`) because DISM cannot mount `.esd` images. Mounts the `.wim` with `/ReadOnly`, extracts AppX/Features/Capabilities/Packages, and always discards on unmount.
