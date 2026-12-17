using System.Text.Json;
using ZeroBuilder.Application.Services;
using ZeroBuilder.Core.Models;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Catalog;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;

namespace ZeroBuilder.Tests;

public sealed class PortablePathAndCatalogTests : IDisposable
{
    private readonly string _tempDir;

    public PortablePathAndCatalogTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ZeroBuilderTests_{Guid.NewGuid():N}");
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
    public void RealCatalogFiles_LoadCleanlyAndRespectSafetyDefaults()
    {
        var resolver = new PortablePathResolver();
        var loader = new JsonCatalogLoader();

        var releases = loader.LoadReleaseCatalog(resolver.CatalogDirectory);
        var mods = loader.LoadModifications(resolver.CatalogDirectory);

        Assert.NotEmpty(releases.Releases);
        Assert.True(mods.Count >= 20);

        foreach (var mod in mods.Where(m => m.Category == ModificationCategory.C_Protected))
        {
            Assert.True(ProtectedComponentGuard.IsLocked(mod));
            Assert.False(mod.DefaultApproved);
        }

        foreach (var exp in mods.Where(m => m.Experimental))
        {
            Assert.False(exp.DefaultApproved);
        }
    }

    [Fact]
    public void PortablePathResolver_ResolvesSameDirectoryAndBlocksIsoOverwrite()
    {
        var resolver = new PortablePathResolver(_tempDir);
        var isoPath = Path.Combine(_tempDir, "isos", "Win11_26H2.iso");

        var sameDir = resolver.ResolveOutputDirectory(OutputPathMode.SameAsSourceIso, isoPath);
        Assert.Equal(Path.GetDirectoryName(isoPath), sameDir);

        var portableDir = resolver.ResolveOutputDirectory(OutputPathMode.PortableOutputFolder, isoPath);
        Assert.Equal(resolver.DefaultOutputDirectory, portableDir);

        Assert.Throws<InvalidOperationException>(() =>
            resolver.BuildNonOverwritingFilePath(Path.GetDirectoryName(isoPath)!, "Win11_26H2", ".iso", isoPath));

        var outDir = Path.Combine(_tempDir, "out");
        Directory.CreateDirectory(outDir);
        var p1 = resolver.BuildNonOverwritingFilePath(outDir, "ProjectZero_Win11", ".iso", isoPath);
        Assert.EndsWith("ProjectZero_Win11.iso", p1);
        File.WriteAllText(p1, "v1");

        var p2 = resolver.BuildNonOverwritingFilePath(outDir, "ProjectZero_Win11", ".iso", isoPath);
        Assert.EndsWith("ProjectZero_Win11_2.iso", p2);
        File.WriteAllText(p2, "v2");

        var p3 = resolver.BuildNonOverwritingFilePath(outDir, "ProjectZero_Win11", ".iso", isoPath);
        Assert.EndsWith("ProjectZero_Win11_3.iso", p3);
    }

    [Fact]
    public async Task ExportAndLoadConfig_ReEnforcesCategoryCLocksEvenIfTampered()
    {
        var resolver = new PortablePathResolver();
        var loader = new JsonCatalogLoader();
        var catalog = loader.LoadModifications(resolver.CatalogDirectory);

        using var logger = new StructuredLogger(Path.Combine(_tempDir, "logs"));
        var exporter = new ReportAndConfigExporter(new PortablePathResolver(_tempDir), logger);

        var iso = new IsoInspectionSummary(
            IsoPath: Path.Combine(_tempDir, "Win11_26H2.iso"),
            IsoFileName: "Win11_26H2.iso",
            IsoSizeBytes: 5_000_000_000,
            Sha256Hash: "ABC123",
            ImageSourceKind: ImageSourceKind.Esd,
            ImageRelativePath: @"sources\install.esd",
            HasBiosBoot: true,
            HasUefiBoot: true,
            Editions: [],
            RequiresElevation: false,
            Warnings: []);

        var edition = new WindowsEditionInfo(6, "Windows 11 Pro", "Windows 11 Pro", "x64", "10.0.26300", 26300, 10251, 18_000_000_000, "Client", ["en-US"]);
        var evaluated = new ModificationMatcher().Evaluate(catalog, null);

        var config = exporter.CreateConfig(iso, edition, evaluated, OutputPathMode.SameAsSourceIso, Path.Combine(_tempDir, "work"), "1.0.0");
        var exportedPath = await exporter.ExportConfigJsonAsync(config, _tempDir, iso.IsoPath);

        // Tamper with JSON to force Category C Defender approved=true
        var text = await File.ReadAllTextAsync(exportedPath);
        var tampered = text.Replace("\"approved\": false,\r\n      \"locked\": true", "\"approved\": true,\r\n      \"locked\": false")
                           .Replace("\"approved\": false,\n      \"locked\": true", "\"approved\": true,\n      \"locked\": false");
        await File.WriteAllTextAsync(exportedPath, tampered);

        var reloaded = await exporter.LoadConfigJsonAsync(exportedPath, catalog);
        var defender = reloaded.Decisions.Single(d => d.ModificationId == "cat-c-defender-sechealth");
        Assert.True(defender.Locked);
        Assert.False(defender.Approved);
    }
}
