using System.Text;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Generates a transparent, auditable PowerShell customization script executed once during the
/// Windows Setup 'specialize' pass via $OEM$ when using Fast Light ISO mode (zero 25 GB WIM mount).
/// Uses [Microsoft.Win32.Registry]::SetValue to avoid PowerShell 5.1 signed DWORD overflows and
/// empty-string argument stripping. Never disables Defender, Windows Update, or Microsoft Store.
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

        var sb = new StringBuilder();
        sb.AppendLine("# PROJECT ZERO — Setup Specialize Script");
        sb.AppendLine("# Applies user-approved modifications once during Windows Setup (SYSTEM).");
        sb.AppendLine("# Never disables Windows Defender, Windows Update, or Microsoft Store.");
        sb.AppendLine();
        sb.AppendLine("$ErrorActionPreference = 'Continue'");
        sb.AppendLine("$LogPath = 'C:\\Windows\\Setup\\Scripts\\ProjectZero-Apply.log'");
        sb.AppendLine("function Write-PZLog([string]$msg) {");
        sb.AppendLine("    $ts = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')");
        sb.AppendLine("    Add-Content -Path $LogPath -Value \"[$ts] $msg\" -Encoding UTF8 -ErrorAction SilentlyContinue");
        sb.AppendLine("}");
        sb.AppendLine("Write-PZLog 'Starting PROJECT ZERO specialize customization...'");
        sb.AppendLine();
        sb.AppendLine("function Normalize-RegRoot([string]$Key) {");
        sb.AppendLine("    if ($Key.StartsWith('HKLM\\')) { return 'HKEY_LOCAL_MACHINE\\' + $Key.Substring(5) }");
        sb.AppendLine("    return $Key");
        sb.AppendLine("}");
        sb.AppendLine("function Set-RegDword([string]$Key, [string]$Name, [int]$Value) {");
        sb.AppendLine("    [Microsoft.Win32.Registry]::SetValue((Normalize-RegRoot $Key), $Name, $Value, [Microsoft.Win32.RegistryValueKind]::DWord)");
        sb.AppendLine("}");
        sb.AppendLine("function Set-RegString([string]$Key, [string]$Name, [string]$Value) {");
        sb.AppendLine("    [Microsoft.Win32.Registry]::SetValue((Normalize-RegRoot $Key), $Name, $Value, [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("}");
        sb.AppendLine();

        var approved = evaluated
            .Where(e => e.IsApproved && !e.IsLocked && !ProtectedComponentGuard.IsLocked(e.Definition))
            .ToList();

        // 1. Provisioned AppX Removals (defense-in-depth protected allow-not-remove list)
        var appxPatterns = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.ProvisionedAppx)
            .Select(e => e.Definition.MatchPattern)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        if (appxPatterns.Count > 0)
        {
            sb.AppendLine("# 1. Approved Provisioned AppX Removals");
            sb.AppendLine("$protectedAppx = @('Microsoft.WindowsStore', 'Microsoft.SecHealthUI', 'Microsoft.StorePurchaseApp', 'Microsoft.DesktopAppInstaller')");
            sb.AppendLine("$appxPatterns = @(");
            foreach (var pat in appxPatterns)
            {
                sb.AppendLine($"    '{EscapePs(pat)}'");
            }
            sb.AppendLine(")");
            sb.AppendLine("try {");
            sb.AppendLine("    $provisioned = Get-AppxProvisionedPackage -Online");
            sb.AppendLine("    foreach ($pkg in $provisioned) {");
            sb.AppendLine("        if ($protectedAppx -contains $pkg.DisplayName) { continue }");
            sb.AppendLine("        $matched = $false");
            sb.AppendLine("        foreach ($group in $appxPatterns) {");
            sb.AppendLine("            foreach ($p in ($group -split '\\|')) {");
            sb.AppendLine("                $t = $p.Trim()");
            sb.AppendLine("                if (-not $t) { continue }");
            sb.AppendLine("                if ($t.Contains('*')) {");
            sb.AppendLine("                    if ($pkg.DisplayName -like $t -or $pkg.PackageName -like $t) { $matched = $true; break }");
            sb.AppendLine("                } else {");
            sb.AppendLine("                    if ($pkg.DisplayName -eq $t -or $pkg.PackageName -like \"*$t*\") { $matched = $true; break }");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            if ($matched) { break }");
            sb.AppendLine("        }");
            sb.AppendLine("        if ($matched) {");
            sb.AppendLine("            Write-PZLog \"Removing provisioned app: $($pkg.PackageName)\"");
            sb.AppendLine("            Remove-AppxProvisionedPackage -Online -PackageName $pkg.PackageName -AllUsers -ErrorAction SilentlyContinue | Out-Null");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("} catch { Write-PZLog \"AppX removal warning: $_\" }");
            sb.AppendLine();
        }

        // 2. Capabilities
        var capPatterns = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.Capability)
            .Select(e => e.Definition.MatchPattern)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        if (capPatterns.Count > 0)
        {
            sb.AppendLine("# 2. Approved Optional Capability Removals");
            sb.AppendLine("$capPatterns = @(");
            foreach (var pat in capPatterns)
            {
                sb.AppendLine($"    '{EscapePs(pat)}'");
            }
            sb.AppendLine(")");
            sb.AppendLine("try {");
            sb.AppendLine("    $caps = Get-WindowsCapability -Online | Where-Object { $_.State -ne 'NotPresent' }");
            sb.AppendLine("    foreach ($cap in $caps) {");
            sb.AppendLine("        foreach ($pat in $capPatterns) {");
            sb.AppendLine("            if ($cap.Name -like $pat) {");
            sb.AppendLine("                Write-PZLog \"Removing capability: $($cap.Name)\"");
            sb.AppendLine("                Remove-WindowsCapability -Online -Name $cap.Name -ErrorAction SilentlyContinue | Out-Null");
            sb.AppendLine("                break");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("} catch { Write-PZLog \"Capability removal warning: $_\" }");
            sb.AppendLine();
        }

        // 3. Optional Features
        var featPatterns = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.OptionalFeature)
            .Select(e => e.Definition.MatchPattern)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        if (featPatterns.Count > 0)
        {
            sb.AppendLine("# 3. Approved Optional Feature Disables");
            sb.AppendLine("$featNames = @(");
            foreach (var pat in featPatterns)
            {
                sb.AppendLine($"    '{EscapePs(pat)}'");
            }
            sb.AppendLine(")");
            sb.AppendLine("foreach ($fn in $featNames) {");
            sb.AppendLine("    try {");
            sb.AppendLine("        Write-PZLog \"Disabling feature: $fn\"");
            sb.AppendLine("        Disable-WindowsOptionalFeature -Online -FeatureName $fn -NoRestart -ErrorAction SilentlyContinue | Out-Null");
            sb.AppendLine("    } catch { Write-PZLog \"Feature disable warning ($fn): $_\" }");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        // 4. Machine Policies (HKLM\SOFTWARE\Policies\...)
        var policyIds = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.OfflineRegistry)
            .Select(e => e.Definition.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (policyIds.Count > 0)
        {
            sb.AppendLine("# 4. Approved Privacy & Gaming Policies");
            if (policyIds.Contains("cat-b-privacy-diag-required"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection' 'AllowTelemetry' 1");
            if (policyIds.Contains("cat-b-privacy-advertising-id"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo' 'DisabledByGroupPolicy' 1");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableTailoredExperiencesWithDiagnosticData' 1");
            }
            if (policyIds.Contains("cat-b-privacy-consumer-features"))
            {
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableWindowsConsumerFeatures' 1");
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\CloudContent' 'DisableSoftLanding' 1");
            }
            if (policyIds.Contains("cat-b-perm-location"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors' 'DisableLocation' 1");
            if (policyIds.Contains("cat-b-perm-camera"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy' 'LetAppsAccessCamera' 2");
            if (policyIds.Contains("cat-b-perm-microphone"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy' 'LetAppsAccessMicrophone' 2");
            if (policyIds.Contains("cat-b-privacy-bg-apps"))
                sb.AppendLine(@"Set-RegDword 'HKLM\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy' 'LetAppsRunInBackground' 2");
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
            sb.AppendLine();
        }

        // 5. Machine-wide Shell Icons & Safe File ProgIDs (Full 28-icon Fluid Blue suite)
        if (style?.ApplyCustomStyle == true && style.IconPack == SystemIconPackChoice.ProjectZeroMinimal && hasCustomIcons)
        {
            sb.AppendLine("# 5. System-wide 28-Icon Fluid Blue Suite (Safe HKLM Explorer Shell Icons & ProgIDs)");
            sb.AppendLine("$si = 'HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Shell Icons'");
            sb.AppendLine("$ir = 'C:\\Windows\\Web\\ProjectZero\\Icons'");
            sb.AppendLine("Set-RegString $si '0' \"$ir\\file-generic.ico,0\"");
            sb.AppendLine("Set-RegString $si '1' \"$ir\\file-text.ico,0\"");
            sb.AppendLine("Set-RegString $si '2' \"$ir\\app-default.ico,0\"");
            sb.AppendLine("Set-RegString $si '3' \"$ir\\folder.ico,0\"");
            sb.AppendLine("Set-RegString $si '4' \"$ir\\folder-open.ico,0\"");
            sb.AppendLine("Set-RegString $si '7' \"$ir\\drive-usb.ico,0\"");
            sb.AppendLine("Set-RegString $si '8' \"$ir\\drive-fixed.ico,0\"");
            sb.AppendLine("Set-RegString $si '9' \"$ir\\drive-network.ico,0\"");
            sb.AppendLine("Set-RegString $si '10' \"$ir\\drive-network.ico,0\"");
            sb.AppendLine("Set-RegString $si '11' \"$ir\\drive-optical.ico,0\"");
            sb.AppendLine("Set-RegString $si '15' \"$ir\\drive-network.ico,0\"");
            sb.AppendLine("Set-RegString $si '17' \"$ir\\this-pc.ico,0\"");
            sb.AppendLine("Set-RegString $si '18' \"$ir\\network.ico,0\"");
            sb.AppendLine("Set-RegString $si '31' \"$ir\\recycle-empty.ico,0\"");
            sb.AppendLine("Set-RegString $si '32' \"$ir\\recycle-full.ico,0\"");
            sb.AppendLine("Set-RegString $si '107' \"$ir\\drive-os.ico,0\"");
            sb.AppendLine("Set-RegString $si '179' \"$ir\\folder-favorites.ico,0\"");
            sb.AppendLine("$cls = 'HKLM\\SOFTWARE\\Classes'");
            sb.AppendLine("Set-RegString \"$cls\\txtfile\\DefaultIcon\" '' \"$ir\\file-text.ico,0\"");
            sb.AppendLine("Set-RegString \"$cls\\inifile\\DefaultIcon\" '' \"$ir\\file-text.ico,0\"");
            sb.AppendLine("Set-RegString \"$cls\\CompressedFolder\\DefaultIcon\" '' \"$ir\\file-archive.ico,0\"");
            sb.AppendLine("Set-RegString \"$cls\\batfile\\DefaultIcon\" '' \"$ir\\file-code.ico,0\"");
            sb.AppendLine("Set-RegString \"$cls\\cmdfile\\DefaultIcon\" '' \"$ir\\file-code.ico,0\"");
            sb.AppendLine("Set-RegString \"$cls\\jpegfile\\DefaultIcon\" '' \"$ir\\file-image.ico,0\"");
            sb.AppendLine("Set-RegString \"$cls\\pngfile\\DefaultIcon\" '' \"$ir\\file-image.ico,0\"");
            sb.AppendLine("Set-RegString \"$cls\\WMP11.AssocFile.MP3\\DefaultIcon\" '' \"$ir\\file-audio.ico,0\"");
            sb.AppendLine("Set-RegString \"$cls\\SoundRec\\DefaultIcon\" '' \"$ir\\file-audio.ico,0\"");
            sb.AppendLine("Set-RegString \"$cls\\WMP11.AssocFile.MP4\\DefaultIcon\" '' \"$ir\\file-video.ico,0\"");
            sb.AppendLine();
        }

        // 6. Default User Hive (Theme, Taskbar, Explorer, Accent, Wallpaper, GameDVR user, 11 CLSID Known Folders)
        bool needsDefaultHive = style?.ApplyCustomStyle == true
            || policyIds.Contains("cat-b-gaming-disable-gamedvr")
            || policyIds.Contains("cat-b-visual-dark-wallpaper");

        if (needsDefaultHive)
        {
            sb.AppendLine("# 6. Default User Profile (NTUSER.DAT) Defaults");
            sb.AppendLine("$defHive = 'C:\\Users\\Default\\NTUSER.DAT'");
            sb.AppendLine("$defKey = 'HKLM\\PZ_ONLINE_DEFAULT'");
            sb.AppendLine("& C:\\Windows\\System32\\reg.exe load $defKey $defHive | Out-Null");
            sb.AppendLine("if ($LASTEXITCODE -eq 0) {");
            sb.AppendLine("    try {");

            if (policyIds.Contains("cat-b-gaming-disable-gamedvr"))
            {
                sb.AppendLine("        Set-RegDword \"$defKey\\System\\GameConfigStore\" 'GameDVR_Enabled' 0");
            }

            if (style?.ApplyCustomStyle == true)
            {
                var isLight = style.ThemeMode == ThemeModeChoice.Light ? 1 : 0;
                sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" 'AppsUseLightTheme' {isLight}");
                sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" 'SystemUsesLightTheme' {isLight}");

                var alignVal = style.TaskbarAlignment == TaskbarAlignmentChoice.Left ? 0 : 1;
                sb.AppendLine("        $adv = \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Advanced\"");
                sb.AppendLine($"        Set-RegDword $adv 'TaskbarAl' {alignVal}");
                sb.AppendLine($"        Set-RegDword $adv 'ShowTaskViewButton' {(style.HideTaskViewButton ? 0 : 1)}");
                sb.AppendLine($"        Set-RegDword $adv 'TaskbarDa' {(style.HideWidgetsButton ? 0 : 1)}");
                sb.AppendLine($"        Set-RegDword $adv 'TaskbarMn' {(style.HideChatButton ? 0 : 1)}");
                sb.AppendLine($"        Set-RegDword $adv 'HideFileExt' {(style.ShowFileExtensions ? 0 : 1)}");
                sb.AppendLine($"        Set-RegDword $adv 'Hidden' {(style.ShowHiddenFiles ? 1 : 2)}");
                sb.AppendLine($"        Set-RegDword $adv 'LaunchTo' {(style.OpenExplorerToThisPc ? 1 : 2)}");
                sb.AppendLine($"        Set-RegDword $adv 'UseCompactMode' {(style.UseCompactExplorerView ? 1 : 0)}");
                sb.AppendLine($"        Set-RegDword \"$adv\\TaskbarDeveloperSettings\" 'TaskbarEndTask' {(style.EnableTaskbarEndTask ? 1 : 0)}");
                sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Search\" 'SearchboxTaskbarMode' {(style.HideTaskbarSearch ? 0 : 1)}");

                if (style.UseClassicContextMenu)
                {
                    sb.AppendLine("        Set-RegString \"$defKey\\Software\\Classes\\CLSID\\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\\InprocServer32\" '' ''");
                }

                if (OfflineRegistryServicer.TryHexToAbgrDword(style.AccentColorHex, out var abgr))
                {
                    sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\DWM\" 'AccentColor' ({abgr})");
                    sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\DWM\" 'ColorizationColor' ({abgr})");
                    sb.AppendLine($"        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\Accent\" 'AccentColorMenu' ({abgr})");
                }

                if (!string.IsNullOrWhiteSpace(wallpaperFileName))
                {
                    var winWall = $@"C:\Windows\Web\Wallpaper\ProjectZero\{wallpaperFileName}";
                    sb.AppendLine($"        Set-RegString \"$defKey\\Control Panel\\Desktop\" 'WallPaper' '{EscapePs(winWall)}'");
                    sb.AppendLine("        Set-RegString \"$defKey\\Control Panel\\Desktop\" 'WallpaperStyle' '10'");
                    sb.AppendLine("        Set-RegString \"$defKey\\Control Panel\\Desktop\" 'TileWallpaper' '0'");
                }

                if (style.IconPack == SystemIconPackChoice.ProjectZeroMinimal && hasCustomIcons)
                {
                    sb.AppendLine("        $ir = 'C:\\Windows\\Web\\ProjectZero\\Icons'");
                    sb.AppendLine("        $clsid = \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\CLSID\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{20D04FE0-3AEA-1069-A2D8-08002B30309D}\\DefaultIcon\" '' \"$ir\\this-pc.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{59031A47-3F72-44A7-89C5-5595FE6B30EE}\\DefaultIcon\" '' \"$ir\\user-folder.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}\\DefaultIcon\" '' \"$ir\\network.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{645FF040-5081-101B-9F08-00AA002F954E}\\DefaultIcon\" '' \"$ir\\recycle-empty.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{645FF040-5081-101B-9F08-00AA002F954E}\\DefaultIcon\" 'empty' \"$ir\\recycle-empty.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{645FF040-5081-101B-9F08-00AA002F954E}\\DefaultIcon\" 'full' \"$ir\\recycle-full.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}\\DefaultIcon\" '' \"$ir\\control-panel.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}\\DefaultIcon\" '' \"$ir\\folder-desktop.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{d3162b92-9365-467a-956b-92703aca08af}\\DefaultIcon\" '' \"$ir\\folder-documents.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{088e3905-0323-4b02-9826-5d99428e115f}\\DefaultIcon\" '' \"$ir\\folder-downloads.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{24ad3ad4-a569-4530-98e1-ab02f941dfa4}\\DefaultIcon\" '' \"$ir\\folder-pictures.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{3dfdf296-dbec-4fb4-81d1-6a3438bcf4de}\\DefaultIcon\" '' \"$ir\\folder-music.ico,0\"");
                    sb.AppendLine("        Set-RegString \"$clsid\\{f86fa3ab-70d2-4fc7-9c99-fcbf05467f3a}\\DefaultIcon\" '' \"$ir\\folder-videos.ico,0\"");
                }
            }
            else if (policyIds.Contains("cat-b-visual-dark-wallpaper"))
            {
                sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" 'AppsUseLightTheme' 0");
                sb.AppendLine("        Set-RegDword \"$defKey\\Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize\" 'SystemUsesLightTheme' 0");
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
        }

        sb.AppendLine("Write-PZLog 'PROJECT ZERO specialize customization finished.'");
        return sb.ToString();
    }

    private static string EscapePs(string s) => s.Replace("'", "''");
}
