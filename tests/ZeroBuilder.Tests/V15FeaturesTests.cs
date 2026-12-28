using System.IO;
using System.Text.Json;
using ZeroBuilder.Application.Services;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Catalog;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;
using ZeroBuilder.Infrastructure.Servicing;

namespace ZeroBuilder.Tests;

public sealed class V15FeaturesTests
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
    public async Task ShareablePreset_RoundTripsAndBlocksProtectedCategoryC()
    {
        var root = FindRepoRoot();
        var tempDir = Path.Combine(Path.GetTempPath(), $"pz_preset_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new PortablePathResolver(root);
            using var logger = new StructuredLogger(Path.Combine(tempDir, "logs"));
            var loader = new JsonCatalogLoader();
            var catalog = loader.LoadModifications(paths.CatalogDirectory);
            var exporter = new ReportAndConfigExporter(paths, logger);

            var evaluated = catalog.Select(d => new EvaluatedModification(
                d,
                detectedInImage: true,
                matchedImageItems: [],
                isApproved: !ProtectedComponentGuard.IsLocked(d) && d.DefaultApproved,
                isLocked: ProtectedComponentGuard.IsLocked(d),
                statusSummary: "Test")).ToList();

            var style = new StyleAndOobeSettings(
                IconPack: SystemIconPackChoice.ProjectZeroMinimal,
                IconTintHex: "#8B5CF6",
                WallpaperChoice: WallpaperChoice.Custom,
                CustomWallpaperPath: @"C:\Secret\my-wall.png",
                DriverFolderPath: @"C:\Local\Drivers",
                SplitInstallWimForFat32: true,
                PreselectedWingetApps: ["Brave.Brave", "7zip.7zip"],
                PinnedWingetVersions: new Dictionary<string, string>
                {
                    ["Brave.Brave"] = "1.75.175",
                    ["NotSelected.App"] = "9.9.9"
                });

            var preset = exporter.CreateShareablePreset("Gaming Rig", "Clean test preset", evaluated, style);
            Assert.Null(preset.StyleAndOobe!.DriverFolderPath);
            Assert.Null(preset.StyleAndOobe.CustomWallpaperPath);
            Assert.Equal(WallpaperChoice.Wallpaper1, preset.StyleAndOobe.WallpaperChoice);
            Assert.True(preset.StyleAndOobe.SplitInstallWimForFat32);
            Assert.NotNull(preset.StyleAndOobe.PinnedWingetVersions);
            Assert.True(preset.StyleAndOobe.PinnedWingetVersions!.ContainsKey("Brave.Brave"));
            Assert.False(preset.StyleAndOobe.PinnedWingetVersions.ContainsKey("NotSelected.App"));

            var presetPath = Path.Combine(tempDir, "gaming.json");
            await exporter.ExportPresetJsonAsync(preset, presetPath);

            // Tamper JSON to try injecting a protected Defender / Store identifier
            var rawJson = await File.ReadAllTextAsync(presetPath);
            using var doc = JsonDocument.Parse(rawJson);
            var tamperedIds = preset.ApprovedModificationIds!.Append("cat-c-defender").Append("Microsoft.WindowsStore").ToList();
            var tampered = preset with { ApprovedModificationIds = tamperedIds };
            await exporter.ExportPresetJsonAsync(tampered, presetPath);

            var (approvedMap, loadedStyle, _, displayName, blockedCount) = await exporter.LoadPresetOrConfigJsonAsync(presetPath, catalog);
            Assert.Equal("Gaming Rig", displayName);
            Assert.True(blockedCount >= 2);
            Assert.False(approvedMap["cat-c-defender"]);
            Assert.False(approvedMap["Microsoft.WindowsStore"]);
            Assert.NotNull(loadedStyle);
            Assert.True(loadedStyle!.SplitInstallWimForFat32);
            Assert.Equal("#8B5CF6", loadedStyle.IconTintHex);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void PreBuildDiffGenerator_IncludesAllRequiredSections()
    {
        var root = FindRepoRoot();
        var catalog = new JsonCatalogLoader().LoadModifications(Path.Combine(root, "catalog"));
        var evaluated = catalog.Select(d => new EvaluatedModification(
            d, true, ["TestPkg"], !ProtectedComponentGuard.IsLocked(d) && d.DefaultApproved, ProtectedComponentGuard.IsLocked(d), "Ready")).ToList();

        var style = new StyleAndOobeSettings(
            ComputerName: "Workstation",
            SplitInstallWimForFat32: true,
            DriverFolderPath: @"C:\Drivers",
            PreselectedWingetApps: ["7zip.7zip"],
            PinnedWingetVersions: new Dictionary<string, string> { ["7zip.7zip"] = "24.09" });

        var audit = new DriverFolderAuditResult(
            @"C:\Drivers", 1, 0, 1,
            [new DriverFileAuditEntry("net\\bad.sys", ".sys", false, false, "", false, "Unsigned kernel driver")],
            "1 unsigned driver file");

        var diff = PreBuildDiffGenerator.GeneratePlainDiff(null, null, evaluated, style, audit, IsoBuildMode.FastLightIso);

        Assert.Contains("[1] TARGET IMAGE", diff);
        Assert.Contains("[2] PACKAGES REMOVED", diff);
        Assert.Contains("[3] CAPABILITIES & OPTIONAL FEATURES", diff);
        Assert.Contains("[4] REGISTRY & PRIVACY POLICIES", diff);
        Assert.Contains("[5] UNATTEND, OOBE & STYLE SETTINGS", diff);
        Assert.Contains("[6] DRIVERS ADDED", diff);
        Assert.Contains("[7] WINGET STARTER APPS", diff);
        Assert.Contains("[8] PROTECTED (UNTOUCHED)", diff);
        Assert.Contains("net\\bad.sys", diff);
        Assert.Contains("7zip.7zip [pinned 24.09", diff);
        Assert.Contains("install.swm", diff);
    }

    [Fact]
    public void SpecializeScript_EnforcesIconConsistencyAndOmitsUnsafeAppPrivacyPolicy()
    {
        var root = FindRepoRoot();
        var catalog = new JsonCatalogLoader().LoadModifications(Path.Combine(root, "catalog"));
        var evaluated = catalog.Select(d => new EvaluatedModification(
            d, true, [],
            d.Id is "cat-b-privacy-bg-apps" or "cat-b-edge-background-off",
            ProtectedComponentGuard.IsLocked(d),
            "Ready")).ToList();

        var style = new StyleAndOobeSettings(
            ApplyCustomStyle: true,
            IconPack: SystemIconPackChoice.ProjectZeroMinimal);

        var script = SetupScriptGenerator.GenerateSpecializeScript(evaluated, WallpaperChoice.Wallpaper1, "bg.png", style, hasCustomIcons: true);

        Assert.DoesNotContain(@"Set-RegString $si '2'", script);
        Assert.Contains(@"Set-RegString $si '5'", script);
        Assert.Contains(@"$defCls\Folder\DefaultIcon", script);
        Assert.Contains(@"$defCls\Directory\DefaultIcon", script);
        Assert.Contains(@"$defCls\Drive\DefaultIcon", script);
        Assert.DoesNotContain(@"HKLM\SOFTWARE\Classes", script);
        Assert.Contains("{1777F761-68AD-4D8A-87BD-30B759FA33DD}", script);
        Assert.Contains("HideFirstRunExperience", script);
        Assert.Contains("AutoImportAtFirstRun", script);
        Assert.DoesNotContain("LetAppsRunInBackground", script);
    }

    [Fact]
    public void StageIconPack_WhenTinted_PreservesUntouchedOriginalsSubfolder()
    {
        var root = FindRepoRoot();
        var srcPack = Path.Combine(root, "CustomIcons", "pack");
        var tempDir = Path.Combine(Path.GetTempPath(), $"pz_ico_orig_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            int count = IconPackTintService.StageIconPack(srcPack, tempDir, "#8B5CF6");
            Assert.Equal(46, count);

            var originalsDir = Path.Combine(tempDir, "Originals");
            Assert.True(Directory.Exists(originalsDir));
            Assert.Equal(46, Directory.GetFiles(originalsDir, "*.ico").Length);

            var srcFolderBytes = File.ReadAllBytes(Path.Combine(srcPack, "folder.ico"));
            var origFolderBytes = File.ReadAllBytes(Path.Combine(originalsDir, "folder.ico"));
            var tintedFolderBytes = File.ReadAllBytes(Path.Combine(tempDir, "folder.ico"));

            Assert.Equal(srcFolderBytes, origFolderBytes);
            Assert.NotEqual(srcFolderBytes, tintedFolderBytes);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RestoreDefaultsScript_RestoresStockHklmProgIdIconsInsteadOfDeletingAll()
    {
        var script = SetupScriptGenerator.GenerateRestoreDefaultsScript();
        Assert.Contains("$stockProgIds = @{", script);
        Assert.Contains(@"%SystemRoot%\System32\shell32.dll,3", script);
        Assert.Contains(@"%SystemRoot%\System32\imageres.dll,-72", script);
        Assert.Contains(@"[Microsoft.Win32.Registry]::SetValue(""HKEY_LOCAL_MACHINE\SOFTWARE\Classes\$p\DefaultIcon""", script);
    }

    [Fact]
    public void FirstBootSetupPlan_EmitsV15MetadataAndPinnedVersions()
    {
        var style = new StyleAndOobeSettings(
            IconTintHex: "#10B981",
            PreselectedWingetApps: ["Brave.Brave", "7zip.7zip"],
            PinnedWingetVersions: new Dictionary<string, string> { ["Brave.Brave"] = "1.75.175" });

        var json = FirstBootSetupGenerator.GenerateSetupPlanJson([], WallpaperChoice.Wallpaper1, "bg.png", style, hasCustomIcons: true);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(ReportAndConfigExporter.BuilderVersion, doc.RootElement.GetProperty("BuilderVersion").GetString());
        Assert.Equal("#10B981", doc.RootElement.GetProperty("IconTintHex").GetString());
        var pins = doc.RootElement.GetProperty("PinnedWingetVersions");
        Assert.Equal(1, pins.GetArrayLength());
        Assert.Equal("Brave.Brave", pins[0].GetProperty("Id").GetString());
        Assert.Equal("1.75.175", pins[0].GetProperty("Version").GetString());
    }

    [Fact]
    public async Task DriverInspectorService_FlagsUnsignedInfAndSys()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"pz_drv_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempDir, "test.inf"), "[Version]\r\nSignature=\"$WINDOWS NT$\"\r\n");
            await File.WriteAllBytesAsync(Path.Combine(tempDir, "test.sys"), [0x4D, 0x5A, 0x90, 0x00]);

            var inspector = new DriverInspectorService();
            var result = await inspector.InspectFolderAsync(tempDir, CancellationToken.None);

            Assert.Equal(1, result.InfCount);
            Assert.Equal(1, result.SysCount);
            Assert.True(result.HasWarnings);
            Assert.Contains(result.FlaggedEntries, e => e.RelativePath == "test.inf" && !e.ChainTrusted);
            Assert.Contains(result.FlaggedEntries, e => e.RelativePath == "test.sys" && !e.HasCatalogMatch);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DriverInspectorService_RequiresCatalogHashMatch_NotJustFileName()
    {
        // Uses a small signed package already in this PC's driver store (copied, never modified).
        var store = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
        var candidates = Directory.EnumerateDirectories(store)
            .Where(d => Directory.GetFiles(d, "*.cat").Length == 1 && Directory.GetFiles(d, "*.inf").Length == 1)
            .Take(25)
            .ToList();
        if (candidates.Count == 0) return;

        var inspector = new DriverInspectorService();
        foreach (var package in candidates)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"pz_cat_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var infSrc = Directory.GetFiles(package, "*.inf")[0];
                var catSrc = Directory.GetFiles(package, "*.cat")[0];
                var inf = Path.Combine(tempDir, Path.GetFileName(infSrc));
                File.WriteAllBytes(inf, File.ReadAllBytes(infSrc));
                File.WriteAllBytes(Path.Combine(tempDir, "package.cat"), File.ReadAllBytes(catSrc));

                if ((await inspector.InspectFolderAsync(tempDir, CancellationToken.None)).FlaggedEntries.Count != 0)
                {
                    continue;
                }

                File.AppendAllText(inf, "\r\n; tampered");
                Assert.Single((await inspector.InspectFolderAsync(tempDir, CancellationToken.None)).FlaggedEntries);
                return;
            }
            finally
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void WingetAppCatalog_IncludesObsStudioWinRarAndChrome()
    {
        Assert.Equal(15, WingetAppCatalog.All.Count);
        var sanitized = WingetAppCatalog.SanitizeIds(["obsproject.obsstudio", "rarlab.winrar", "google.chrome"]);
        Assert.Equal(["OBSProject.OBSStudio", "RARLab.WinRAR", "Google.Chrome"], sanitized);
    }

    [Fact]
    public async Task ShareablePreset_AllowsSafeDefenderLowCpuAndBlocksProtectedDefender()
    {
        var root = FindRepoRoot();
        var tempDir = Path.Combine(Path.GetTempPath(), $"pz_preset_def_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var catalog = new JsonCatalogLoader().LoadModifications(Path.Combine(root, "catalog"));
            using var logger = new StructuredLogger(tempDir);
            var exporter = new ReportAndConfigExporter(new PortablePathResolver(), logger);

            var preset = new ShareablePresetConfig(
                SchemaVersion: ReportAndConfigExporter.ShareablePresetSchemaVersion,
                BuilderVersion: ReportAndConfigExporter.BuilderVersion,
                PresetName: "defender-low-cpu-regression",
                Description: "Regression test for safe Category B Defender scan CPU cap",
                CreatedUtc: DateTimeOffset.UtcNow,
                ApprovedModificationIds: ["cat-b-perf-defender-low-cpu", "cat-c-defender"],
                StyleAndOobe: new StyleAndOobeSettings());

            var file = Path.Combine(tempDir, "preset.json");
            await exporter.ExportPresetJsonAsync(preset, file);

            var (approvedMap, _, _, _, blockedProtected) = await exporter.LoadPresetOrConfigJsonAsync(file, catalog);
            Assert.True(approvedMap["cat-b-perf-defender-low-cpu"]);
            Assert.False(approvedMap["cat-c-defender"]);
            Assert.Equal(1, blockedProtected);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
