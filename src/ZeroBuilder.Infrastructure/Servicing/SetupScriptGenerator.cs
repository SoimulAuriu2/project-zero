using System.Text;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Generates a fast (~2-3 second) PowerShell script executed during the Windows Setup 'specialize'
/// pass via $OEM$. Applies machine policies, Clipboard History policy, Storage Sense policy,
/// all 45 Titanium-Slate Shell Icons & ProgIDs, and Default\NTUSER.DAT user defaults ONLY.
/// Heavy AppX/Capability/Feature removals run cleanly inside ProjectZero-Oobe.ps1 with live progress UI
/// so Windows Setup never hangs on a blank black screen.
/// </summary>
public static class SetupScriptGenerator
{
    public static string GenerateSpecializeScript(
        IReadOnlyList<EvaluatedModification> evaluated,
        WallpaperChoice wallpaperChoice,
        string? wallpaperFileName,
        StyleAndOobeSettings? style,
        bool hasCustomIcons)
    {
        ArgumentNullException.ThrowIfNull(evaluated);
        var effectiveStyle = style ?? new StyleAndOobeSettings();

        var sb = new StringBuilder();
        sb.AppendLine("# PROJECT ZERO — Fast Setup Specialize Script (Registry & Defaults Only, ~2s)");
        sb.AppendLine("# Never disables Windows Defender, Windows Update, or Microsoft Store.");
        sb.AppendLine();
        sb.AppendLine("$ErrorActionPreference = 'Continue'");
        sb.AppendLine("$LogDir = 'C:\\Windows\\Setup\\Scripts'");
        sb.AppendLine("New-Item -ItemType Directory -Path $LogDir -Force -ErrorAction SilentlyContinue | Out-Null");
        sb.AppendLine("$LogPath = Join-Path $LogDir 'ProjectZero-Apply.log'");
        sb.AppendLine("function Write-PZLog([string]$msg) {");
        sb.AppendLine("    $ts = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')");
        sb.AppendLine("    Add-Content -Path $LogPath -Value \"[$ts] $msg\" -Encoding UTF8 -ErrorAction SilentlyContinue");
        sb.AppendLine("}");
        sb.AppendLine("Write-PZLog 'Starting PROJECT ZERO fast specialize pass...'");
        sb.AppendLine("foreach ($pzDir in @('C:\\Windows\\Web\\ProjectZero', 'C:\\Program Files\\Project Zero', 'C:\\Windows\\Setup\\ProjectZero')) {");
        sb.AppendLine("    if (Test-Path $pzDir) { Get-ChildItem -Path $pzDir -Recurse -File -Force -ErrorAction SilentlyContinue | ForEach-Object { if ($_.Attributes -band [System.IO.FileAttributes]::ReadOnly) { $_.Attributes = $_.Attributes -band (-bnot [System.IO.FileAttributes]::ReadOnly) } } }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("function Normalize-RegRoot([string]$Key) {");
        sb.AppendLine("    if ($Key.StartsWith('HKLM\\')) { return 'HKEY_LOCAL_MACHINE\\' + $Key.Substring(5) }");
        sb.AppendLine("    return $Key");
        sb.AppendLine("}");
        sb.AppendLine("function Set-RegDword([string]$Key, [string]$Name, [object]$Value) {");
        sb.AppendLine("    try {");
        sb.AppendLine("        [int64]$n = [int64]$Value");
        sb.AppendLine("        $signed = if ($n -lt 0) { [int32]$n } else { [System.BitConverter]::ToInt32([System.BitConverter]::GetBytes([uint32]$n), 0) }");
        sb.AppendLine("        [Microsoft.Win32.Registry]::SetValue((Normalize-RegRoot $Key), $Name, $signed, [Microsoft.Win32.RegistryValueKind]::DWord)");
        sb.AppendLine("    } catch [System.UnauthorizedAccessException] {");
        sb.AppendLine("        if ($Name -ne 'TaskbarDa') { Write-PZLog \"Set-RegDword warn ($Key\\$Name): $_\" }");
        sb.AppendLine("    } catch { Write-PZLog \"Set-RegDword warn ($Key\\$Name): $_\" }");
        sb.AppendLine("}");
        sb.AppendLine("function Set-RegString([string]$Key, [string]$Name, [string]$Value) {");
        sb.AppendLine("    try {");
        sb.AppendLine("        [Microsoft.Win32.Registry]::SetValue((Normalize-RegRoot $Key), $Name, [string]$Value, [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("    } catch { Write-PZLog \"Set-RegString warn ($Key\\$Name): $_\" }");
        sb.AppendLine("}");
        sb.AppendLine();

        // Keep OOBE BypassNRO and fast first-logon flags active regardless of order
        sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\OOBE' 'BypassNRO' 1");
        sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' 'EnableFirstLogonAnimation' 0");
        sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' 'DelayedDesktopSwitchTimeout' 0");
        sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\OOBE' 'DisablePrivacyExperience' 1");
        sb.AppendLine(@"Set-RegDword 'HKLM\SYSTEM\CurrentControlSet\Control\BitLocker' 'PreventDeviceEncryption' 1");
        if (effectiveStyle.DisableReservedStorage)
        {
            sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\ReserveManager' 'ShippedWithReserves' 0");
        }
        if (effectiveStyle.AccountMode != AccountSetupMode.OnlineMicrosoftAccount)
        {
            sb.AppendLine("# Defer console-flashing tzsync / rgnupdt scheduled tasks until first-boot setup finishes");
            sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\Microsoft\Windows\Time Zone\SynchronizeTimeZone' 'Enabled' 0");
            sb.AppendLine("& C:\\Windows\\System32\\schtasks.exe /change /tn '\\Microsoft\\Windows\\Time Zone\\SynchronizeTimeZone' /disable 2>&1 | Out-Null");
            sb.AppendLine("& C:\\Windows\\System32\\schtasks.exe /change /tn '\\Microsoft\\Windows\\International\\Synchronize Language Settings' /disable 2>&1 | Out-Null");
        }

        var approved = evaluated
            .Where(e => e.IsApproved && !e.IsLocked && !ProtectedComponentGuard.IsLocked(e.Definition))
            .ToList();

        // 1. Machine Policies (HKLM\SOFTWARE\Policies\...)
        var policyIds = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.OfflineRegistry)
            .Select(e => e.Definition.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var disableGetStarted = approved.Any(e => e.Definition.Id.Equals("cat-a-getstarted", StringComparison.OrdinalIgnoreCase));

        if (policyIds.Count > 0 || disableGetStarted)
        {
            sb.AppendLine("# 1. Approved Privacy & Gaming Policies");
            if (disableGetStarted)
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableGetStarted' 1");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableSoftLanding' 1");
            }
            if (policyIds.Contains("cat-b-privacy-diag-required"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection' 'AllowTelemetry' 1");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection' 'AllowTelemetry' 1");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection' 'MaxTelemetryAllowed' 1");
            }
            if (policyIds.Contains("cat-b-privacy-advertising-id"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo' 'DisabledByGroupPolicy' 1");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableTailoredExperiencesWithDiagnosticData' 1");
            }
            if (policyIds.Contains("cat-b-privacy-consumer-features"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableWindowsConsumerFeatures' 1");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableSoftLanding' 1");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableCloudOptimizedContent' 1");
            }
            if (policyIds.Contains("cat-b-perm-location"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors' 'DisableLocation' 1");
                sb.AppendLine(@"Set-RegString 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location' 'Value' 'Deny'");
            }
            if (policyIds.Contains("cat-b-perm-camera"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy' 'LetAppsAccessCamera' 2");
                sb.AppendLine(@"Set-RegString 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam' 'Value' 'Deny'");
            }
            if (policyIds.Contains("cat-b-perm-microphone"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy' 'LetAppsAccessMicrophone' 2");
                sb.AppendLine(@"Set-RegString 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone' 'Value' 'Deny'");
            }
            if (policyIds.Contains("cat-b-privacy-bg-apps"))
            {
                // Avoid HKLM AppPrivacy\LetAppsRunInBackground=2 (causes Settings app freezes during Windows Updates).
                // Safe per-user keys are applied in Default\NTUSER.DAT and SetupExecutor instead.
            }
            if (policyIds.Contains("cat-b-privacy-activity-history"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\System' 'EnableActivityFeed' 0");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\System' 'PublishUserActivities' 0");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\System' 'UploadUserActivities' 0");
            }
            if (policyIds.Contains("cat-b-privacy-copilot-policy"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot' 'TurnOffWindowsCopilot' 1");
            if (policyIds.Contains("cat-b-privacy-widgets-policy"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Dsh' 'AllowNewsAndInterests' 0");
            if (policyIds.Contains("cat-b-gaming-disable-gamedvr"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\GameDVR' 'AllowGameDVR' 0");
            if (policyIds.Contains("cat-b-privacy-start-websearch"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\Explorer' 'DisableSearchBoxSuggestions' 1");
            if (policyIds.Contains("cat-b-privacy-lockscreen-tips"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableWindowsSpotlightFeatures' 1");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableThirdPartySuggestions' 1");
            }
            if (policyIds.Contains("cat-b-privacy-delivery-opt"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization' 'DODownloadMode' 1");
            if (policyIds.Contains("cat-b-privacy-remote-assist"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services' 'fAllowToGetHelp' 0");
            if (policyIds.Contains("cat-b-edge-background-off"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Edge' 'StartupBoostEnabled' 0");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Edge' 'BackgroundModeEnabled' 0");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Edge' 'HubsSidebarEnabled' 0");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Edge' 'EdgeShoppingAssistantEnabled' 0");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Edge' 'HideFirstRunExperience' 1");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Edge' 'AutoImportAtFirstRun' 4");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Edge' 'ShowRecommendationsEnabled' 0");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Edge' 'PromotionalTabsEnabled' 0");
                sb.AppendLine(@"if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\edgeupdate') { Set-RegDword 'HKLM\SYSTEM\CurrentControlSet\Services\edgeupdate' 'Start' 3 }");
                sb.AppendLine(@"if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\edgeupdatem') { Set-RegDword 'HKLM\SYSTEM\CurrentControlSet\Services\edgeupdatem' 'Start' 3 }");
            }
            if (policyIds.Contains("cat-b-perf-hibernation-off"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SYSTEM\CurrentControlSet\Control\Power' 'HibernateEnabled' 0");
                sb.AppendLine(@"Set-RegDword 'HKLM\SYSTEM\CurrentControlSet\Control\Power' 'HibernateEnabledDefault' 0");
                sb.AppendLine(@"Set-RegDword 'HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power' 'HiberbootEnabled' 0");
                sb.AppendLine("& C:\\Windows\\System32\\powercfg.exe /hibernate off 2>&1 | Out-Null");
                sb.AppendLine("& C:\\Windows\\System32\\powercfg.exe /change hibernate-timeout-ac 0 2>&1 | Out-Null");
                sb.AppendLine("& C:\\Windows\\System32\\powercfg.exe /change hibernate-timeout-dc 0 2>&1 | Out-Null");
                sb.AppendLine("& C:\\Windows\\System32\\powercfg.exe /setacvalueindex SCHEME_CURRENT SUB_SLEEP HIBERNATEIDLE 0 2>&1 | Out-Null");
                sb.AppendLine("& C:\\Windows\\System32\\powercfg.exe /setdcvalueindex SCHEME_CURRENT SUB_SLEEP HIBERNATEIDLE 0 2>&1 | Out-Null");
                sb.AppendLine("& C:\\Windows\\System32\\powercfg.exe /setactive SCHEME_CURRENT 2>&1 | Out-Null");
            }
            if (policyIds.Contains("cat-b-perf-sysmain-off"))
            {
                sb.AppendLine(@"if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\SysMain') { Set-RegDword 'HKLM\SYSTEM\CurrentControlSet\Services\SysMain' 'Start' 4 }");
            }
            if (policyIds.Contains("cat-b-perf-defender-low-cpu"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows Defender\Scan' 'AvgCPULoadFactor' 25");
            }
            sb.AppendLine();
        }

        // 2. Built-in Productivity Policies (Clipboard History + Storage Sense 1-day)
        if (effectiveStyle.EnableClipboardHistory)
        {
            sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\System' 'AllowClipboardHistory' 1");
        }
        if (effectiveStyle.EnableStorageSenseDaily)
        {
            sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\StorageSense' 'AllowStorageSenseGlobal' 1");
            sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\StorageSense' 'ConfigStorageSenseGlobalCadence' 1");
            sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\StorageSense' 'AllowStorageSenseTemporaryFilesCleanup' 1");
        }
        sb.AppendLine();

        // Configure a clean minimal Start layout (CloudContent policies are emitted only inside their opted-in blocks above)
        sb.AppendLine(@"Set-RegString 'HKLM\SOFTWARE\Microsoft\PolicyManager\current\device\Start' 'ConfigureStartPins' '{""pinnedList"":[{""packagedAppId"":""Microsoft.WindowsStore_8wekyb3d8bbwe!App""},{""packagedAppId"":""windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel""},{""desktopAppLink"":""%APPDATA%\\Microsoft\\Windows\\Start Menu\\Programs\\File Explorer.lnk""},{""desktopAppLink"":""%ALLUSERSPROFILE%\\Microsoft\\Windows\\Start Menu\\Programs\\Microsoft Edge.lnk""}]}'");
        sb.AppendLine();

        // 3. Machine-wide 46-Icon Titanium-Slate Shell Icons & Safe ProgIDs
        if (effectiveStyle.ApplyCustomStyle && effectiveStyle.IconPack == SystemIconPackChoice.ProjectZeroMinimal && hasCustomIcons)
        {
            sb.AppendLine("# 3. System-wide 46-Icon Titanium-Slate & Prism Suite");
            sb.AppendLine(@"Set-RegString 'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer' 'Max Cached Icons' '4096'");
            sb.AppendLine("$si = 'HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Shell Icons'");
            sb.AppendLine("$ir = 'C:\\Windows\\Web\\ProjectZero\\Icons'");
            sb.AppendLine("Set-RegString $si '0' \"$ir\\file-generic.ico,0\"");
            sb.AppendLine("Set-RegString $si '1' \"$ir\\file-text.ico,0\"");
            sb.AppendLine("Set-RegString $si '3' \"$ir\\folder.ico,0\"");
            sb.AppendLine("Set-RegString $si '4' \"$ir\\folder-open.ico,0\"");
            sb.AppendLine("Set-RegString $si '5' \"$ir\\folder-open.ico,0\"");
            sb.AppendLine("Set-RegString $si '7' \"$ir\\drive-usb.ico,0\"");
            sb.AppendLine("Set-RegString $si '8' \"$ir\\drive-fixed.ico,0\"");
            sb.AppendLine("Set-RegString $si '9' \"$ir\\drive-network.ico,0\"");
            sb.AppendLine("Set-RegString $si '10' \"$ir\\drive-network-off.ico,0\"");
            sb.AppendLine("Set-RegString $si '11' \"$ir\\drive-optical.ico,0\"");
            sb.AppendLine("Set-RegString $si '15' \"$ir\\drive-network.ico,0\"");
            sb.AppendLine("Set-RegString $si '16' \"$ir\\printer.ico,0\"");
            sb.AppendLine("Set-RegString $si '17' \"$ir\\this-pc.ico,0\"");
            sb.AppendLine("Set-RegString $si '18' \"$ir\\network.ico,0\"");
            sb.AppendLine("Set-RegString $si '21' \"$ir\\control-panel.ico,0\"");
            sb.AppendLine("Set-RegString $si '29' \"$ir\\shortcut-overlay.ico,0\"");
            sb.AppendLine("Set-RegString $si '31' \"$ir\\recycle-empty.ico,0\"");
            sb.AppendLine("Set-RegString $si '32' \"$ir\\recycle-full.ico,0\"");
            sb.AppendLine("Set-RegString $si '77' \"$ir\\uac-shield.ico,0\"");
            sb.AppendLine("Set-RegString $si '106' \"$ir\\settings.ico,0\"");
            sb.AppendLine("Set-RegString $si '107' \"$ir\\drive-os.ico,0\"");
            sb.AppendLine("Set-RegString $si '179' \"$ir\\folder-favorites.ico,0\"");
            sb.AppendLine("try {");
            sb.AppendLine("    $wsh = New-Object -ComObject WScript.Shell");
            sb.AppendLine("    $sysLinks = @(");
            sb.AppendLine("        @{ Path='C:\\Users\\Default\\AppData\\Roaming\\Microsoft\\Windows\\Start Menu\\Programs\\System Tools\\Control Panel.lnk'; Ico='control-panel.ico' },");
            sb.AppendLine("        @{ Path='C:\\Users\\Default\\AppData\\Roaming\\Microsoft\\Windows\\Start Menu\\Programs\\File Explorer.lnk'; Ico='explorer.ico' },");
            sb.AppendLine("        @{ Path='C:\\Users\\Public\\Desktop\\Microsoft Edge.lnk'; Ico='edge.ico' },");
            sb.AppendLine("        @{ Path='C:\\ProgramData\\Microsoft\\Windows\\Start Menu\\Programs\\Microsoft Edge.lnk'; Ico='edge.ico' }");
            sb.AppendLine("    )");
            sb.AppendLine("    foreach ($sl in $sysLinks) {");
            sb.AppendLine("        $icoFile = Join-Path $ir $sl.Ico");
            sb.AppendLine("        if ((Test-Path $sl.Path) -and (Test-Path $icoFile)) {");
            sb.AppendLine("            $sc = $wsh.CreateShortcut($sl.Path)");
            sb.AppendLine("            $sc.IconLocation = \"$icoFile,0\"");
            sb.AppendLine("            $sc.Save()");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("} catch {}");
            sb.AppendLine();
        }

        // 4. Default User Hive (NTUSER.DAT) Defaults
        sb.AppendLine("# 4. Default User Profile (NTUSER.DAT) Defaults");
        sb.AppendLine("$defHive = 'C:\\Users\\Default\\NTUSER.DAT'");
        sb.AppendLine("$defKey = 'HKLM\\PZ_ONLINE_DEFAULT'");
        sb.AppendLine("& C:\\Windows\\System32\\reg.exe load $defKey $defHive | Out-Null");
        sb.AppendLine("if ($LASTEXITCODE -eq 0) {");
        sb.AppendLine("    try {");
        sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Serialize\" 'StartupDelayInMSec' 0");
        sb.AppendLine("        Set-RegString \"$defKey\\Control Panel\\Desktop\" 'MenuShowDelay' '150'");

        if (policyIds.Contains("cat-b-gaming-disable-gamedvr"))
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\System\\GameConfigStore\" 'GameDVR_Enabled' 0");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\GameDVR\" 'AppCaptureEnabled' 0");
        }

        if (policyIds.Contains("cat-b-perf-transparency-off"))
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" 'EnableTransparency' 0");
        }

        if (policyIds.Contains("cat-b-privacy-diag-required"))
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Privacy\" 'TailoredExperiencesWithDiagnosticDataEnabled' 0");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Diagnostics\\DiagTrack\" 'ShowedToastAtLevel' 1");
        }

        if (policyIds.Contains("cat-b-privacy-advertising-id"))
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\AdvertisingInfo\" 'Enabled' 0");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Privacy\" 'TailoredExperiencesWithDiagnosticDataEnabled' 0");
        }

        if (policyIds.Contains("cat-b-privacy-consumer-features"))
        {
            sb.AppendLine("        $cdm = \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\ContentDeliveryManager\"");
            sb.AppendLine("        foreach ($v in @('SilentInstalledAppsEnabled','ContentDeliveryAllowed','OemPreInstalledAppsEnabled','PreInstalledAppsEnabled','PreInstalledAppsEverEnabled','SoftLandingEnabled','SystemPaneSuggestionsEnabled','SubscribedContentEnabled','SubscribedContent-310093Enabled','SubscribedContent-338387Enabled','SubscribedContent-338388Enabled','SubscribedContent-338389Enabled','SubscribedContent-338393Enabled','SubscribedContent-353694Enabled','SubscribedContent-353696Enabled')) { Set-RegDword $cdm $v 0 }");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\UserProfileEngagement\" 'ScoobeSystemSettingEnabled' 0");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced\" 'Start_IrisRecommendations' 0");
        }

        if (policyIds.Contains("cat-b-privacy-lockscreen-tips"))
        {
            sb.AppendLine("        $cdm = \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\ContentDeliveryManager\"");
            sb.AppendLine("        foreach ($v in @('RotatingLockScreenEnabled','RotatingLockScreenOverlayEnabled','SubscribedContent-338387Enabled')) { Set-RegDword $cdm $v 0 }");
        }

        if (policyIds.Contains("cat-b-privacy-start-websearch"))
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Policies\\Microsoft\\Windows\\Explorer\" 'DisableSearchBoxSuggestions' 1");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Search\" 'BingSearchEnabled' 0");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\SearchSettings\" 'IsDynamicSearchBoxEnabled' 0");
        }

        if (policyIds.Contains("cat-b-privacy-widgets-policy"))
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced\" 'TaskbarDa' 0");
        }

        if (policyIds.Contains("cat-b-privacy-copilot-policy"))
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Policies\\Microsoft\\Windows\\WindowsCopilot\" 'TurnOffWindowsCopilot' 1");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced\" 'ShowCopilotButton' 0");
        }

        if (policyIds.Contains("cat-b-privacy-bg-apps"))
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\BackgroundAccessApplications\" 'GlobalUserDisabled' 1");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Search\" 'BackgroundAppGlobalToggle' 0");
        }

        if (effectiveStyle.EnableClipboardHistory)
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Clipboard\" 'EnableClipboardHistory' 1");
        }

        if (effectiveStyle.EnableStorageSenseDaily)
        {
            sb.AppendLine("        $ss = \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\StorageSense\\Parameters\\StoragePolicy\"");
            sb.AppendLine("        Set-RegDword $ss '01' 1");
            sb.AppendLine("        Set-RegDword $ss '2048' 1");
            sb.AppendLine("        Set-RegDword $ss '04' 1");
            sb.AppendLine("        Set-RegDword $ss '08' 1");
            sb.AppendLine("        Set-RegDword $ss '256' 1");
            sb.AppendLine("        Set-RegDword $ss '32' 0");
        }

        if (disableGetStarted)
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Policies\\Microsoft\\Windows\\CloudContent\" 'DisableWindowsSpotlightWindowsWelcomeExperience' 1");
            sb.AppendLine("        $cdmGs = \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\ContentDeliveryManager\"");
            sb.AppendLine("        Set-RegDword $cdmGs 'SoftLandingEnabled' 0");
            sb.AppendLine("        Set-RegDword $cdmGs 'SubscribedContent-310093Enabled' 0");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\UserProfileEngagement\" 'ScoobeSystemSettingEnabled' 0");
        }

        var removeOneDrive = approved.Any(e => e.Definition.Id.Equals("cat-a-onedrive", StringComparison.OrdinalIgnoreCase));
        if (removeOneDrive)
        {
            sb.AppendLine("        & C:\\Windows\\System32\\reg.exe delete \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\" /v OneDriveSetup /f 2>&1 | Out-Null");
        }

        if (effectiveStyle.ApplyCustomStyle)
        {
            var isLight = effectiveStyle.ThemeMode == ThemeModeChoice.Light ? 1 : 0;
            sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" 'AppsUseLightTheme' {isLight}");
            sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" 'SystemUsesLightTheme' {isLight}");
            if (isLight == 0)
            {
                sb.AppendLine("        Set-RegString \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\" 'CurrentTheme' 'C:\\Windows\\Resources\\Themes\\dark.theme'");
                sb.AppendLine("        Set-RegString \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\" 'InstallTheme' 'C:\\Windows\\Resources\\Themes\\dark.theme'");
            }

            var alignVal = effectiveStyle.TaskbarAlignment == TaskbarAlignmentChoice.Left ? 0 : 1;
            sb.AppendLine("        $adv = \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced\"");
            sb.AppendLine($"        Set-RegDword $adv 'TaskbarAl' {alignVal}");
            sb.AppendLine($"        Set-RegDword $adv 'ShowTaskViewButton' {(effectiveStyle.HideTaskViewButton ? 0 : 1)}");
            sb.AppendLine($"        Set-RegDword $adv 'TaskbarDa' {(effectiveStyle.HideWidgetsButton ? 0 : 1)}");
            sb.AppendLine($"        Set-RegDword $adv 'TaskbarMn' {(effectiveStyle.HideChatButton ? 0 : 1)}");
            sb.AppendLine($"        Set-RegDword $adv 'HideFileExt' {(effectiveStyle.ShowFileExtensions ? 0 : 1)}");
            sb.AppendLine($"        Set-RegDword $adv 'Hidden' {(effectiveStyle.ShowHiddenFiles ? 1 : 2)}");
            sb.AppendLine($"        Set-RegDword $adv 'LaunchTo' {(effectiveStyle.OpenExplorerToThisPc ? 1 : 2)}");
            sb.AppendLine($"        Set-RegDword $adv 'UseCompactMode' {(effectiveStyle.UseCompactExplorerView ? 1 : 0)}");
            sb.AppendLine($"        Set-RegDword \"$adv\\TaskbarDeveloperSettings\" 'TaskbarEndTask' {(effectiveStyle.EnableTaskbarEndTask ? 1 : 0)}");
            sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Search\" 'SearchboxTaskbarMode' {(effectiveStyle.HideTaskbarSearch ? 0 : 1)}");

            if (effectiveStyle.UseClassicContextMenu)
            {
                sb.AppendLine("        Set-RegString \"$defKey\\Software\\Classes\\CLSID\\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\\InprocServer32\" '' ''");
            }

            if (OfflineRegistryServicer.TryHexToAbgrDword(effectiveStyle.AccentColorHex, out var abgr) &&
                OfflineRegistryServicer.TryHexToArgbDword(effectiveStyle.AccentColorHex, out var argb) &&
                OfflineRegistryServicer.TryBuildAccentPaletteBytes(effectiveStyle.AccentColorHex, out var palette))
            {
                var paletteCsv = string.Join(",", palette);
                var abgrU = unchecked((uint)abgr);
                var argbU = unchecked((uint)argb);
                sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" 'ColorPrevalence' 0");
                sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\DWM\" 'AccentColor' {abgrU}");
                sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\DWM\" 'ColorizationColor' {argbU}");
                sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\DWM\" 'ColorizationAfterglow' {argbU}");
                sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Accent\" 'AccentColorMenu' {abgrU}");
                sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Accent\" 'StartColorMenu' {abgrU}");
                sb.AppendLine($"        [Microsoft.Win32.Registry]::SetValue((Normalize-RegRoot \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Accent\"), 'AccentPalette', ([byte[]]@({paletteCsv})), [Microsoft.Win32.RegistryValueKind]::Binary)");
            }

            if (!string.IsNullOrWhiteSpace(wallpaperFileName))
            {
                var winWall = $@"C:\Windows\Web\Wallpaper\ProjectZero\{wallpaperFileName}";
                sb.AppendLine($"        Set-RegString \"$defKey\\Control Panel\\Desktop\" 'WallPaper' '{EscapePs(winWall)}'");
                sb.AppendLine("        Set-RegString \"$defKey\\Control Panel\\Desktop\" 'WallpaperStyle' '10'");
                sb.AppendLine("        Set-RegString \"$defKey\\Control Panel\\Desktop\" 'TileWallpaper' '0'");
                sb.AppendLine("        $cdm = \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\ContentDeliveryManager\"");
                sb.AppendLine("        Set-RegDword $cdm 'SubscribedContent-338387Enabled' 0");
                sb.AppendLine("        Set-RegDword $cdm 'RotatingLockScreenEnabled' 0");
                sb.AppendLine("        Set-RegDword $cdm 'RotatingLockScreenOverlayEnabled' 0");
                sb.AppendLine("        Set-RegDword $cdm 'ContentDeliveryAllowed' 0");
                sb.AppendLine("        Set-RegDword $cdm 'SilentInstalledAppsEnabled' 0");
                sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\HideDesktopIcons\\NewStartPanel\" '{2cc5ca98-6485-489a-920e-b3e88a6ccce3}' 1");
            }

            if (effectiveStyle.IconPack == SystemIconPackChoice.ProjectZeroMinimal && hasCustomIcons)
            {
                sb.AppendLine("        $ir = 'C:\\Windows\\Web\\ProjectZero\\Icons'");
                sb.AppendLine("        $clsidIconMap = @(");
                sb.AppendLine("            @{ Id='{20D04FE0-3AEA-1069-A2D8-08002B30309D}'; Val='';      Ico='this-pc.ico' },");
                sb.AppendLine("            @{ Id='{59031A47-3F72-44A7-89C5-5595FE6B30EE}'; Val='';      Ico='user-folder.ico' },");
                sb.AppendLine("            @{ Id='{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}'; Val='';      Ico='network.ico' },");
                sb.AppendLine("            @{ Id='{645FF040-5081-101B-9F08-00AA002F954E}'; Val='';      Ico='recycle-empty.ico' },");
                sb.AppendLine("            @{ Id='{645FF040-5081-101B-9F08-00AA002F954E}'; Val='empty'; Ico='recycle-empty.ico' },");
                sb.AppendLine("            @{ Id='{645FF040-5081-101B-9F08-00AA002F954E}'; Val='full';  Ico='recycle-full.ico' },");
                sb.AppendLine("            @{ Id='{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}'; Val='';      Ico='control-panel.ico' },");
                sb.AppendLine("            @{ Id='{26EE0668-A00A-44D7-9371-BEB064C98683}'; Val='';      Ico='control-panel.ico' },");
                sb.AppendLine("            @{ Id='{ED7BA470-8E54-465E-825C-99712043E01C}'; Val='';      Ico='control-panel.ico' },");
                sb.AppendLine("            @{ Id='{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}'; Val='';      Ico='folder-desktop.ico' },");
                sb.AppendLine("            @{ Id='{d3162b92-9365-467a-956b-92703aca08af}'; Val='';      Ico='folder-documents.ico' },");
                sb.AppendLine("            @{ Id='{A8CDFF1C-4878-43be-B5FD-F8091C1C60D0}'; Val='';      Ico='folder-documents.ico' },");
                sb.AppendLine("            @{ Id='{088e3905-0323-4b02-9826-5d99428e115f}'; Val='';      Ico='folder-downloads.ico' },");
                sb.AppendLine("            @{ Id='{374DE290-123F-4565-9164-39C4925E467B}'; Val='';      Ico='folder-downloads.ico' },");
                sb.AppendLine("            @{ Id='{24ad3ad4-a569-4530-98e1-ab02f941dfa4}'; Val='';      Ico='folder-pictures.ico' },");
                sb.AppendLine("            @{ Id='{3ADD1653-EB32-4cb0-BBD7-DFA0ABB5ACCA}'; Val='';      Ico='folder-pictures.ico' },");
                sb.AppendLine("            @{ Id='{3dfdf296-dbec-4fb4-81d1-6a3438bcf4de}'; Val='';      Ico='folder-music.ico' },");
                sb.AppendLine("            @{ Id='{1CF1260C-4DD0-4ebb-811F-33C572699FDE}'; Val='';      Ico='folder-music.ico' },");
                sb.AppendLine("            @{ Id='{f86fa3ab-70d2-4fc7-9c99-fcbf05467f3a}'; Val='';      Ico='folder-videos.ico' },");
                sb.AppendLine("            @{ Id='{A0953C92-50DC-43bf-BE83-3742FED03C9C}'; Val='';      Ico='folder-videos.ico' },");
                sb.AppendLine("            @{ Id='{f874310e-b6b7-47dc-bc84-b9e6b38f5903}'; Val='';      Ico='home.ico' },");
                sb.AppendLine("            @{ Id='{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}'; Val='';      Ico='gallery.ico' },");
                sb.AppendLine("            @{ Id='{1777F761-68AD-4D8A-87BD-30B759FA33DD}'; Val='';      Ico='folder-favorites.ico' },");
                sb.AppendLine("            @{ Id='{BFB9D5E0-C6A9-404C-B2B2-AE6DB6AF4968}'; Val='';      Ico='folder-favorites.ico' },");
                sb.AppendLine("            @{ Id='{56784854-C6CB-462B-8169-88E350ACB882}'; Val='';      Ico='user-folder.ico' },");
                sb.AppendLine("            @{ Id='{4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4}'; Val='';      Ico='folder.ico' },");
                sb.AppendLine("            @{ Id='{7D1D3A04-DEBB-4115-95CF-2F29DA2920DA}'; Val='';      Ico='folder.ico' },");
                sb.AppendLine("            @{ Id='{0DB7E03F-FC29-4DC6-9020-FF41B59E513A}'; Val='';      Ico='folder.ico' }");
                sb.AppendLine("        )");
                sb.AppendLine("        foreach ($root in @(\"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\CLSID\", \"$defKey\\Software\\Classes\\CLSID\")) {");
                sb.AppendLine("            foreach ($entry in $clsidIconMap) {");
                sb.AppendLine("                Set-RegString \"$root\\$($entry.Id)\\DefaultIcon\" $entry.Val \"$ir\\$($entry.Ico),0\"");
                sb.AppendLine("            }");
                sb.AppendLine("        }");
                sb.AppendLine("        $defCls = \"$defKey\\Software\\Classes\"");
                sb.AppendLine("        Set-RegString \"$defCls\\Folder\\DefaultIcon\" '' \"$ir\\folder.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\Directory\\DefaultIcon\" '' \"$ir\\folder.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\Drive\\DefaultIcon\" '' \"$ir\\drive-fixed.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\ms-settings\\DefaultIcon\" '' \"$ir\\settings.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\txtfile\\DefaultIcon\" '' \"$ir\\file-text.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\rtffile\\DefaultIcon\" '' \"$ir\\file-text.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\inifile\\DefaultIcon\" '' \"$ir\\file-text.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\CompressedFolder\\DefaultIcon\" '' \"$ir\\file-archive.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\CABFolder\\DefaultIcon\" '' \"$ir\\file-archive.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\batfile\\DefaultIcon\" '' \"$ir\\file-code.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\cmdfile\\DefaultIcon\" '' \"$ir\\file-code.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\VBSFile\\DefaultIcon\" '' \"$ir\\file-code.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\JSFile\\DefaultIcon\" '' \"$ir\\file-code.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\WSFFile\\DefaultIcon\" '' \"$ir\\file-code.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\jpegfile\\DefaultIcon\" '' \"$ir\\file-image.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\pngfile\\DefaultIcon\" '' \"$ir\\file-image.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\Paint.Picture\\DefaultIcon\" '' \"$ir\\file-image.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\giffile\\DefaultIcon\" '' \"$ir\\file-image.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\TIFImage.Document\\DefaultIcon\" '' \"$ir\\file-image.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\WMP11.AssocFile.MP3\\DefaultIcon\" '' \"$ir\\file-audio.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\WMP11.AssocFile.WAV\\DefaultIcon\" '' \"$ir\\file-audio.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\WMP11.AssocFile.FLAC\\DefaultIcon\" '' \"$ir\\file-audio.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\SoundRec\\DefaultIcon\" '' \"$ir\\file-audio.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\WMP11.AssocFile.MP4\\DefaultIcon\" '' \"$ir\\file-video.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\WMP11.AssocFile.MKV\\DefaultIcon\" '' \"$ir\\file-video.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\WMP11.AssocFile.AVI\\DefaultIcon\" '' \"$ir\\file-video.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\WMP11.AssocFile.MOV\\DefaultIcon\" '' \"$ir\\file-video.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\Windows.IsoFile\\DefaultIcon\" '' \"$ir\\file-iso.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\dllfile\\DefaultIcon\" '' \"$ir\\file-dll.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\sysfile\\DefaultIcon\" '' \"$ir\\file-dll.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\Msi.Package\\DefaultIcon\" '' \"$ir\\file-msi.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\regfile\\DefaultIcon\" '' \"$ir\\file-reg.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\ttffile\\DefaultIcon\" '' \"$ir\\file-font.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\otffile\\DefaultIcon\" '' \"$ir\\file-font.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\inffile\\DefaultIcon\" '' \"$ir\\file-config.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\xmlfile\\DefaultIcon\" '' \"$ir\\file-config.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\jsonfile\\DefaultIcon\" '' \"$ir\\file-config.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\Microsoft.PowerShellScript.1\\DefaultIcon\" '' \"$ir\\file-ps1.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\MSEdgePDF\\DefaultIcon\" '' \"$ir\\file-pdf.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\InternetShortcut\\DefaultIcon\" '' \"$ir\\file-web.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\htmlfile\\DefaultIcon\" '' \"$ir\\file-web.ico,0\"");
                sb.AppendLine("        Set-RegString \"$defCls\\MSEdgeHTM\\DefaultIcon\" '' \"$ir\\file-web.ico,0\"");
                sb.AppendLine("        $defFolders = @(");
                sb.AppendLine("            @{ Name='Desktop';   Ico='folder-desktop.ico';   ResId=-21769 },");
                sb.AppendLine("            @{ Name='Documents'; Ico='folder-documents.ico'; ResId=-21770 },");
                sb.AppendLine("            @{ Name='Downloads'; Ico='folder-downloads.ico'; ResId=-21798 },");
                sb.AppendLine("            @{ Name='Pictures';  Ico='folder-pictures.ico';  ResId=-21779 },");
                sb.AppendLine("            @{ Name='Music';     Ico='folder-music.ico';     ResId=-21790 },");
                sb.AppendLine("            @{ Name='Videos';    Ico='folder-videos.ico';    ResId=-21791 },");
                sb.AppendLine("            @{ Name='Favorites'; Ico='folder-favorites.ico'; ResId=-21796 }");
                sb.AppendLine("        )");
                sb.AppendLine("        foreach ($df in $defFolders) {");
                sb.AppendLine("            $fDir = Join-Path 'C:\\Users\\Default' $df.Name");
                sb.AppendLine("            $fIco = Join-Path $ir $df.Ico");
                sb.AppendLine("            if ((Test-Path $fDir) -and (Test-Path $fIco)) {");
                sb.AppendLine("                $ini = Join-Path $fDir 'desktop.ini'");
                sb.AppendLine("                if (Test-Path $ini) { & C:\\Windows\\System32\\attrib.exe -h -s $ini | Out-Null }");
                sb.AppendLine("                Set-Content -Path $ini -Value \"[.ShellClassInfo]`r`nLocalizedResourceName=@%SystemRoot%\\system32\\shell32.dll,$($df.ResId)`r`nIconResource=$fIco,0\" -Encoding Unicode -Force");
                sb.AppendLine("                & C:\\Windows\\System32\\attrib.exe +h +s $ini | Out-Null");
                sb.AppendLine("                & C:\\Windows\\System32\\attrib.exe +r $fDir | Out-Null");
                sb.AppendLine("            }");
                sb.AppendLine("        }");
            }
        }
        else if (policyIds.Contains("cat-b-visual-dark-wallpaper"))
        {
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" 'AppsUseLightTheme' 0");
            sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" 'SystemUsesLightTheme' 0");
            sb.AppendLine("        Set-RegString \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\" 'CurrentTheme' 'C:\\Windows\\Resources\\Themes\\dark.theme'");
            sb.AppendLine("        Set-RegString \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\" 'InstallTheme' 'C:\\Windows\\Resources\\Themes\\dark.theme'");
        }

        sb.AppendLine("    } finally {");
        sb.AppendLine("        [GC]::Collect(); [GC]::WaitForPendingFinalizers()");
        sb.AppendLine("        for ($i = 0; $i -lt 3; $i++) {");
        sb.AppendLine("            & C:\\Windows\\System32\\reg.exe unload $defKey | Out-Null");
        sb.AppendLine("            if ($LASTEXITCODE -eq 0) { break }");
        sb.AppendLine("            Start-Sleep -Milliseconds 300");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("} else { Write-PZLog 'Warning: Could not load Default User NTUSER.DAT hive.' }");
        sb.AppendLine();
        sb.AppendLine("Write-PZLog 'PROJECT ZERO fast specialize pass finished.'");
        return sb.ToString();
    }

    /// <summary>
    /// Generates a user-facing C:\Windows\Setup\ProjectZero\Restore-Defaults.ps1 script so users can cleanly
    /// revert custom Titanium-Slate icons and optional policies back to stock Windows 11 defaults at any time.
    /// Never modifies Windows Defender, Windows Update, or Microsoft Store.
    /// </summary>
    public static string GenerateRestoreDefaultsScript()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# PROJECT ZERO - Restore Stock Windows 11 Icons and Policies");
        sb.AppendLine("# Run as Administrator. Preserves Windows Defender, Windows Update, and Microsoft Store.");
        sb.AppendLine("param([switch]$IconsOnly)");
        sb.AppendLine();
        sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
        sb.AppendLine("Write-Host 'Restoring stock Windows 11 Explorer and Shell icons...' -ForegroundColor Cyan");
        sb.AppendLine();
        sb.AppendLine("Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer' -Name 'Max Cached Icons' -ErrorAction SilentlyContinue");
        sb.AppendLine("$shellIcons = 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Shell Icons'");
        sb.AppendLine("if (Test-Path $shellIcons) {");
        sb.AppendLine("    '0','1','2','3','4','5','7','8','9','10','11','15','16','17','18','21','29','31','32','77','106','107','179' | ForEach-Object {");
        sb.AppendLine("        Remove-ItemProperty -Path $shellIcons -Name $_ -ErrorAction SilentlyContinue");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("$progIds = @('Folder','Directory','Drive','ms-settings','txtfile','rtffile','inifile','CompressedFolder','CABFolder','batfile','cmdfile','VBSFile','JSFile','WSFFile','jpegfile','pngfile','Paint.Picture','giffile','TIFImage.Document','WMP11.AssocFile.MP3','WMP11.AssocFile.WAV','WMP11.AssocFile.FLAC','SoundRec','WMP11.AssocFile.MP4','WMP11.AssocFile.MKV','WMP11.AssocFile.AVI','WMP11.AssocFile.MOV','Windows.IsoFile','dllfile','sysfile','Msi.Package','regfile','ttffile','otffile','inffile','xmlfile','jsonfile','Microsoft.PowerShellScript.1','MSEdgePDF','InternetShortcut','htmlfile','MSEdgeHTM')");
        sb.AppendLine("$stockProgIds = @{");
        sb.AppendLine("    'Folder'='%SystemRoot%\\System32\\shell32.dll,3'; 'Directory'='%SystemRoot%\\System32\\shell32.dll,3'; 'Drive'='%SystemRoot%\\System32\\shell32.dll,8';");
        sb.AppendLine("    'txtfile'='%SystemRoot%\\system32\\imageres.dll,-102'; 'inifile'='%SystemRoot%\\system32\\imageres.dll,-69'; 'inffile'='%SystemRoot%\\system32\\imageres.dll,-69';");
        sb.AppendLine("    'CompressedFolder'='%SystemRoot%\\System32\\zipfldr.dll'; 'CABFolder'='%SystemRoot%\\system32\\cabview.dll,0';");
        sb.AppendLine("    'batfile'='%SystemRoot%\\System32\\imageres.dll,-68'; 'cmdfile'='%SystemRoot%\\System32\\imageres.dll,-68';");
        sb.AppendLine("    'VBSFile'='%SystemRoot%\\System32\\WScript.exe,2'; 'JSFile'='%SystemRoot%\\System32\\WScript.exe,3'; 'WSFFile'='%SystemRoot%\\System32\\WScript.exe,2';");
        sb.AppendLine("    'jpegfile'='%SystemRoot%\\System32\\imageres.dll,-72'; 'pngfile'='%SystemRoot%\\System32\\imageres.dll,-83';");
        sb.AppendLine("    'giffile'='%SystemRoot%\\System32\\imageres.dll,-71'; 'TIFImage.Document'='%SystemRoot%\\System32\\imageres.dll,-122';");
        sb.AppendLine("    'WMP11.AssocFile.MP3'='%SystemRoot%\\system32\\wmploc.dll,-732'; 'WMP11.AssocFile.WAV'='%SystemRoot%\\system32\\wmploc.dll,-734'; 'WMP11.AssocFile.FLAC'='%SystemRoot%\\system32\\wmploc.dll,-738';");
        sb.AppendLine("    'WMP11.AssocFile.MP4'='%SystemRoot%\\system32\\wmploc.dll,-730'; 'WMP11.AssocFile.MKV'='%SystemRoot%\\system32\\wmploc.dll,-730'; 'WMP11.AssocFile.AVI'='%SystemRoot%\\system32\\wmploc.dll,-731'; 'WMP11.AssocFile.MOV'='%SystemRoot%\\system32\\wmploc.dll,-730';");
        sb.AppendLine("    'Windows.IsoFile'='%SystemRoot%\\System32\\imageres.dll,-5205'; 'dllfile'='%SystemRoot%\\system32\\imageres.dll,-67'; 'sysfile'='%SystemRoot%\\system32\\imageres.dll,-67';");
        sb.AppendLine("    'Msi.Package'='%SystemRoot%\\System32\\msiexec.exe,0'; 'regfile'='%SystemRoot%\\regedit.exe,1';");
        sb.AppendLine("    'ttffile'='%SystemRoot%\\System32\\fontext.dll,-419'; 'otffile'='%SystemRoot%\\System32\\fontext.dll,-419';");
        sb.AppendLine("    'xmlfile'='%SystemRoot%\\System32\\msxml3.dll,0'; 'InternetShortcut'='%SystemRoot%\\System32\\url.dll,5';");
        sb.AppendLine("    'htmlfile'='%ProgramFiles%\\Internet Explorer\\iexplore.exe,-17';");
        sb.AppendLine("    'MSEdgeHTM'='%ProgramFiles(x86)%\\Microsoft\\Edge\\Application\\msedge.exe,0'; 'MSEdgePDF'='%ProgramFiles(x86)%\\Microsoft\\Edge\\Application\\msedge.exe,13'");
        sb.AppendLine("}");
        sb.AppendLine("foreach ($p in $progIds) {");
        sb.AppendLine("    $cuCur = Get-ItemPropertyValue -Path \"Registry::HKEY_CURRENT_USER\\Software\\Classes\\$p\\DefaultIcon\" -Name '(default)' -ErrorAction SilentlyContinue");
        sb.AppendLine("    if ($cuCur -like '*ProjectZero\\Icons*') {");
        sb.AppendLine("        Remove-Item -Path \"Registry::HKEY_CURRENT_USER\\Software\\Classes\\$p\\DefaultIcon\" -Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("    }");
        sb.AppendLine("    $lmCur = Get-ItemPropertyValue -Path \"Registry::HKEY_LOCAL_MACHINE\\SOFTWARE\\Classes\\$p\\DefaultIcon\" -Name '(default)' -ErrorAction SilentlyContinue");
        sb.AppendLine("    if ($lmCur -like '*ProjectZero\\Icons*') {");
        sb.AppendLine("        if ($stockProgIds.ContainsKey($p)) {");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue(\"HKEY_LOCAL_MACHINE\\SOFTWARE\\Classes\\$p\\DefaultIcon\", '', $stockProgIds[$p], [Microsoft.Win32.RegistryValueKind]::ExpandString)");
        sb.AppendLine("        } else {");
        sb.AppendLine("            Remove-Item -Path \"Registry::HKEY_LOCAL_MACHINE\\SOFTWARE\\Classes\\$p\\DefaultIcon\" -Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine("Remove-Item -Path 'HKCU:\\Software\\Classes\\ms-settings\\DefaultIcon' -Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("Unregister-ScheduledTask -TaskName 'ProjectZeroIconSync' -Confirm:$false -ErrorAction SilentlyContinue");
        sb.AppendLine("& C:\\Windows\\System32\\schtasks.exe /delete /tn 'ProjectZeroIconSync' /f 2>&1 | Out-Null");
        sb.AppendLine();
        sb.AppendLine("$defHive = 'C:\\Users\\Default\\NTUSER.DAT'");
        sb.AppendLine("$defLoaded = $false");
        sb.AppendLine("if (Test-Path $defHive) {");
        sb.AppendLine("    & C:\\Windows\\System32\\reg.exe load 'HKLM\\PZ_RESTORE_DEF' $defHive 2>&1 | Out-Null");
        sb.AppendLine("    if ($LASTEXITCODE -eq 0) { $defLoaded = $true }");
        sb.AppendLine("}");
        sb.AppendLine("try {");
        sb.AppendLine("    $clsidRoots = @('HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\CLSID', 'HKCU:\\Software\\Classes\\CLSID')");
        sb.AppendLine("    if ($defLoaded) { $clsidRoots += @('Registry::HKEY_LOCAL_MACHINE\\PZ_RESTORE_DEF\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\CLSID', 'Registry::HKEY_LOCAL_MACHINE\\PZ_RESTORE_DEF\\Software\\Classes\\CLSID') }");
        sb.AppendLine("    $clsids = @('{20D04FE0-3AEA-1069-A2D8-08002B30309D}','{59031A47-3F72-44A7-89C5-5595FE6B30EE}','{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}','{645FF040-5081-101B-9F08-00AA002F954E}','{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}','{26EE0668-A00A-44D7-9371-BEB064C98683}','{ED7BA470-8E54-465E-825C-99712043E01C}','{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}','{d3162b92-9365-467a-956b-92703aca08af}','{A8CDFF1C-4878-43be-B5FD-F8091C1C60D0}','{088e3905-0323-4b02-9826-5d99428e115f}','{374DE290-123F-4565-9164-39C4925E467B}','{24ad3ad4-a569-4530-98e1-ab02f941dfa4}','{3ADD1653-EB32-4cb0-BBD7-DFA0ABB5ACCA}','{3dfdf296-dbec-4fb4-81d1-6a3438bcf4de}','{1CF1260C-4DD0-4ebb-811F-33C572699FDE}','{f86fa3ab-70d2-4fc7-9c99-fcbf05467f3a}','{A0953C92-50DC-43bf-BE83-3742FED03C9C}','{f874310e-b6b7-47dc-bc84-b9e6b38f5903}','{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}','{1777F761-68AD-4D8A-87BD-30B759FA33DD}','{BFB9D5E0-C6A9-404C-B2B2-AE6DB6AF4968}','{56784854-C6CB-462B-8169-88E350ACB882}','{4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4}','{7D1D3A04-DEBB-4115-95CF-2F29DA2920DA}','{0DB7E03F-FC29-4DC6-9020-FF41B59E513A}')");
        sb.AppendLine("    foreach ($root in $clsidRoots) {");
        sb.AppendLine("        foreach ($id in $clsids) {");
        sb.AppendLine("            $k = Join-Path $root \"$id\\DefaultIcon\"");
        sb.AppendLine("            if (Test-Path $k) { Remove-Item -Path $k -Recurse -Force -ErrorAction SilentlyContinue }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("    if ($defLoaded) {");
        sb.AppendLine("        foreach ($p in $progIds) {");
        sb.AppendLine("            $dp = \"Registry::HKEY_LOCAL_MACHINE\\PZ_RESTORE_DEF\\Software\\Classes\\$p\\DefaultIcon\"");
        sb.AppendLine("            $dv = Get-ItemPropertyValue -Path $dp -Name '(default)' -ErrorAction SilentlyContinue");
        sb.AppendLine("            if ($dv -like '*ProjectZero\\Icons*') { Remove-Item -Path $dp -Recurse -Force -ErrorAction SilentlyContinue }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("} finally {");
        sb.AppendLine("    if ($defLoaded) { [gc]::Collect(); [gc]::WaitForPendingFinalizers(); & C:\\Windows\\System32\\reg.exe unload 'HKLM\\PZ_RESTORE_DEF' 2>&1 | Out-Null }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("$wsh = New-Object -ComObject WScript.Shell");
        sb.AppendLine("foreach ($lnk in @(");
        sb.AppendLine("    (Join-Path $env:APPDATA 'Microsoft\\Windows\\Start Menu\\Programs\\File Explorer.lnk'),");
        sb.AppendLine("    (Join-Path $env:APPDATA 'Microsoft\\Internet Explorer\\Quick Launch\\User Pinned\\TaskBar\\File Explorer.lnk'),");
        sb.AppendLine("    'C:\\Users\\Default\\AppData\\Roaming\\Microsoft\\Windows\\Start Menu\\Programs\\File Explorer.lnk'");
        sb.AppendLine(")) {");
        sb.AppendLine("    if (Test-Path $lnk) {");
        sb.AppendLine("        $sc = $wsh.CreateShortcut($lnk)");
        sb.AppendLine("        if ($sc.IconLocation -like '*ProjectZero\\Icons*') {");
        sb.AppendLine("            $sc.IconLocation = '%SystemRoot%\\explorer.exe,0'");
        sb.AppendLine("            $sc.Save()");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine("foreach ($lnk in @(");
        sb.AppendLine("    (Join-Path $env:APPDATA 'Microsoft\\Windows\\Start Menu\\Programs\\System Tools\\Control Panel.lnk'),");
        sb.AppendLine("    'C:\\Users\\Default\\AppData\\Roaming\\Microsoft\\Windows\\Start Menu\\Programs\\System Tools\\Control Panel.lnk'");
        sb.AppendLine(")) {");
        sb.AppendLine("    if (Test-Path $lnk) {");
        sb.AppendLine("        $sc = $wsh.CreateShortcut($lnk)");
        sb.AppendLine("        if ($sc.IconLocation -like '*ProjectZero\\Icons*') {");
        sb.AppendLine("            $sc.IconLocation = '%SystemRoot%\\System32\\imageres.dll,-27'");
        sb.AppendLine("            $sc.Save()");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine("foreach ($lnk in @(");
        sb.AppendLine("    (Join-Path $env:PUBLIC 'Desktop\\Microsoft Edge.lnk'),");
        sb.AppendLine("    (Join-Path $env:USERPROFILE 'Desktop\\Microsoft Edge.lnk'),");
        sb.AppendLine("    (Join-Path $env:ProgramData 'Microsoft\\Windows\\Start Menu\\Programs\\Microsoft Edge.lnk'),");
        sb.AppendLine("    (Join-Path $env:APPDATA 'Microsoft\\Windows\\Start Menu\\Programs\\Microsoft Edge.lnk'),");
        sb.AppendLine("    (Join-Path $env:APPDATA 'Microsoft\\Internet Explorer\\Quick Launch\\User Pinned\\TaskBar\\Microsoft Edge.lnk')");
        sb.AppendLine(")) {");
        sb.AppendLine("    if (Test-Path $lnk) {");
        sb.AppendLine("        $sc = $wsh.CreateShortcut($lnk)");
        sb.AppendLine("        if ($sc.IconLocation -like '*ProjectZero\\Icons*') {");
        sb.AppendLine("            $sc.IconLocation = '%ProgramFiles(x86)%\\Microsoft\\Edge\\Application\\msedge.exe,0'");
        sb.AppendLine("            $sc.Save()");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("foreach ($profileDir in @($env:USERPROFILE, 'C:\\Users\\Default')) {");
        sb.AppendLine("    foreach ($f in @('Desktop','Documents','Downloads','Pictures','Music','Videos','Favorites')) {");
        sb.AppendLine("        $ini = Join-Path (Join-Path $profileDir $f) 'desktop.ini'");
        sb.AppendLine("        if (Test-Path $ini) {");
        sb.AppendLine("            $lines = Get-Content -Path $ini -ErrorAction SilentlyContinue");
        sb.AppendLine("            if ($lines -and (($lines -join \"`n\") -like '*ProjectZero\\Icons*')) {");
        sb.AppendLine("                & attrib.exe -h -s $ini | Out-Null");
        sb.AppendLine("                $kept = @($lines | Where-Object { $_ -notmatch '^IconResource=.*ProjectZero\\\\Icons' })");
        sb.AppendLine("                if ($kept | Where-Object { $_ -match '^LocalizedResourceName=' }) {");
        sb.AppendLine("                    Set-Content -Path $ini -Value ($kept -join \"`r`n\") -Encoding Unicode -Force");
        sb.AppendLine("                    & attrib.exe +h +s $ini | Out-Null");
        sb.AppendLine("                } else {");
        sb.AppendLine("                    Remove-Item -LiteralPath $ini -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("if (-not $IconsOnly) {");
        sb.AppendLine("    Write-Host 'Reverting Project Zero optional privacy and Edge policies...' -ForegroundColor Cyan");
        sb.AppendLine("    $policyPaths = @(");
        sb.AppendLine("        'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\DataCollection',");
        sb.AppendLine("        'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\AdvertisingInfo',");
        sb.AppendLine("        'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\CloudContent',");
        sb.AppendLine("        'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\WindowsCopilot',");
        sb.AppendLine("        'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Dsh',");
        sb.AppendLine("        'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\GameDVR',");
        sb.AppendLine("        'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\DeliveryOptimization',");
        sb.AppendLine("        'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\LocationAndSensors',");
        sb.AppendLine("        'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Edge'");
        sb.AppendLine("    )");
        sb.AppendLine("    foreach ($pp in $policyPaths) {");
        sb.AppendLine("        if (Test-Path $pp) { Remove-Item -Path $pp -Recurse -Force -ErrorAction SilentlyContinue }");
        sb.AppendLine("    }");
        sb.AppendLine("    foreach ($apName in @('LetAppsAccessCamera','LetAppsAccessMicrophone','LetAppsRunInBackground')) {");
        sb.AppendLine("        Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\AppPrivacy' -Name $apName -ErrorAction SilentlyContinue");
        sb.AppendLine("    }");
        sb.AppendLine("    foreach ($sysName in @('EnableActivityFeed','PublishUserActivities','UploadUserActivities')) {");
        sb.AppendLine("        Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\System' -Name $sysName -ErrorAction SilentlyContinue");
        sb.AppendLine("    }");
        sb.AppendLine("    Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\CloudContent' -Name 'DisableGetStarted' -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\CloudContent' -Name 'DisableSoftLanding' -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-ItemProperty -Path 'HKCU:\\Software\\Policies\\Microsoft\\Windows\\CloudContent' -Name 'DisableWindowsSpotlightWindowsWelcomeExperience' -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Dsh' -Name 'AllowNewsAndInterests' -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\DataCollection' -Name 'AllowTelemetry' -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows NT\\Terminal Services' -Name 'fAllowToGetHelp' -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Microsoft\\PolicyManager\\current\\device\\Start' -Name 'ConfigureStartPins' -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows Defender\\Scan' -Name 'AvgCPULoadFactor' -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-ItemProperty -Path 'HKLM:\\SOFTWARE\\Policies\\Microsoft\\Windows\\Explorer' -Name 'DisableSearchBoxSuggestions' -ErrorAction SilentlyContinue");
        sb.AppendLine("    if (Test-Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\SysMain') { Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\SysMain' -Name 'Start' -Value 2 -Type DWord -ErrorAction SilentlyContinue }");
        sb.AppendLine("    if (Test-Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\edgeupdate') { Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Services\\edgeupdate' -Name 'Start' -Value 2 -Type DWord -ErrorAction SilentlyContinue }");
        sb.AppendLine("    Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Power' -Name 'HibernateEnabled' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Power' -Name 'HibernateEnabledDefault' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Session Manager\\Power' -Name 'HiberbootEnabled' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    & C:\\Windows\\System32\\powercfg.exe /hibernate on 2>&1 | Out-Null");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize' -Name 'EnableTransparency' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-Item -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Policies\\DataCollection' -Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("    foreach ($cs in @('location','webcam','microphone')) {");
        sb.AppendLine("        $p = \"HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\CapabilityAccessManager\\ConsentStore\\$cs\"");
        sb.AppendLine("        if (Test-Path $p) { Set-ItemProperty -Path $p -Name 'Value' -Value 'Allow' -Type String -ErrorAction SilentlyContinue }");
        sb.AppendLine("        $cp = \"HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\CapabilityAccessManager\\ConsentStore\\$cs\"");
        sb.AppendLine("        if (Test-Path $cp) { Set-ItemProperty -Path $cp -Name 'Value' -Value 'Allow' -Type String -ErrorAction SilentlyContinue }");
        sb.AppendLine("    }");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\AdvertisingInfo' -Name 'Enabled' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Search' -Name 'BingSearchEnabled' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\SearchSettings' -Name 'IsDynamicSearchBoxEnabled' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\GameDVR' -Name 'AppCaptureEnabled' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\System\\GameConfigStore' -Name 'GameDVR_Enabled' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\BackgroundAccessApplications' -Name 'GlobalUserDisabled' -Value 0 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Search' -Name 'BackgroundAppGlobalToggle' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced' -Name 'ShowCopilotButton' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\ContentDeliveryManager' -Name 'SoftLandingEnabled' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\ContentDeliveryManager' -Name 'SubscribedContent-310093Enabled' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\UserProfileEngagement' -Name 'ScoobeSystemSettingEnabled' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Set-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced' -Name 'Start_IrisRecommendations' -Value 1 -Type DWord -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-ItemProperty -Path 'HKCU:\\Software\\Policies\\Microsoft\\Windows\\Explorer' -Name 'DisableSearchBoxSuggestions' -ErrorAction SilentlyContinue");
        sb.AppendLine("    Remove-Item -Path 'HKCU:\\Software\\Policies\\Microsoft\\Windows\\WindowsCopilot' -Recurse -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("& C:\\Windows\\System32\\ie4uinit.exe -show | Out-Null");
        sb.AppendLine("Write-Host 'Done. Sign out or restart File Explorer to complete icon cache refresh.' -ForegroundColor Green");
        return sb.ToString();
    }

    /// <summary>
    /// Generates a double-clickable / Run-as-Admin CMD wrapper so users can invoke Restore-Defaults.ps1
    /// cleanly even when Windows PowerShell ExecutionPolicy defaults to Restricted.
    /// </summary>
    public static string GenerateRestoreDefaultsLauncherCmd()
    {
        return string.Join("\r\n",
        [
            "@echo off",
            "net session >nul 2>&1",
            "if not %errorlevel%==0 (",
            "    echo Please right-click Restore-Defaults.cmd and choose \"Run as administrator\".",
            "    pause",
            "    exit /b 1",
            ")",
            "powershell.exe -NoProfile -ExecutionPolicy Bypass -File \"%~dp0Restore-Defaults.ps1\" %*",
            "echo.",
            "pause",
            string.Empty
        ]);
    }

    private static string EscapePs(string s) => s.Replace("'", "''");
}
