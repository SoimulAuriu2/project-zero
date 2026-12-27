using System.Text;
using ZeroBuilder.Core.Models;

namespace ZeroBuilder.Core.Services;

/// <summary>
/// Generates a plain-text pre-build diff showing every package removed,
/// capability/feature touched, registry/policy edit, unattend/style change,
/// driver audit result, Winget starter app (with pinned version), and
/// protected component left untouched.
/// </summary>
public static class PreBuildDiffGenerator
{
    public static string GeneratePlainDiff(
        IsoInspectionSummary? iso,
        WindowsEditionInfo? edition,
        IReadOnlyList<EvaluatedModification> evaluated,
        StyleAndOobeSettings style,
        DriverFolderAuditResult? driverAudit,
        IsoBuildMode buildMode)
    {
        ArgumentNullException.ThrowIfNull(evaluated);
        var sb = new StringBuilder();
        var effectiveStyle = style ?? new StyleAndOobeSettings();

        sb.AppendLine("=== PROJECT ZERO PRE-BUILD DIFF (v1.5.13) ===");
        sb.AppendLine();

        // 1. Target image
        sb.AppendLine("[1] TARGET IMAGE");
        sb.AppendLine($"  Source ISO:          {iso?.IsoFileName ?? "(none selected)"}");
        sb.AppendLine($"  Edition:             {(edition is null ? "(none selected)" : $"{edition.Index}: {edition.Name} ({edition.Architecture}, build {edition.MajorBuild})")}");
        sb.AppendLine($"  Build Mode:          {(buildMode == IsoBuildMode.FastLightIso ? "FastLightIso ($OEM$ + IMAPI2 UDF)" : "FullOfflineWim (DISM offline mount)")}");
        sb.AppendLine($"  Trim Other Editions: {(effectiveStyle.TrimOtherEditions ? "YES" : "NO")}");
        sb.AppendLine($"  Split WIM (FAT32):   {(effectiveStyle.SplitInstallWimForFat32 ? "YES (install.swm, 3800 MB chunks)" : "NO (UDF >4 GB install.wim)")}");
        sb.AppendLine();

        var approved = evaluated
            .Where(e => e.IsApproved && !e.IsLocked && !ProtectedComponentGuard.IsLocked(e.Definition))
            .ToList();

        // 2. Provisioned AppX removed
        var appx = approved.Where(e => e.Definition.TargetType == ModificationTargetType.ProvisionedAppx).ToList();
        sb.AppendLine($"[2] PACKAGES REMOVED (PROVISIONED APPX: {appx.Count})");
        if (appx.Count == 0)
        {
            sb.AppendLine("  (none)");
        }
        else
        {
            foreach (var item in appx)
            {
                var detail = item.MatchedImageItems.Count > 0
                    ? string.Join(", ", item.MatchedImageItems)
                    : item.Definition.MatchPattern;
                sb.AppendLine($"  - {item.Definition.Name} [{detail}]");
            }
        }
        sb.AppendLine();

        // 3. Capabilities & Optional Features
        var capsAndFeats = approved
            .Where(e => e.Definition.TargetType is ModificationTargetType.Capability or ModificationTargetType.OptionalFeature)
            .ToList();
        sb.AppendLine($"[3] CAPABILITIES & OPTIONAL FEATURES ({capsAndFeats.Count})");
        if (capsAndFeats.Count == 0)
        {
            sb.AppendLine("  (none)");
        }
        else
        {
            foreach (var item in capsAndFeats)
            {
                var kind = item.Definition.TargetType == ModificationTargetType.Capability ? "Capability" : "Feature";
                sb.AppendLine($"  - [{kind}] {item.Definition.Name} ({item.Definition.MatchPattern})");
            }
        }
        sb.AppendLine();

        // 4. Registry & Privacy Policies
        var policies = approved
            .Where(e => e.Definition.TargetType is ModificationTargetType.OfflineRegistry or ModificationTargetType.VisualAsset)
            .ToList();
        sb.AppendLine($"[4] REGISTRY & PRIVACY POLICIES ({policies.Count})");
        if (policies.Count == 0)
        {
            sb.AppendLine("  (none)");
        }
        else
        {
            foreach (var item in policies)
            {
                sb.AppendLine($"  ~ {item.Definition.Name} -> {item.Definition.MatchPattern}");
            }
        }
        sb.AppendLine();

        // 5. Unattend, OOBE & Style Settings
        sb.AppendLine("[5] UNATTEND, OOBE & STYLE SETTINGS");
        sb.AppendLine($"  ComputerName:        {(string.IsNullOrWhiteSpace(effectiveStyle.ComputerName) ? "ProjectZero" : effectiveStyle.ComputerName.Trim())}");
        sb.AppendLine($"  AccountMode:         {effectiveStyle.AccountMode}");
        sb.AppendLine($"  Hardware Bypass:     {(effectiveStyle.BypassHardwareRequirements ? "ENABLED (LabConfig TPM/SecureBoot/RAM/CPU/Storage)" : "DISABLED")}");
        sb.AppendLine($"  CompactOS:           {(effectiveStyle.EnableCompactOs ? "ON" : "OFF")}");
        sb.AppendLine($"  Reserved Storage:    {(effectiveStyle.DisableReservedStorage ? "DISABLED" : "DEFAULT")}");
        if (effectiveStyle.ApplyCustomStyle)
        {
            sb.AppendLine($"  Theme / Taskbar:     {effectiveStyle.ThemeMode} / {effectiveStyle.TaskbarAlignment} (HideSearch={effectiveStyle.HideTaskbarSearch}, HideTaskView={effectiveStyle.HideTaskViewButton}, HideWidgets={effectiveStyle.HideWidgetsButton}, HideChat={effectiveStyle.HideChatButton})");
            sb.AppendLine($"  Accent / Wallpaper:  {effectiveStyle.AccentColorHex} / {effectiveStyle.WallpaperChoice}");
            sb.AppendLine($"  Explorer:            FileExt={effectiveStyle.ShowFileExtensions}, Hidden={effectiveStyle.ShowHiddenFiles}, LaunchToThisPC={effectiveStyle.OpenExplorerToThisPc}, Compact={effectiveStyle.UseCompactExplorerView}, EndTask={effectiveStyle.EnableTaskbarEndTask}");
            sb.AppendLine($"  Icon Pack / Tint:    {effectiveStyle.IconPack} (Tint={effectiveStyle.IconTintHex})");
        }
        else
        {
            sb.AppendLine("  Custom Style:        DISABLED (Windows defaults kept)");
        }
        sb.AppendLine($"  Shell Defaults:      ClassicMenu={effectiveStyle.UseClassicContextMenu}, ClipboardHistory={effectiveStyle.EnableClipboardHistory}, StorageSense1d={effectiveStyle.EnableStorageSenseDaily}");
        sb.AppendLine();

        // 6. Drivers Added
        sb.AppendLine("[6] DRIVERS ADDED");
        if (string.IsNullOrWhiteSpace(effectiveStyle.DriverFolderPath))
        {
            sb.AppendLine("  (none)");
        }
        else
        {
            sb.AppendLine($"  + Folder:            {effectiveStyle.DriverFolderPath}");
            sb.AppendLine($"  + Inject to WinPE:   {(effectiveStyle.InjectDriversToWinPe ? "YES" : "NO")}");
            sb.AppendLine("  + DISM Flags:        /Add-Driver /Recurse (no /ForceUnsigned)");
            if (driverAudit is not null)
            {
                sb.AppendLine($"  + Audit Counts:      {driverAudit.InfCount} .inf, {driverAudit.CatCount} .cat, {driverAudit.SysCount} .sys");
                if (driverAudit.FlaggedEntries.Count == 0)
                {
                    sb.AppendLine("  + Signature Audit:   OK — no unsigned .inf/.cat or uncataloged .sys flagged.");
                }
                else
                {
                    sb.AppendLine($"  ! Signature Warnings ({driverAudit.FlaggedEntries.Count}):");
                    foreach (var f in driverAudit.FlaggedEntries)
                    {
                        sb.AppendLine($"    ! {f.RelativePath}: {f.Warning}");
                    }
                }
            }
            else
            {
                sb.AppendLine("  + Signature Audit:   (pending or not yet scanned)");
            }
        }
        sb.AppendLine();

        // 7. Winget Starter Apps
        var apps = WingetAppCatalog.SanitizeIds(effectiveStyle.PreselectedWingetApps);
        sb.AppendLine($"[7] WINGET STARTER APPS ({apps.Count})");
        if (apps.Count == 0)
        {
            sb.AppendLine("  (none preselected)");
        }
        else
        {
            var pins = WingetAppCatalog.SanitizePinnedVersions(effectiveStyle.PinnedWingetVersions, apps);
            foreach (var appId in apps)
            {
                string verLabel = "latest";
                if (pins is not null && pins.TryGetValue(appId, out var ver) && !string.IsNullOrWhiteSpace(ver))
                {
                    verLabel = $"pinned {ver} (fallback to latest on failure)";
                }
                sb.AppendLine($"  + {appId} [{verLabel}]");
            }
        }
        sb.AppendLine();

        // 8. Protected
        sb.AppendLine("[8] PROTECTED (UNTOUCHED)");
        sb.AppendLine("  = Microsoft Defender, Windows Update, Microsoft Store, Servicing Stack, WinSxS");
        return sb.ToString().TrimEnd();
    }
}
