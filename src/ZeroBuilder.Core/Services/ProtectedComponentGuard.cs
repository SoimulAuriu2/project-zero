using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Core.Services;

/// <summary>
/// Enforces non-negotiable PROJECT ZERO protection rules so security, updates, Store,
/// gaming, recovery, and core runtimes can never be approved for removal.
/// </summary>
public static class ProtectedComponentGuard
{
    private static readonly string[] ProtectedIdentifiers =
    [
        "SecHealthUI",
        "Defender",
        "WindowsStore",
        "StorePurchaseApp",
        "DesktopAppInstaller",
        "VCLibs",
        "UI.Xaml",
        "NET.Native",
        "GamingServices",
        "GamingApp",
        "XboxIdentityProvider",
        "XboxGamingOverlay",
        "Xbox.TCUI",
        "WindowsUpdate",
        "Servicing",
        "WinRE",
        "Recovery",
        "WindowsFirewall",
        "WindowsTerminal",
        "WindowsCalculator",
        "WindowsNotepad",
        "ScreenSketch",
        "Microsoft.Paint"
    ];

    public static bool IsProtectedIdentifier(string? identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return false;
        }

        foreach (var token in ProtectedIdentifiers)
        {
            if (identifier.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsLocked(ModificationDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        if (definition.Id.Equals("cat-b-perf-defender-low-cpu", StringComparison.OrdinalIgnoreCase)
            && definition.Category == ModificationCategory.B_Optional
            && definition.TargetType == ModificationTargetType.OfflineRegistry
            && !definition.Locked
            && definition.RiskLevel != RiskLevel.Protected
            && definition.MatchPattern.EndsWith(@"\AvgCPULoadFactor", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return definition.Category == ModificationCategory.C_Protected
            || definition.Locked
            || definition.RiskLevel == RiskLevel.Protected
            || IsProtectedIdentifier(definition.MatchPattern)
            || IsProtectedIdentifier(definition.Name);
    }

    public static bool CanApprove(ModificationDefinition definition) => !IsLocked(definition);
}
