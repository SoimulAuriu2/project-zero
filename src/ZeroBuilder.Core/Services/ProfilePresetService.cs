using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Core.Services;

/// <summary>
/// Applies curated configuration profiles while preserving Category C protection
/// and keeping experimental items disabled by default.
/// </summary>
public sealed class ProfilePresetService
{
    private static readonly HashSet<string> MinimalPromoAppIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cat-a-clipchamp",
        "cat-a-bing-news",
        "cat-a-bing-weather",
        "cat-a-bing-search",
        "cat-a-bing-finance",
        "cat-a-bing-sports",
        "cat-a-getstarted",
        "cat-a-office-hub",
        "cat-a-solitaire",
        "cat-a-copilot",
        "cat-a-cortana",
        "cat-a-onedrive",
        "cat-a-msteams",
        "cat-a-outlook-new",
        "cat-a-feedback-hub",
        "cat-a-devhome",
        "cat-a-pcmanager",
        "cat-a-family",
        "cat-a-spotify",
        "cat-a-linkedin",
        "cat-a-disney",
        "cat-a-tiktok",
        "cat-a-instagram",
        "cat-a-primevideo",
        "cat-a-netflix",
        "cat-a-candycrush",
        "cat-a-mixed-reality",
        "cat-a-skype",
        "cat-a-mail-calendar",
        "cat-a-journal",
        "cat-a-whiteboard",
        "cat-a-power-automate",
        "cat-a-todos",
        "cat-a-people",
        "cat-a-crossdevice"
    };

    private static readonly HashSet<string> QuietDesktopPolicyIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cat-b-privacy-widgets-policy",
        "cat-b-edge-background-off",
        "cat-b-privacy-consumer-features"
    };

    private static readonly HashSet<string> BalancedPrivacyPolicyIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cat-b-privacy-diag-required",
        "cat-b-privacy-advertising-id",
        "cat-b-privacy-consumer-features",
        "cat-b-privacy-activity-history",
        "cat-b-privacy-copilot-policy",
        "cat-b-privacy-widgets-policy",
        "cat-b-privacy-start-websearch",
        "cat-b-privacy-lockscreen-tips",
        "cat-b-privacy-delivery-opt",
        "cat-b-privacy-remote-assist",
        "cat-b-edge-background-off",
        "cat-b-feat-recall"
    };

    private static readonly HashSet<string> GamingExtraIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cat-b-gaming-disable-gamedvr",
        "cat-b-privacy-bg-apps",
        "cat-b-perf-sysmain-off",
        "cat-b-perf-hibernation-off",
        "cat-b-perf-defender-low-cpu"
    };

    private static readonly HashSet<string> LowFootprintExtraIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cat-b-perf-transparency-off"
    };

    private static readonly HashSet<string> SafeCleanCapabilityAndFeatureIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "cat-b-cap-steps-recorder",
        "cat-b-cap-math-recognizer",
        "cat-b-cap-wordpad",
        "cat-b-cap-powershell-ise",
        "cat-b-cap-fax-scan",
        "cat-b-feat-recall",
        "cat-b-feat-xps",
        "cat-b-feat-workfolders"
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

            var id = item.Definition.Id;
            var presentOk = !hasInventory || item.DetectedInImage;
            var isDefaultSafeApp = item.Definition.Category == ModificationCategory.A_Safe
                && !item.Definition.Experimental
                && item.Definition.DefaultApproved
                && presentOk;
            var isAnySafeCategoryAApp = item.Definition.Category == ModificationCategory.A_Safe
                && !item.Definition.Experimental
                && presentOk;

            item.IsApproved = profile switch
            {
                ConfigurationProfileKind.MinimalSafe =>
                    (MinimalPromoAppIds.Contains(id) && presentOk) ||
                    QuietDesktopPolicyIds.Contains(id),

                ConfigurationProfileKind.BalancedPrivacy =>
                    isDefaultSafeApp || BalancedPrivacyPolicyIds.Contains(id),

                ConfigurationProfileKind.GamingClean =>
                    (isDefaultSafeApp ||
                     (BalancedPrivacyPolicyIds.Contains(id) && !id.Equals("cat-b-privacy-remote-assist", StringComparison.OrdinalIgnoreCase)) ||
                     GamingExtraIds.Contains(id)) &&
                    !id.Equals("cat-b-cap-wmp-legacy", StringComparison.OrdinalIgnoreCase),

                ConfigurationProfileKind.MaximumClean =>
                    isAnySafeCategoryAApp ||
                    BalancedPrivacyPolicyIds.Contains(id) ||
                    GamingExtraIds.Contains(id) ||
                    LowFootprintExtraIds.Contains(id) ||
                    id.Equals("cat-b-perm-location", StringComparison.OrdinalIgnoreCase) ||
                    SafeCleanCapabilityAndFeatureIds.Contains(id),

                _ => false
            };
        }
    }
}
