using System.Text.Json;
using ZeroBuilder.Application.Services;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Catalog;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;
using ZeroBuilder.Infrastructure.Servicing;
using ZeroBuilder.Infrastructure.System;

namespace ZeroBuilder.Tests;

public sealed class V158SecurityAndFixesTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "catalog")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void WingetAppCatalog_SanitizeVersionAndPinnedVersions_RejectUnsafeInputs()
    {
        Assert.Equal("24.09", WingetAppCatalog.SanitizeVersion(" 24.09 "));
        Assert.Equal("1.75.175-beta+1", WingetAppCatalog.SanitizeVersion("1.75.175-beta+1"));
        Assert.Null(WingetAppCatalog.SanitizeVersion(""));
        Assert.Null(WingetAppCatalog.SanitizeVersion("1.0 & calc.exe"));
        Assert.Null(WingetAppCatalog.SanitizeVersion("1.0;rm -rf /"));
        Assert.Null(WingetAppCatalog.SanitizeVersion("1.0\" --override foo"));
        Assert.Null(WingetAppCatalog.SanitizeVersion(new string('1', 65)));

        var pins = WingetAppCatalog.SanitizePinnedVersions(
            new Dictionary<string, string>
            {
                ["7zip.7zip"] = "24.09",
                ["brave.brave"] = "1.0 & whoami",
                ["vlc"] = "3.0.21"
            },
            ["7zip.7zip", "Brave.Brave"]);

        Assert.NotNull(pins);
        Assert.Single(pins!);
        Assert.Equal("24.09", pins!["7zip.7zip"]);
    }

    [Fact]
    public async Task ReportAndConfigExporter_PresetSanitizesPathsAndPins_AndConfigRejectsUnc()
    {
        var root = FindRepoRoot();
        var tempDir = Path.Combine(Path.GetTempPath(), $"pz_v158_exp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new PortablePathResolver(root);
            using var logger = new StructuredLogger(Path.Combine(tempDir, "logs"));
            var catalog = new JsonCatalogLoader().LoadModifications(paths.CatalogDirectory);
            var exporter = new ReportAndConfigExporter(paths, logger);

            var preset = new ShareablePresetConfig(
                SchemaVersion: ReportAndConfigExporter.ShareablePresetSchemaVersion,
                BuilderVersion: ReportAndConfigExporter.BuilderVersion,
                PresetName: "UnsafePreset",
                Description: "Testing sanitization",
                CreatedUtc: DateTimeOffset.UtcNow,
                ApprovedModificationIds: ["cat-b-perf-defender-low-cpu", "cat-c-defender"],
                StyleAndOobe: new StyleAndOobeSettings(
                    WallpaperChoice: WallpaperChoice.Custom,
                    CustomWallpaperPath: @"\\evil\share\wall.png",
                    DriverFolderPath: @"\\evil\share\drivers",
                    PreselectedWingetApps: ["7zip.7zip", "Brave.Brave"],
                    PinnedWingetVersions: new Dictionary<string, string>
                    {
                        ["7zip.7zip"] = "24.09",
                        ["Brave.Brave"] = "1.0;calc"
                    }));

            var presetPath = Path.Combine(tempDir, "unsafe.json");
            await exporter.ExportPresetJsonAsync(preset, presetPath);

            var (approved, style, _, _, blocked) = await exporter.LoadPresetOrConfigJsonAsync(presetPath, catalog);
            Assert.True(approved["cat-b-perf-defender-low-cpu"]);
            Assert.False(approved["cat-c-defender"]);
            Assert.Equal(1, blocked);
            Assert.NotNull(style);
            Assert.Null(style!.DriverFolderPath);
            Assert.Null(style.CustomWallpaperPath);
            Assert.Equal(WallpaperChoice.Wallpaper1, style.WallpaperChoice);
            Assert.NotNull(style.PinnedWingetVersions);
            Assert.Single(style.PinnedWingetVersions!);
            Assert.Equal("24.09", style.PinnedWingetVersions!["7zip.7zip"]);

            var uncConfigPath = Path.Combine(tempDir, "unc-cfg.json");
            var uncCfg = new BuildProfileConfig(
                SchemaVersion: ReportAndConfigExporter.CurrentSchemaVersion,
                BuilderVersion: ReportAndConfigExporter.BuilderVersion,
                CreatedUtc: DateTimeOffset.UtcNow,
                SourceIsoFileName: @"\\server\share\win11.iso",
                SourceIsoSha256: null,
                SelectedEditionIndex: 1,
                SelectedEditionName: "Windows 11 Pro",
                WindowsVersion: "26H2",
                Architecture: "x64",
                OutputPathMode: OutputPathMode.PortableOutputFolder,
                PlannedOutputIsoFileName: "out.iso",
                WorkDirectory: Path.Combine(tempDir, "work"),
                CatalogVersion: "1.0",
                Decisions: [],
                StyleAndOobe: new StyleAndOobeSettings(
                    WallpaperChoice: WallpaperChoice.Custom,
                    CustomWallpaperPath: @"\\server\share\wall.png",
                    DriverFolderPath: @"\\server\share\drivers"));
            await File.WriteAllTextAsync(uncConfigPath, JsonSerializer.Serialize(uncCfg, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            }));

            var loadedCfg = await exporter.LoadConfigJsonAsync(uncConfigPath, catalog);
            Assert.NotNull(loadedCfg.StyleAndOobe);
            Assert.Null(loadedCfg.StyleAndOobe!.DriverFolderPath);
            Assert.Null(loadedCfg.StyleAndOobe.CustomWallpaperPath);
            Assert.Equal(WallpaperChoice.Wallpaper1, loadedCfg.StyleAndOobe.WallpaperChoice);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BuildPlannedOutputIsoFileName_Bounds26H2AndSkipsBuildPrefix()
    {
        var ed26H2 = new WindowsEditionInfo(6, "Windows 11 Pro", "Pro", "x64", "10.0.26300", 26300, 10253, 18_000_000_000, "Client", ["en-US"]);
        var name26 = ReportAndConfigExporter.BuildPlannedOutputIsoFileName("Win11.iso", ed26H2, null);
        Assert.Contains("_26H2_", name26);

        var edFuture = new WindowsEditionInfo(6, "Windows 11 Pro", "Pro", "x64", "10.0.26400", 26400, 1000, 18_000_000_000, "Client", ["en-US"]);
        var futureServicing = new ServicingCheckResult(true, false, "Build 26400", 26400, "Unlisted", [], "", "2026-12-26");
        var nameFuture = ReportAndConfigExporter.BuildPlannedOutputIsoFileName("Win11.iso", edFuture, futureServicing);
        Assert.DoesNotContain("26H2", nameFuture);
        Assert.DoesNotContain("Build_26400", nameFuture);
        Assert.Contains("_26400_", nameFuture);
    }

    [Fact]
    public void SanitizeComputerName_EnforcesStrictAsciiRules()
    {
        Assert.Equal("Workstation-1", UnattendGenerator.SanitizeComputerName("Workstation-1"));
        Assert.Equal("ABCDEFGHIJKLMNO", UnattendGenerator.SanitizeComputerName("ABCDEFGHIJKLMNOPQRST"));
        Assert.Equal("MyPC", UnattendGenerator.SanitizeComputerName("---MyPC---"));
        Assert.Equal("ProjectZero", UnattendGenerator.SanitizeComputerName("123456"));
        Assert.Equal("PC", UnattendGenerator.SanitizeComputerName("PC日本語"));
        Assert.Equal("ProjectZero", UnattendGenerator.SanitizeComputerName("日本語"));
    }

    [Fact]
    public void DriverInspectorService_ParseAuthenticodeJsonInto_HandlesArrayAndSingleObject()
    {
        var mapSingle = new Dictionary<string, DriverInspectorService.SigInfo>(StringComparer.OrdinalIgnoreCase);
        DriverInspectorService.ParseAuthenticodeJsonInto(
            "{\"path\":\"C:\\\\drv\\\\a.sys\",\"status\":\"Valid\",\"signer\":\"CN=Microsoft Windows, O=Microsoft\"}",
            mapSingle);
        Assert.Single(mapSingle);
        Assert.True(mapSingle[@"C:\drv\a.sys"].IsValid);
        Assert.Equal("Microsoft Windows", mapSingle[@"C:\drv\a.sys"].Signer);

        var mapArray = new Dictionary<string, DriverInspectorService.SigInfo>(StringComparer.OrdinalIgnoreCase);
        DriverInspectorService.ParseAuthenticodeJsonInto(
            "[{\"path\":\"C:\\\\drv\\\\a.sys\",\"status\":\"NotSigned\",\"signer\":\"\"},{\"path\":\"C:\\\\drv\\\\b.sys\",\"status\":\"Valid\",\"signer\":\"CN=Vendor\"}]",
            mapArray);
        Assert.Equal(2, mapArray.Count);
        Assert.False(mapArray[@"C:\drv\a.sys"].IsSigned);
        Assert.True(mapArray[@"C:\drv\b.sys"].IsValid);
    }

    [Fact]
    public void PreBuildDiffGenerator_IncludesShellDefaultsWithoutApplyCustomStyleAndMatchesPinsCaseInsensitively()
    {
        var root = FindRepoRoot();
        var catalog = new JsonCatalogLoader().LoadModifications(Path.Combine(root, "catalog"));
        var evaluated = catalog.Select(d => new EvaluatedModification(
            d, true, [], false, ProtectedComponentGuard.IsLocked(d), "Ready")).ToList();

        var style = new StyleAndOobeSettings(
            ApplyCustomStyle: false,
            UseClassicContextMenu: true,
            EnableClipboardHistory: true,
            EnableStorageSenseDaily: true,
            PreselectedWingetApps: ["7zip.7zip"],
            PinnedWingetVersions: new Dictionary<string, string> { ["7ZIP.7ZIP"] = "24.09" });

        var diff = PreBuildDiffGenerator.GeneratePlainDiff(null, null, evaluated, style, null, IsoBuildMode.FastLightIso);
        Assert.Contains("ClassicMenu=True", diff);
        Assert.Contains("ClipboardHistory=True", diff);
        Assert.Contains("StorageSense1d=True", diff);
        Assert.Contains("7zip.7zip [pinned 24.09", diff);
    }

    [Fact]
    public void SetupScripts_CloudContentGatedAndRestoreDefaultsCleansPolicies()
    {
        var root = FindRepoRoot();
        var catalog = new JsonCatalogLoader().LoadModifications(Path.Combine(root, "catalog"));
        var noneApproved = catalog.Select(d => new EvaluatedModification(
            d, true, [], false, ProtectedComponentGuard.IsLocked(d), "Ready")).ToList();

        var specWithout = SetupScriptGenerator.GenerateSpecializeScript(noneApproved, WallpaperChoice.None, null, new StyleAndOobeSettings(ApplyCustomStyle: false), false);
        Assert.DoesNotContain("DisableCloudOptimizedContent", specWithout);

        var restore = SetupScriptGenerator.GenerateRestoreDefaultsScript();
        Assert.Contains(@"C:\Users\Default\NTUSER.DAT", restore);
        Assert.Contains("AppPrivacy", restore);
        Assert.Contains("LocationAndSensors", restore);
        Assert.Contains("ConfigureStartPins", restore);
        Assert.Contains("AllowNewsAndInterests", restore);
        Assert.Contains("AllowTelemetry", restore);
        Assert.Contains("edgeupdate", restore);

        // Never a whole policy key, only the values Project Zero writes there.
        Assert.DoesNotMatch(@"Remove-Item\s[^\r\n]*(Policies|\$pp)", restore);
        var allApproved = catalog.Select(d => new EvaluatedModification(
            d, true, [], !ProtectedComponentGuard.IsLocked(d), ProtectedComponentGuard.IsLocked(d), "Ready")).ToList();
        var spec = SetupScriptGenerator.GenerateSpecializeScript(allApproved, WallpaperChoice.None, null, new StyleAndOobeSettings(ApplyCustomStyle: false), false);
        var written = System.Text.RegularExpressions.Regex.Matches(spec, @"Set-RegDword 'HKLM\\SOFTWARE\\([^']*(?:DataCollection|AdvertisingInfo|CloudContent|WindowsCopilot|Dsh|GameDVR|DeliveryOptimization|LocationAndSensors|Edge))' '([^']+)'");
        Assert.True(written.Count >= 20, $"only {written.Count} policy writes found");
        foreach (System.Text.RegularExpressions.Match w in written)
        {
            Assert.Matches(@"'HKLM:\\SOFTWARE\\" + System.Text.RegularExpressions.Regex.Escape(w.Groups[1].Value) + @"' = @\([^)]*'" + w.Groups[2].Value + "'", restore);
        }
    }

    [Fact]
    public void StorageSense_NeverTouchesTheRecycleBin()
    {
        var style = new StyleAndOobeSettings(EnableStorageSenseDaily: true);
        var spec = SetupScriptGenerator.GenerateSpecializeScript([], WallpaperChoice.None, null, style, false);
        var oobe = FirstBootSetupGenerator.GenerateFirstBootScript([], WallpaperChoice.None, null, style, false);
        foreach (var script in new[] { spec, oobe })
        {
            Assert.Contains("StoragePolicy", script);
            Assert.DoesNotContain("'08'", script);
            Assert.DoesNotContain("'256'", script);
        }

        var offline = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "ZeroBuilder.Infrastructure", "Servicing", "OfflineRegistryServicer.cs"));
        Assert.DoesNotContain("(ss, \"08\"", offline);
        Assert.DoesNotContain("(ss, \"256\"", offline);
    }

    [Fact]
    public async Task OfflineOptimizationEngine_FullOfflineWimDryRun_SucceedsWithOnlineMsaAndNoBypass()
    {
        var root = FindRepoRoot();
        var tempDir = Path.Combine(Path.GetTempPath(), $"pz_v158_dry_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var resolver = new PortablePathResolver(root);
            var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
            var evaluated = new ModificationMatcher().Evaluate(catalog, null);
            var isoPath = Path.Combine(tempDir, "Win11_Test.iso");
            await File.WriteAllBytesAsync(isoPath, [1, 2, 3, 4]);

            using var logger = new StructuredLogger(Path.Combine(tempDir, "logs"));
            var dism = new DismRunner(logger);
            var engine = new OfflineOptimizationEngine(
                new HostPreflightInspector(dism),
                new IsoMounter(logger),
                dism,
                new OfflineRegistryServicer(logger),
                new IsoGeneratorService(logger),
                new PortablePathResolver(tempDir),
                logger);

            var iso = new IsoInspectionSummary(isoPath, "Win11_Test.iso", 4, "AABBCC", ImageSourceKind.Wim, @"sources\install.wim", true, true, [], false, []);
            var edition = new WindowsEditionInfo(6, "Windows 11 Pro", "Pro", "x64", "10.0.26300", 26300, 10253, 18_000_000_000, "Client", ["en-US"]);
            var style = new StyleAndOobeSettings(
                AccountMode: AccountSetupMode.OnlineMicrosoftAccount,
                BypassHardwareRequirements: false);

            var report = await engine.ExecuteAsync(
                iso, edition, evaluated, Path.Combine(tempDir, "work"), tempDir,
                WallpaperChoice.None, resolver.AppRoot, dryRun: true, null, null, CancellationToken.None,
                styleSettings: style,
                buildMode: IsoBuildMode.FullOfflineWim);

            Assert.True(report.IsDryRun);
            Assert.True(report.ProtectedIntegrityVerified);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
