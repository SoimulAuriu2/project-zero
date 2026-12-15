using ZeroBuilder.Application.Services;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Catalog;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;
using ZeroBuilder.Infrastructure.Servicing;
using ZeroBuilder.Infrastructure.System;

namespace ZeroBuilder.Tests;

public sealed class OptimizationEngineTests : IDisposable
{
    private readonly string _tempDir;

    public OptimizationEngineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ZeroBuilderM2Tests_{Guid.NewGuid():N}");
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
    public void DependencyChecker_BlocksProtectedItemAndWarnsOnWmpAndPlaceholderWallpaper()
    {
        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
        var evaluated = new ModificationMatcher().Evaluate(catalog, null);

        // Force-approve WMP legacy + experimental wallpaper
        var wmp = evaluated.Single(e => e.Definition.Id == "cat-b-cap-wmp-legacy");
        wmp.IsApproved = true;

        var wall = evaluated.Single(e => e.Definition.Id == "cat-b-visual-dark-wallpaper");
        wall.IsApproved = true;

        var result = new DependencyChecker().Validate(evaluated, WallpaperChoice.Wallpaper1);
        Assert.True(result.CanProceed);
        Assert.Contains(result.Issues, i => i.ModificationId == "cat-b-cap-wmp-legacy" && i.Severity == DependencyIssueSeverity.Warning);
        Assert.DoesNotContain(result.Issues, i => i.ModificationId == "wallpaper");

        // Simulate tampered unlocked Category C evaluation
        var storeDef = catalog.Single(c => c.Id == "cat-c-windows-store");
        var tamperedEval = new EvaluatedModification(storeDef, true, ["Microsoft.WindowsStore"], isApproved: true, isLocked: false, "Tampered");
        var blockedResult = new DependencyChecker().Validate([tamperedEval], WallpaperChoice.None);
        Assert.False(blockedResult.CanProceed);
        Assert.Contains(blockedResult.Issues, i => i.Severity == DependencyIssueSeverity.Error);
    }

    [Fact]
    public void ProfilePresetService_AppliesGamingCleanSafely()
    {
        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
        var evaluated = new ModificationMatcher().Evaluate(catalog, null);

        var presetService = new ProfilePresetService();
        presetService.ApplyProfile(ConfigurationProfileKind.GamingClean, evaluated, hasInventory: false);

        Assert.True(evaluated.Single(e => e.Definition.Id == "cat-a-clipchamp").IsApproved);
        Assert.True(evaluated.Single(e => e.Definition.Id == "cat-b-privacy-diag-required").IsApproved);
        Assert.False(evaluated.Single(e => e.Definition.Id == "cat-b-cap-wmp-legacy").IsApproved);
        Assert.False(evaluated.Single(e => e.Definition.Id == "cat-b-visual-dark-wallpaper").IsApproved);
        Assert.False(evaluated.Single(e => e.Definition.Id == "cat-c-defender-sechealth").IsApproved);
    }

    [Fact]
    public async Task OfflineOptimizationEngine_DryRunExportsReportsAndLeavesIsoUntouched()
    {
        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);
        var evaluated = new ModificationMatcher().Evaluate(catalog, null);

        var isoPath = Path.Combine(_tempDir, "Win11_Test.iso");
        await File.WriteAllBytesAsync(isoPath, [1, 2, 3, 4]);

        using var logger = new StructuredLogger(Path.Combine(_tempDir, "logs"));
        var dism = new DismRunner(logger);
        var engine = new OfflineOptimizationEngine(
            new HostPreflightInspector(dism),
            new IsoMounter(logger),
            dism,
            new OfflineRegistryServicer(logger),
            new IsoGeneratorService(logger),
            new PortablePathResolver(_tempDir),
            logger);

        var iso = new IsoInspectionSummary(
            isoPath, "Win11_Test.iso", 4, "AABBCC", ImageSourceKind.Esd, @"sources\install.esd",
            true, true, [], false, []);
        var edition = new WindowsEditionInfo(6, "Windows 11 Pro", "Windows 11 Pro", "x64", "10.0.26300", 26300, 10251, 18_000_000_000, "Client", ["en-US"]);

        var report = await engine.ExecuteAsync(
            iso, edition, evaluated, Path.Combine(_tempDir, "work"), _tempDir,
            WallpaperChoice.None, resolver.AppRoot, dryRun: true, null, null, CancellationToken.None);

        Assert.True(report.IsDryRun);
        Assert.True(report.ProtectedIntegrityVerified);
        Assert.Contains(report.Items, i => i.Status == ModificationExecutionStatus.DryRunPlanned);
        Assert.Contains(report.Items, i => i.Status == ModificationExecutionStatus.BlockedProtected);
        Assert.True(File.Exists(Path.Combine(_tempDir, "Win11_Test_servicing-dryrun.md")));
        Assert.True(File.Exists(Path.Combine(_tempDir, "Win11_Test_servicing-dryrun.json")));
        Assert.Equal([1, 2, 3, 4], await File.ReadAllBytesAsync(isoPath));
    }

    [Fact]
    public void ExpandedCatalog_LoadsOver45Rules_WithCategoryCLockedAndCategoryBOffByDefault()
    {
        var resolver = new PortablePathResolver();
        var catalog = new JsonCatalogLoader().LoadModifications(resolver.CatalogDirectory);

        Assert.True(catalog.Count >= 52);
        Assert.Contains(catalog, m => m.Id == "cat-b-perm-location");
        Assert.Contains(catalog, m => m.Id == "cat-b-feat-recall");
        Assert.Contains(catalog, m => m.Id == "cat-b-gaming-disable-gamedvr");
        Assert.Contains(catalog, m => m.Id == "cat-b-privacy-start-websearch");
        Assert.All(catalog.Where(m => m.Category == ModificationCategory.C_Protected), m => Assert.True(m.Locked && !m.DefaultApproved));
        var defaultOnCatB = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cat-b-privacy-widgets-policy", "cat-b-edge-background-off" };
        Assert.All(catalog.Where(m => m.Category == ModificationCategory.B_Optional && defaultOnCatB.Contains(m.Id)), m => Assert.True(m.DefaultApproved));
        Assert.All(catalog.Where(m => m.Category == ModificationCategory.B_Optional && !defaultOnCatB.Contains(m.Id)), m => Assert.False(m.DefaultApproved));
    }

    [Fact]
    public void StyleAndAccountValidation_AndUnattendXml_AndPasswordRedactionWork()
    {
        var checker = new DependencyChecker();

        var invalidStyle = new StyleAndOobeSettings(
            AccountMode: AccountSetupMode.PreconfiguredLocalAccount,
            LocalAccountUsername: "Bad/User*Name");
        var invalidRes = checker.Validate([], WallpaperChoice.None, invalidStyle);
        Assert.False(invalidRes.CanProceed);

        var validStyle = new StyleAndOobeSettings(
            ThemeMode: ThemeModeChoice.Dark,
            TaskbarAlignment: TaskbarAlignmentChoice.Left,
            AccentColorHex: "#3B82F6",
            WallpaperChoice: WallpaperChoice.Wallpaper1,
            AccountMode: AccountSetupMode.PreconfiguredLocalAccount,
            LocalAccountUsername: "Player&One",
            LocalAccountPassword: "SecretPassword123",
            ShowFileExtensions: true,
            OpenExplorerToThisPc: true,
            UseClassicContextMenu: true,
            IconPack: SystemIconPackChoice.ProjectZeroMinimal);
        var validRes = checker.Validate([], WallpaperChoice.Wallpaper1, validStyle);
        Assert.True(validRes.CanProceed);

        var xml = UnattendGenerator.GenerateAutounattendXml(validStyle);
        Assert.Contains("Player&amp;One", xml);
        Assert.Contains("Administrators", xml);
        Assert.Contains("Microsoft-Windows-Shell-Setup", xml);

        Assert.True(OfflineRegistryServicer.TryHexToAbgrDword("#3B82F6", out var abgr));
        Assert.Equal(unchecked((int)0xFFF6823B), abgr);

        using var logger = new StructuredLogger(Path.Combine(_tempDir, "logs"));
        var exporter = new ReportAndConfigExporter(new PortablePathResolver(_tempDir), logger);
        var iso = new IsoInspectionSummary("Win11.iso", "Win11.iso", 10, "AA", ImageSourceKind.Wim, @"sources\install.wim", true, true, [], false, []);
        var ed = new WindowsEditionInfo(6, "Windows 11 Pro", "Windows 11 Pro", "x64", "10.0.26300", 26300, 10251, 100, "Client", ["en-US"]);

        var cfg = exporter.CreateConfig(iso, ed, [], OutputPathMode.SameAsSourceIso, _tempDir, "1.0.0", validStyle);
        Assert.NotNull(cfg.StyleAndOobe);
        Assert.Equal(string.Empty, cfg.StyleAndOobe!.LocalAccountPassword);
        Assert.True(cfg.StyleAndOobe.UseClassicContextMenu);
        Assert.Equal(SystemIconPackChoice.ProjectZeroMinimal, cfg.StyleAndOobe.IconPack);

        // Verify 4K PNG wallpapers and 5 transparent ICO pack assets resolve cleanly
        var repoRoot = new PortablePathResolver().AppRoot;
        var w1 = WallpaperAssetResolver.Resolve(Path.Combine(repoRoot, "wallpapers"), WallpaperChoice.Wallpaper1);
        var w2 = WallpaperAssetResolver.Resolve(Path.Combine(repoRoot, "wallpapers"), WallpaperChoice.Wallpaper2);
        Assert.NotNull(w1);
        Assert.NotNull(w2);
        Assert.EndsWith("1.png", w1, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("2.png", w2, StringComparison.OrdinalIgnoreCase);

        var packDir = Path.Combine(repoRoot, "CustomIcons", "pack");
        Assert.Equal(45, Directory.GetFiles(packDir, "*.ico").Length);
    }
}
