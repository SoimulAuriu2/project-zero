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
    public const string BuilderVersion = "1.3.3";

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
            if (string.IsNullOrWhiteSpace(release) || release.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            {
                release = edition.MajorBuild switch
                {
                    >= 26300 => "26H2",
                    >= 26200 => "25H2",
                    >= 26100 => "24H2",
                    >= 22631 => "23H2",
                    >= 22621 => "22H2",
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

        // Never persist local account passwords in exported JSON files.
        var sanitizedStyle = styleAndOobe is null ? null : styleAndOobe with { LocalAccountPassword = string.Empty };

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
            StyleAndOobe: sanitizedStyle);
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
        var raw = JsonSerializer.Deserialize<BuildProfileConfig>(json, JsonOptions)
            ?? throw new InvalidDataException($"Could not parse build config '{configPath}'.");

        var catalogById = catalog.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);

        var sanitizedDecisions = raw.Decisions
            .Select(d =>
            {
                var isLocked = d.Locked ||
                               d.Category == ModificationCategory.C_Protected ||
                               ProtectedComponentGuard.IsProtectedIdentifier(d.Name) ||
                               (catalogById.TryGetValue(d.ModificationId, out var def) && ProtectedComponentGuard.IsLocked(def));

                return d with
                {
                    Locked = isLocked,
                    Approved = !isLocked && d.Approved
                };
            })
            .ToList();

        _logger.Info("Config", $"Loaded build config '{configPath}' ({sanitizedDecisions.Count} decisions, Category C locks enforced).");
        return raw with { Decisions = sanitizedDecisions };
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
