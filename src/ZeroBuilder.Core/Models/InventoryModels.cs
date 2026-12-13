namespace ZeroBuilder.Core.Models;

public sealed record ProvisionedAppxItem(
    string DisplayName,
    string Version,
    string Architecture,
    string ResourceId,
    string PackageName);

public sealed record WindowsFeatureItem(
    string FeatureName,
    string State);

public sealed record WindowsCapabilityItem(
    string CapabilityIdentity,
    string State);

public sealed record WindowsPackageItem(
    string PackageIdentity,
    string State,
    string ReleaseType,
    string InstallTime);

/// <summary>
/// Stage 2 read-only DISM component inventory extracted from a mounted image index.
/// </summary>
public sealed record ImageInventory(
    int EditionIndex,
    string EditionName,
    DateTimeOffset CapturedUtc,
    bool WasReadOnlyMount,
    bool UsedCachedWimFromEsd,
    IReadOnlyList<ProvisionedAppxItem> ProvisionedApps,
    IReadOnlyList<WindowsFeatureItem> Features,
    IReadOnlyList<WindowsCapabilityItem> Capabilities,
    IReadOnlyList<WindowsPackageItem> Packages,
    IReadOnlyList<string> Notes);
