using System.Diagnostics;
using System.Globalization;
using System.Text;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Safely loads offline Windows registry hives from a mounted WIM, writes strictly allowlisted
/// Microsoft policy and out-of-the-box style keys, verifies each write, and guarantees hive unload.
/// </summary>
public sealed class OfflineRegistryServicer
{
    private const string RegExe = @"C:\Windows\System32\reg.exe";
    private const string SoftwareMountKey = @"HKLM\PZ_OFFLINE_SOFTWARE";
    private const string SystemMountKey = @"HKLM\PZ_OFFLINE_SYSTEM";
    private const string DefaultUserMountKey = @"HKLM\PZ_OFFLINE_DEFAULT";

    private readonly StructuredLogger _logger;

    public OfflineRegistryServicer(StructuredLogger logger)
    {
        _logger = logger;
    }

    public static bool IsSupportedOfflineModification(string modificationId) =>
        modificationId is "cat-b-privacy-diag-required"
            or "cat-b-privacy-advertising-id"
            or "cat-b-privacy-consumer-features"
            or "cat-b-perm-location"
            or "cat-b-perm-camera"
            or "cat-b-perm-microphone"
            or "cat-b-privacy-bg-apps"
            or "cat-b-privacy-activity-history"
            or "cat-b-privacy-copilot-policy"
            or "cat-b-privacy-widgets-policy"
            or "cat-b-gaming-disable-gamedvr"
            or "cat-b-privacy-start-websearch"
            or "cat-b-privacy-lockscreen-tips"
            or "cat-b-privacy-delivery-opt"
            or "cat-b-privacy-remote-assist"
            or "cat-b-edge-background-off"
            or "cat-b-perf-hibernation-off"
            or "cat-b-perf-sysmain-off"
            or "cat-b-perf-defender-low-cpu"
            or "cat-b-perf-transparency-off"
            or "cat-b-visual-dark-wallpaper";

    public async Task<(bool Succeeded, string Detail)> ApplyPoliciesAsync(
        string mountDir,
        IReadOnlyList<string> modificationIds,
        WallpaperChoice wallpaperChoice,
        string wallpapersDirectory,
        CancellationToken ct)
    {
        var ids = modificationIds.Where(IsSupportedOfflineModification).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0)
        {
            return (true, "No offline registry or visual asset changes requested.");
        }

        var needsSoftwareHive = ids.Any(id =>
            !id.Equals("cat-b-visual-dark-wallpaper", StringComparison.OrdinalIgnoreCase) &&
            !id.Equals("cat-b-perf-transparency-off", StringComparison.OrdinalIgnoreCase) &&
            !id.Equals("cat-b-perf-hibernation-off", StringComparison.OrdinalIgnoreCase) &&
            !id.Equals("cat-b-perf-sysmain-off", StringComparison.OrdinalIgnoreCase));
        var needsSystemHive = ids.Any(id =>
            id.Equals("cat-b-perf-hibernation-off", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("cat-b-perf-sysmain-off", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("cat-b-edge-background-off", StringComparison.OrdinalIgnoreCase));
        var needsDefaultUserHive = ids.Contains("cat-b-visual-dark-wallpaper", StringComparer.OrdinalIgnoreCase)
            || ids.Contains("cat-b-gaming-disable-gamedvr", StringComparer.OrdinalIgnoreCase)
            || ids.Contains("cat-b-perf-transparency-off", StringComparer.OrdinalIgnoreCase)
            || ids.Contains("cat-b-privacy-diag-required", StringComparer.OrdinalIgnoreCase)
            || ids.Contains("cat-b-privacy-advertising-id", StringComparer.OrdinalIgnoreCase)
            || ids.Contains("cat-b-privacy-consumer-features", StringComparer.OrdinalIgnoreCase)
            || ids.Contains("cat-b-privacy-lockscreen-tips", StringComparer.OrdinalIgnoreCase)
            || ids.Contains("cat-b-privacy-start-websearch", StringComparer.OrdinalIgnoreCase)
            || ids.Contains("cat-b-privacy-widgets-policy", StringComparer.OrdinalIgnoreCase)
            || ids.Contains("cat-b-privacy-copilot-policy", StringComparer.OrdinalIgnoreCase)
            || ids.Contains("cat-b-privacy-bg-apps", StringComparer.OrdinalIgnoreCase);

        var appliedDetails = new List<string>();

        if (needsSoftwareHive)
        {
            var softwareHive = Path.Combine(mountDir, "Windows", "System32", "config", "SOFTWARE");
            await WithLoadedHiveAsync(SoftwareMountKey, softwareHive, async () =>
            {
                foreach (var id in ids)
                {
                    switch (id)
                    {
                        case "cat-b-privacy-diag-required":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "AllowTelemetry", 1, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "MaxTelemetryAllowed", 1, ct).ConfigureAwait(false);
                            appliedDetails.Add("AllowTelemetry=1");
                            break;

                        case "cat-b-privacy-advertising-id":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy", 1, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\CloudContent", "DisableTailoredExperiencesWithDiagnosticData", 1, ct).ConfigureAwait(false);
                            appliedDetails.Add("AdvertisingInfo=Disabled");
                            break;

                        case "cat-b-privacy-consumer-features":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\CloudContent", "DisableSoftLanding", 1, ct).ConfigureAwait(false);
                            appliedDetails.Add("ConsumerFeatures=Disabled");
                            break;

                        case "cat-b-perm-location":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\LocationAndSensors", "DisableLocation", 1, ct).ConfigureAwait(false);
                            await SetStringAndVerifyAsync($@"{SoftwareMountKey}\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", "Value", "Deny", ct).ConfigureAwait(false);
                            appliedDetails.Add("DisableLocation=1");
                            break;

                        case "cat-b-perm-camera":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\AppPrivacy", "LetAppsAccessCamera", 2, ct).ConfigureAwait(false);
                            await SetStringAndVerifyAsync($@"{SoftwareMountKey}\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam", "Value", "Deny", ct).ConfigureAwait(false);
                            appliedDetails.Add("LetAppsAccessCamera=2");
                            break;

                        case "cat-b-perm-microphone":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\AppPrivacy", "LetAppsAccessMicrophone", 2, ct).ConfigureAwait(false);
                            await SetStringAndVerifyAsync($@"{SoftwareMountKey}\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone", "Value", "Deny", ct).ConfigureAwait(false);
                            appliedDetails.Add("LetAppsAccessMicrophone=2");
                            break;

                        case "cat-b-privacy-bg-apps":
                            // Avoid HKLM AppPrivacy\LetAppsRunInBackground=2 (causes Settings app freezes during Windows Updates).
                            // Safe per-user keys are written to Default\NTUSER.DAT instead.
                            appliedDetails.Add("BackgroundApps=PerUserDefaultOnly");
                            break;

                        case "cat-b-privacy-activity-history":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\System", "UploadUserActivities", 0, ct).ConfigureAwait(false);
                            appliedDetails.Add("ActivityHistory=Disabled");
                            break;

                        case "cat-b-privacy-copilot-policy":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, ct).ConfigureAwait(false);
                            appliedDetails.Add("TurnOffWindowsCopilot=1");
                            break;

                        case "cat-b-privacy-widgets-policy":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, ct).ConfigureAwait(false);
                            appliedDetails.Add("AllowNewsAndInterests=0");
                            break;

                        case "cat-b-gaming-disable-gamedvr":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0, ct).ConfigureAwait(false);
                            appliedDetails.Add("AllowGameDVR=0");
                            break;

                        case "cat-b-privacy-start-websearch":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, ct).ConfigureAwait(false);
                            appliedDetails.Add("DisableSearchBoxSuggestions=1");
                            break;

                        case "cat-b-privacy-lockscreen-tips":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\CloudContent", "DisableWindowsSpotlightFeatures", 1, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\CloudContent", "DisableThirdPartySuggestions", 1, ct).ConfigureAwait(false);
                            appliedDetails.Add("LockScreenTips=Disabled");
                            break;

                        case "cat-b-privacy-delivery-opt":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 1, ct).ConfigureAwait(false);
                            appliedDetails.Add("DODownloadMode=1");
                            break;

                        case "cat-b-privacy-remote-assist":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows NT\Terminal Services", "fAllowToGetHelp", 0, ct).ConfigureAwait(false);
                            appliedDetails.Add("fAllowToGetHelp=0");
                            break;

                        case "cat-b-edge-background-off":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Edge", "StartupBoostEnabled", 0, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Edge", "BackgroundModeEnabled", 0, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Edge", "HubsSidebarEnabled", 0, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Edge", "EdgeShoppingAssistantEnabled", 0, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Edge", "HideFirstRunExperience", 1, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Edge", "AutoImportAtFirstRun", 4, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Edge", "ShowRecommendationsEnabled", 0, ct).ConfigureAwait(false);
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Edge", "PromotionalTabsEnabled", 0, ct).ConfigureAwait(false);
                            appliedDetails.Add("EdgeBackgroundAndFirstRun=Disabled");
                            break;

                        case "cat-b-perf-defender-low-cpu":
                            await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows Defender\Scan", "AvgCPULoadFactor", 25, ct).ConfigureAwait(false);
                            appliedDetails.Add("DefenderAvgCPULoad=25");
                            break;
                    }
                }
            }).ConfigureAwait(false);
        }

        if (needsDefaultUserHive)
        {
            var defaultHive = Path.Combine(mountDir, "Users", "Default", "NTUSER.DAT");
            await WithLoadedHiveAsync(DefaultUserMountKey, defaultHive, async () =>
            {
                if (ids.Contains("cat-b-visual-dark-wallpaper", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0, ct).ConfigureAwait(false);
                    appliedDetails.Add("DefaultDarkTheme=Enabled");

                    var wallRes = ApplyWallpaperFile(mountDir, wallpaperChoice, null, wallpapersDirectory);
                    if (wallRes is { } w)
                    {
                        await SetStringAndVerifyAsync($@"{DefaultUserMountKey}\Control Panel\Desktop", "WallPaper", w.InstalledWindowsPath, ct).ConfigureAwait(false);
                        appliedDetails.Add($"Wallpaper={w.SourceName}");
                    }
                }

                if (ids.Contains("cat-b-gaming-disable-gamedvr", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\System\GameConfigStore", "GameDVR_Enabled", 0, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, ct).ConfigureAwait(false);
                    appliedDetails.Add("GameDVR_Enabled=0");
                }

                if (ids.Contains("cat-b-perf-transparency-off", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0, ct).ConfigureAwait(false);
                    appliedDetails.Add("EnableTransparency=0");
                }

                if (ids.Contains("cat-b-privacy-diag-required", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Diagnostics\DiagTrack", "ShowedToastAtLevel", 1, ct).ConfigureAwait(false);
                }

                if (ids.Contains("cat-b-privacy-advertising-id", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, ct).ConfigureAwait(false);
                }

                if (ids.Contains("cat-b-privacy-consumer-features", StringComparer.OrdinalIgnoreCase))
                {
                    string cdm = $@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
                    foreach (var v in new[] { "SilentInstalledAppsEnabled", "ContentDeliveryAllowed", "OemPreInstalledAppsEnabled", "PreInstalledAppsEnabled", "PreInstalledAppsEverEnabled", "SoftLandingEnabled", "SystemPaneSuggestionsEnabled", "SubscribedContentEnabled", "SubscribedContent-310093Enabled", "SubscribedContent-338387Enabled", "SubscribedContent-338388Enabled", "SubscribedContent-338389Enabled", "SubscribedContent-338393Enabled", "SubscribedContent-353694Enabled", "SubscribedContent-353696Enabled" })
                    {
                        await SetDwordAndVerifyAsync(cdm, v, 0, ct).ConfigureAwait(false);
                    }
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Start_IrisRecommendations", 0, ct).ConfigureAwait(false);
                }

                if (ids.Contains("cat-b-privacy-lockscreen-tips", StringComparer.OrdinalIgnoreCase))
                {
                    string cdm = $@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
                    await SetDwordAndVerifyAsync(cdm, "RotatingLockScreenEnabled", 0, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync(cdm, "RotatingLockScreenOverlayEnabled", 0, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync(cdm, "SubscribedContent-338387Enabled", 0, ct).ConfigureAwait(false);
                }

                if (ids.Contains("cat-b-privacy-start-websearch", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0, ct).ConfigureAwait(false);
                }

                if (ids.Contains("cat-b-privacy-widgets-policy", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa", 0, ct).ConfigureAwait(false);
                }

                if (ids.Contains("cat-b-privacy-copilot-policy", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowCopilotButton", 0, ct).ConfigureAwait(false);
                }

                if (ids.Contains("cat-b-privacy-bg-apps", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle", 0, ct).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
        }

        if (needsSystemHive)
        {
            var systemHive = Path.Combine(mountDir, "Windows", "System32", "config", "SYSTEM");
            await WithLoadedHiveAsync(SystemMountKey, systemHive, async () =>
            {
                if (ids.Contains("cat-b-perf-hibernation-off", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{SystemMountKey}\ControlSet001\Control\Power", "HibernateEnabled", 0, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{SystemMountKey}\ControlSet001\Control\Power", "HibernateEnabledDefault", 0, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{SystemMountKey}\ControlSet001\Control\Session Manager\Power", "HiberbootEnabled", 0, ct).ConfigureAwait(false);
                    appliedDetails.Add("HibernateEnabled=0,HibernateEnabledDefault=0,HiberbootEnabled=0");
                }

                if (ids.Contains("cat-b-perf-sysmain-off", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{SystemMountKey}\ControlSet001\Services\SysMain", "Start", 4, ct).ConfigureAwait(false);
                    appliedDetails.Add("SysMain=Disabled");
                }

                if (ids.Contains("cat-b-edge-background-off", StringComparer.OrdinalIgnoreCase))
                {
                    await SetDwordAndVerifyAsync($@"{SystemMountKey}\ControlSet001\Services\edgeupdate", "Start", 3, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync($@"{SystemMountKey}\ControlSet001\Services\edgeupdatem", "Start", 3, ct).ConfigureAwait(false);
                    appliedDetails.Add("EdgeUpdaters=Manual");
                }
            }).ConfigureAwait(false);
        }

        return (true, string.Join("; ", appliedDetails));
    }

    public async Task<string> ApplyStyleSettingsAsync(
        string mountDir,
        StyleAndOobeSettings style,
        string wallpapersDirectory,
        CancellationToken ct,
        string? customIconsPackDirectory = null)
    {
        if (!style.ApplyCustomStyle)
        {
            return "Out-of-the-box style customization disabled.";
        }

        var defaultHive = Path.Combine(mountDir, "Users", "Default", "NTUSER.DAT");
        var details = new List<string>();

        await WithLoadedHiveAsync(DefaultUserMountKey, defaultHive, async () =>
        {
            var isLight = style.ThemeMode == ThemeModeChoice.Light ? 1 : 0;
            await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", isLight, ct).ConfigureAwait(false);
            await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", isLight, ct).ConfigureAwait(false);
            details.Add($"Theme={style.ThemeMode}");

            var alignVal = style.TaskbarAlignment == TaskbarAlignmentChoice.Left ? 0 : 1;
            var advKey = $@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
            await SetDwordAndVerifyAsync(advKey, "TaskbarAl", alignVal, ct).ConfigureAwait(false);
            await SetDwordAndVerifyAsync(advKey, "ShowTaskViewButton", style.HideTaskViewButton ? 0 : 1, ct).ConfigureAwait(false);
            await SetDwordAndVerifyAsync(advKey, "TaskbarDa", style.HideWidgetsButton ? 0 : 1, ct).ConfigureAwait(false);
            await SetDwordAndVerifyAsync(advKey, "TaskbarMn", style.HideChatButton ? 0 : 1, ct).ConfigureAwait(false);
            await SetDwordAndVerifyAsync(advKey, "HideFileExt", style.ShowFileExtensions ? 0 : 1, ct).ConfigureAwait(false);
            await SetDwordAndVerifyAsync(advKey, "Hidden", style.ShowHiddenFiles ? 1 : 2, ct).ConfigureAwait(false);
            await SetDwordAndVerifyAsync(advKey, "LaunchTo", style.OpenExplorerToThisPc ? 1 : 2, ct).ConfigureAwait(false);
            await SetDwordAndVerifyAsync(advKey, "UseCompactMode", style.UseCompactExplorerView ? 1 : 0, ct).ConfigureAwait(false);
            await SetDwordAndVerifyAsync($@"{advKey}\TaskbarDeveloperSettings", "TaskbarEndTask", style.EnableTaskbarEndTask ? 1 : 0, ct).ConfigureAwait(false);
            await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", style.HideTaskbarSearch ? 0 : 1, ct).ConfigureAwait(false);

            if (style.EnableClipboardHistory)
            {
                await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Clipboard", "EnableClipboardHistory", 1, ct).ConfigureAwait(false);
                details.Add("ClipboardHistory=1");
            }
            if (style.EnableStorageSenseDaily)
            {
                var ss = $@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy";
                await SetDwordAndVerifyAsync(ss, "01", 1, ct).ConfigureAwait(false);
                await SetDwordAndVerifyAsync(ss, "2048", 1, ct).ConfigureAwait(false);
                await SetDwordAndVerifyAsync(ss, "04", 1, ct).ConfigureAwait(false);
                await SetDwordAndVerifyAsync(ss, "08", 1, ct).ConfigureAwait(false);
                await SetDwordAndVerifyAsync(ss, "256", 1, ct).ConfigureAwait(false);
                await SetDwordAndVerifyAsync(ss, "32", 0, ct).ConfigureAwait(false);
                details.Add("StorageSense=1Day");
            }
            details.Add($"Taskbar={style.TaskbarAlignment}");

            if (style.UseClassicContextMenu)
            {
                await SetStringAndVerifyAsync(
                    $@"{DefaultUserMountKey}\Software\Classes\CLSID\{{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}}\InprocServer32",
                    string.Empty,
                    string.Empty,
                    ct).ConfigureAwait(false);
                details.Add("ClassicContextMenu=Enabled");
            }

            if (TryHexToAbgrDword(style.AccentColorHex, out var abgr) &&
                TryHexToArgbDword(style.AccentColorHex, out var argb) &&
                TryBuildAccentPaletteBytes(style.AccentColorHex, out var palette))
            {
                await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "ColorPrevalence", 0, ct).ConfigureAwait(false);
                await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\DWM", "AccentColor", abgr, ct).ConfigureAwait(false);
                await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\DWM", "ColorizationColor", argb, ct).ConfigureAwait(false);
                await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\DWM", "ColorizationAfterglow", argb, ct).ConfigureAwait(false);
                await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentColorMenu", abgr, ct).ConfigureAwait(false);
                await SetDwordAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "StartColorMenu", abgr, ct).ConfigureAwait(false);
                await SetBinaryAndVerifyAsync($@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", palette, ct).ConfigureAwait(false);
                details.Add($"Accent={style.AccentColorHex}");
            }

            var wallRes = ApplyWallpaperFile(mountDir, style.WallpaperChoice, style.CustomWallpaperPath, wallpapersDirectory);
            if (wallRes is { } w)
            {
                await SetStringAndVerifyAsync($@"{DefaultUserMountKey}\Control Panel\Desktop", "WallPaper", w.InstalledWindowsPath, ct).ConfigureAwait(false);
                await SetStringAndVerifyAsync($@"{DefaultUserMountKey}\Control Panel\Desktop", "WallpaperStyle", "10", ct).ConfigureAwait(false);
                await SetStringAndVerifyAsync($@"{DefaultUserMountKey}\Control Panel\Desktop", "TileWallpaper", "0", ct).ConfigureAwait(false);
                details.Add($"Wallpaper={w.SourceName}");
            }

            if (style.IconPack == SystemIconPackChoice.ProjectZeroMinimal &&
                !string.IsNullOrWhiteSpace(customIconsPackDirectory) &&
                Directory.Exists(customIconsPackDirectory))
            {
                var iconsDest = Path.Combine(mountDir, "Windows", "Web", "ProjectZero", "Icons");
                IconPackTintService.StageIconPack(customIconsPackDirectory, iconsDest, style.IconTintHex);

                const string winIconsRoot = @"C:\Windows\Web\ProjectZero\Icons";
                (string Clsid, string ValueName, string IcoFile)[] clsidMappings =
                [
                    ("{20D04FE0-3AEA-1069-A2D8-08002B30309D}", string.Empty, "this-pc.ico"),
                    ("{59031A47-3F72-44A7-89C5-5595FE6B30EE}", string.Empty, "user-folder.ico"),
                    ("{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", string.Empty, "network.ico"),
                    ("{645FF040-5081-101B-9F08-00AA002F954E}", string.Empty, "recycle-empty.ico"),
                    ("{645FF040-5081-101B-9F08-00AA002F954E}", "empty", "recycle-empty.ico"),
                    ("{645FF040-5081-101B-9F08-00AA002F954E}", "full", "recycle-full.ico"),
                    ("{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}", string.Empty, "control-panel.ico"),
                    ("{26EE0668-A00A-44D7-9371-BEB064C98683}", string.Empty, "control-panel.ico"),
                    ("{ED7BA470-8E54-465E-825C-99712043E01C}", string.Empty, "control-panel.ico"),
                    ("{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}", string.Empty, "folder-desktop.ico"),
                    ("{d3162b92-9365-467a-956b-92703aca08af}", string.Empty, "folder-documents.ico"),
                    ("{A8CDFF1C-4878-43be-B5FD-F8091C1C60D0}", string.Empty, "folder-documents.ico"),
                    ("{088e3905-0323-4b02-9826-5d99428e115f}", string.Empty, "folder-downloads.ico"),
                    ("{374DE290-123F-4565-9164-39C4925E467B}", string.Empty, "folder-downloads.ico"),
                    ("{24ad3ad4-a569-4530-98e1-ab02f941dfa4}", string.Empty, "folder-pictures.ico"),
                    ("{3ADD1653-EB32-4cb0-BBD7-DFA0ABB5ACCA}", string.Empty, "folder-pictures.ico"),
                    ("{3dfdf296-dbec-4fb4-81d1-6a3438bcf4de}", string.Empty, "folder-music.ico"),
                    ("{1CF1260C-4DD0-4ebb-811F-33C572699FDE}", string.Empty, "folder-music.ico"),
                    ("{f86fa3ab-70d2-4fc7-9c99-fcbf05467f3a}", string.Empty, "folder-videos.ico"),
                    ("{A0953C92-50DC-43bf-BE83-3742FED03C9C}", string.Empty, "folder-videos.ico"),
                    ("{f874310e-b6b7-47dc-bc84-b9e6b38f5903}", string.Empty, "home.ico"),
                    ("{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}", string.Empty, "gallery.ico"),
                    ("{1777F761-68AD-4D8A-87BD-30B759FA33DD}", string.Empty, "folder-favorites.ico"),
                    ("{BFB9D5E0-C6A9-404C-B2B2-AE6DB6AF4968}", string.Empty, "folder-favorites.ico"),
                    ("{56784854-C6CB-462B-8169-88E350ACB882}", string.Empty, "user-folder.ico"),
                    ("{4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4}", string.Empty, "folder.ico"),
                    ("{7D1D3A04-DEBB-4115-95CF-2F29DA2920DA}", string.Empty, "folder.ico"),
                    ("{0DB7E03F-FC29-4DC6-9020-FF41B59E513A}", string.Empty, "folder.ico")
                ];
                string[] clsidRoots =
                [
                    $@"{DefaultUserMountKey}\Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID",
                    $@"{DefaultUserMountKey}\Software\Classes\CLSID"
                ];
                foreach (var clsidRoot in clsidRoots)
                {
                    foreach (var (clsid, valueName, icoFile) in clsidMappings)
                    {
                        await SetStringAndVerifyAsync($@"{clsidRoot}\{clsid}\DefaultIcon", valueName, $@"{winIconsRoot}\{icoFile},0", ct).ConfigureAwait(false);
                    }
                }

                var defClasses = $@"{DefaultUserMountKey}\Software\Classes";
                await SetStringAndVerifyAsync($@"{defClasses}\Folder\DefaultIcon", string.Empty, $@"{winIconsRoot}\folder.ico,0", ct).ConfigureAwait(false);
                await SetStringAndVerifyAsync($@"{defClasses}\Directory\DefaultIcon", string.Empty, $@"{winIconsRoot}\folder.ico,0", ct).ConfigureAwait(false);
                await SetStringAndVerifyAsync($@"{defClasses}\Drive\DefaultIcon", string.Empty, $@"{winIconsRoot}\drive-fixed.ico,0", ct).ConfigureAwait(false);
                await SetStringAndVerifyAsync($@"{defClasses}\ms-settings\DefaultIcon", string.Empty, $@"{winIconsRoot}\settings.ico,0", ct).ConfigureAwait(false);
                await SetStringAndVerifyAsync($@"{defClasses}\MSEdgeHTM\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-web.ico,0", ct).ConfigureAwait(false);
                await SetStringAndVerifyAsync($@"{defClasses}\MSEdgePDF\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-pdf.ico,0", ct).ConfigureAwait(false);

                (string Folder, string Ico, int ResId)[] defaultFolders =
                [
                    ("Desktop", "folder-desktop.ico", -21769),
                    ("Documents", "folder-documents.ico", -21770),
                    ("Downloads", "folder-downloads.ico", -21798),
                    ("Pictures", "folder-pictures.ico", -21779),
                    ("Music", "folder-music.ico", -21790),
                    ("Videos", "folder-videos.ico", -21791),
                    ("Favorites", "folder-favorites.ico", -21796)
                ];
                foreach (var df in defaultFolders)
                {
                    var folderDir = Path.Combine(mountDir, "Users", "Default", df.Folder);
                    if (!Directory.Exists(folderDir)) continue;
                    var iniPath = Path.Combine(folderDir, "desktop.ini");
                    if (File.Exists(iniPath)) File.SetAttributes(iniPath, FileAttributes.Normal);
                    var content =
                        $"[.ShellClassInfo]{Environment.NewLine}" +
                        $"LocalizedResourceName=@%SystemRoot%\\system32\\shell32.dll,{df.ResId}{Environment.NewLine}" +
                        $"IconResource={winIconsRoot}\\{df.Ico},0{Environment.NewLine}";
                    File.WriteAllText(iniPath, content, Encoding.Unicode);
                    File.SetAttributes(iniPath, FileAttributes.Hidden | FileAttributes.System);
                    var di = new DirectoryInfo(folderDir);
                    di.Attributes |= FileAttributes.ReadOnly;
                }
                details.Add("IconPack=ProjectZeroTitaniumSlate(45)");
            }
        }).ConfigureAwait(false);

        var needsSoftwareUpdates = style.EnableClipboardHistory || style.EnableStorageSenseDaily ||
            (style.IconPack == SystemIconPackChoice.ProjectZeroMinimal &&
             !string.IsNullOrWhiteSpace(customIconsPackDirectory) &&
             Directory.Exists(customIconsPackDirectory));

        if (needsSoftwareUpdates)
        {
            var softwareHive = Path.Combine(mountDir, "Windows", "System32", "config", "SOFTWARE");
            await WithLoadedHiveAsync(SoftwareMountKey, softwareHive, async () =>
            {
                if (style.EnableClipboardHistory)
                {
                    await SetDwordAndVerifyAsync($@"{SoftwareMountKey}\Policies\Microsoft\Windows\System", "AllowClipboardHistory", 1, ct).ConfigureAwait(false);
                }

                if (style.EnableStorageSenseDaily)
                {
                    var ssPolicy = $@"{SoftwareMountKey}\Policies\Microsoft\Windows\StorageSense";
                    await SetDwordAndVerifyAsync(ssPolicy, "AllowStorageSenseGlobal", 1, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync(ssPolicy, "ConfigStorageSenseGlobalCadence", 1, ct).ConfigureAwait(false);
                    await SetDwordAndVerifyAsync(ssPolicy, "AllowStorageSenseTemporaryFilesCleanup", 1, ct).ConfigureAwait(false);
                }

                if (style.IconPack == SystemIconPackChoice.ProjectZeroMinimal &&
                    !string.IsNullOrWhiteSpace(customIconsPackDirectory) &&
                    Directory.Exists(customIconsPackDirectory))
                {
                    await SetStringAndVerifyAsync($@"{SoftwareMountKey}\Microsoft\Windows\CurrentVersion\Explorer", "Max Cached Icons", "4096", ct).ConfigureAwait(false);
                    const string shellIcons = $@"{SoftwareMountKey}\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons";
                    const string winIconsRoot = @"C:\Windows\Web\ProjectZero\Icons";
                    await SetStringAndVerifyAsync(shellIcons, "0", $@"{winIconsRoot}\file-generic.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "1", $@"{winIconsRoot}\file-text.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "3", $@"{winIconsRoot}\folder.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "4", $@"{winIconsRoot}\folder-open.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "5", $@"{winIconsRoot}\folder-open.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "7", $@"{winIconsRoot}\drive-usb.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "8", $@"{winIconsRoot}\drive-fixed.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "9", $@"{winIconsRoot}\drive-network.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "10", $@"{winIconsRoot}\drive-network-off.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "11", $@"{winIconsRoot}\drive-optical.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "15", $@"{winIconsRoot}\drive-network.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "16", $@"{winIconsRoot}\printer.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "17", $@"{winIconsRoot}\this-pc.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "18", $@"{winIconsRoot}\network.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "21", $@"{winIconsRoot}\control-panel.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "29", $@"{winIconsRoot}\shortcut-overlay.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "31", $@"{winIconsRoot}\recycle-empty.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "32", $@"{winIconsRoot}\recycle-full.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "77", $@"{winIconsRoot}\uac-shield.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "106", $@"{winIconsRoot}\settings.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "107", $@"{winIconsRoot}\drive-os.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync(shellIcons, "179", $@"{winIconsRoot}\folder-favorites.ico,0", ct).ConfigureAwait(false);

                    // Safe common file type ProgID + Settings URI DefaultIcon overrides
                    var classes = $@"{SoftwareMountKey}\Classes";
                    await SetStringAndVerifyAsync($@"{classes}\Folder\DefaultIcon", string.Empty, $@"{winIconsRoot}\folder.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\Directory\DefaultIcon", string.Empty, $@"{winIconsRoot}\folder.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\Drive\DefaultIcon", string.Empty, $@"{winIconsRoot}\drive-fixed.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\ms-settings\DefaultIcon", string.Empty, $@"{winIconsRoot}\settings.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\txtfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-text.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\rtffile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-text.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\inifile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-text.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\CompressedFolder\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-archive.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\CABFolder\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-archive.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\batfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-code.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\cmdfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-code.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\VBSFile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-code.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\JSFile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-code.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\WSFFile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-code.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\jpegfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-image.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\pngfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-image.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\Paint.Picture\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-image.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\giffile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-image.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\TIFImage.Document\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-image.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\WMP11.AssocFile.MP3\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-audio.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\WMP11.AssocFile.WAV\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-audio.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\WMP11.AssocFile.FLAC\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-audio.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\SoundRec\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-audio.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\WMP11.AssocFile.MP4\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-video.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\WMP11.AssocFile.MKV\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-video.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\WMP11.AssocFile.AVI\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-video.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\WMP11.AssocFile.MOV\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-video.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\Windows.IsoFile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-iso.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\dllfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-dll.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\sysfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-dll.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\Msi.Package\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-msi.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\regfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-reg.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\ttffile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-font.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\otffile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-font.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\inffile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-config.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\xmlfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-config.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\jsonfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-config.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\Microsoft.PowerShellScript.1\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-ps1.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\MSEdgePDF\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-pdf.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\InternetShortcut\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-web.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\htmlfile\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-web.ico,0", ct).ConfigureAwait(false);
                    await SetStringAndVerifyAsync($@"{classes}\MSEdgeHTM\DefaultIcon", string.Empty, $@"{winIconsRoot}\file-web.ico,0", ct).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
        }

        return string.Join("; ", details);
    }

    public static bool TryHexToAbgrDword(string? hex, out int abgr)
    {
        abgr = 0;
        if (!TryParseHexRgb(hex, out var r, out var g, out var b))
        {
            return false;
        }

        uint val = (0xFFu << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
        abgr = unchecked((int)val);
        return true;
    }

    public static bool TryHexToArgbDword(string? hex, out int argb)
    {
        argb = 0;
        if (!TryParseHexRgb(hex, out var r, out var g, out var b))
        {
            return false;
        }

        uint val = (0xC4u << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
        argb = unchecked((int)val);
        return true;
    }

    public static bool TryBuildAccentPaletteBytes(string? hex, out byte[] palette)
    {
        palette = [];
        if (!TryParseHexRgb(hex, out var r, out var g, out var b))
        {
            return false;
        }

        // Windows 11 Explorer\Accent\AccentPalette stores 8 4-byte (R,G,B,0x00) shades:
        // [0..2] light tints -> [3] base color -> [4..7] dark shades
        ReadOnlySpan<double> shifts = [0.68, 0.48, 0.28, 0.0, -0.16, -0.34, -0.54, -0.72];
        var bytes = new byte[32];
        for (int i = 0; i < 8; i++)
        {
            double f = shifts[i];
            byte sr, sg, sb;
            if (f >= 0)
            {
                sr = (byte)Math.Clamp(Math.Round(r + (255 - r) * f), 0, 255);
                sg = (byte)Math.Clamp(Math.Round(g + (255 - g) * f), 0, 255);
                sb = (byte)Math.Clamp(Math.Round(b + (255 - b) * f), 0, 255);
            }
            else
            {
                double scale = 1.0 + f;
                sr = (byte)Math.Clamp(Math.Round(r * scale), 0, 255);
                sg = (byte)Math.Clamp(Math.Round(g * scale), 0, 255);
                sb = (byte)Math.Clamp(Math.Round(b * scale), 0, 255);
            }

            int off = i * 4;
            bytes[off] = sr;
            bytes[off + 1] = sg;
            bytes[off + 2] = sb;
            bytes[off + 3] = 0x00;
        }

        palette = bytes;
        return true;
    }

    private static bool TryParseHexRgb(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(hex) || hex.Equals("Default", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var clean = hex.Trim().TrimStart('#');
        if (clean.Length != 6)
        {
            return false;
        }

        return byte.TryParse(clean[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }

    private static (string InstalledWindowsPath, string SourceName)? ApplyWallpaperFile(
        string mountDir,
        WallpaperChoice choice,
        string? customPath,
        string wallpapersDirectory)
    {
        var src = WallpaperAssetResolver.Resolve(wallpapersDirectory, choice, customPath);

        if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
        {
            return null;
        }

        var ext = Path.GetExtension(src);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".jpg";
        var fileName = $"project-zero-default{ext}";
        var destDir = Path.Combine(mountDir, "Windows", "Web", "Wallpaper", "ProjectZero");
        Directory.CreateDirectory(destDir);
        File.Copy(src, Path.Combine(destDir, fileName), overwrite: true);

        return ($@"C:\Windows\Web\Wallpaper\ProjectZero\{fileName}", Path.GetFileName(src));
    }

    private async Task WithLoadedHiveAsync(string mountKey, string hiveFilePath, Func<Task> action)
    {
        if (!File.Exists(hiveFilePath))
        {
            throw new FileNotFoundException($"Offline registry hive not found at '{hiveFilePath}'.", hiveFilePath);
        }

        _logger.Info("Registry", $"Loading offline hive '{hiveFilePath}' at {mountKey}...");
        var load = await RunRegAsync($"load {mountKey} \"{hiveFilePath}\"", CancellationToken.None).ConfigureAwait(false);
        if (load.ExitCode != 0)
        {
            throw new InvalidOperationException($"Failed to load hive '{hiveFilePath}': {load.StdErr} {load.StdOut}".Trim());
        }

        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();

            for (var attempt = 1; attempt <= 3; attempt++)
            {
                var unload = await RunRegAsync($"unload {mountKey}", CancellationToken.None).ConfigureAwait(false);
                if (unload.ExitCode == 0)
                {
                    _logger.Info("Registry", $"Unloaded offline hive {mountKey}.");
                    break;
                }

                if (attempt == 3)
                {
                    _logger.Error("Registry", $"Could not unload hive {mountKey}: {unload.StdErr}");
                }
                else
                {
                    await Task.Delay(300).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task SetBinaryAndVerifyAsync(string keyPath, string valueName, byte[] data, CancellationToken ct)
    {
        var hex = Convert.ToHexString(data);
        var add = await RunRegAsync($"add \"{keyPath}\" /v \"{valueName}\" /t REG_BINARY /d {hex} /f", ct).ConfigureAwait(false);
        if (add.ExitCode != 0)
        {
            throw new InvalidOperationException($"reg add failed for {keyPath}\\{valueName}: {add.StdErr}");
        }

        var query = await RunRegAsync($"query \"{keyPath}\" /v \"{valueName}\"", ct).ConfigureAwait(false);
        if (query.ExitCode != 0)
        {
            throw new InvalidOperationException($"Verification reg query failed for {keyPath}\\{valueName}.");
        }
    }

    private async Task SetDwordAndVerifyAsync(string keyPath, string valueName, int data, CancellationToken ct)
    {
        var hexValue = $"0x{unchecked((uint)data):x}";
        var add = await RunRegAsync($"add \"{keyPath}\" /v \"{valueName}\" /t REG_DWORD /d {hexValue} /f", ct).ConfigureAwait(false);
        if (add.ExitCode != 0)
        {
            throw new InvalidOperationException($"reg add failed for {keyPath}\\{valueName}: {add.StdErr}");
        }

        var query = await RunRegAsync($"query \"{keyPath}\" /v \"{valueName}\"", ct).ConfigureAwait(false);
        if (query.ExitCode != 0)
        {
            throw new InvalidOperationException($"Verification reg query failed for {keyPath}\\{valueName}.");
        }
    }

    private async Task SetStringAndVerifyAsync(string keyPath, string valueName, string data, CancellationToken ct)
    {
        var valArg = string.IsNullOrEmpty(valueName) ? "/ve" : $"/v \"{valueName}\"";
        var add = await RunRegAsync($"add \"{keyPath}\" {valArg} /t REG_SZ /d \"{data}\" /f", ct).ConfigureAwait(false);
        if (add.ExitCode != 0)
        {
            throw new InvalidOperationException($"reg add failed for {keyPath}\\{valueName}: {add.StdErr}");
        }

        var query = await RunRegAsync($"query \"{keyPath}\" {valArg}", ct).ConfigureAwait(false);
        if (query.ExitCode != 0)
        {
            throw new InvalidOperationException($"Verification reg query failed for {keyPath}\\{valueName}.");
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunRegAsync(string arguments, CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = RegExe,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);

        return (process.ExitCode, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
    }
}
