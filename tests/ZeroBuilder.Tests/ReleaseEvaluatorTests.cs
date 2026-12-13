using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;

namespace ZeroBuilder.Tests;

public sealed class ReleaseEvaluatorTests
{
    private static readonly ReleaseCatalog TestCatalog = new()
    {
        CatalogVersion = "1.0.0",
        LastVerifiedDate = "2026-12-12",
        OfficialReferenceUrl = "https://learn.microsoft.com/en-us/windows/release-health/windows11-release-information",
        Releases =
        [
            new WindowsReleaseEntry { DisplayVersion = "23H2", OsBuild = 22631, ServicingStatus = "EndOfServicingPro", IsSupportedForPro = false, Notes = "EOS" },
            new WindowsReleaseEntry { DisplayVersion = "26H2", OsBuild = 26300, ServicingStatus = "Supported", IsSupportedForPro = true, Notes = "Active" }
        ]
    };

    [Fact]
    public void SupportedProX64_PassesCleanlyWithNoWarnings()
    {
        var edition = new WindowsEditionInfo(6, "Windows 11 Pro", "Windows 11 Pro", "x64", "10.0.26300", 26300, 10251, 18_000_000_000, "Client", ["en-US"]);
        var result = new ReleaseEvaluator().Evaluate(edition, TestCatalog);

        Assert.True(result.IsTargetEditionProX64);
        Assert.True(result.IsSupportedRelease);
        Assert.Equal("26H2", result.DetectedDisplayVersion);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void HomeAndEndOfServicingBuild_ProducesHonestWarnings()
    {
        var edition = new WindowsEditionInfo(1, "Windows 11 Home", "Windows 11 Home", "x64", "10.0.22631", 22631, 4000, 18_000_000_000, "Client", ["en-US"]);
        var result = new ReleaseEvaluator().Evaluate(edition, TestCatalog);

        Assert.False(result.IsTargetEditionProX64);
        Assert.False(result.IsSupportedRelease);
        Assert.Equal("23H2", result.DetectedDisplayVersion);
        Assert.True(result.Warnings.Count >= 2);
    }
}
