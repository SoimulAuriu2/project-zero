using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Core.Services;

/// <summary>
/// Validates approved modifications, device permission impacts, placeholder assets,
/// and optional local account inputs before servicing runs.
/// </summary>
public sealed class DependencyChecker
{
    public DependencyCheckResult Validate(
        IReadOnlyList<EvaluatedModification> evaluated,
        WallpaperChoice wallpaperChoice,
        StyleAndOobeSettings? style = null)
    {
        ArgumentNullException.ThrowIfNull(evaluated);

        var issues = new List<DependencyIssue>();
        var approved = evaluated.Where(e => e.IsApproved).ToList();

        if (approved.Count == 0 && style?.ApplyCustomStyle != true)
        {
            issues.Add(new DependencyIssue(
                "general",
                DependencyIssueSeverity.Info,
                "No modifications are currently approved. Image will remain unchanged."));
        }

        foreach (var item in approved)
        {
            if (ProtectedComponentGuard.IsLocked(item.Definition))
            {
                issues.Add(new DependencyIssue(
                    item.Definition.Id,
                    DependencyIssueSeverity.Error,
                    $"'{item.Definition.Name}' is protected (Category C) and cannot be modified or removed."));
            }

            if (item.Definition.Id.Equals("cat-b-cap-wmp-legacy", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new DependencyIssue(
                    item.Definition.Id,
                    DependencyIssueSeverity.Warning,
                    "Removing Legacy Windows Media Player can break cutscene playback in older PC games (2005-2015)."));
            }

            if (item.Definition.Id.Equals("cat-b-perm-camera", StringComparison.OrdinalIgnoreCase) ||
                item.Definition.Id.Equals("cat-b-perm-microphone", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new DependencyIssue(
                    item.Definition.Id,
                    DependencyIssueSeverity.Warning,
                    $"'{item.Definition.Name}' enforces a system privacy policy that may block Discord/Zoom/in-game voice or webcam until reverted."));
            }

            if (item.Definition.Experimental)
            {
                issues.Add(new DependencyIssue(
                    item.Definition.Id,
                    DependencyIssueSeverity.Warning,
                    $"'{item.Definition.Name}' is marked experimental — verify thoroughly before release."));
            }
        }

        var effectiveWallpaper = style?.WallpaperChoice ?? wallpaperChoice;
        if (effectiveWallpaper == WallpaperChoice.Custom && string.IsNullOrWhiteSpace(style?.CustomWallpaperPath))
        {
            issues.Add(new DependencyIssue(
                "wallpaper",
                DependencyIssueSeverity.Warning,
                "Custom wallpaper is selected, but no image file has been chosen."));
        }

        if (!string.IsNullOrWhiteSpace(style?.ComputerName))
        {
            var pc = style.ComputerName.Trim();
            if (pc.Length > 15 || !pc.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') || pc.StartsWith('-') || pc.EndsWith('-') || pc.All(char.IsAsciiDigit))
            {
                issues.Add(new DependencyIssue(
                    "computer-name",
                    DependencyIssueSeverity.Error,
                    $"PC name '{pc}' must be 1-15 ASCII letters, numbers, or hyphens, cannot start/end with '-', and cannot be all digits."));
            }
        }

        if (style?.BypassHardwareRequirements == true)
        {
            issues.Add(new DependencyIssue(
                "labconfig-bypass",
                DependencyIssueSeverity.Info,
                "Hardware requirement checks (TPM 2.0, Secure Boot, RAM, CPU, Storage) will be bypassed during Setup via LabConfig registry keys."));
        }

        var canProceed = !issues.Any(i => i.Severity == DependencyIssueSeverity.Error);
        return new DependencyCheckResult(canProceed, issues);
    }
}
