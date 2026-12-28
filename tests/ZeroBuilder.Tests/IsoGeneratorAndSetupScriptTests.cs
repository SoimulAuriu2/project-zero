using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Catalog;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;
using ZeroBuilder.Infrastructure.Servicing;

namespace ZeroBuilder.Tests;

public sealed class IsoGeneratorAndSetupScriptTests : IDisposable
{
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private readonly string _tempDir;

    public IsoGeneratorAndSetupScriptTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ZeroBuilderIsoTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Imapi2BootableIsoWithOverlay_CreatesValidIsoWithoutWindowsAdk()
    {
        var baseDir = Path.Combine(_tempDir, "base");
        var overlayDir = Path.Combine(_tempDir, "overlay");
        var outIso = Path.Combine(_tempDir, "pz_test.iso");

        Directory.CreateDirectory(Path.Combine(baseDir, "efi", "microsoft", "boot"));
        Directory.CreateDirectory(Path.Combine(baseDir, "sources"));
        await File.WriteAllBytesAsync(Path.Combine(baseDir, "efi", "microsoft", "boot", "efisys.bin"), new byte[4096]);
        await File.WriteAllTextAsync(Path.Combine(baseDir, "sources", "boot.wim"), "stub");

        Directory.CreateDirectory(Path.Combine(overlayDir, "sources", "$OEM$", "$$", "Setup", "Scripts"));
        await File.WriteAllTextAsync(Path.Combine(overlayDir, "autounattend.xml"), "<unattend />");
        await File.WriteAllTextAsync(
            Path.Combine(overlayDir, "sources", "$OEM$", "$$", "Setup", "Scripts", "ProjectZero-Specialize.ps1"),
            "Write-Output 'ok'");

        using var logger = new StructuredLogger(Path.Combine(_tempDir, "logs"));
        var isoGen = new IsoGeneratorService(logger);
        var reportedPct = new List<double>();
        var progress = new SyncProgress<double>(p => { lock (reportedPct) { reportedPct.Add(p); } });

        var res = await isoGen.BuildBootableIsoWithOverlayAsync(
            baseDir, overlayDir, outIso, "PROJECT_ZERO", null, null, CancellationToken.None, progress);

        Assert.True(res.Succeeded, res.Detail);
        Assert.Contains("IMAPI2", res.EngineUsed, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(outIso));
        Assert.True(new FileInfo(outIso).Length > 100_000);
        double[] pctSnapshot;
        lock (reportedPct)
        {
            pctSnapshot = [.. reportedPct];
        }
        Assert.Contains(pctSnapshot, p => p >= 0 && p <= 100);

        // Verify IMAPI2 helper never depends on System.Diagnostics.Stopwatch or runs with CWD inside self-contained ZeroBuilder/System.dll
        var resolver = new PortablePathResolver();
        var isoGenSrc = File.ReadAllText(Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.Infrastructure", "Servicing", "IsoGeneratorService.cs"));
        Assert.DoesNotContain("Stopwatch", isoGenSrc);
        Assert.Contains("WorkingDirectory = Path.GetTempPath()", isoGenSrc);

        var publishedDir = Path.Combine(resolver.AppRoot, "ZeroBuilder");
        if (Directory.Exists(publishedDir))
        {
            var prevCwd = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = publishedDir;
                var outIso2 = Path.Combine(_tempDir, "pz_test_cwd.iso");
                var res2 = await isoGen.BuildBootableIsoWithOverlayAsync(
                    baseDir, overlayDir, outIso2, "PROJECT_ZERO", null, null, CancellationToken.None);
                Assert.True(res2.Succeeded, $"IMAPI2 failed from self-contained CWD '{publishedDir}': {res2.Detail}");
                Assert.True(File.Exists(outIso2));
            }
            finally
            {
                Environment.CurrentDirectory = prevCwd;
            }
        }
    }

    [Fact]
    public void SetupScriptGenerator_IncludesAll13IconsProtectedGuardsAndNewPolicies()
    {
        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
        var evaluated = new ModificationMatcher().Evaluate(catalog, null);

        new ProfilePresetService().ApplyProfile(ConfigurationProfileKind.GamingClean, evaluated, hasInventory: false);
        Assert.True(evaluated.Single(e => e.Definition.Id == "cat-b-gaming-disable-gamedvr").IsApproved);
        Assert.True(evaluated.Single(e => e.Definition.Id == "cat-b-perf-sysmain-off").IsApproved);
        Assert.True(evaluated.Single(e => e.Definition.Id == "cat-b-perf-hibernation-off").IsApproved);
        Assert.True(evaluated.Single(e => e.Definition.Id == "cat-b-perf-defender-low-cpu").IsApproved);

        new ProfilePresetService().ApplyProfile(ConfigurationProfileKind.MaximumClean, evaluated, hasInventory: false);
        Assert.True(evaluated.Single(e => e.Definition.Id == "cat-b-perf-hibernation-off").IsApproved);
        Assert.True(evaluated.Single(e => e.Definition.Id == "cat-b-perf-transparency-off").IsApproved);

        var style = new StyleAndOobeSettings(
            ApplyCustomStyle: true,
            ThemeMode: ThemeModeChoice.Dark,
            TaskbarAlignment: TaskbarAlignmentChoice.Left,
            AccentColorHex: "#3B82F6",
            WallpaperChoice: WallpaperChoice.Wallpaper1,
            IconPack: SystemIconPackChoice.ProjectZeroMinimal,
            ShowHiddenFiles: true,
            EnableTaskbarEndTask: true,
            UseClassicContextMenu: true);

        var script = SetupScriptGenerator.GenerateSpecializeScript(
            evaluated, WallpaperChoice.Wallpaper1, "project-zero-default.png", style, hasCustomIcons: true);
        var oobeScript = FirstBootSetupGenerator.GenerateFirstBootScript(
            evaluated, WallpaperChoice.Wallpaper1, "project-zero-default.png", style, hasCustomIcons: true);

        Assert.Contains("$protected = @('Microsoft.WindowsStore', 'Microsoft.SecHealthUI'", oobeScript);
        Assert.Contains("Microsoft.ScreenSketch", oobeScript);
        Assert.Contains("Microsoft.WindowsCalculator", oobeScript);
        Assert.Contains("DelayedDesktopSwitchTimeout", script);
        Assert.Contains("StartupDelayInMSec", script);
        Assert.Contains("MenuShowDelay", script);
        Assert.Contains("StartupBoostEnabled", script);
        Assert.Contains("BackgroundModeEnabled", script);
        Assert.Contains("dark.theme", script);
        Assert.Contains("settings.ico,0", script);
        Assert.Contains("[Microsoft.Win32.Registry]::SetValue", script);
        Assert.Contains("DisableWindowsSpotlightFeatures", script);
        Assert.Contains("SubscribedContent-338387Enabled", script);
        Assert.Contains("ConfigureStartPins", script);
        Assert.Contains("AllowGameDVR", script);
        Assert.Contains("DisableSearchBoxSuggestions", script);
        Assert.Contains("DODownloadMode", script);
        Assert.Contains("'Hidden' 1", script);
        Assert.Contains("'TaskbarEndTask' 1", script);
        Assert.Contains("project-zero-default.png", script);
        Assert.Contains("this-pc.ico,0", script);
        Assert.Contains("folder-downloads.ico", script);
        Assert.Contains("drive-os.ico,0", script);
        Assert.Contains("drive-network.ico,0", script);
        Assert.Contains("control-panel.ico,0", script);
        Assert.Contains("file-generic.ico,0", script);
        Assert.Contains("file-archive.ico,0", script);
        Assert.DoesNotContain("app-default.ico,0", script);
        Assert.Contains("file-iso.ico,0", script);
        Assert.Contains("file-dll.ico,0", script);
        Assert.Contains("file-msi.ico,0", script);
        Assert.Contains("file-reg.ico,0", script);
        Assert.Contains("file-font.ico,0", script);
        Assert.Contains("file-config.ico,0", script);
        Assert.Contains("file-ps1.ico,0", script);
        Assert.Contains("drive-network-off.ico,0", script);
        Assert.Contains("printer.ico,0", script);
        Assert.Contains("shortcut-overlay.ico,0", script);
        Assert.Contains("uac-shield.ico,0", script);
        Assert.Contains("home.ico", script);
        Assert.Contains("gallery.ico", script);
        Assert.Contains(@"$ir\$($entry.Ico),0", script);
        Assert.Contains("file-pdf.ico,0", script);
        Assert.Contains("file-web.ico,0", script);
        Assert.Contains("WMP11.AssocFile.MKV", script);
        Assert.Contains("CABFolder", script);
        Assert.Contains("VBSFile", script);
        Assert.Contains("giffile", script);
        Assert.Contains(@"C:\Users\Default", script);
        Assert.Contains("{A8CDFF1C-4878-43be-B5FD-F8091C1C60D0}", script);
        Assert.Contains("{374DE290-123F-4565-9164-39C4925E467B}", script);
        Assert.Contains("{3ADD1653-EB32-4cb0-BBD7-DFA0ABB5ACCA}", script);
        Assert.Contains("{1CF1260C-4DD0-4ebb-811F-33C572699FDE}", script);
        Assert.Contains("{A0953C92-50DC-43bf-BE83-3742FED03C9C}", script);
        Assert.Contains("LocalizedResourceName=@%SystemRoot%", script);
        Assert.Contains("AccentPalette", script);
        Assert.Contains("StartColorMenu", script);
        Assert.Contains("ColorizationAfterglow", script);
        Assert.Contains("Max Cached Icons", script);
        Assert.Contains("PreventDeviceEncryption", script);
        Assert.Contains(@"Schedule\TaskCache\Tree\Microsoft\Windows\Time Zone\SynchronizeTimeZone", script);
        Assert.Contains("SynchronizeTimeZone", script);
        Assert.Contains("rgnupdt", script);
        Assert.Contains("HibernateEnabled", script);
        Assert.Contains("SysMain", script);
        Assert.Contains("EnableTransparency", script);
        Assert.Contains("edgeupdate", script);
        Assert.Contains("AvgCPULoadFactor", script);
        Assert.Contains(@"Software\Classes\CLSID", script);
        Assert.Contains("{26EE0668-A00A-44D7-9371-BEB064C98683}", script);
        Assert.Contains("{ED7BA470-8E54-465E-825C-99712043E01C}", script);
        Assert.DoesNotMatch(@"Users\\Default\\[^\r\n]*\.lnk", script);
        Assert.Contains("MSEdgeHTM", script);

        // Verify the generated script has zero PowerShell syntax errors
        var scriptPath = Path.Combine(_tempDir, "ProjectZero-Specialize.ps1");
        File.WriteAllText(scriptPath, script);
        var psi = new global::System.Diagnostics.ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -Command \"$err = $null; [void][System.Management.Automation.Language.Parser]::ParseFile('{scriptPath.Replace("'", "''")}', [ref]$null, [ref]$err); if ($err.Count -gt 0) {{ throw ($err | Out-String) }}\"",
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var proc = global::System.Diagnostics.Process.Start(psi)!;
        proc.WaitForExit();
        Assert.Equal(0, proc.ExitCode);
    }

    [Fact]
    public void UnattendGenerator_SupportsOnlineOobeAndFirstBootSetupModes()
    {
        var onlineStyle = new StyleAndOobeSettings(AccountMode: AccountSetupMode.OnlineMicrosoftAccount, ComputerName: "ZeroOnlinePC");
        var xmlOnline = UnattendGenerator.GenerateAutounattendXml(onlineStyle, includeSpecializeSetupScript: true);
        Assert.Contains("pass=\"specialize\"", xmlOnline);
        Assert.Contains("<ComputerName>ZeroOnlinePC</ComputerName>", xmlOnline);
        Assert.DoesNotContain("<TimeZone>UTC</TimeZone>", xmlOnline);
        Assert.Contains("ProjectZero-Specialize.ps1", xmlOnline);
        Assert.Contains("pass=\"oobeSystem\"", xmlOnline);
        Assert.Contains("<FirstLogonCommands>", xmlOnline);
        Assert.Contains("ProjectZeroSetup.exe", xmlOnline);
        Assert.DoesNotContain("<LocalAccounts>", xmlOnline);
        Assert.DoesNotContain("<AutoLogon>", xmlOnline);
        Assert.DoesNotContain("Microsoft-Windows-International-Core", xmlOnline);
        Assert.DoesNotContain("<HideOnlineAccountScreens>", xmlOnline);
        Assert.DoesNotContain("<SkipMachineOOBE>", xmlOnline);
        Assert.DoesNotContain("<SkipUserOOBE>", xmlOnline);

        var firstBootStyle = new StyleAndOobeSettings(AccountMode: AccountSetupMode.ProjectZeroFirstBootSetup);
        var xmlFirstBoot = UnattendGenerator.GenerateAutounattendXml(firstBootStyle, includeSpecializeSetupScript: true);
        Assert.Contains("<TimeZone>UTC</TimeZone>", xmlFirstBoot);
        Assert.Contains("Microsoft-Windows-International-Core", xmlFirstBoot);
        Assert.Contains("<SkipMachineOOBE>true</SkipMachineOOBE>", xmlFirstBoot);
        Assert.Contains("<SkipUserOOBE>true</SkipUserOOBE>", xmlFirstBoot);
        Assert.Contains("<HideOnlineAccountScreens>true</HideOnlineAccountScreens>", xmlFirstBoot);
        Assert.Contains("ProjectZeroSetup", xmlFirstBoot);
        Assert.Contains("<AutoLogon>", xmlFirstBoot);
        Assert.Contains("<FirstLogonCommands>", xmlFirstBoot);
        Assert.Contains("conhost.exe --headless", xmlFirstBoot);
        Assert.DoesNotContain("systray.exe", xmlFirstBoot);
        Assert.DoesNotContain("ZeroUser", xmlFirstBoot);
        Assert.DoesNotContain("ConsentPromptBehaviorAdmin", xmlFirstBoot);

        var onlineSpecialize = SetupScriptGenerator.GenerateSpecializeScript(
            [], WallpaperChoice.Wallpaper1, "project-zero-default.png", onlineStyle, hasCustomIcons: false);
        Assert.DoesNotContain("SynchronizeTimeZone", onlineSpecialize);

        var firstBootSpecialize = SetupScriptGenerator.GenerateSpecializeScript(
            [], WallpaperChoice.Wallpaper1, "project-zero-default.png", firstBootStyle, hasCustomIcons: false);
        Assert.Contains("SynchronizeTimeZone", firstBootSpecialize);

        // Full Offline WIM mode passes includeSpecializeSetupScript: false — must NOT reference unstaged ProjectZero-Specialize.ps1
        var fullWimOnlineXml = UnattendGenerator.GenerateAutounattendXml(onlineStyle, includeSpecializeSetupScript: false, includeFirstBootSetup: true);
        Assert.DoesNotContain("ProjectZero-Specialize.ps1", fullWimOnlineXml);
        Assert.Contains("PreventDeviceEncryption", fullWimOnlineXml);
        Assert.Contains("<FirstLogonCommands>", fullWimOnlineXml);
        Assert.Contains("ProjectZeroSetup.exe", fullWimOnlineXml);
    }

    [Fact]
    public void FirstBootSetupPlan_EnablesOneDriveRemovalWhenApproved()
    {
        var resolver = new PortablePathResolver();
        var loader = new JsonCatalogLoader();
        var mods = loader.LoadModifications(resolver.CatalogDirectory);

        var oneDriveDef = Assert.Single(mods, m => m.Id == "cat-a-onedrive");
        var copilotDef = Assert.Single(mods, m => m.Id == "cat-a-copilot");
        Assert.True(oneDriveDef.DefaultApproved);
        Assert.True(copilotDef.DefaultApproved);

        var evaluated = new List<EvaluatedModification>
        {
            new(oneDriveDef, detectedInImage: true, ["Microsoft.OneDriveSync"], isApproved: true, isLocked: false, "Approved")
        };

        var json = FirstBootSetupGenerator.GenerateSetupPlanJson(
            evaluated,
            WallpaperChoice.Wallpaper1,
            "project-zero-default.png",
            new StyleAndOobeSettings(),
            hasCustomIcons: true,
            preferredEditionIndex: 1);

        var onlinePlanJson = FirstBootSetupGenerator.GenerateSetupPlanJson(
            evaluated,
            WallpaperChoice.Wallpaper1,
            "project-zero-default.png",
            new StyleAndOobeSettings(AccountMode: AccountSetupMode.OnlineMicrosoftAccount),
            hasCustomIcons: true,
            preferredEditionIndex: 1);

        Assert.Contains("\"IsOnlineMicrosoftAccount\": true", onlinePlanJson);
        Assert.Contains("\"RemoveOneDrive\": true", json);
        Assert.Contains("\"DisableHibernation\": false", json);
        Assert.Contains("\"IsOnlineMicrosoftAccount\": false", json);
        Assert.Contains("\"ApplyCustomStyle\": true", json);
        Assert.Contains("\"IsLightTheme\": false", json);
        Assert.Contains("Microsoft.OneDriveSync", json);

        var hibDef = Assert.Single(mods, m => m.Id == "cat-b-perf-hibernation-off");
        var evaluatedHib = new List<EvaluatedModification>
        {
            new(hibDef, detectedInImage: true, ["powercfg"], isApproved: true, isLocked: false, "Approved")
        };
        var hibPlanJson = FirstBootSetupGenerator.GenerateSetupPlanJson(
            evaluatedHib,
            WallpaperChoice.Wallpaper1,
            "project-zero-default.png",
            new StyleAndOobeSettings(),
            hasCustomIcons: true,
            preferredEditionIndex: 1);
        Assert.Contains("\"DisableHibernation\": true", hibPlanJson);

        var hibSpecialize = SetupScriptGenerator.GenerateSpecializeScript(
            evaluatedHib, WallpaperChoice.Wallpaper1, "project-zero-default.png", new StyleAndOobeSettings(), hasCustomIcons: false);
        Assert.Contains("HibernateEnabledDefault", hibSpecialize);
        Assert.Contains("HiberbootEnabled", hibSpecialize);
        Assert.Contains("powercfg.exe /hibernate off", hibSpecialize);
        Assert.Contains("hibernate-timeout-ac 0", hibSpecialize);
        Assert.Contains("hibernate-timeout-dc 0", hibSpecialize);
        Assert.Contains("HIBERNATEIDLE", hibSpecialize);

        // Verify all-edition Home + Pro privacy keys in SetupScriptGenerator, setup-plan.json, and Restore-Defaults.ps1
        var homePrivacyMods = mods
            .Where(m => m.Id is "cat-b-privacy-advertising-id" or "cat-b-privacy-consumer-features" or "cat-b-privacy-start-websearch"
                or "cat-b-gaming-disable-gamedvr" or "cat-b-perm-location" or "cat-b-privacy-bg-apps")
            .Select(m => new EvaluatedModification(m, detectedInImage: true, [], isApproved: true, isLocked: false, "Approved"))
            .ToList();

        var homePlanJson = FirstBootSetupGenerator.GenerateSetupPlanJson(
            homePrivacyMods, WallpaperChoice.Wallpaper1, "project-zero-default.png", new StyleAndOobeSettings(), hasCustomIcons: true, preferredEditionIndex: 1);
        Assert.Contains("\"PrivacyPolicyIds\":", homePlanJson);
        Assert.Contains("cat-b-privacy-advertising-id", homePlanJson);
        Assert.Contains("cat-b-perm-location", homePlanJson);

        var homeSpecialize = SetupScriptGenerator.GenerateSpecializeScript(
            homePrivacyMods, WallpaperChoice.Wallpaper1, "project-zero-default.png", new StyleAndOobeSettings(), hasCustomIcons: false);
        Assert.Contains("AdvertisingInfo", homeSpecialize);
        Assert.Contains("SilentInstalledAppsEnabled", homeSpecialize);
        Assert.Contains("SubscribedContent-310093Enabled", homeSpecialize);
        Assert.Contains("ScoobeSystemSettingEnabled", homeSpecialize);
        Assert.Contains("Start_IrisRecommendations", homeSpecialize);
        Assert.Contains("BingSearchEnabled", homeSpecialize);
        Assert.Contains("IsDynamicSearchBoxEnabled", homeSpecialize);
        Assert.Contains("AppCaptureEnabled", homeSpecialize);
        Assert.Contains(@"ConsentStore\location", homeSpecialize);
        Assert.Contains("GlobalUserDisabled", homeSpecialize);

        var restorePs = SetupScriptGenerator.GenerateRestoreDefaultsScript();
        Assert.Contains(@"ConsentStore\", restorePs);
        Assert.Contains("AdvertisingInfo", restorePs);
        Assert.Contains("'Allow'", restorePs);
        Assert.Contains("SubscribedContent-310093Enabled", restorePs);
        Assert.Contains("ScoobeSystemSettingEnabled", restorePs);
        Assert.Contains("Start_IrisRecommendations", restorePs);
    }

    [Fact]
    public void SetupExecutor_GuaranteesUserSwitchSystemCleanupAndScreenSketchProtection()
    {
        var resolver = new PortablePathResolver();
        var setupCsprojPath = Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.Setup", "ZeroBuilder.Setup.csproj");
        var setupExecutorPath = Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.Setup", "SetupExecutor.cs");
        Assert.True(File.Exists(setupCsprojPath), $"Expected ZeroBuilder.Setup.csproj at {setupCsprojPath}");
        Assert.True(File.Exists(setupExecutorPath), $"Expected SetupExecutor.cs at {setupExecutorPath}");

        var csproj = File.ReadAllText(setupCsprojPath);
        Assert.Contains("<PlatformTarget>x64</PlatformTarget>", csproj);
        Assert.Contains("<Prefer32Bit>false</Prefer32Bit>", csproj);

        var src = File.ReadAllText(setupExecutorPath);

        var setupAppPath = Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.Setup", "App.xaml.cs");
        var setupAppSrc = File.ReadAllText(setupAppPath);
        Assert.Contains("--finish-first-logon", setupAppSrc);

        Assert.Contains("\"Microsoft.ScreenSketch\"", src);
        Assert.Contains("\"Microsoft.WindowsCalculator\"", src);
        Assert.Contains("\"Microsoft.WindowsTerminal\"", src);
        Assert.Contains("S-1-5-32-544", src);
        Assert.Contains("net.exe user", src);
        Assert.Contains("$verified = Get-LocalUser", src);
        Assert.Contains("'AutoAdminLogon', '0'", src);
        Assert.DoesNotContain("/v DefaultPassword /t REG_SZ /d ''", src);
        Assert.Contains("/v AutoLogonSID /f", src);
        Assert.Contains("/v DefaultPassword /f", src);
        Assert.Contains("/v DefaultDomainName /f", src);
        Assert.Contains("DevicePasswordLessBuildVersion", src);
        Assert.Contains("Disable-LocalUser -Name $tempUser", src);
        Assert.Contains(@"System32\WindowsPowerShell\v1.0\powershell.exe", src);
        Assert.Contains("Register-ScheduledTask -TaskName 'ProjectZeroCleanup'", src);
        Assert.Contains("SubscribedContent-310093Enabled", src);
        Assert.Contains("ScoobeSystemSettingEnabled", src);
        Assert.Contains("Start_IrisRecommendations", src);
        Assert.DoesNotContain("\\\"ProjectZeroCleanup\\\"", src);
        Assert.Contains("Win32_UserProfile", src);
        Assert.Contains("--finish-first-logon", src);
        Assert.Contains("ms-screenclip", src);
        Assert.Contains("SHChangeNotify", src);
        Assert.Contains("SendMessageTimeout", src);

        var finishIdx = src.IndexOf("public static void RunFinishFirstLogon()", StringComparison.Ordinal);
        Assert.True(finishIdx > 0);
        var finishMethod = src.Substring(finishIdx);
        Assert.Contains("ApplyShortcutIcons", finishMethod);
        Assert.Contains("explorer.ico", src);
        Assert.Contains("edge.ico", src);
        Assert.Contains("Microsoft Edge.lnk", src);
        Assert.Contains("SHChangeNotify", finishMethod);
        Assert.Contains("SendMessageTimeout", finishMethod);
        Assert.Contains("ie4uinit.exe", finishMethod);
        Assert.Contains("LocaleChoicePath", finishMethod);
        Assert.Contains("LaunchFinishFirstLogonDetached", finishMethod);
        Assert.Contains("waitForExplorerTaskbar", finishMethod);
        Assert.Contains("CurrentVersion\\Policies\\DataCollection", src);
        Assert.Contains("FindWindow(\"Shell_TrayWnd\"", finishMethod);
        Assert.Contains("TranscodedWallpaper", finishMethod);
        Assert.Contains("TrySet(", src);
        Assert.Contains("LocationAndSensors", src);

        var winPeBackendPath = Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.WinPE", "WinPEBackend.cpp");
        var winPeSrc = File.ReadAllText(winPeBackendPath);
        Assert.Contains("WaitForSingleObject(pi.hProcess, 8000)", winPeSrc);
        Assert.Contains("ExitWindowsEx(EWX_REBOOT | EWX_FORCE", winPeSrc);

        Assert.Contains("Copy-UserInternationalSettingsToSystem -WelcomeScreen $true -NewUser $true", src);
        Assert.Contains("locale-choice.txt", src);
        Assert.Contains("RunWindowsAndDriverUpdatesAsync", src);
        Assert.Contains("RunWindowsAndDriverUpdatesWorker", src);
        Assert.Contains("--run-updates-worker", src);
        Assert.Contains("Microsoft.Update.Session", src);
        Assert.Contains("ApartmentState.STA", src);
        Assert.Contains("KillProcessTree(worker)", src);
        Assert.Contains("0x80240016", src);
        Assert.Contains("SynchronizeTimeZone", src);
        Assert.Contains(@"Schedule\\TaskCache\\Tree\\Microsoft\\Windows\\Time Zone\\SynchronizeTimeZone", src);
        Assert.Contains("ApplyDisableHibernationLive", src);
        Assert.Contains("HibernateEnabledDefault", src);
        Assert.Contains("ApplyUserPrivacySettingsToCurrentUser", src);
        Assert.Contains("rgnupdt", src);

        Assert.Contains("{A8CDFF1C-4878-43be-B5FD-F8091C1C60D0}", src);
        Assert.Contains("{374DE290-123F-4565-9164-39C4925E467B}", src);
        Assert.Contains("{3ADD1653-EB32-4cb0-BBD7-DFA0ABB5ACCA}", src);
        Assert.Contains("{1CF1260C-4DD0-4ebb-811F-33C572699FDE}", src);
        Assert.Contains("{A0953C92-50DC-43bf-BE83-3742FED03C9C}", src);
        Assert.Contains("folder-downloads.ico", src);
        Assert.Contains("folder-documents.ico", src);
        Assert.Contains("folder-pictures.ico", src);
        Assert.Contains("home.ico", src);
        Assert.Contains("gallery.ico", src);
    }

    [Fact]
    public void RestoreDefaultsScript_RevertsIconsAndPoliciesSafelyWithZeroSyntaxErrors()
    {
        var restore = SetupScriptGenerator.GenerateRestoreDefaultsScript();
        Assert.Contains("Shell Icons", restore);
        Assert.Contains("'29','31','32','77'", restore);
        Assert.Contains("Windows.IsoFile", restore);
        Assert.Contains("Microsoft.PowerShellScript.1", restore);
        Assert.Contains("MSEdgePDF", restore);
        Assert.Contains("InternetShortcut", restore);
        Assert.Contains("File Explorer.lnk", restore);
        Assert.Contains("Microsoft Edge.lnk", restore);
        Assert.Contains("Max Cached Icons", restore);
        Assert.Contains("Restore-Defaults.ps1", SetupScriptGenerator.GenerateRestoreDefaultsLauncherCmd());
        Assert.Contains("-ExecutionPolicy Bypass", SetupScriptGenerator.GenerateRestoreDefaultsLauncherCmd());
        Assert.Contains("{f874310e-b6b7-47dc-bc84-b9e6b38f5903}", restore);
        Assert.Contains("{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}", restore);
        Assert.Contains("{A8CDFF1C-4878-43be-B5FD-F8091C1C60D0}", restore);
        Assert.Contains("{374DE290-123F-4565-9164-39C4925E467B}", restore);
        Assert.Contains("{3ADD1653-EB32-4cb0-BBD7-DFA0ABB5ACCA}", restore);
        Assert.Contains("{1CF1260C-4DD0-4ebb-811F-33C572699FDE}", restore);
        Assert.Contains("{A0953C92-50DC-43bf-BE83-3742FED03C9C}", restore);
        Assert.Contains(@"C:\Users\Default", restore);
        Assert.Contains("IconsOnly", restore);
        Assert.Contains("ie4uinit.exe", restore);
        Assert.Contains("HibernateEnabled", restore);
        Assert.Contains("SysMain", restore);
        Assert.Contains("EnableTransparency", restore);
        Assert.Contains("AvgCPULoadFactor", restore);
        Assert.Contains(@"HKCU:\Software\Classes\CLSID", restore);
        Assert.Contains("{ED7BA470-8E54-465E-825C-99712043E01C}", restore);
        Assert.Contains("Control Panel.lnk", restore);
        Assert.Contains("MSEdgeHTM", restore);
        Assert.DoesNotContain("Remove-Appx", restore);

        var psPath = Path.Combine(_tempDir, "Restore-Defaults.ps1");
        File.WriteAllText(psPath, restore);
        var psi = new global::System.Diagnostics.ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -Command \"$err = $null; [void][System.Management.Automation.Language.Parser]::ParseFile('{psPath.Replace("'", "''")}', [ref]$null, [ref]$err); if ($err.Count -gt 0) {{ throw ($err | Out-String) }}\"",
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var proc = global::System.Diagnostics.Process.Start(psi)!;
        proc.WaitForExit();
        Assert.Equal(0, proc.ExitCode);
    }

    [Fact]
    public void WinPEBackend_HandlesLegacyBiosMbrBootConfigurationSafely()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "ZeroBuilder.WinPE", "WinPEBackend.cpp"));
        Assert.True(File.Exists(path));
        var src = File.ReadAllText(path);
        Assert.Contains("IsMbrSystemPartitionCandidate", src);
        Assert.Contains("sysRoot = winRoot", src);
        Assert.Contains(" /f BIOS", src);
        Assert.Contains(@"X:\\Windows\\System32\\bcdboot.exe", src);
    }

    [Fact]
    public void IsoGeneratorService_StripsRawClixmlProgressNoiseFromErrors()
    {
        const string clixml = "#< CLIXML\r\n<Objs Version=\"1.1.0.1\" xmlns=\"http://schemas.microsoft.com/powershell/2004/04\"><Obj S=\"progress\" RefId=\"0\"><MS><S N=\"T\">Preparing modules for first use.</S></MS></Obj><S S=\"Error\">Exception calling \"WriteStreamToFile\": The process cannot access the file._x000D__x000A_</S></Objs>";
        var cleaned = IsoGeneratorService.CleanPowerShellError(clixml);
        Assert.DoesNotContain("#< CLIXML", cleaned);
        Assert.DoesNotContain("Preparing modules for first use", cleaned);
        Assert.Contains("WriteStreamToFile", cleaned);
        Assert.Contains("The process cannot access the file.", cleaned);
    }

    [Fact]
    public void WingetCatalogAndDriverInjection_SanitizeIdsAndWireOfflineDism()
    {
        Assert.Equal(15, WingetAppCatalog.All.Count);
        var sanitized = WingetAppCatalog.SanitizeIds(["brave.brave", "foo & calc.exe", "7zip.7zip", "BRAVE.BRAVE", ""]);
        Assert.Equal(["Brave.Brave", "7zip.7zip"], sanitized);

        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
        var evaluated = new ModificationMatcher().Evaluate(catalog, null);
        var style = new StyleAndOobeSettings(
            DriverFolderPath: @"C:\Drivers\Test",
            PreselectedWingetApps: ["discord.discord", "malicious;whoami", "voidtools.everything"]);

        var planJson = FirstBootSetupGenerator.GenerateSetupPlanJson(
            evaluated, WallpaperChoice.Wallpaper1, "project-zero-default.png", style, hasCustomIcons: true);
        Assert.Contains("Discord.Discord", planJson);
        Assert.Contains("voidtools.Everything", planJson);
        Assert.DoesNotContain("malicious", planJson);

        var winPeSrc = File.ReadAllText(Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.WinPE", "WinPEBackend.cpp"));
        Assert.Contains(@"Setup\\ProjectZero\\Drivers", winPeSrc);
        Assert.Contains("/Add-Driver /Driver:", winPeSrc);

        var dismSrc = File.ReadAllText(Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.Infrastructure", "Servicing", "DismRunner.cs"));
        Assert.Contains("AddDriversAsync", dismSrc);
        Assert.Contains("ExportOnlineDriversAsync", dismSrc);

        var isoMounterSrc = File.ReadAllText(Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.Infrastructure", "Servicing", "IsoMounter.cs"));
        Assert.Contains(".Attached", isoMounterSrc);
        Assert.Contains("DISMOUNT_OK", isoMounterSrc);

        var setupExecSrc = File.ReadAllText(Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.Setup", "SetupExecutor.cs"));
        Assert.Contains("--source winget", setupExecSrc);
        Assert.Contains("taskkill.exe", setupExecSrc);
        Assert.Contains("/T /F", setupExecSrc);
        Assert.Contains("IsWingetPackageAlreadyInstalled", setupExecSrc);
        Assert.Contains("list --id", setupExecSrc);

        var setupAppSrc = File.ReadAllText(Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.Setup", "App.xaml.cs"));
        Assert.Contains("ProjectZero_WingetInstall", setupAppSrc);
    }

    [Fact]
    public async Task Imapi2BootableIsoWithOverlay_SupportsDualBiosAndUefiWhenEtfsbootPresent()
    {
        var baseDir = Path.Combine(_tempDir, "base_dual");
        var overlayDir = Path.Combine(_tempDir, "overlay_dual");
        var outIso = Path.Combine(_tempDir, "pz_dual_test.iso");

        Directory.CreateDirectory(Path.Combine(baseDir, "boot"));
        Directory.CreateDirectory(Path.Combine(baseDir, "efi", "microsoft", "boot"));
        Directory.CreateDirectory(Path.Combine(baseDir, "sources"));
        await File.WriteAllBytesAsync(Path.Combine(baseDir, "boot", "etfsboot.com"), new byte[4096]);
        await File.WriteAllBytesAsync(Path.Combine(baseDir, "efi", "microsoft", "boot", "efisys.bin"), new byte[4096]);
        await File.WriteAllTextAsync(Path.Combine(baseDir, "sources", "boot.wim"), "stub");

        Directory.CreateDirectory(Path.Combine(overlayDir, "sources"));
        await File.WriteAllTextAsync(Path.Combine(overlayDir, "autounattend.xml"), "<unattend />");

        using var logger = new StructuredLogger(Path.Combine(_tempDir, "logs_dual"));
        var isoGen = new IsoGeneratorService(logger);
        var res = await isoGen.BuildBootableIsoWithOverlayAsync(
            baseDir, overlayDir, outIso, "PROJECT_ZERO", null, null, CancellationToken.None);

        Assert.True(res.Succeeded, res.Detail);
        Assert.Contains("BIOS + UEFI", res.EngineUsed, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(outIso));
        Assert.True(new FileInfo(outIso).Length > 100_000);
    }

    [Fact]
    public async Task SetupScriptGenerator_ReservedStorageAndNegativeAccentDword_NoOverflow()
    {
        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
        var evaluated = new ModificationMatcher().Evaluate(catalog, null);

        var styleOn = new StyleAndOobeSettings(
            ApplyCustomStyle: true,
            AccentColorHex: "#8B5CF6",
            DisableReservedStorage: true);
        var styleOff = new StyleAndOobeSettings(
            ApplyCustomStyle: true,
            AccentColorHex: "#8B5CF6",
            DisableReservedStorage: false);

        var specOn = SetupScriptGenerator.GenerateSpecializeScript(
            evaluated, WallpaperChoice.Wallpaper1, "project-zero-default.png", styleOn, hasCustomIcons: true);
        var specOff = SetupScriptGenerator.GenerateSpecializeScript(
            evaluated, WallpaperChoice.Wallpaper1, "project-zero-default.png", styleOff, hasCustomIcons: true);
        Assert.Contains("ShippedWithReserves", specOn);
        Assert.DoesNotContain("ShippedWithReserves", specOff);

        var planOn = FirstBootSetupGenerator.GenerateSetupPlanJson(
            evaluated, WallpaperChoice.Wallpaper1, "project-zero-default.png", styleOn, hasCustomIcons: true);
        var planOff = FirstBootSetupGenerator.GenerateSetupPlanJson(
            evaluated, WallpaperChoice.Wallpaper1, "project-zero-default.png", styleOff, hasCustomIcons: true);
        Assert.Contains("\"DisableReservedStorage\": true", planOn);
        Assert.Contains("\"DisableReservedStorage\": false", planOff);

        var setupExecSrc = File.ReadAllText(Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.Setup", "SetupExecutor.cs"));
        Assert.Contains("/Online /Set-ReservedStorageState /State:Disabled", setupExecSrc);

        var winPeUiSrc = File.ReadAllText(Path.Combine(resolver.AppRoot, "src", "ZeroBuilder.WinPE", "WinPEUi.cpp"));
        Assert.Contains("RebootTriggered", winPeUiSrc);
        var updateIdx = winPeUiSrc.IndexOf("UpdateWindow(st.Hwnd);", StringComparison.Ordinal);
        var rebootIdx = winPeUiSrc.IndexOf("RebootNow();", updateIdx >= 0 ? updateIdx : 0, StringComparison.Ordinal);
        Assert.True(updateIdx >= 0 && rebootIdx > updateIdx, "WinPEUi.cpp must call UpdateWindow(st.Hwnd) before RebootNow().");

        // Extract and execute the generated Set-RegDword function in Windows PowerShell 5.1
        var fnStart = specOn.IndexOf("function Normalize-RegRoot", StringComparison.Ordinal);
        var fnEnd = specOn.IndexOf("\r\n\r\n", fnStart, StringComparison.Ordinal);
        if (fnEnd < 0) fnEnd = specOn.IndexOf("\n\n", fnStart, StringComparison.Ordinal);
        Assert.True(fnStart >= 0 && fnEnd > fnStart);
        var fnBlock = specOn[fnStart..fnEnd];

        var tempKeyName = $"ProjectZero_UnitTest_{Guid.NewGuid():N}";
        var psScript = $@"
$ErrorActionPreference = 'Stop'
$warnings = @()
function Write-PZLog([string]$msg) {{ $script:warnings += $msg }}
{fnBlock}
$testKey = 'HKEY_CURRENT_USER\Software\{tempKeyName}'
try {{
    Set-RegDword $testKey 'NegVal' -16015627
    Set-RegDword $testKey 'UintVal' 4278951669
    $v1 = [int][Microsoft.Win32.Registry]::GetValue($testKey, 'NegVal', 0)
    $v2 = [int][Microsoft.Win32.Registry]::GetValue($testKey, 'UintVal', 0)
    if ($warnings.Count -gt 0) {{ throw ('Unexpected warnings: ' + ($warnings -join '; ')) }}
    Write-Output ""NEG=$v1|UINT=$v2""
}} finally {{
    Remove-Item -Path 'HKCU:\Software\{tempKeyName}' -Recurse -Force -ErrorAction SilentlyContinue
}}";
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(psScript));
        var psExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\WindowsPowerShell\v1.0\powershell.exe");
        using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = psExe,
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        })!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        Assert.True(proc.ExitCode == 0, $"PowerShell failed ({proc.ExitCode}): {stderr} {stdout}");
        Assert.Contains("NEG=-16015627", stdout);
        Assert.Contains("UINT=-16015627", stdout);
    }
}
