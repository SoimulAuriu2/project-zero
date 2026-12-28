using ZeroBuilder.Application.Services;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Catalog;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;
using ZeroBuilder.Infrastructure.Servicing;

namespace ZeroBuilder.Tests;

public sealed class FeatureEndToEndTests : IDisposable
{
    private readonly string _tempDir;

    public FeatureEndToEndTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ZeroBuilderE2E_{Guid.NewGuid():N}");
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
    public void ProfilePresets_AllFourProfilesAreDistinctAndEnforceSafetyRules()
    {
        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
        var service = new ProfilePresetService();

        // 1. MinimalSafe -> removes obvious promo bloat while keeping Clock/Sticky Notes, disables Widgets & Edge bg
        var evalMin = new ModificationMatcher().Evaluate(catalog, null);
        service.ApplyProfile(ConfigurationProfileKind.MinimalSafe, evalMin, hasInventory: false);
        Assert.True(evalMin.Single(e => e.Definition.Id == "cat-a-clipchamp").IsApproved);
        Assert.False(evalMin.Single(e => e.Definition.Id == "cat-a-alarms").IsApproved);
        Assert.False(evalMin.Single(e => e.Definition.Id == "cat-a-sticky-notes").IsApproved);
        Assert.True(evalMin.Single(e => e.Definition.Id == "cat-b-privacy-widgets-policy").IsApproved);
        Assert.True(evalMin.Single(e => e.Definition.Id == "cat-b-edge-background-off").IsApproved);
        Assert.False(evalMin.Single(e => e.Definition.Id == "cat-b-privacy-diag-required").IsApproved);
        Assert.DoesNotContain(evalMin, e => e.Definition.Category == ModificationCategory.C_Protected && e.IsApproved);

        // 2. BalancedPrivacy -> Category A bloat + Privacy + Recall + Widgets/Edge off, keeps GameDVR & Camera
        var evalBal = new ModificationMatcher().Evaluate(catalog, null);
        service.ApplyProfile(ConfigurationProfileKind.BalancedPrivacy, evalBal, hasInventory: false);
        Assert.True(evalBal.Single(e => e.Definition.Id == "cat-b-privacy-diag-required").IsApproved);
        Assert.True(evalBal.Single(e => e.Definition.Id == "cat-b-privacy-start-websearch").IsApproved);
        Assert.True(evalBal.Single(e => e.Definition.Id == "cat-b-feat-recall").IsApproved);
        Assert.False(evalBal.Single(e => e.Definition.Id == "cat-b-gaming-disable-gamedvr").IsApproved);
        Assert.False(evalBal.Single(e => e.Definition.Id == "cat-a-camera").IsApproved);
        Assert.DoesNotContain(evalBal, e => e.Definition.Category == ModificationCategory.C_Protected && e.IsApproved);

        // 3. GamingClean -> Privacy + Game DVR off + Bg Apps off, keeps WMP Legacy for older games
        var evalGame = new ModificationMatcher().Evaluate(catalog, null);
        service.ApplyProfile(ConfigurationProfileKind.GamingClean, evalGame, hasInventory: false);
        Assert.True(evalGame.Single(e => e.Definition.Id == "cat-b-gaming-disable-gamedvr").IsApproved);
        Assert.True(evalGame.Single(e => e.Definition.Id == "cat-b-privacy-bg-apps").IsApproved);
        Assert.False(evalGame.Single(e => e.Definition.Id == "cat-b-cap-wmp-legacy").IsApproved);
        Assert.DoesNotContain(evalGame, e => e.Definition.Category == ModificationCategory.C_Protected && e.IsApproved);

        // 4. MaximumClean -> removes ALL safe Category A apps + low-risk legacy features while keeping hardware cams/mics & Category C safe
        var evalMax = new ModificationMatcher().Evaluate(catalog, null);
        service.ApplyProfile(ConfigurationProfileKind.MaximumClean, evalMax, hasInventory: false);
        Assert.True(evalMax.Single(e => e.Definition.Id == "cat-a-camera").IsApproved);
        Assert.True(evalMax.Single(e => e.Definition.Id == "cat-a-soundrecorder").IsApproved);
        Assert.True(evalMax.Single(e => e.Definition.Id == "cat-b-cap-wordpad").IsApproved);
        Assert.True(evalMax.Single(e => e.Definition.Id == "cat-b-feat-xps").IsApproved);
        Assert.True(evalMax.Single(e => e.Definition.Id == "cat-b-perm-location").IsApproved);
        Assert.False(evalMax.Single(e => e.Definition.Id == "cat-b-cap-wmp-legacy").IsApproved);
        Assert.False(evalMax.Single(e => e.Definition.Id == "cat-b-perm-camera").IsApproved);
        Assert.False(evalMax.Single(e => e.Definition.Id == "cat-b-perm-microphone").IsApproved);
        Assert.DoesNotContain(evalMax, e => e.Definition.Category == ModificationCategory.C_Protected && e.IsApproved);
    }

    [Fact]
    public void DependencyChecker_ValidatesAllEdgeCasesCleanly()
    {
        var checker = new DependencyChecker();

        // Invalid computer name -> Error
        var badPc = new StyleAndOobeSettings(ComputerName: "Invalid_Name_With_Underscore_Long");
        var res1 = checker.Validate([], WallpaperChoice.None, badPc);
        Assert.False(res1.CanProceed);
        Assert.Contains(res1.Issues, i => i.ModificationId == "computer-name" && i.Severity == DependencyIssueSeverity.Error);

        // Missing custom wallpaper -> Warning (does not block build)
        var missingWall = new StyleAndOobeSettings(WallpaperChoice: WallpaperChoice.Custom, CustomWallpaperPath: null);
        var res2 = checker.Validate([], WallpaperChoice.Custom, missingWall);
        Assert.True(res2.CanProceed);
        Assert.Contains(res2.Issues, i => i.ModificationId == "wallpaper" && i.Severity == DependencyIssueSeverity.Warning);

        // Provided custom wallpaper clears the warning immediately
        var validWall = new StyleAndOobeSettings(WallpaperChoice: WallpaperChoice.Custom, CustomWallpaperPath: @"C:\wall.png");
        var res3 = checker.Validate([], WallpaperChoice.Custom, validWall);
        Assert.True(res3.CanProceed);
        Assert.DoesNotContain(res3.Issues, i => i.ModificationId == "wallpaper");
    }

    [Fact]
    public async Task ConfigExportAndReload_PreservesAllNewStyleAndExplorerSettings()
    {
        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
        using var logger = new StructuredLogger(Path.Combine(_tempDir, "logs"));
        var exporter = new ReportAndConfigExporter(new PortablePathResolver(_tempDir), logger);

        var iso = new IsoInspectionSummary(
            Path.Combine(_tempDir, "Win11_26H2.iso"), "Win11_26H2.iso", 8_000_000_000, "ABC123",
            ImageSourceKind.Wim, @"sources\install.wim", true, true, [], false, []);
        var ed = new WindowsEditionInfo(6, "Windows 11 Pro", "Windows 11 Pro", "x64", "10.0.26300", 26300, 10251, 24_000_000_000, "Client", ["en-US"]);

        var evaluated = new ModificationMatcher().Evaluate(catalog, null);
        new ProfilePresetService().ApplyProfile(ConfigurationProfileKind.GamingClean, evaluated, hasInventory: false);

        var fullStyle = new StyleAndOobeSettings(
            ApplyCustomStyle: true,
            ThemeMode: ThemeModeChoice.Dark,
            TaskbarAlignment: TaskbarAlignmentChoice.Left,
            HideTaskbarSearch: true,
            AccentColorHex: "#3B82F6",
            WallpaperChoice: WallpaperChoice.Wallpaper2,
            AccountMode: AccountSetupMode.OnlineMicrosoftAccount,
            ShowFileExtensions: true,
            OpenExplorerToThisPc: true,
            UseCompactExplorerView: true,
            UseClassicContextMenu: true,
            IconPack: SystemIconPackChoice.ProjectZeroMinimal,
            ShowHiddenFiles: true,
            EnableTaskbarEndTask: true,
            IconTintHex: "#8B5CF6");

        var cfg = exporter.CreateConfig(iso, ed, evaluated, OutputPathMode.PortableOutputFolder, _tempDir, "2026-12", fullStyle);
        var jsonPath = await exporter.ExportConfigJsonAsync(cfg, _tempDir, iso.IsoPath);
        var reloaded = await exporter.LoadConfigJsonAsync(jsonPath, catalog);

        Assert.NotNull(reloaded.StyleAndOobe);
        Assert.Equal(AccountSetupMode.OnlineMicrosoftAccount, reloaded.StyleAndOobe!.AccountMode);
        Assert.True(reloaded.StyleAndOobe.ShowHiddenFiles);
        Assert.True(reloaded.StyleAndOobe.EnableTaskbarEndTask);
        Assert.True(reloaded.StyleAndOobe.UseClassicContextMenu);
        Assert.True(reloaded.StyleAndOobe.UseCompactExplorerView);
        Assert.Equal(SystemIconPackChoice.ProjectZeroMinimal, reloaded.StyleAndOobe.IconPack);
        Assert.Equal("#8B5CF6", reloaded.StyleAndOobe.IconTintHex);
        Assert.True(reloaded.Decisions.Single(d => d.ModificationId == "cat-b-gaming-disable-gamedvr").Approved);
        Assert.False(reloaded.Decisions.Single(d => d.ModificationId == "cat-c-defender-sechealth").Approved);
    }

    [Fact]
    public async Task ConfigReload_NormalizesLegacyPreconfiguredLocalAccountToProjectZeroSetup()
    {
        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
        using var logger = new StructuredLogger(Path.Combine(_tempDir, "logs-legacy"));
        var exporter = new ReportAndConfigExporter(new PortablePathResolver(_tempDir), logger);

        var iso = new IsoInspectionSummary(
            Path.Combine(_tempDir, "Win11_26H2.iso"), "Win11_26H2.iso", 8_000_000_000, "ABC123",
            ImageSourceKind.Wim, @"sources\install.wim", true, true, [], false, []);
        var ed = new WindowsEditionInfo(6, "Windows 11 Pro", "Windows 11 Pro", "x64", "10.0.26300", 26300, 10251, 24_000_000_000, "Client", ["en-US"]);

        var evaluated = new ModificationMatcher().Evaluate(catalog, null);
        var cfg = exporter.CreateConfig(iso, ed, evaluated, OutputPathMode.PortableOutputFolder, _tempDir, "2026-12", new StyleAndOobeSettings());
        var jsonPath = await exporter.ExportConfigJsonAsync(cfg, _tempDir, iso.IsoPath);
        var legacyJson = (await File.ReadAllTextAsync(jsonPath)).Replace("\"ProjectZeroFirstBootSetup\"", "\"PreconfiguredLocalAccount\"");
        await File.WriteAllTextAsync(jsonPath, legacyJson);

        var reloaded = await exporter.LoadConfigJsonAsync(jsonPath, catalog);
        Assert.Equal(AccountSetupMode.ProjectZeroFirstBootSetup, reloaded.StyleAndOobe!.AccountMode);
    }

    [Fact]
    public void CleanupTemporaryWorkFiles_FreesSpaceAndRemovesTempFolders()
    {
        var work = OfflineOptimizationEngine.EnsureWorkDirectory(Path.Combine(_tempDir, "work"));
        foreach (var sub in new[] { "cache", "mount", "serviced", "iso-stage" })
        {
            var d = Path.Combine(work, sub);
            Directory.CreateDirectory(d);
            File.WriteAllBytes(Path.Combine(d, "temp.bin"), new byte[4096]);
        }

        var freed = OfflineOptimizationEngine.CleanupTemporaryWorkFiles(work);
        Assert.Equal(4 * 4096, freed);
        Assert.False(Directory.Exists(Path.Combine(work, "cache")));
        Assert.False(Directory.Exists(Path.Combine(work, "iso-stage")));
    }

    [Fact]
    public async Task CleanupTemporaryWorkFiles_NeverTouchesFoldersProjectZeroDidNotCreate()
    {
        var chosen = Path.Combine(_tempDir, "my-files");
        var userOwned = Path.Combine(chosen, "ProjectZeroWork");
        foreach (var dir in new[] { chosen, userOwned })
        {
            Directory.CreateDirectory(Path.Combine(dir, "cache"));
            File.WriteAllText(Path.Combine(dir, "cache", "mine.txt"), "keep");
        }

        // A non-empty ProjectZeroWork folder without our marker is not adopted.
        Assert.Equal(userOwned, OfflineOptimizationEngine.EnsureWorkDirectory(chosen));
        foreach (var dir in new[] { chosen, userOwned })
        {
            Assert.Equal(0, OfflineOptimizationEngine.CleanupTemporaryWorkFiles(dir));
            Assert.Equal((0L, false), await OfflineOptimizationEngine.CleanupTemporaryWorkFilesAsync(dir, null, null, CancellationToken.None));
            Assert.True(File.Exists(Path.Combine(dir, "cache", "mine.txt")));
        }

        Assert.Equal(@"D:\ProjectZeroWork", OfflineOptimizationEngine.ResolveWorkDirectory(@"D:\"));
        Assert.Equal(@"D:\ProjectZeroWork", OfflineOptimizationEngine.ResolveWorkDirectory(@"D:\ProjectZeroWork\"));
    }

    [Fact]
    public void All28CustomIcons_HaveValidMultiResolutionIcoHeaders()
    {
        var packDir = Path.Combine(new PortablePathResolver().AppRoot, "CustomIcons", "pack");
        var files = Directory.GetFiles(packDir, "*.ico");
        Assert.Equal(46, files.Length);

        foreach (var ico in files)
        {
            var bytes = File.ReadAllBytes(ico);
            Assert.True(bytes.Length > 1000, $"Icon '{Path.GetFileName(ico)}' is unexpectedly small.");
            Assert.Equal(0, bytes[0]);
            Assert.Equal(0, bytes[1]);
            Assert.Equal(1, bytes[2]); // ICO type
            Assert.Equal(0, bytes[3]);
            ushort count = BitConverter.ToUInt16(bytes, 4);
            Assert.Equal((ushort)7, count); // 16, 24, 32, 48, 64, 128, 256
        }
    }

    [Fact]
    public void BuildPlannedOutputIsoFileName_StartsWithProjectZeroAndIncludesReleaseAndEdition()
    {
        var ed = new WindowsEditionInfo(6, "Windows 11 Pro", "Windows 11 Pro", "x64", "10.0.26300", 26300, 9457, 24_000_000_000, "Client", ["en-US"]);
        var nameWithEdition = ReportAndConfigExporter.BuildPlannedOutputIsoFileName("Windows11_Client_x64_en-us_26300_9457.iso", ed);

        Assert.StartsWith("ProjectZero_Windows11_26H2_Pro_x64_26300_", nameWithEdition);
        Assert.EndsWith(".iso", nameWithEdition);

        var nameFallback = ReportAndConfigExporter.BuildPlannedOutputIsoFileName("Win11_26H2.iso");
        Assert.StartsWith("ProjectZero_Win11_26H2_", nameFallback);
        Assert.EndsWith(".iso", nameFallback);
    }

    [Fact]
    public void UnattendAndFirstBootGenerators_EmitLabConfigBypassLoopPreventionAndValidWpfScript()
    {
        var style = new StyleAndOobeSettings(
            AccountMode: AccountSetupMode.ProjectZeroFirstBootSetup,
            ComputerName: "ProjectZero",
            EnableClipboardHistory: true,
            EnableStorageSenseDaily: true,
            BypassHardwareRequirements: true,
            IconPack: SystemIconPackChoice.ProjectZeroMinimal);

        var xml = UnattendGenerator.GenerateAutounattendXml(style, includeSpecializeSetupScript: true);
        Assert.Contains("BypassTPMCheck", xml);
        Assert.Contains("BypassSecureBootCheck", xml);
        Assert.Contains("BypassRAMCheck", xml);
        Assert.Contains("BypassCPUCheck", xml);
        Assert.Contains("BypassStorageCheck", xml);
        Assert.Contains("<ComputerName>ProjectZero</ComputerName>", xml);
        Assert.Contains("BypassNRO", xml);
        Assert.Contains("HideOnlineAccountScreens", xml);
        Assert.Contains("ProjectZeroSetup.exe", xml);

        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
        var evaluated = new ModificationMatcher().Evaluate(catalog, null);
        new ProfilePresetService().ApplyProfile(ConfigurationProfileKind.MinimalSafe, evaluated, hasInventory: false);

        var planJson = FirstBootSetupGenerator.GenerateSetupPlanJson(
            evaluated, WallpaperChoice.Wallpaper1, "project-zero-default.png", style, hasCustomIcons: true, preferredEditionIndex: 6);
        Assert.Contains("\"PreferredEditionIndex\": 6", planJson);
        Assert.Contains("\"DefaultPcName\": \"ProjectZero\"", planJson);
        Assert.Contains("\"EnableClipboardHistory\": true", planJson);
        Assert.Contains("\"EnableStorageSenseDaily\": true", planJson);
        Assert.Contains("\"ApplyCarbonIcons\": true", planJson);

        var winpeshl = BootWimServicer.BuildWinpeshlIniContent();
        Assert.Contains("ProjectZeroWinPE.exe", winpeshl);

        var setupAssetsDir = BootWimServicer.ResolveAssetsSetupDirectory(resolver.AppRoot);
        Assert.False(string.IsNullOrWhiteSpace(setupAssetsDir));
        Assert.True(File.Exists(Path.Combine(setupAssetsDir, "ProjectZeroWinPE.exe")));
        Assert.True(File.Exists(Path.Combine(setupAssetsDir, "ProjectZeroSetup.exe")));
        foreach (var art in new[] { "art-drive.png", "art-globe.png", "art-keyboard.png", "art-account.png" })
        {
            Assert.True(File.Exists(Path.Combine(setupAssetsDir, art)));
        }

        var oobePs1 = FirstBootSetupGenerator.GenerateFirstBootScript(
            evaluated, WallpaperChoice.Wallpaper1, "project-zero-default.png", style, hasCustomIcons: true);
        Assert.Contains("EnableClipboardHistory", oobePs1);
        Assert.Contains("StoragePolicy", oobePs1);
        Assert.Contains("settings.ico,0", oobePs1);

        var scriptPath = Path.Combine(_tempDir, "ProjectZero-Oobe.ps1");
        File.WriteAllText(scriptPath, oobePs1);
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
}
