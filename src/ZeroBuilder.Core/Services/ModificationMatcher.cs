using System.Text.RegularExpressions;
using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Core.Services;

/// <summary>
/// Matches declarative modification rules against a read-only DISM image inventory
/// and surfaces unclassified provisioned apps transparently.
/// </summary>
public sealed class ModificationMatcher
{
    public IReadOnlyList<EvaluatedModification> Evaluate(
        IReadOnlyList<ModificationDefinition> catalog,
        ImageInventory? inventory)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var results = new List<EvaluatedModification>(catalog.Count);
        var matchedAppxNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var def in catalog)
        {
            var isLocked = ProtectedComponentGuard.IsLocked(def);
            var matchedItems = FindMatches(def, inventory);

            if (def.TargetType == ModificationTargetType.ProvisionedAppx)
            {
                foreach (var item in matchedItems)
                {
                    matchedAppxNames.Add(item);
                }
            }

            var detected = matchedItems.Count > 0;
            var defaultApproved = !isLocked && !def.Experimental && def.DefaultApproved;

            // Only pre-approve Category A items automatically if inventory hasn't been scanned yet
            // or if the item was actually detected in the scanned image.
            if (inventory is not null && def.TargetType is ModificationTargetType.ProvisionedAppx
                or ModificationTargetType.Capability
                or ModificationTargetType.OptionalFeature && !detected)
            {
                defaultApproved = false;
            }

            var statusSummary = BuildStatusSummary(def, isLocked, detected, inventory is not null);
            results.Add(new EvaluatedModification(
                def,
                detected,
                matchedItems,
                defaultApproved,
                isLocked,
                statusSummary));
        }

        if (inventory is not null)
        {
            foreach (var app in inventory.ProvisionedApps)
            {
                if (matchedAppxNames.Contains(app.DisplayName) || matchedAppxNames.Contains(app.PackageName))
                {
                    continue;
                }

                var isProtected = ProtectedComponentGuard.IsProtectedIdentifier(app.DisplayName) ||
                                  ProtectedComponentGuard.IsProtectedIdentifier(app.PackageName);

                var syntheticDef = new ModificationDefinition
                {
                    Id = $"unclassified-appx-{SanitizeId(app.DisplayName)}",
                    Name = app.DisplayName,
                    Category = isProtected ? ModificationCategory.C_Protected : ModificationCategory.B_Optional,
                    TargetType = ModificationTargetType.ProvisionedAppx,
                    ExecutionPhase = isProtected ? "Protected_NeverModify" : "Milestone2_DismServicing",
                    MatchPattern = app.DisplayName,
                    CurrentConfiguration = $"Detected in image ({app.PackageName}, v{app.Version}).",
                    ProposedConfiguration = isProtected
                        ? "KEEP UNCHANGED (Detected protected component)."
                        : "Review before deciding whether to remove provisioned AppX package.",
                    TechnicalExplanation = isProtected
                        ? "Matched PROJECT ZERO protected runtime/inbox component policy."
                        : "Provisioned AppX package found in the image without a pre-authored catalog rule. Kept by default.",
                    ExpectedBenefit = isProtected ? "Preserves OS and app compatibility." : "Unknown until reviewed.",
                    CompatibilityRisks = isProtected
                        ? "CRITICAL/HIGH if removed."
                        : "Unknown — verify dependencies before approving removal.",
                    Reversibility = "Reinstallable via Microsoft Store or original package if available.",
                    TestingRequirements = "Verify clean boot, Store, and inbox app functionality after removal.",
                    MicrosoftDocsUrl = "https://learn.microsoft.com/en-us/windows/application-management/remove-provisioned-apps-during-os-deployment",
                    RiskLevel = isProtected ? RiskLevel.Protected : RiskLevel.Medium,
                    DefaultApproved = false,
                    Experimental = !isProtected,
                    Locked = isProtected
                };

                results.Add(new EvaluatedModification(
                    syntheticDef,
                    detectedInImage: true,
                    matchedImageItems: [app.DisplayName],
                    isApproved: false,
                    isLocked: isProtected,
                    statusSummary: isProtected
                        ? "Protected component detected in image (locked)"
                        : "Unclassified image app — kept by default until reviewed"));
            }
        }

        return results;
    }

    private static IReadOnlyList<string> FindMatches(ModificationDefinition def, ImageInventory? inventory)
    {
        if (inventory is null)
        {
            return [];
        }

        var patterns = def.MatchPattern.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matches = new List<string>();

        switch (def.TargetType)
        {
            case ModificationTargetType.ProvisionedAppx:
                foreach (var app in inventory.ProvisionedApps)
                {
                    if (MatchesAny(app.DisplayName, patterns) || MatchesAny(app.PackageName, patterns))
                    {
                        matches.Add(app.DisplayName);
                    }
                }
                // OneDrive ships as inbox Win32 OneDriveSetup.exe on Windows 11 even when Microsoft.OneDriveSync AppX is absent.
                if (matches.Count == 0 && def.Id.Equals("cat-a-onedrive", StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add("OneDriveSetup.exe (inbox Win32 installer)");
                }
                // Windows 11 24H2+ embeds Get Started in MicrosoftWindows.Client.CBS (WebExperienceHost),
                // disabled via Microsoft's official CloudContent\DisableGetStarted policy even when Microsoft.Getstarted AppX is absent.
                if (matches.Count == 0 && def.Id.Equals("cat-a-getstarted", StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add("Windows Get Started (24H2+ CloudContent policy)");
                }
                break;

            case ModificationTargetType.Capability:
                foreach (var cap in inventory.Capabilities)
                {
                    if (MatchesAny(cap.CapabilityIdentity, patterns))
                    {
                        matches.Add($"{cap.CapabilityIdentity} ({cap.State})");
                    }
                }
                break;

            case ModificationTargetType.OptionalFeature:
                foreach (var feat in inventory.Features)
                {
                    if (MatchesAny(feat.FeatureName, patterns))
                    {
                        matches.Add($"{feat.FeatureName} ({feat.State})");
                    }
                }
                break;
        }

        return matches;
    }

    private static bool MatchesAny(string candidate, string[] patterns)
    {
        foreach (var pattern in patterns)
        {
            if (pattern.Contains('*'))
            {
                var regexPattern = "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$";
                if (Regex.IsMatch(candidate, regexPattern, RegexOptions.IgnoreCase))
                {
                    return true;
                }
            }
            else if (candidate.Equals(pattern, StringComparison.OrdinalIgnoreCase) ||
                     candidate.StartsWith(pattern + "_", StringComparison.OrdinalIgnoreCase) ||
                     candidate.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildStatusSummary(
        ModificationDefinition def,
        bool isLocked,
        bool detected,
        bool inventoryAvailable)
    {
        if (isLocked)
        {
            return detected
                ? "Protected (Category C) — detected in image, locked"
                : "Protected (Category C) — locked";
        }

        if (def.TargetType is ModificationTargetType.OfflineRegistry
            or ModificationTargetType.ScheduledTask
            or ModificationTargetType.VisualAsset)
        {
            return "Offline policy / Milestone 2 target (not inspectable via DISM inventory alone)";
        }

        if (!inventoryAvailable)
        {
            return "Awaiting deep read-only DISM inventory";
        }

        return detected
            ? "Detected in inspected image"
            : "Not present in inspected edition";
    }

    private static string SanitizeId(string value)
    {
        var chars = value.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray();
        return new string(chars).Trim('-');
    }
}
