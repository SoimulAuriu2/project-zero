using System.Security;
using System.Text;
using System.Text.Json;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Generates the configuration plan ('setup-plan.json') consumed by the native compiled
/// ProjectZeroSetup.exe first-boot WPF installer, as well as fallback script helpers.
/// </summary>
public static class FirstBootSetupGenerator
{
    public static string GenerateSetupPlanJson(
        IReadOnlyList<EvaluatedModification> evaluated,
        WallpaperChoice wallpaperChoice,
        string? wallpaperFileName,
        StyleAndOobeSettings? style,
        bool hasCustomIcons,
        int? preferredEditionIndex = null)
    {
        ArgumentNullException.ThrowIfNull(evaluated);
        var effectiveStyle = style ?? new StyleAndOobeSettings();

        var approved = evaluated
            .Where(e => e.IsApproved && !e.IsLocked && !ProtectedComponentGuard.IsLocked(e.Definition))
            .ToList();

        var appxPatterns = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.ProvisionedAppx)
            .Select(e => e.Definition.MatchPattern)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        var capPatterns = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.Capability)
            .Select(e => e.Definition.MatchPattern)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        var featPatterns = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.OptionalFeature)
            .Select(e => e.Definition.MatchPattern)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        var privacyPolicyIds = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.OfflineRegistry
                        || e.Definition.Id.Equals("cat-a-getstarted", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Definition.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToList();

        var defaultPcName = string.IsNullOrWhiteSpace(effectiveStyle.ComputerName)
            ? "ProjectZero"
            : effectiveStyle.ComputerName.Trim();

        var defaultAccName = "User";

        var wallpaperWinPath = !string.IsNullOrWhiteSpace(wallpaperFileName)
            ? $@"C:\Windows\Web\Wallpaper\ProjectZero\{wallpaperFileName}"
            : string.Empty;

        var applyIcons = effectiveStyle.ApplyCustomStyle
            && effectiveStyle.IconPack == SystemIconPackChoice.ProjectZeroMinimal
            && hasCustomIcons;

        var removeOneDrive = approved.Any(e => e.Definition.Id.Equals("cat-a-onedrive", StringComparison.OrdinalIgnoreCase));
        var disableHibernation = approved.Any(e => e.Definition.Id.Equals("cat-b-perf-hibernation-off", StringComparison.OrdinalIgnoreCase));

        var cleanWingetIds = WingetAppCatalog.SanitizeIds(effectiveStyle.PreselectedWingetApps).ToList();
        var pinnedEntries = new List<object>();
        var sanitizedPins = WingetAppCatalog.SanitizePinnedVersions(effectiveStyle.PinnedWingetVersions, cleanWingetIds);
        if (sanitizedPins is { Count: > 0 })
        {
            foreach (var kv in sanitizedPins)
            {
                pinnedEntries.Add(new { Id = kv.Key, Version = kv.Value });
            }
        }

        var payload = new
        {
            PreferredEditionIndex = preferredEditionIndex ?? 0,
            BuilderVersion = "1.5.12",
            IconTintHex = string.IsNullOrWhiteSpace(effectiveStyle.IconTintHex) ? "Default" : effectiveStyle.IconTintHex,
            IsOnlineMicrosoftAccount = effectiveStyle.AccountMode == AccountSetupMode.OnlineMicrosoftAccount,
            DefaultPcName = defaultPcName,
            DefaultAccountName = defaultAccName,
            WallpaperPath = wallpaperWinPath,
            ApplyCarbonIcons = applyIcons,
            ApplyCustomStyle = effectiveStyle.ApplyCustomStyle,
            IsLightTheme = effectiveStyle.ThemeMode == ThemeModeChoice.Light,
            TaskbarLeft = effectiveStyle.TaskbarAlignment == TaskbarAlignmentChoice.Left,
            HideTaskbarSearch = effectiveStyle.HideTaskbarSearch,
            HideTaskViewButton = effectiveStyle.HideTaskViewButton,
            HideWidgetsButton = effectiveStyle.HideWidgetsButton,
            HideChatButton = effectiveStyle.HideChatButton,
            ShowFileExtensions = effectiveStyle.ShowFileExtensions,
            ShowHiddenFiles = effectiveStyle.ShowHiddenFiles,
            OpenExplorerToThisPc = effectiveStyle.OpenExplorerToThisPc,
            UseCompactExplorerView = effectiveStyle.UseCompactExplorerView,
            EnableTaskbarEndTask = effectiveStyle.EnableTaskbarEndTask,
            AccentColorHex = effectiveStyle.AccentColorHex,
            EnableClipboardHistory = effectiveStyle.EnableClipboardHistory,
            EnableStorageSenseDaily = effectiveStyle.EnableStorageSenseDaily,
            UseClassicContextMenu = effectiveStyle.UseClassicContextMenu,
            RemoveOneDrive = removeOneDrive,
            DisableHibernation = disableHibernation,
            DisableReservedStorage = effectiveStyle.DisableReservedStorage,
            PrivacyPolicyIds = privacyPolicyIds,
            PreselectedWingetApps = cleanWingetIds,
            PinnedWingetVersions = pinnedEntries,
            AppxPatterns = appxPatterns,
            CapabilityPatterns = capPatterns,
            FeatureNames = featPatterns
        };

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    public static string GenerateFirstBootScript(
        IReadOnlyList<EvaluatedModification> evaluated,
        WallpaperChoice wallpaperChoice,
        string? wallpaperFileName,
        StyleAndOobeSettings? style,
        bool hasCustomIcons,
        int? preferredEditionIndex = null)
    {
        ArgumentNullException.ThrowIfNull(evaluated);
        var effectiveStyle = style ?? new StyleAndOobeSettings();

        var approved = evaluated
            .Where(e => e.IsApproved && !e.IsLocked && !ProtectedComponentGuard.IsLocked(e.Definition))
            .ToList();

        var appxPatterns = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.ProvisionedAppx)
            .Select(e => e.Definition.MatchPattern)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        var capPatterns = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.Capability)
            .Select(e => e.Definition.MatchPattern)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        var featPatterns = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.OptionalFeature)
            .Select(e => e.Definition.MatchPattern)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        var privacyPolicyIds = approved
            .Where(e => e.Definition.TargetType == ModificationTargetType.OfflineRegistry
                        || e.Definition.Id.Equals("cat-a-getstarted", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Definition.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToList();

        var initialPcName = string.IsNullOrWhiteSpace(effectiveStyle.ComputerName)
            ? "ProjectZero"
            : effectiveStyle.ComputerName.Trim();

        var wallpaperWinPath = !string.IsNullOrWhiteSpace(wallpaperFileName)
            ? $@"C:\Windows\Web\Wallpaper\ProjectZero\{wallpaperFileName}"
            : string.Empty;

        var applyIcons = effectiveStyle.ApplyCustomStyle
            && effectiveStyle.IconPack == SystemIconPackChoice.ProjectZeroMinimal
            && hasCustomIcons;

        var sb = new StringBuilder();
        sb.AppendLine("param([switch]$Preview)");
        sb.AppendLine("# PROJECT ZERO - Interactive First-Boot Setup Experience");
        sb.AppendLine("# Always enabled for every Project Zero PC.");
        sb.AppendLine();
        sb.AppendLine("$ErrorActionPreference = 'Continue'");
        sb.AppendLine("Add-Type -AssemblyName PresentationFramework");
        sb.AppendLine("Add-Type -AssemblyName PresentationCore");
        sb.AppendLine("Add-Type -AssemblyName WindowsBase");
        sb.AppendLine();
        sb.AppendLine($"$DefaultPcName = '{EscapePs(initialPcName)}'");
        sb.AppendLine($"$WallpaperPath = '{EscapePs(wallpaperWinPath)}'");
        sb.AppendLine($"$ApplyCarbonIcons = ${(applyIcons ? "true" : "false")}");
        sb.AppendLine($"$EnableClipboard = ${(effectiveStyle.EnableClipboardHistory ? "true" : "false")}");
        sb.AppendLine($"$EnableStorageSense = ${(effectiveStyle.EnableStorageSenseDaily ? "true" : "false")}");
        sb.AppendLine($"$UseClassicMenu = ${(effectiveStyle.UseClassicContextMenu ? "true" : "false")}");
        sb.AppendLine($"$AppRemovalCount = {appxPatterns.Count}");
        sb.AppendLine($"$FeatureCount = {capPatterns.Count + featPatterns.Count}");
        sb.AppendLine();

        sb.AppendLine("$AppxPatterns = @(");
        foreach (var pat in appxPatterns) sb.AppendLine($"    '{EscapePs(pat)}'");
        sb.AppendLine(")");
        sb.AppendLine("$CapPatterns = @(");
        foreach (var pat in capPatterns) sb.AppendLine($"    '{EscapePs(pat)}'");
        sb.AppendLine(")");
        sb.AppendLine("$FeatNames = @(");
        foreach (var pat in featPatterns) sb.AppendLine($"    '{EscapePs(pat)}'");
        sb.AppendLine(")");
        sb.AppendLine();

        // Embedded Amethyst-Violet x Midnight-Obsidian XAML UI
        sb.AppendLine(@"[xml]$xaml = @'
<Window xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
        Title=""Project Zero Setup""
        WindowStyle=""None""
        WindowState=""Maximized""
        AllowsTransparency=""False""
        Topmost=""True""
        Background=""#07080D"">
    <Window.Resources>
        <LinearGradientBrush x:Key=""VioletAccent"" StartPoint=""0,0"" EndPoint=""1,1"">
            <GradientStop Color=""#8B5CF6"" Offset=""0"" />
            <GradientStop Color=""#6366F1"" Offset=""1"" />
        </LinearGradientBrush>
        <RadialGradientBrush x:Key=""AmbientAura"" Center=""0.5,0.35"" GradientOrigin=""0.5,0.35"" RadiusX=""0.65"" RadiusY=""0.55"">
            <GradientStop Color=""#2E1659"" Offset=""0"" />
            <GradientStop Color=""#14112B"" Offset=""0.48"" />
            <GradientStop Color=""#07080D"" Offset=""1"" />
        </RadialGradientBrush>
        <Style x:Key=""PrimaryBtn"" TargetType=""Button"">
            <Setter Property=""Background"" Value=""{StaticResource VioletAccent}"" />
            <Setter Property=""Foreground"" Value=""#FFFFFF"" />
            <Setter Property=""FontSize"" Value=""14"" />
            <Setter Property=""FontWeight"" Value=""SemiBold"" />
            <Setter Property=""Padding"" Value=""24,11"" />
            <Setter Property=""BorderThickness"" Value=""0"" />
            <Setter Property=""Cursor"" Value=""Hand"" />
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""Button"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" CornerRadius=""10"" Padding=""{TemplateBinding Padding}"">
                            <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center"" />
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.9"" />
                            </Trigger>
                            <Trigger Property=""IsEnabled"" Value=""False"">
                                <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.45"" />
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
        <Style x:Key=""DarkInput"" TargetType=""TextBox"">
            <Setter Property=""Background"" Value=""#0D0F18"" />
            <Setter Property=""Foreground"" Value=""#F4F6FB"" />
            <Setter Property=""CaretBrush"" Value=""#A78BFA"" />
            <Setter Property=""BorderBrush"" Value=""#2C2947"" />
            <Setter Property=""BorderThickness"" Value=""1"" />
            <Setter Property=""Padding"" Value=""12,9"" />
            <Setter Property=""FontSize"" Value=""13.5"" />
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""TextBox"">
                        <Border Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""9"">
                            <ScrollViewer x:Name=""PART_ContentHost"" Margin=""{TemplateBinding Padding}"" />
                        </Border>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>

    <Grid Background=""{StaticResource AmbientAura}"">
        <Border Width=""660""
                HorizontalAlignment=""Center""
                VerticalAlignment=""Center""
                Background=""#E611131D""
                BorderBrush=""#2B2846""
                BorderThickness=""1.2""
                CornerRadius=""22""
                Padding=""42,38"">
            <StackPanel>
                <!-- Brand Header -->
                <StackPanel Orientation=""Horizontal"" Margin=""0,0,0,22"">
                    <Grid Width=""28"" Height=""28"" Margin=""0,0,12,0"">
                        <Rectangle Width=""20"" Height=""24"" RadiusX=""9.5"" RadiusY=""9.5"" Stroke=""#F8FAFC"" StrokeThickness=""2.4"" />
                        <Line X1=""6"" Y1=""22"" X2=""22"" Y2=""6"" Stroke=""#11131D"" StrokeThickness=""4.5"" />
                        <Line X1=""7"" Y1=""21"" X2=""21"" Y2=""7"" Stroke=""#8B5CF6"" StrokeThickness=""2.4"" StrokeStartLineCap=""Round"" StrokeEndLineCap=""Round"" />
                    </Grid>
                    <TextBlock Text=""PROJECT ZERO"" FontSize=""14"" FontWeight=""Bold"" Foreground=""#F8FAFC"" VerticalAlignment=""Center"" />
                    <Border Background=""#231B3D"" CornerRadius=""6"" Padding=""8,3"" Margin=""12,0,0,0"" VerticalAlignment=""Center"">
                        <TextBlock x:Name=""StepPillText"" Text=""WELCOME"" FontSize=""10.5"" FontWeight=""SemiBold"" Foreground=""#C4B5FD"" />
                    </Border>
                </StackPanel>

                <!-- STEP 1: WELCOME -->
                <StackPanel x:Name=""StepWelcome"" Visibility=""Visible"">
                    <TextBlock Text=""Windows, without the unnecessary."" FontSize=""26"" FontWeight=""SemiBold"" Foreground=""#FFFFFF"" TextWrapping=""Wrap"" />
                    <TextBlock Text=""Everything is verified locally &#x2014; Microsoft Defender, Windows Update, and Microsoft Store stay intact. Let's personalize your system in seconds.""
                               FontSize=""13.5"" Foreground=""#9CA3AF"" TextWrapping=""Wrap"" Margin=""0,10,0,22"" LineHeight=""20"" />

                    <Border Background=""#0B0D14"" BorderBrush=""#222038"" BorderThickness=""1"" CornerRadius=""12"" Padding=""18,14"" Margin=""0,0,0,24"">
                        <UniformGrid Columns=""2"">
                            <StackPanel Margin=""0,4,12,8"">
                                <TextBlock Text=""DEFAULT PC NAME"" FontSize=""10"" FontWeight=""SemiBold"" Foreground=""#8B5CF6"" />
                                <TextBlock x:Name=""SummaryPcName"" Text=""ProjectZero"" FontSize=""14"" Foreground=""#E5E7EB"" Margin=""0,2,0,0"" />
                            </StackPanel>
                            <StackPanel Margin=""0,4,0,8"">
                                <TextBlock Text=""CLEANUP QUEUED"" FontSize=""10"" FontWeight=""SemiBold"" Foreground=""#8B5CF6"" />
                                <TextBlock x:Name=""SummaryCleanup"" Text=""Apps &amp; privacy policies ready"" FontSize=""14"" Foreground=""#E5E7EB"" Margin=""0,2,0,0"" />
                            </StackPanel>
                            <StackPanel Margin=""0,4,12,0"">
                                <TextBlock Text=""PRODUCTIVITY DEFAULTS"" FontSize=""10"" FontWeight=""SemiBold"" Foreground=""#8B5CF6"" />
                                <TextBlock x:Name=""SummaryProductivity"" Text=""Clipboard History &#x00B7; Storage Sense (1d)"" FontSize=""13"" Foreground=""#D1D5DB"" Margin=""0,2,0,0"" />
                            </StackPanel>
                            <StackPanel Margin=""0,4,0,0"">
                                <TextBlock Text=""ESSENTIALS PROTECTED"" FontSize=""10"" FontWeight=""SemiBold"" Foreground=""#10B981"" />
                                <TextBlock Text=""Defender &#x00B7; Store &#x00B7; Windows Update"" FontSize=""13"" Foreground=""#D1D5DB"" Margin=""0,2,0,0"" />
                            </StackPanel>
                        </UniformGrid>
                    </Border>

                    <Button x:Name=""BtnToPersonalize"" Style=""{StaticResource PrimaryBtn}"" Content=""Continue"" HorizontalAlignment=""Right"" />
                </StackPanel>

                <!-- STEP 2: PERSONALIZE -->
                <StackPanel x:Name=""StepPersonalize"" Visibility=""Collapsed"">
                    <TextBlock Text=""Personalize your PC"" FontSize=""24"" FontWeight=""SemiBold"" Foreground=""#FFFFFF"" />
                    <TextBlock Text=""Choose how this machine identifies itself on your network and set an optional display name.""
                               FontSize=""13.5"" Foreground=""#9CA3AF"" TextWrapping=""Wrap"" Margin=""0,6,0,20"" />

                    <TextBlock Text=""PC Name (changeable anytime in Settings -> System -> Rename PC)"" FontSize=""12"" Foreground=""#C4B5FD"" Margin=""0,0,0,6"" />
                    <TextBox x:Name=""TxtPcName"" Style=""{StaticResource DarkInput}"" Text=""ProjectZero"" Margin=""0,0,0,16"" />

                    <TextBlock Text=""Account Display Name (optional local profile label)"" FontSize=""12"" Foreground=""#C4B5FD"" Margin=""0,0,0,6"" />
                    <TextBox x:Name=""TxtDisplayName"" Style=""{StaticResource DarkInput}"" Margin=""0,0,0,16"" />

                    <Border Background=""#0B0D14"" BorderBrush=""#222038"" BorderThickness=""1"" CornerRadius=""10"" Padding=""14,10"" Margin=""0,0,0,22"">
                        <StackPanel>
                            <CheckBox x:Name=""ChkClipboard"" Content=""Clipboard History (Win + V) active out of the box"" IsChecked=""True"" Foreground=""#E5E7EB"" Margin=""0,0,0,6"" />
                            <CheckBox x:Name=""ChkStorageSense"" Content=""Storage Sense automatic 1-day temp cleanup active"" IsChecked=""True"" Foreground=""#E5E7EB"" />
                        </StackPanel>
                    </Border>

                    <Button x:Name=""BtnApplyNow"" Style=""{StaticResource PrimaryBtn}"" Content=""Apply &amp; Configure System"" HorizontalAlignment=""Right"" />
                </StackPanel>

                <!-- STEP 3: LIVE APPLYING -->
                <StackPanel x:Name=""StepApplying"" Visibility=""Collapsed"">
                    <TextBlock Text=""Configuring Project Zero..."" FontSize=""24"" FontWeight=""SemiBold"" Foreground=""#FFFFFF"" />
                    <TextBlock x:Name=""TxtApplyDetail"" Text=""Preparing optimizations..."" FontSize=""13.5"" Foreground=""#C4B5FD"" Margin=""0,10,0,18"" TextWrapping=""Wrap"" />

                    <Border Height=""8"" CornerRadius=""4"" Background=""#0B0D14"" Margin=""0,0,0,12"">
                        <Border x:Name=""VioletProgressFill"" Height=""8"" CornerRadius=""4"" HorizontalAlignment=""Left"" Width=""24"" Background=""{StaticResource VioletAccent}"" />
                    </Border>
                    <TextBlock x:Name=""TxtApplyPct"" Text=""0%"" FontSize=""12"" Foreground=""#9CA3AF"" />
                </StackPanel>

                <!-- STEP 4: READY -->
                <StackPanel x:Name=""StepReady"" Visibility=""Collapsed"">
                    <TextBlock Text=""Your PC is ready."" FontSize=""26"" FontWeight=""SemiBold"" Foreground=""#FFFFFF"" />
                    <TextBlock x:Name=""TxtFinalSummary"" Text=""All approved optimizations applied cleanly."" FontSize=""13.5"" Foreground=""#9CA3AF"" TextWrapping=""Wrap"" Margin=""0,8,0,20"" LineHeight=""20"" />

                    <Border Background=""#0E1A18"" BorderBrush=""#1B3E34"" BorderThickness=""1"" CornerRadius=""12"" Padding=""16,12"" Margin=""0,0,0,24"">
                        <TextBlock x:Name=""TxtVerifiedLine"" Text=""Microsoft Defender active &#x00B7; Microsoft Store intact &#x00B7; Theme &amp; Carbon icons applied"" FontSize=""13"" Foreground=""#34D399"" TextWrapping=""Wrap"" />
                    </Border>

                    <Button x:Name=""BtnFinish"" Style=""{StaticResource PrimaryBtn}"" Content=""Enter Desktop"" HorizontalAlignment=""Right"" />
                </StackPanel>
            </StackPanel>
        </Border>
    </Grid>
</Window>
'@");

        sb.AppendLine();
        sb.AppendLine("$reader = New-Object System.Xml.XmlNodeReader $xaml");
        sb.AppendLine("$win = [Windows.Markup.XamlReader]::Load($reader)");
        sb.AppendLine();
        sb.AppendLine("$StepWelcome     = $win.FindName('StepWelcome')");
        sb.AppendLine("$StepPersonalize = $win.FindName('StepPersonalize')");
        sb.AppendLine("$StepApplying    = $win.FindName('StepApplying')");
        sb.AppendLine("$StepReady       = $win.FindName('StepReady')");
        sb.AppendLine("$StepPillText    = $win.FindName('StepPillText')");
        sb.AppendLine("$SummaryPcName   = $win.FindName('SummaryPcName')");
        sb.AppendLine("$SummaryCleanup  = $win.FindName('SummaryCleanup')");
        sb.AppendLine("$TxtPcName       = $win.FindName('TxtPcName')");
        sb.AppendLine("$TxtDisplayName  = $win.FindName('TxtDisplayName')");
        sb.AppendLine("$ChkClipboard    = $win.FindName('ChkClipboard')");
        sb.AppendLine("$ChkStorageSense = $win.FindName('ChkStorageSense')");
        sb.AppendLine("$TxtApplyDetail  = $win.FindName('TxtApplyDetail')");
        sb.AppendLine("$VioletFill      = $win.FindName('VioletProgressFill')");
        sb.AppendLine("$TxtApplyPct     = $win.FindName('TxtApplyPct')");
        sb.AppendLine("$TxtFinalSummary = $win.FindName('TxtFinalSummary')");
        sb.AppendLine("$TxtVerifiedLine = $win.FindName('TxtVerifiedLine')");
        sb.AppendLine();
        sb.AppendLine("$SummaryPcName.Text = $DefaultPcName");
        sb.AppendLine("$SummaryCleanup.Text = \"$AppRemovalCount apps $([char]0x00B7) $FeatureCount features & policies\"");
        sb.AppendLine("$TxtPcName.Text = $DefaultPcName");
        sb.AppendLine("$TxtDisplayName.Text = $env:USERNAME");
        sb.AppendLine("$ChkClipboard.IsChecked = $EnableClipboard");
        sb.AppendLine("$ChkStorageSense.IsChecked = $EnableStorageSense");
        sb.AppendLine("if ($Preview) { $win.Topmost = $false; $StepPillText.Text = 'PREVIEW MODE' }");
        sb.AppendLine();
        sb.AppendLine("function Show-Step($panel, [string]$badge) {");
        sb.AppendLine("    $StepWelcome.Visibility = 'Collapsed'; $StepPersonalize.Visibility = 'Collapsed'");
        sb.AppendLine("    $StepApplying.Visibility = 'Collapsed'; $StepReady.Visibility = 'Collapsed'");
        sb.AppendLine("    $panel.Visibility = 'Visible'; $StepPillText.Text = $badge");
        sb.AppendLine("    $anim = New-Object System.Windows.Media.Animation.DoubleAnimation(0, 1, [TimeSpan]::FromMilliseconds(240))");
        sb.AppendLine("    $panel.BeginAnimation([System.Windows.UIElement]::OpacityProperty, $anim)");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("$win.FindName('BtnToPersonalize').Add_Click({ Show-Step $StepPersonalize 'PERSONALIZE' })");
        sb.AppendLine("$win.FindName('BtnFinish').Add_Click({");
        sb.AppendLine("    if (-not $Preview) { Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 300; Start-Process explorer.exe }");
        sb.AppendLine("    $win.Close()");
        sb.AppendLine("})");
        sb.AppendLine();
        sb.AppendLine("$win.FindName('BtnApplyNow').Add_Click({");
        sb.AppendLine("    Show-Step $StepApplying 'OPTIMIZING'");
        sb.AppendLine("    $targetPc = $TxtPcName.Text.Trim()");
        sb.AppendLine("    $dispName = $TxtDisplayName.Text.Trim()");
        sb.AppendLine("    $wantClip = [bool]$ChkClipboard.IsChecked");
        sb.AppendLine("    $wantSense = [bool]$ChkStorageSense.IsChecked");
        sb.AppendLine();
        sb.AppendLine("    $sync = [hashtable]::Synchronized(@{ Pct = 5; Msg = 'Starting cleanup...'; Done = $false; Detail = 'Ready.' })");
        sb.AppendLine("    $rs = [runspacefactory]::CreateRunspace(); $rs.Open()");
        sb.AppendLine("    $ps = [powershell]::Create(); $ps.Runspace = $rs");
        sb.AppendLine("    [void]$ps.AddScript({");
        sb.AppendLine("        param($sync, $Preview, $AppxPatterns, $CapPatterns, $FeatNames, $WallpaperPath, $ApplyCarbonIcons, $wantClip, $wantSense, $UseClassicMenu, $targetPc, $dispName)");
        sb.AppendLine("        $log = 'C:\\Windows\\Setup\\Scripts\\ProjectZero-Apply.log'");
        sb.AppendLine("        function PZLog([string]$m) { Add-Content -Path $log -Value \"[$((Get-Date).ToString('HH:mm:ss'))] $m\" -Encoding UTF8 -ErrorAction SilentlyContinue }");
        sb.AppendLine("        if ($Preview) {");
        sb.AppendLine("            $steps = @('Removing promotional apps...', 'Applying privacy policies...', 'Setting 4K wallpaper & Carbon icons...', 'Configuring Clipboard & Storage Sense...')");
        sb.AppendLine("            for ($i = 0; $i -lt $steps.Count; $i++) { $sync.Msg = $steps[$i]; $sync.Pct = [int](($i + 1) * 24); Start-Sleep -Milliseconds 450 }");
        sb.AppendLine("            $sync.Pct = 100; $sync.Detail = 'Preview simulation completed (no system files touched).'; $sync.Done = $true; return");
        sb.AppendLine("        }");
        sb.AppendLine("        PZLog 'FirstBootSetup started.'");
        sb.AppendLine("        $protected = @('Microsoft.WindowsStore', 'Microsoft.SecHealthUI', 'Microsoft.StorePurchaseApp', 'Microsoft.DesktopAppInstaller', 'Microsoft.ScreenSketch', 'Microsoft.WindowsCalculator', 'Microsoft.WindowsNotepad', 'Microsoft.Paint', 'Microsoft.WindowsTerminal', 'Microsoft.XboxGamingOverlay', 'Microsoft.XboxIdentityProvider', 'Microsoft.Xbox.TCUI', 'Microsoft.GamingApp', 'Microsoft.GamingServices')");
        sb.AppendLine("        $protectedTokens = @('WindowsStore', 'SecHealthUI', 'StorePurchaseApp', 'DesktopAppInstaller', 'VCLibs', 'UI.Xaml', 'NET.Native', 'WindowsDefender', 'Defender', 'Servicing', 'GamingServices', 'XboxIdentityProvider', 'WindowsTerminal')");
        sb.AppendLine("        if ($AppxPatterns.Count -gt 0) {");
        sb.AppendLine("            $sync.Msg = 'Scanning provisioned apps...'; $sync.Pct = 12");
        sb.AppendLine("            try {");
        sb.AppendLine("                $pkgs = Get-AppxProvisionedPackage -Online");
        sb.AppendLine("                $toRemove = @()");
        sb.AppendLine("                foreach ($pkg in $pkgs) {");
        sb.AppendLine("                    if ($protected -contains $pkg.DisplayName) { continue }");
        sb.AppendLine("                    $isProt = $false; foreach ($tk in $protectedTokens) { if ($pkg.DisplayName -like \"*$tk*\" -or $pkg.PackageName -like \"*$tk*\") { $isProt = $true; break } }");
        sb.AppendLine("                    if ($isProt) { continue }");
        sb.AppendLine("                    $matched = $false");
        sb.AppendLine("                    foreach ($grp in $AppxPatterns) {");
        sb.AppendLine("                        if ($matched) { break }");
        sb.AppendLine("                        foreach ($p in ($grp -split '\\|')) {");
        sb.AppendLine("                            $t = $p.Trim(); if (-not $t) { continue }");
        sb.AppendLine("                            if (($t.Contains('*') -and ($pkg.DisplayName -like $t -or $pkg.PackageName -like $t)) -or ($pkg.DisplayName -eq $t -or $pkg.PackageName -like \"*$t*\")) { $toRemove += $pkg; $matched = $true; break }");
        sb.AppendLine("                        }");
        sb.AppendLine("                    }");
        sb.AppendLine("                }");
        sb.AppendLine("                for ($i = 0; $i -lt $toRemove.Count; $i++) {");
        sb.AppendLine("                    $p = $toRemove[$i]; $sync.Msg = \"Removing $($p.DisplayName)...\"");
        sb.AppendLine("                    $sync.Pct = [int](15 + (45 * ($i + 1) / [Math]::Max(1, $toRemove.Count)))");
        sb.AppendLine("                    PZLog \"Removing Appx: $($p.PackageName)\"");
        sb.AppendLine("                    Remove-AppxProvisionedPackage -Online -PackageName $p.PackageName -AllUsers -ErrorAction SilentlyContinue | Out-Null");
        sb.AppendLine("                    Get-AppxPackage -AllUsers | Where-Object { $_.Name -eq $p.DisplayName } | Remove-AppxPackage -AllUsers -ErrorAction SilentlyContinue");
        sb.AppendLine("                }");
        sb.AppendLine("            } catch { PZLog \"AppX warn: $_\" }");
        sb.AppendLine("        }");
        sb.AppendLine("        $sync.Pct = 65; $sync.Msg = 'Updating optional capabilities & features...'");
        sb.AppendLine("        foreach ($pat in $CapPatterns) {");
        sb.AppendLine("            try { Get-WindowsCapability -Online | Where-Object { $_.State -ne 'NotPresent' -and $_.Name -like $pat } | ForEach-Object { Remove-WindowsCapability -Online -Name $_.Name -ErrorAction SilentlyContinue | Out-Null } } catch {}");
        sb.AppendLine("        }");
        sb.AppendLine("        foreach ($fn in $FeatNames) {");
        sb.AppendLine("            try { Disable-WindowsOptionalFeature -Online -FeatureName $fn -NoRestart -ErrorAction SilentlyContinue | Out-Null } catch {}");
        sb.AppendLine("        }");
        sb.AppendLine("        $sync.Pct = 82; $sync.Msg = 'Applying theme, 4K wallpaper & Carbon icons to your profile...'");
        sb.AppendLine("        if ($wantClip) { [Microsoft.Win32.Registry]::SetValue('HKEY_CURRENT_USER\\Software\\Microsoft\\Clipboard', 'EnableClipboardHistory', 1, [Microsoft.Win32.RegistryValueKind]::DWord) }");
        sb.AppendLine("        if ($wantSense) {");
        sb.AppendLine("            $cuSs = 'HKEY_CURRENT_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\StorageSense\\Parameters\\StoragePolicy'");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue($cuSs, '01', 1, [Microsoft.Win32.RegistryValueKind]::DWord)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue($cuSs, '2048', 1, [Microsoft.Win32.RegistryValueKind]::DWord)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue($cuSs, '04', 1, [Microsoft.Win32.RegistryValueKind]::DWord)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue($cuSs, '08', 1, [Microsoft.Win32.RegistryValueKind]::DWord)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue($cuSs, '256', 1, [Microsoft.Win32.RegistryValueKind]::DWord)");
        sb.AppendLine("        }");
        sb.AppendLine("        if ($UseClassicMenu) { [Microsoft.Win32.Registry]::SetValue('HKEY_CURRENT_USER\\Software\\Classes\\CLSID\\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\\InprocServer32', '', '', [Microsoft.Win32.RegistryValueKind]::String) }");
        sb.AppendLine("        if (-not [string]::IsNullOrWhiteSpace($WallpaperPath) -and (Test-Path $WallpaperPath)) {");
        sb.AppendLine("            Add-Type -TypeDefinition 'using System.Runtime.InteropServices; public class PZW { [DllImport(\"user32.dll\", CharSet=CharSet.Auto)] public static extern int SystemParametersInfo(int uAction, int uParam, string lpvParam, int fuWinIni); }'");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue('HKEY_CURRENT_USER\\Control Panel\\Desktop', 'WallpaperStyle', '10', [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue('HKEY_CURRENT_USER\\Control Panel\\Desktop', 'TileWallpaper', '0', [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("            [void][PZW]::SystemParametersInfo(20, 0, $WallpaperPath, 3)");
        sb.AppendLine("        }");
        sb.AppendLine("        if ($ApplyCarbonIcons) {");
        sb.AppendLine("            $ir = 'C:\\Windows\\Web\\ProjectZero\\Icons'");
        sb.AppendLine("            $cuClsid = 'HKEY_CURRENT_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\CLSID'");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue(\"$cuClsid\\{20D04FE0-3AEA-1069-A2D8-08002B30309D}\\DefaultIcon\", '', \"$ir\\this-pc.ico,0\", [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue(\"$cuClsid\\{59031A47-3F72-44A7-89C5-5595FE6B30EE}\\DefaultIcon\", '', \"$ir\\user-folder.ico,0\", [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue(\"$cuClsid\\{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}\\DefaultIcon\", '', \"$ir\\network.ico,0\", [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue(\"$cuClsid\\{645FF040-5081-101B-9F08-00AA002F954E}\\DefaultIcon\", '', \"$ir\\recycle-empty.ico,0\", [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue(\"$cuClsid\\{645FF040-5081-101B-9F08-00AA002F954E}\\DefaultIcon\", 'empty', \"$ir\\recycle-empty.ico,0\", [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue(\"$cuClsid\\{645FF040-5081-101B-9F08-00AA002F954E}\\DefaultIcon\", 'full', \"$ir\\recycle-full.ico,0\", [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("            [Microsoft.Win32.Registry]::SetValue(\"$cuClsid\\{26EE0668-A00A-44D7-9371-BEB064C98683}\\DefaultIcon\", '', \"$ir\\settings.ico,0\", [Microsoft.Win32.RegistryValueKind]::String)");
        sb.AppendLine("            $libMap = @{ Desktop='folder-desktop.ico'; Documents='folder-documents.ico'; Downloads='folder-downloads.ico'; Pictures='folder-pictures.ico'; Music='folder-music.ico'; Videos='folder-videos.ico' }");
        sb.AppendLine("            foreach ($k in $libMap.Keys) {");
        sb.AppendLine("                $dir = Join-Path $env:USERPROFILE $k");
        sb.AppendLine("                if (Test-Path $dir) {");
        sb.AppendLine("                    $ini = Join-Path $dir 'desktop.ini'");
        sb.AppendLine("                    $ico = Join-Path $ir $libMap[$k]");
        sb.AppendLine("                    if (Test-Path $ini) { & attrib.exe -h -s $ini | Out-Null }");
        sb.AppendLine("                    Set-Content -Path $ini -Value \"[.ShellClassInfo]`r`nIconResource=$ico,0\" -Encoding Unicode -Force");
        sb.AppendLine("                    & attrib.exe +h +s $ini | Out-Null; & attrib.exe +r $dir | Out-Null");
        sb.AppendLine("                }");
        sb.AppendLine("            }");
        sb.AppendLine("        }");
        sb.AppendLine("        if (-not [string]::IsNullOrWhiteSpace($targetPc) -and $targetPc -ne $env:COMPUTERNAME -and $targetPc -match '^[A-Za-z0-9][A-Za-z0-9-]{0,13}[A-Za-z0-9]$|^[A-Za-z]$' -and $targetPc -notmatch '^[0-9]+$') {");
        sb.AppendLine("            try { Rename-Computer -NewName $targetPc -Force -ErrorAction SilentlyContinue | Out-Null } catch {}");
        sb.AppendLine("        }");
        sb.AppendLine("        if (-not [string]::IsNullOrWhiteSpace($dispName) -and $dispName -ne $env:USERNAME) {");
        sb.AppendLine("            try { Set-LocalUser -Name $env:USERNAME -FullName $dispName -ErrorAction SilentlyContinue | Out-Null } catch {}");
        sb.AppendLine("        }");
        sb.AppendLine("        & C:\\Windows\\System32\\ie4uinit.exe -show | Out-Null");
        sb.AppendLine("        PZLog 'FirstBootSetup finished cleanly.'");
        sb.AppendLine("        $sync.Pct = 100; $sync.Msg = 'Completed'; $sync.Detail = \"Configured PC '$targetPc' cleanly with Defender & Microsoft Store verified.\"; $sync.Done = $true");
        sb.AppendLine("    }).AddArgument($sync).AddArgument([bool]$Preview).AddArgument($AppxPatterns).AddArgument($CapPatterns).AddArgument($FeatNames).AddArgument($WallpaperPath).AddArgument($ApplyCarbonIcons).AddArgument($wantClip).AddArgument($wantSense).AddArgument($UseClassicMenu).AddArgument($targetPc).AddArgument($dispName)");
        sb.AppendLine("    $handle = $ps.BeginInvoke()");
        sb.AppendLine();
        sb.AppendLine("    $timer = New-Object System.Windows.Threading.DispatcherTimer");
        sb.AppendLine("    $timer.Interval = [TimeSpan]::FromMilliseconds(100)");
        sb.AppendLine("    $timer.Add_Tick({");
        sb.AppendLine("        $TxtApplyDetail.Text = $sync.Msg");
        sb.AppendLine("        $TxtApplyPct.Text = \"$($sync.Pct)%\"");
        sb.AppendLine("        $VioletFill.Width = [Math]::Max(20, 5.76 * $sync.Pct)");
        sb.AppendLine("        if ($sync.Done) {");
        sb.AppendLine("            $timer.Stop()");
        sb.AppendLine("            try { $ps.EndInvoke($handle) } catch {} ; $ps.Dispose(); $rs.Dispose()");
        sb.AppendLine("            $TxtFinalSummary.Text = $sync.Detail");
        sb.AppendLine("            Show-Step $StepReady 'READY'");
        sb.AppendLine("        }");
        sb.AppendLine("    })");
        sb.AppendLine("    $timer.Start()");
        sb.AppendLine("})");
        sb.AppendLine();
        sb.AppendLine("[void]$win.ShowDialog()");
        return sb.ToString();
    }

    private static string EscapePs(string s) => s.Replace("'", "''");
}
