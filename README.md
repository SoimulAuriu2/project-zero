# PROJECT ZERO — Zero Builder (v0.1.0)

**Windows, without the unnecessary.**

PROJECT ZERO is a reproducible, approval-based Windows 11 Pro x64 customization and ISO-generation project built on supported Microsoft servicing mechanisms (DISM, Windows Setup, and Windows ADK).

## Milestone 1 Scope (`Zero Builder v0.1`)

`Zero Builder v0.1` is strictly **read-only**:
- Inspects an official user-supplied Windows 11 ISO without modifying it.
- Detects editions, architecture, build number, and servicing status against official release metadata.
- Runs read-only DISM inventory (Provisioned AppX packages, Optional Features, Capabilities, Packages), exporting `.esd` to a cached working `.wim` on the configurable work directory when needed.
- Matches discovered components against declarative JSON modification catalogs (Category A Safe, Category B Optional, Category C Protected).
- Lets the user inspect risks/reversibility and individually approve or reject modifications while hard-locking Category C components (Defender, Windows Update, Microsoft Store, Recovery, Core Frameworks).
- Exports reproducible build configuration JSON and detailed modification reports (Markdown + JSON) either alongside the source ISO or in the portable `output\` folder.

## Portable Directory Layout

Zero Builder resolves `catalog\`, `work\`, `logs\`, and `output\` relative to the application root so it can run from any directory on any Windows 11 PC:

```text
Project Zero\
├── catalog\         # Declarative release and modification JSON catalogs
├── docs\            # Architecture, known issues, and supported Windows references
├── src\             # ZeroBuilder.sln (.NET 10 / WPF)
├── tests\           # xUnit automated test suite
├── wallpapers\      # Visual assets (placeholder JPEGs in v0.1)
├── work\            # [gitignored] ESD-to-WIM cache & read-only mount points
├── logs\            # [gitignored] Structured session logs (.log + .jsonl)
└── output\          # [gitignored] Default portable export directory
```

## Build, Test, and Run

Requirements: `.NET 10 SDK` (Windows Desktop Runtime) and Windows 11 (`DISM`).

```powershell
dotnet build "src\ZeroBuilder.sln" -c Debug
dotnet test "src\ZeroBuilder.sln" -c Debug
dotnet run --project "src\ZeroBuilder.UI\ZeroBuilder.UI.csproj"
```

> **Note:** Reading WIM/ESD metadata and mounting Windows images with DISM requires Administrator privileges. Zero Builder can launch unelevated to review catalogs/reports and provides a **Restart as Administrator** action that preserves your selected ISO.
