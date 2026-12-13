using ZeroBuilder.Infrastructure.Servicing;

namespace ZeroBuilder.Tests;

public sealed class DismOutputParserTests
{
    [Fact]
    public void ParseWimInfoSummary_ParsesMultipleEditions()
    {
        const string sample = """
            Deployment Image Servicing and Management tool
            Version: 10.0.26100.1

            Details for image : E:\sources\install.esd

            Index : 1
            Name : Windows 11 Home
            Description : Windows 11 Home
            Size : 18,456,123,456 bytes

            Index : 6
            Name : Windows 11 Pro
            Description : Windows 11 Pro
            Size : 18,912,000,128 bytes
            """;

        var items = DismOutputParser.ParseWimInfoSummary(sample);

        Assert.Equal(2, items.Count);
        Assert.Equal(1, items[0].Index);
        Assert.Equal("Windows 11 Home", items[0].Name);
        Assert.Equal(18456123456L, items[0].SizeBytes);

        Assert.Equal(6, items[1].Index);
        Assert.Equal("Windows 11 Pro", items[1].Name);
        Assert.Equal(18912000128L, items[1].SizeBytes);
    }

    [Fact]
    public void ParseWimInfoDetail_ExtractsBuildArchitectureAndLanguages()
    {
        const string sample = """
            Details for image : E:\sources\install.wim

            Index : 6
            Name : Windows 11 Pro
            Description : Windows 11 Pro
            Size : 18,912,000,128 bytes
            WIM Bootable : No
            Architecture : x64
            Hal : <undefined>
            Version : 10.0.26300
            ServicePack Build : 10251
            ServicePack Level : 0
            Edition : Professional
            Installation : Client
            Languages :
                en-US (Default)
                en-GB
            """;

        var info = DismOutputParser.ParseWimInfoDetail(sample, 6);

        Assert.Equal(6, info.Index);
        Assert.Equal("Windows 11 Pro", info.Name);
        Assert.Equal("x64", info.Architecture);
        Assert.Equal("10.0.26300", info.Version);
        Assert.Equal(26300, info.MajorBuild);
        Assert.Equal(10251, info.ServicePackBuild);
        Assert.Equal("Client", info.InstallationType);
        Assert.True(info.IsWindows11ProX64);
        Assert.Equal(["en-US", "en-GB"], info.Languages);
    }

    [Fact]
    public void ParseProvisionedAppxPackages_ParsesBlocks()
    {
        const string sample = """
            Getting the list of 3rd party Maps...
            DisplayName : Clipchamp.Clipchamp
            Version : 3.1.11420.0
            Architecture : neutral
            ResourceId : ~
            PackageName : Clipchamp.Clipchamp_3.1.11420.0_neutral_~_yxz26nhyzhsrt

            DisplayName : Microsoft.WindowsStore
            Version : 22411.1401.4.0
            Architecture : x64
            ResourceId : ~
            PackageName : Microsoft.WindowsStore_22411.1401.4.0_x64__8wekyb3d8bbwe
            """;

        var apps = DismOutputParser.ParseProvisionedAppxPackages(sample);

        Assert.Equal(2, apps.Count);
        Assert.Equal("Clipchamp.Clipchamp", apps[0].DisplayName);
        Assert.Equal("3.1.11420.0", apps[0].Version);
        Assert.Equal("Microsoft.WindowsStore", apps[1].DisplayName);
        Assert.Equal("x64", apps[1].Architecture);
    }

    [Fact]
    public void ParseFeaturesCapabilitiesPackagesAndMounts_WorkCorrectly()
    {
        const string featuresSample = """
            Feature Name : NetFx4-AdvSrvs
            State : Enabled

            Feature Name : TelnetClient
            State : Disabled
            """;

        const string capsSample = """
            Capability Identity : App.StepsRecorder~~~~0.0.1.0
            State : Installed

            Capability Identity : OpenSSH.Client~~~~0.0.1.0
            State : Not Present
            """;

        const string pkgSample = """
            Package Identity : Package_for_RollupFix~31bf3856ad364e35~amd64~~26300.10251.1.1
            State : Installed
            Release Type : Security Update
            Install Time : 12/12/2026 10:00 AM
            """;

        const string mountSample = """
            Mounted images:

            Mount Dir : D:\Project Zero\work\mount\20261212_idx6
            Image File : D:\Project Zero\work\cache\install.wim
            Image Index : 1
            Mounted For Write : No
            Status : Ok
            """;

        var feats = DismOutputParser.ParseFeatures(featuresSample);
        var caps = DismOutputParser.ParseCapabilities(capsSample);
        var pkgs = DismOutputParser.ParsePackages(pkgSample);
        var mounts = DismOutputParser.ParseMountedWimInfo(mountSample);

        Assert.Equal(2, feats.Count);
        Assert.Equal("Enabled", feats[0].State);
        Assert.Equal(2, caps.Count);
        Assert.Equal("Installed", caps[0].State);
        Assert.Single(pkgs);
        Assert.Equal("Security Update", pkgs[0].ReleaseType);
        Assert.Single(mounts);
        Assert.Equal(@"D:\Project Zero\work\mount\20261212_idx6", mounts[0]);
    }
}
