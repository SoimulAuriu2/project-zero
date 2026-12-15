using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Core.Services;

/// <summary>
/// Applies curated configuration profiles while preserving Category C protection
/// and keeping experimental items disabled by default.
/// </summary>
public sealed class ProfilePresetService
{
    private static readonly HashSet<string> BalancedPrivacyPolicyIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cat-b-privacy-diag-required",
        "cat-b-privacy-advertising-id",
        "cat-b-privacy-consumer-features",
        "cat-b-privacy-copilot-policy",
        "cat-b-privacy-start-websearch",
        "cat-b-privacy-lockscreen-tips",
        "cat-b-privacy-delivery-opt",
        "cat-b-edge-background-off"
    };

    private static readonly HashSet<string> GamingExtraIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cat-b-gaming-disable-gamedvr"
    };

    public void ApplyProfile(
        ConfigurationProfileKind profile,
        IReadOnlyList<EvaluatedModification> items,
        bool hasInventory)
    {
        ArgumentNullException.ThrowIfNull(items);

        foreach (var item in items)
        {
            if (item.IsLocked || ProtectedComponentGuard.IsLocked(item.Definition))
            {
                continue;
            }

            var isSafeApp = item.Definition.Category == ModificationCategory.A_Safe
                && !item.Definition.Experimental
                && item.Definition.DefaultApproved
                && (!hasInventory || item.DetectedInImage);

            var isPrivacyPolicy = BalancedPrivacyPolicyIds.Contains(item.Definition.Id);
            var isGamingExtra = GamingExtraIds.Contains(item.Definition.Id);

            item.IsApproved = profile switch
            {
                ConfigurationProfileKind.MinimalSafe => isSafeApp,
                ConfigurationProfileKind.BalancedPrivacy => isSafeApp || isPrivacyPolicy,
                ConfigurationProfileKind.GamingClean =>
                    (isSafeApp || isPrivacyPolicy || isGamingExtra) &&
                    !item.Definition.Id.Equals("cat-b-cap-wmp-legacy", StringComparison.OrdinalIgnoreCase),
                _ => false
            };
        }
    }
}
