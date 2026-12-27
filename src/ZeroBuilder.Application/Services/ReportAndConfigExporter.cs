using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;

namespace ZeroBuilder.Application.Services;

/// <summary>
/// Exports and reloads reproducible build configurations and generates human/machine-readable
/// modification reports without touching the source ISO.
/// </summary>
public sealed class ReportAndConfigExporter
{
    public const string CurrentSchemaVersion = "1.0";
    public const string ShareablePresetSchemaVersion = "1.5";
    public const string BuilderVersion = "1.5.13";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PortablePathResolver _paths;
    private readonly StructuredLogger _logger;

    public ReportAndConfigExporter(PortablePathResolver paths, StructuredLogger logger)
    {
        _paths = paths;
        _logger = logger;
    }

    public static string BuildPlannedOutputIsoFileName(
        string sourceIsoFileName,
        WindowsEditionInfo? edition = null,
        ServicingCheckResult? servicing = null)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd");
        if (edition is not null)
        {
            var release = servicing?.DetectedDisplayVersion;
            if (string.IsNullOrWhiteSpace(release)
                || release.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                || release.StartsWith("Build ", StringComparison.OrdinalIgnoreCase))
            {
                release = edition.MajorBuild switch
                {
                    >= 26300 and < 26400 => "26H2",
                    >= 26200 and < 26300 => "25H2",
                    >= 26100 and < 26200 => "24H2",
                    >= 22631 and < 26100 => "23H2",
                    >= 22621 and < 22631 => "22H2",
                    _ => string.Empty
                };
            }

            var shortEdition = SanitizeToken(edition.Name
                .Replace("Windows 11 ", "", StringComparison.OrdinalIgnoreCase)
                .Replace("Windows ", "", StringComparison.OrdinalIgnoreCase));
            var arch = SanitizeToken(edition.Architecture);
            var buildPart = edition.MajorBuild > 0 ? edition.MajorBuild.ToString() : string.Empty;

            var parts = new List<string> { "ProjectZero", "Windows11" };
            if (!string.IsNullOrWhiteSpace(release)) parts.Add(SanitizeToken(release));
            if (!string.IsNullOrWhiteSpace(shortEdition)) parts.Add(shortEdition);
            if (!string.IsNullOrWhiteSpace(arch) && !arch.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) parts.Add(arch);
            if (!string.IsNullOrWhiteSpace(buildPart)) parts.Add(buildPart);
            parts.Add(stamp);

            return string.Join("_", parts) + ".iso";
        }

        var baseName = Path.GetFileNameWithoutExtension(sourceIsoFileName);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "Windows11";
        }
        return $"ProjectZero_{SanitizeToken(baseName)}_{stamp}.iso";
    }

    private static string SanitizeToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var chars = raw.Trim().Replace(' ', '_')
            .Where(c => char.IsLetterOrDigit(c) || c is '_' or '-')
            .ToArray();
        return new string(chars).Trim('_');
    }

    public BuildProfileConfig CreateConfig(
        IsoInspectionSummary iso,
        WindowsEditionInfo edition,
        IReadOnlyList<EvaluatedModification> evaluated,
        OutputPathMode outputMode,
        string workDirectory,
        string catalogVersion,
        StyleAndOobeSettings? styleAndOobe = null)
    {
        var decisions = evaluated
            .Select(e => new ApprovalDecision(
                ModificationId: e.Definition.Id,
                Name: e.Definition.Name,
                Category: e.Definition.Category,
                Approved: !e.IsLocked && !ProtectedComponentGuard.IsLocked(e.Definition) && e.IsApproved,
                Locked: e.IsLocked || ProtectedComponentGuard.IsLocked(e.Definition),
                DetectedInImage: e.DetectedInImage,
                MatchedImageItems: e.MatchedImageItems))
            .ToList();

        return new BuildProfileConfig(
            SchemaVersion: CurrentSchemaVersion,
            BuilderVersion: BuilderVersion,
            CreatedUtc: DateTimeOffset.UtcNow,
            SourceIsoFileName: iso.IsoFileName,
            SourceIsoSha256: iso.Sha256Hash,
            SelectedEditionIndex: edition.Index,
            SelectedEditionName: edition.Name,
            WindowsVersion: edition.Version,
            Architecture: edition.Architecture,
            OutputPathMode: outputMode,
            PlannedOutputIsoFileName: BuildPlannedOutputIsoFileName(iso.IsoFileName, edition),
            WorkDirectory: workDirectory,
            CatalogVersion: catalogVersion,
            Decisions: decisions,
            StyleAndOobe: styleAndOobe);
    }

    public async Task<string> ExportConfigJsonAsync(
        BuildProfileConfig config,
        string outputDirectory,
        string? sourceIsoPath)
    {
        Directory.CreateDirectory(outputDirectory);
        var baseName = Path.GetFileNameWithoutExtension(config.SourceIsoFileName);
        var targetPath = _paths.BuildNonOverwritingFilePath(
            outputDirectory,
            $"{baseName}_project-zero-config",
            ".json",
            sourceIsoPath);

        var json = JsonSerializer.Serialize(config, JsonOptions);
        await File.WriteAllTextAsync(targetPath, json, Encoding.UTF8).ConfigureAwait(false);
        _logger.Info("Export", $"Exported build configuration to '{targetPath}'.");
        return targetPath;
    }

    public async Task<BuildProfileConfig> LoadConfigJsonAsync(
        string configPath,
        IReadOnlyList<ModificationDefinition> catalog)
    {
        var json = await File.ReadAllTextAsync(configPath, Encoding.UTF8).ConfigureAwait(false);
        json = json.Replace("\"PreconfiguredLocalAccount\"", "\"ProjectZeroFirstBootSetup\"");
        var raw = JsonSerializer.Deserialize<BuildProfileConfig>(json, JsonOptions)
            ?? throw new InvalidDataException($"Could not parse build config '{configPath}'.");

        if (raw.Decisions is null)
        {
            throw new InvalidDataException($"Build config '{configPath}' is missing required 'decisions' array.");
        }

        var catalogById = catalog.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);

        var sanitizedDecisions = raw.Decisions
            .Where(d => d is not null && !string.IsNullOrWhiteSpace(d.ModificationId))
            .Select(d =>
            {
                var isLocked = d.Locked ||
                               d.Category == ModificationCategory.C_Protected ||
                               (catalogById.TryGetValue(d.ModificationId, out var def)
                                   ? ProtectedComponentGuard.IsLocked(def)
                                   : (ProtectedComponentGuard.IsProtectedIdentifier(d.Name) || ProtectedComponentGuard.IsProtectedIdentifier(d.ModificationId)));

                return d with
                {
                    Locked = isLocked,
                    Approved = !isLocked && d.Approved
                };
            })
            .ToList();

        StyleAndOobeSettings? sanitizedStyle = raw.StyleAndOobe;
        if (sanitizedStyle is not null)
        {
            var cleanApps = WingetAppCatalog.SanitizeIds(sanitizedStyle.PreselectedWingetApps);
            var cleanPins = WingetAppCatalog.SanitizePinnedVersions(sanitizedStyle.PinnedWingetVersions, cleanApps);
            bool driverIsUnc = IsUncPath(sanitizedStyle.DriverFolderPath);
            bool wallIsUnc = IsUncPath(sanitizedStyle.CustomWallpaperPath);
            if (driverIsUnc)
            {
                _logger.Warning("Config", $"Rejected UNC driver folder path '{sanitizedStyle.DriverFolderPath}' from config '{configPath}'.");
            }
            if (wallIsUnc)
            {
                _logger.Warning("Config", $"Rejected UNC custom wallpaper path '{sanitizedStyle.CustomWallpaperPath}' from config '{configPath}'.");
            }
            sanitizedStyle = sanitizedStyle with
            {
                DriverFolderPath = driverIsUnc ? null : sanitizedStyle.DriverFolderPath,
                CustomWallpaperPath = wallIsUnc ? null : sanitizedStyle.CustomWallpaperPath,
                WallpaperChoice = wallIsUnc && sanitizedStyle.WallpaperChoice == WallpaperChoice.Custom ? WallpaperChoice.Wallpaper1 : sanitizedStyle.WallpaperChoice,
                PreselectedWingetApps = cleanApps,
                PinnedWingetVersions = cleanPins
            };
        }

        _logger.Info("Config", $"Loaded build config '{configPath}' ({sanitizedDecisions.Count} decisions, Category C locks enforced).");
        return raw with { Decisions = sanitizedDecisions, StyleAndOobe = sanitizedStyle };
    }

    private static bool IsUncPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) && (path.TrimStart().StartsWith(@"\\", StringComparison.Ordinal) || path.TrimStart().StartsWith("//", StringComparison.Ordinal));

    private static StyleAndOobeSettings? SanitizeImportedPresetStyle(StyleAndOobeSettings? style)
    {
        if (style is null) return null;
        var cleanApps = WingetAppCatalog.SanitizeIds(style.PreselectedWingetApps);
        var cleanPins = WingetAppCatalog.SanitizePinnedVersions(style.PinnedWingetVersions, cleanApps);
        return style with
        {
            DriverFolderPath = null,
            CustomWallpaperPath = null,
            WallpaperChoice = style.WallpaperChoice == WallpaperChoice.Custom ? WallpaperChoice.Wallpaper1 : style.WallpaperChoice,
            PreselectedWingetApps = cleanApps,
            PinnedWingetVersions = cleanPins
        };
    }

    public ShareablePresetConfig CreateShareablePreset(
        string presetName,
        string description,
        IReadOnlyList<EvaluatedModification> evaluated,
        StyleAndOobeSettings style)
    {
        ArgumentNullException.ThrowIfNull(evaluated);
        var effective = style ?? new StyleAndOobeSettings();

        var approvedIds = evaluated
            .Where(e => e.IsApproved && !e.IsLocked && !ProtectedComponentGuard.IsLocked(e.Definition))
            .Select(e => e.Definition.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var cleanApps = WingetAppCatalog.SanitizeIds(effective.PreselectedWingetApps);
        var cleanPins = WingetAppCatalog.SanitizePinnedVersions(effective.PinnedWingetVersions, cleanApps);

        // Strip machine-local paths so presets are cleanly shareable across PCs
        var portableStyle = effective with
        {
            DriverFolderPath = null,
            CustomWallpaperPath = null,
            WallpaperChoice = effective.WallpaperChoice == WallpaperChoice.Custom
                ? WallpaperChoice.Wallpaper1
                : effective.WallpaperChoice,
            PreselectedWingetApps = cleanApps,
            PinnedWingetVersions = cleanPins
        };

        return new ShareablePresetConfig(
            SchemaVersion: ShareablePresetSchemaVersion,
            BuilderVersion: BuilderVersion,
            PresetName: string.IsNullOrWhiteSpace(presetName) ? "Custom Project Zero Preset" : presetName.Trim(),
            Description: description?.Trim() ?? string.Empty,
            CreatedUtc: DateTimeOffset.UtcNow,
            ApprovedModificationIds: approvedIds,
            StyleAndOobe: portableStyle);
    }

    public async Task<string> ExportPresetJsonAsync(ShareablePresetConfig preset, string targetFilePath)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var dir = Path.GetDirectoryName(Path.GetFullPath(targetFilePath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(preset, JsonOptions);
        await File.WriteAllTextAsync(targetFilePath, json, Utf8NoBom).ConfigureAwait(false);
        _logger.Info("Preset", $"Exported shareable v1.5 preset '{preset.PresetName}' to '{targetFilePath}'.");
        return targetFilePath;
    }

    public async Task<(IReadOnlyDictionary<string, bool> ApprovedMap, StyleAndOobeSettings? Style, OutputPathMode? OutputMode, string DisplayName, int BlockedProtectedCount)> LoadPresetOrConfigJsonAsync(
        string filePath,
        IReadOnlyList<ModificationDefinition> catalog)
    {
        var json = await File.ReadAllTextAsync(filePath, Encoding.UTF8).ConfigureAwait(false);
        json = json.Replace("\"PreconfiguredLocalAccount\"", "\"ProjectZeroFirstBootSetup\"");

        var catalogById = catalog.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var approvedMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        int blockedProtected = 0;

        if (root.TryGetProperty("approvedModificationIds", out _))
        {
            var preset = JsonSerializer.Deserialize<ShareablePresetConfig>(json, JsonOptions)
                ?? throw new InvalidDataException($"Could not parse preset '{filePath}'.");

            foreach (var def in catalog)
            {
                approvedMap[def.Id] = false;
            }

            foreach (var rawId in preset.ApprovedModificationIds ?? [])
            {
                if (string.IsNullOrWhiteSpace(rawId)) continue;
                var id = rawId.Trim();
                bool isProtected = catalogById.TryGetValue(id, out var def)
                    ? ProtectedComponentGuard.IsLocked(def)
                    : ProtectedComponentGuard.IsProtectedIdentifier(id);

                if (isProtected)
                {
                    blockedProtected++;
                    approvedMap[id] = false;
                    continue;
                }

                approvedMap[id] = true;
            }

            _logger.Info("Preset", $"Imported shareable preset '{preset.PresetName}' from '{filePath}' ({approvedMap.Count(kv => kv.Value)} enabled, {blockedProtected} protected blocked).");
            return (approvedMap, SanitizeImportedPresetStyle(preset.StyleAndOobe), null, preset.PresetName, blockedProtected);
        }

        var legacy = JsonSerializer.Deserialize<BuildProfileConfig>(json, JsonOptions)
            ?? throw new InvalidDataException($"Could not parse configuration '{filePath}'.");

        if (legacy.Decisions is null)
        {
            throw new InvalidDataException($"Configuration '{filePath}' is missing required 'decisions' array.");
        }

        foreach (var d in legacy.Decisions.Where(x => x is not null && !string.IsNullOrWhiteSpace(x.ModificationId)))
        {
            bool isProtected = d.Locked ||
                d.Category == ModificationCategory.C_Protected ||
                (catalogById.TryGetValue(d.ModificationId, out var def)
                    ? ProtectedComponentGuard.IsLocked(def)
                    : (ProtectedComponentGuard.IsProtectedIdentifier(d.Name) || ProtectedComponentGuard.IsProtectedIdentifier(d.ModificationId)));

            if (isProtected)
            {
                if (d.Approved) blockedProtected++;
                approvedMap[d.ModificationId] = false;
            }
            else
            {
                approvedMap[d.ModificationId] = d.Approved;
            }
        }

        _logger.Info("Config", $"Loaded legacy v1.0 config '{filePath}' ({approvedMap.Count} decisions, {blockedProtected} protected blocked).");
        return (approvedMap, SanitizeImportedPresetStyle(legacy.StyleAndOobe), legacy.OutputPathMode, Path.GetFileNameWithoutExtension(filePath), blockedProtected);
    }

    public async Task<(string MarkdownPath, string JsonPath)> ExportModificationReportAsync(
        IsoInspectionSummary iso,
        WindowsEditionInfo edition,
        ServicingCheckResult servicing,
        ImageInventory? inventory,
        IReadOnlyList<EvaluatedModification> evaluated,
        OutputPathMode outputMode,
        string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var baseName = Path.GetFileNameWithoutExtension(iso.IsoFileName);

        var mdPath = _paths.BuildNonOverwritingFilePath(
            outputDirectory,
            $"{baseName}_project-zero-report",
            ".md",
            iso.IsoPath);

        var jsonPath = _paths.BuildNonOverwritingFilePath(
            outputDirectory,
            $"{baseName}_project-zero-report",
            ".json",
            iso.IsoPath);

        var md = BuildMarkdownReport(iso, edition, servicing, inventory, evaluated, outputMode);
        await File.WriteAllTextAsync(mdPath, md, Encoding.UTF8).ConfigureAwait(false);

        var reportModel = new
        {
            GeneratedUtc = DateTimeOffset.UtcNow,
            BuilderVersion,
            BuildStage = "Project Zero Configuration & Modification Report",
            OutputPathMode = outputMode,
            SourceIso = iso,
            SelectedEdition = edition,
            ServicingCheck = servicing,
            InventorySummary = inventory is null ? null : new
            {
                inventory.CapturedUtc,
                inventory.WasReadOnlyMount,
                inventory.UsedCachedWimFromEsd,
                ProvisionedAppCount = inventory.ProvisionedApps.Count,
                FeatureCount = inventory.Features.Count,
                CapabilityCount = inventory.Capabilities.Count,
                PackageCount = inventory.Packages.Count,
                inventory.Notes
            },
            Modifications = evaluated.Select(e => new
            {
                e.Definition.Id,
                e.Definition.Name,
                e.Definition.Category,
                e.Definition.TargetType,
                e.Definition.ExecutionPhase,
                e.Definition.RiskLevel,
                e.Definition.Experimental,
                e.IsLocked,
                e.IsApproved,
                e.DetectedInImage,
                e.MatchedImageItems,
                e.StatusSummary,
                e.Definition.CurrentConfiguration,
                e.Definition.ProposedConfiguration,
                e.Definition.TechnicalExplanation,
                e.Definition.ExpectedBenefit,
                e.Definition.CompatibilityRisks,
                e.Definition.Reversibility,
                e.Definition.TestingRequirements,
                e.Definition.MicrosoftDocsUrl
            })
        };

        var json = JsonSerializer.Serialize(reportModel, JsonOptions);
        await File.WriteAllTextAsync(jsonPath, json, Encoding.UTF8).ConfigureAwait(false);

        _logger.Info("Export", $"Exported modification reports: '{mdPath}' and '{jsonPath}'.");
        return (mdPath, jsonPath);
    }

    private static string BuildMarkdownReport(
        IsoInspectionSummary iso,
        WindowsEditionInfo edition,
        ServicingCheckResult servicing,
        ImageInventory? inventory,
        IReadOnlyList<EvaluatedModification> evaluated,
        OutputPathMode outputMode)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# PROJECT ZERO — Modification & Inspection Report");
        sb.AppendLine();
        sb.AppendLine($"- **Generated (UTC):** {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"- **Zero Builder Version:** {BuilderVersion}");
        sb.AppendLine($"- **Source ISO:** `{iso.IsoFileName}` ({iso.IsoSizeGb:N2} GB)");
        sb.AppendLine($"- **Source ISO SHA-256:** `{iso.Sha256Hash ?? "Not computed"}`");
        sb.AppendLine($"- **Image Format:** `{iso.ImageRelativePath ?? "Unknown"}` ({iso.ImageSourceKind})");
        sb.AppendLine($"- **Selected Edition:** Index {edition.Index} — {edition.Name} (`{edition.Architecture}`, Build `{edition.Version}`, SP `{edition.ServicePackBuild}`)");
        sb.AppendLine($"- **Servicing Check:** {servicing.Summary}");
        sb.AppendLine($"- **Output Strategy:** `{outputMode}` (Planned ISO: `{BuildPlannedOutputIsoFileName(iso.IsoFileName, edition, servicing)}`)");
        sb.AppendLine();

        if (servicing.Warnings.Count > 0)
        {
            sb.AppendLine("## Warnings");
            foreach (var w in servicing.Warnings)
            {
                sb.AppendLine($"- {w}");
            }
            sb.AppendLine();
        }

        if (inventory is not null)
        {
            sb.AppendLine("## Read-Only Image Inventory Summary");
            sb.AppendLine($"- **Provisioned AppX Packages:** {inventory.ProvisionedApps.Count}");
            sb.AppendLine($"- **Optional Features:** {inventory.Features.Count}");
            sb.AppendLine($"- **Capabilities:** {inventory.Capabilities.Count}");
            sb.AppendLine($"- **Servicing Packages:** {inventory.Packages.Count}");
            sb.AppendLine();
        }

        var approvedCount = evaluated.Count(e => e.IsApproved && !e.IsLocked);
        var lockedCount = evaluated.Count(e => e.IsLocked);
        sb.AppendLine("## Approval Summary");
        sb.AppendLine($"- **Approved for Future Execution:** {approvedCount}");
        sb.AppendLine($"- **Protected / Locked (Category C):** {lockedCount}");
        sb.AppendLine($"- **Rejected / Kept Unchanged:** {evaluated.Count - approvedCount - lockedCount}");
        sb.AppendLine();

        sb.AppendLine("## Detailed Modification Decisions");
        foreach (var item in evaluated)
        {
            var decisionLabel = item.IsLocked ? "LOCKED (Protected)"
                : item.IsApproved ? "APPROVED"
                : "REJECTED / KEPT";

            sb.AppendLine($"### [{decisionLabel}] {item.Definition.Name} (`{item.Definition.Id}`)");
            sb.AppendLine($"- **Category:** `{item.Definition.Category}` | **Target:** `{item.Definition.TargetType}` | **Risk:** `{item.Definition.RiskLevel}` | **Experimental:** `{item.Definition.Experimental}`");
            sb.AppendLine($"- **Detection Status:** {item.StatusSummary}");
            if (item.MatchedImageItems.Count > 0)
            {
                sb.AppendLine($"- **Matched Image Items:** {string.Join(", ", item.MatchedImageItems)}");
            }
            sb.AppendLine($"- **Current Configuration:** {item.Definition.CurrentConfiguration}");
            sb.AppendLine($"- **Proposed Configuration:** {item.Definition.ProposedConfiguration}");
            sb.AppendLine($"- **Technical Explanation:** {item.Definition.TechnicalExplanation}");
            sb.AppendLine($"- **Expected Benefit:** {item.Definition.ExpectedBenefit}");
            sb.AppendLine($"- **Compatibility Risks:** {item.Definition.CompatibilityRisks}");
            sb.AppendLine($"- **Reversibility:** {item.Definition.Reversibility}");
            sb.AppendLine($"- **Testing Requirements:** {item.Definition.TestingRequirements}");
            sb.AppendLine($"- **Microsoft Documentation:** {item.Definition.MicrosoftDocsUrl}");
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
