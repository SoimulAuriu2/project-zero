using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;

namespace ZeroBuilder.Tests;

public sealed class ModificationMatcherTests
{
    [Fact]
    public void Evaluate_MatchesInventory_LocksCategoryC_AndSurfacesUnclassifiedApps()
    {
        var catalog = new List<ModificationDefinition>
        {
            CreateDef("cat-a-clipchamp", ModificationCategory.A_Safe, ModificationTargetType.ProvisionedAppx, "Clipchamp.Clipchamp", defaultApproved: true),
            CreateDef("cat-b-exp", ModificationCategory.B_Optional, ModificationTargetType.Capability, "App.StepsRecorder*", defaultApproved: true, experimental: true),
            CreateDef("cat-c-store", ModificationCategory.C_Protected, ModificationTargetType.ProvisionedAppx, "Microsoft.WindowsStore", defaultApproved: true, locked: true)
        };

        var inventory = new ImageInventory(
            EditionIndex: 6,
            EditionName: "Windows 11 Pro",
            CapturedUtc: DateTimeOffset.UtcNow,
            WasReadOnlyMount: true,
            UsedCachedWimFromEsd: true,
            ProvisionedApps:
            [
                new ProvisionedAppxItem("Clipchamp.Clipchamp", "3.1", "neutral", "~", "Clipchamp.Clipchamp_3.1"),
                new ProvisionedAppxItem("Microsoft.WindowsStore", "22411", "x64", "~", "Microsoft.WindowsStore_22411"),
                new ProvisionedAppxItem("Contoso.UnknownApp", "1.0", "x64", "~", "Contoso.UnknownApp_1.0")
            ],
            Features: [],
            Capabilities: [new WindowsCapabilityItem("App.StepsRecorder~~~~0.0.1.0", "Installed")],
            Packages: [],
            Notes: []);

        var matcher = new ModificationMatcher();
        var evaluated = matcher.Evaluate(catalog, inventory);

        var clipchamp = evaluated.Single(e => e.Definition.Id == "cat-a-clipchamp");
        Assert.True(clipchamp.DetectedInImage);
        Assert.True(clipchamp.IsApproved);
        Assert.False(clipchamp.IsLocked);

        var exp = evaluated.Single(e => e.Definition.Id == "cat-b-exp");
        Assert.True(exp.DetectedInImage);
        Assert.False(exp.IsApproved); // Experimental is never approved by default

        var store = evaluated.Single(e => e.Definition.Id == "cat-c-store");
        Assert.True(store.DetectedInImage);
        Assert.True(store.IsLocked);
        Assert.False(store.IsApproved); // Category C can never be approved

        var unknown = evaluated.Single(e => e.Definition.Name == "Contoso.UnknownApp");
        Assert.True(unknown.DetectedInImage);
        Assert.False(unknown.IsApproved); // Unclassified apps default to kept
        Assert.Equal(ModificationCategory.B_Optional, unknown.Definition.Category);
    }

    [Fact]
    public void Evaluate_KeepsOneDriveDetectedAndApproved_EvenWithoutOneDriveAppx()
    {
        var catalog = new List<ModificationDefinition>
        {
            CreateDef("cat-a-onedrive", ModificationCategory.A_Safe, ModificationTargetType.ProvisionedAppx, "Microsoft.OneDriveSync", defaultApproved: true)
        };

        var inventory = new ImageInventory(
            EditionIndex: 6,
            EditionName: "Windows 11 Pro",
            CapturedUtc: DateTimeOffset.UtcNow,
            WasReadOnlyMount: true,
            UsedCachedWimFromEsd: false,
            ProvisionedApps: [new ProvisionedAppxItem("Microsoft.WindowsStore", "22506", "neutral", "~", "Microsoft.WindowsStore_22506")],
            Features: [],
            Capabilities: [],
            Packages: [],
            Notes: []);

        var evaluated = new ModificationMatcher().Evaluate(catalog, inventory);
        var od = Assert.Single(evaluated, e => e.Definition.Id == "cat-a-onedrive");
        Assert.True(od.DetectedInImage);
        Assert.True(od.IsApproved);
        Assert.Equal("Detected in inspected image", od.StatusSummary);
    }

    [Fact]
    public void Evaluate_KeepsGetStartedDetectedAndApproved_EvenWithoutGetStartedAppx()
    {
        var catalog = new List<ModificationDefinition>
        {
            CreateDef("cat-a-getstarted", ModificationCategory.A_Safe, ModificationTargetType.ProvisionedAppx, "Microsoft.Getstarted", defaultApproved: true)
        };

        var inventory = new ImageInventory(
            EditionIndex: 6,
            EditionName: "Windows 11 Pro",
            CapturedUtc: DateTimeOffset.UtcNow,
            WasReadOnlyMount: true,
            UsedCachedWimFromEsd: false,
            ProvisionedApps: [new ProvisionedAppxItem("Microsoft.WindowsStore", "22506", "neutral", "~", "Microsoft.WindowsStore_22506")],
            Features: [],
            Capabilities: [],
            Packages: [],
            Notes: []);

        var evaluated = new ModificationMatcher().Evaluate(catalog, inventory);
        var gs = Assert.Single(evaluated, e => e.Definition.Id == "cat-a-getstarted");
        Assert.True(gs.DetectedInImage);
        Assert.True(gs.IsApproved);
        Assert.Equal("Detected in inspected image", gs.StatusSummary);
        Assert.Contains(gs.MatchedImageItems, s => s.Contains("CloudContent policy", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GetStarted_FlowsIntoSetupScript_FirstBootPlan_AndRestoreDefaults()
    {
        var catalog = new List<ModificationDefinition>
        {
            CreateDef("cat-a-getstarted", ModificationCategory.A_Safe, ModificationTargetType.ProvisionedAppx, "Microsoft.Getstarted", defaultApproved: true)
        };

        var evaluated = new ModificationMatcher().Evaluate(catalog, null);
        var style = new ZeroBuilder.Core.Models.StyleAndOobeSettings();

        var script = ZeroBuilder.Infrastructure.Servicing.SetupScriptGenerator.GenerateSpecializeScript(evaluated, ZeroBuilder.Core.Models.WallpaperChoice.Wallpaper1, null, style, hasCustomIcons: false);
        Assert.Contains("DisableGetStarted", script, StringComparison.Ordinal);
        Assert.Contains("DisableSoftLanding", script, StringComparison.Ordinal);
        Assert.Contains("DisableWindowsSpotlightWindowsWelcomeExperience", script, StringComparison.Ordinal);

        var planJson = ZeroBuilder.Infrastructure.Servicing.FirstBootSetupGenerator.GenerateSetupPlanJson(evaluated, ZeroBuilder.Core.Models.WallpaperChoice.Wallpaper1, null, style, hasCustomIcons: false);
        Assert.Contains("cat-a-getstarted", planJson, StringComparison.OrdinalIgnoreCase);

        var restore = ZeroBuilder.Infrastructure.Servicing.SetupScriptGenerator.GenerateRestoreDefaultsScript();
        Assert.Contains("DisableGetStarted", restore, StringComparison.Ordinal);
        Assert.Contains("DisableWindowsSpotlightWindowsWelcomeExperience", restore, StringComparison.Ordinal);
        Assert.Contains("SoftLandingEnabled", restore, StringComparison.Ordinal);
    }

    private static ModificationDefinition CreateDef(
        string id,
        ModificationCategory category,
        ModificationTargetType targetType,
        string pattern,
        bool defaultApproved = false,
        bool experimental = false,
        bool locked = false) =>
        new()
        {
            Id = id,
            Name = id,
            Category = category,
            TargetType = targetType,
            ExecutionPhase = "Test",
            MatchPattern = pattern,
            CurrentConfiguration = "Default",
            ProposedConfiguration = "Modified",
            TechnicalExplanation = "Explanation",
            ExpectedBenefit = "Benefit",
            CompatibilityRisks = "Low",
            Reversibility = "Reversible",
            TestingRequirements = "VM Test",
            MicrosoftDocsUrl = "https://learn.microsoft.com",
            RiskLevel = category == ModificationCategory.C_Protected ? RiskLevel.Protected : RiskLevel.Low,
            DefaultApproved = defaultApproved,
            Experimental = experimental,
            Locked = locked
        };
}
