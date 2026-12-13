namespace ZeroBuilder.Core.Models;

public sealed record WindowsReleaseEntry
{
    public required string DisplayVersion { get; init; }
    public required int OsBuild { get; init; }
    public required string ServicingStatus { get; init; }
    public required bool IsSupportedForPro { get; init; }
    public required string Notes { get; init; }
}

public sealed record ReleaseCatalog
{
    public required string CatalogVersion { get; init; }
    public required string LastVerifiedDate { get; init; }
    public required string OfficialReferenceUrl { get; init; }
    public required IReadOnlyList<WindowsReleaseEntry> Releases { get; init; }
}

public sealed record ServicingCheckResult(
    bool IsTargetEditionProX64,
    bool IsSupportedRelease,
    string DetectedDisplayVersion,
    int DetectedBuild,
    string Summary,
    IReadOnlyList<string> Warnings,
    string OfficialDocsUrl,
    string CatalogLastVerifiedDate);
