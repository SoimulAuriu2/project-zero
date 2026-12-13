using System.Text.Json.Serialization;

namespace ZeroBuilder.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OutputPathMode
{
    SameAsSourceIso,
    PortableOutputFolder
}

public sealed record ApprovalDecision(
    string ModificationId,
    string Name,
    ModificationCategory Category,
    bool Approved,
    bool Locked,
    bool DetectedInImage,
    IReadOnlyList<string> MatchedImageItems);

public sealed record BuildProfileConfig(
    string SchemaVersion,
    string BuilderVersion,
    DateTimeOffset CreatedUtc,
    string SourceIsoFileName,
    string? SourceIsoSha256,
    int SelectedEditionIndex,
    string SelectedEditionName,
    string WindowsVersion,
    string Architecture,
    OutputPathMode OutputPathMode,
    string PlannedOutputIsoFileName,
    string WorkDirectory,
    string CatalogVersion,
    IReadOnlyList<ApprovalDecision> Decisions,
    StyleAndOobeSettings? StyleAndOobe = null);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PreflightSeverity
{
    Pass,
    Warning,
    Fail,
    Info
}

public sealed record PreflightCheckItem(
    string Name,
    PreflightSeverity Status,
    string Detail);

public sealed record PreflightReport(
    DateTimeOffset CheckedUtc,
    bool IsElevated,
    double WorkDriveFreeGb,
    double TotalRamGb,
    double AvailableRamGb,
    bool HasDism,
    bool HasAdkOscdimg,
    IReadOnlyList<string> OrphanedMountPaths,
    IReadOnlyList<PreflightCheckItem> Checks);
