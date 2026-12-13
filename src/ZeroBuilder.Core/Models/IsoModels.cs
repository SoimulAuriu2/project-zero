namespace ZeroBuilder.Core.Models;

/// <summary>
/// Format of the Windows installation image inside the ISO.
/// </summary>
public enum ImageSourceKind
{
    Unknown,
    Wim,
    Esd
}

/// <summary>
/// Metadata describing a single Windows edition index within install.wim or install.esd.
/// </summary>
public sealed record WindowsEditionInfo(
    int Index,
    string Name,
    string Description,
    string Architecture,
    string Version,
    int MajorBuild,
    int ServicePackBuild,
    long SizeBytes,
    string InstallationType,
    IReadOnlyList<string> Languages)
{
    public double SizeGb => Math.Round(SizeBytes / (1024d * 1024d * 1024d), 2);

    public bool IsX64 =>
        Architecture.Equals("x64", StringComparison.OrdinalIgnoreCase) ||
        Architecture.Equals("amd64", StringComparison.OrdinalIgnoreCase);

    public bool IsProEdition =>
        Name.Contains("Pro", StringComparison.OrdinalIgnoreCase) &&
        !Name.Contains("Education", StringComparison.OrdinalIgnoreCase) &&
        !Name.EndsWith(" N", StringComparison.OrdinalIgnoreCase) &&
        !Name.Contains(" N ", StringComparison.OrdinalIgnoreCase);

    public bool IsWindows11ProX64 => IsX64 && IsProEdition && MajorBuild >= 22000;
}

/// <summary>
/// Stage 1 read-only inspection result for a user-supplied ISO.
/// </summary>
public sealed record IsoInspectionSummary(
    string IsoPath,
    string IsoFileName,
    long IsoSizeBytes,
    string? Sha256Hash,
    ImageSourceKind ImageSourceKind,
    string? ImageRelativePath,
    bool HasBiosBoot,
    bool HasUefiBoot,
    IReadOnlyList<WindowsEditionInfo> Editions,
    bool RequiresElevation,
    IReadOnlyList<string> Warnings)
{
    public double IsoSizeGb => Math.Round(IsoSizeBytes / (1024d * 1024d * 1024d), 2);
}
