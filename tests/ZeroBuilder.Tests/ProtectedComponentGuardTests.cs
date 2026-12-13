using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;

namespace ZeroBuilder.Tests;

public sealed class ProtectedComponentGuardTests
{
    [Theory]
    [InlineData("Microsoft.SecHealthUI")]
    [InlineData("Microsoft.WindowsStore")]
    [InlineData("Microsoft.StorePurchaseApp")]
    [InlineData("Microsoft.DesktopAppInstaller")]
    [InlineData("Microsoft.VCLibs.140.00")]
    [InlineData("Microsoft.GamingApp")]
    [InlineData("WindowsUpdate")]
    [InlineData("WinRE")]
    [InlineData("Microsoft Defender Antivirus")]
    public void ProtectedIdentifiers_AreAlwaysDetected(string identifier)
    {
        Assert.True(ProtectedComponentGuard.IsProtectedIdentifier(identifier));
    }

    [Fact]
    public void ProtectedDefinition_CannotBeUnlockedEvenIfMisconfigured()
    {
        var misconfiguredDef = new ModificationDefinition
        {
            Id = "sneaky-defender",
            Name = "Microsoft.SecHealthUI",
            Category = ModificationCategory.A_Safe,
            TargetType = ModificationTargetType.ProvisionedAppx,
            ExecutionPhase = "Milestone2_DismServicing",
            MatchPattern = "Microsoft.SecHealthUI",
            CurrentConfiguration = "Enabled",
            ProposedConfiguration = "Remove",
            TechnicalExplanation = "Test",
            ExpectedBenefit = "None",
            CompatibilityRisks = "Critical",
            Reversibility = "No",
            TestingRequirements = "Test",
            MicrosoftDocsUrl = "https://learn.microsoft.com",
            RiskLevel = RiskLevel.Low,
            DefaultApproved = true,
            Experimental = false,
            Locked = false
        };

        Assert.True(ProtectedComponentGuard.IsLocked(misconfiguredDef));
        Assert.False(ProtectedComponentGuard.CanApprove(misconfiguredDef));
    }
}
