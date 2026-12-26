using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Core.Services;

/// <summary>
/// Evaluates a detected Windows edition against target architecture/edition rules
/// and the local official Windows 11 servicing catalog.
/// </summary>
public sealed class ReleaseEvaluator
{
    public ServicingCheckResult Evaluate(WindowsEditionInfo edition, ReleaseCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(edition);
        ArgumentNullException.ThrowIfNull(catalog);

        var warnings = new List<string>();

        if (!edition.IsX64)
        {
            warnings.Add($"Architecture '{edition.Architecture}' is not x64. PROJECT ZERO targets Windows 11 Pro x64.");
        }

        if (!edition.IsProEdition)
        {
            warnings.Add($"Selected edition '{edition.Name}' is not Windows 11 Pro. User-level privacy, theme, icon, and app changes apply across all Windows 11 editions; some Group Policy keys apply on Pro/Education/Enterprise only.");
        }

        if (edition.MajorBuild > 0 && edition.MajorBuild < 22000)
        {
            warnings.Add($"OS build {edition.MajorBuild} appears to be Windows 10 or older, not Windows 11 (22000+).");
        }

        var matched = catalog.Releases.FirstOrDefault(r => r.OsBuild == edition.MajorBuild);
        bool isSupported;
        string displayVersion;
        string summary;

        if (matched is not null)
        {
            displayVersion = matched.DisplayVersion;
            isSupported = matched.IsSupportedForPro;
            summary = $"Windows 11 {matched.DisplayVersion} (Build {edition.MajorBuild}.{edition.ServicePackBuild}) — {matched.ServicingStatus}. {matched.Notes}";
            if (!matched.IsSupportedForPro)
            {
                warnings.Add($"Release {matched.DisplayVersion} (build {edition.MajorBuild}) is marked '{matched.ServicingStatus}' and is not recommended for new builds.");
            }
        }
        else if (edition.MajorBuild >= 22000)
        {
            displayVersion = $"Build {edition.MajorBuild}";
            isSupported = false;
            summary = $"Unlisted Windows 11 build {edition.MajorBuild}.{edition.ServicePackBuild}. Zero Builder inspects packages, capabilities, and features dynamically, so newer releases (such as 27H2+) can still be built; verify servicing status on Microsoft Learn.";
            warnings.Add($"Build {edition.MajorBuild} is not listed in local catalog v{catalog.CatalogVersion} (last verified {catalog.LastVerifiedDate}). It may be a newer feature update (such as 27H2+) or Insider Preview.");
        }
        else
        {
            displayVersion = string.IsNullOrWhiteSpace(edition.Version) ? "Unknown" : edition.Version;
            isSupported = false;
            summary = $"Build {edition.MajorBuild} could not be matched as a supported Windows 11 release.";
        }

        return new ServicingCheckResult(
            IsTargetEditionProX64: edition.IsWindows11ProX64,
            IsSupportedRelease: isSupported,
            DetectedDisplayVersion: displayVersion,
            DetectedBuild: edition.MajorBuild,
            Summary: summary,
            Warnings: warnings,
            OfficialDocsUrl: catalog.OfficialReferenceUrl,
            CatalogLastVerifiedDate: catalog.LastVerifiedDate);
    }
}
