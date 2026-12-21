using System.Buffers.Binary;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;
using ZeroBuilder.Core.Services;
using ZeroBuilder.Infrastructure.Logging;
using ZeroBuilder.Infrastructure.Paths;
using ZeroBuilder.Infrastructure.Servicing;

namespace ZeroBuilder.Tests;

public sealed class IconTintAndWallpaperTests : IDisposable
{
    private readonly string _tempDir;

    public IconTintAndWallpaperTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pz_tint_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public void IconTintEngine_PreservesWhiteChalkAndTransparentAlpha_AndShiftsTitaniumHue()
    {
        Assert.False(IconTintEngine.TryParseTintHex("Default", out _, out _, out _, out _, out _));
        Assert.True(IconTintEngine.TryParseTintHex("#8B5CF6", out var vHue, out var vSat, out _, out _, out _));

        // 1. Transparent pixel stays transparent
        var t = IconTintEngine.TintRgbaPixel(92, 106, 140, 0, vHue, vSat);
        Assert.Equal((byte)0, t.A);

        // 2. Pure white chalk glyph (L >= 0.90) stays unchanged
        var chalk = IconTintEngine.TintRgbaPixel(248, 250, 255, 255, vHue, vSat);
        Assert.Equal((byte)248, chalk.R);
        Assert.Equal((byte)250, chalk.G);
        Assert.Equal((byte)255, chalk.B);

        // 3. Titanium-Slate body pixel shifts strongly toward Violet (B >= R > G)
        var violetBody = IconTintEngine.TintRgbaPixel(92, 106, 140, 255, vHue, vSat);
        Assert.True(violetBody.B > violetBody.G);
        Assert.True(violetBody.R > violetBody.G);

        // 4. Crimson preset shifts strongly toward red (R > G and R > B)
        Assert.True(IconTintEngine.TryParseTintHex("#EF4444", out var rHue, out var rSat, out _, out _, out _));
        var crimsonBody = IconTintEngine.TintRgbaPixel(92, 106, 140, 255, rHue, rSat);
        Assert.True(crimsonBody.R > crimsonBody.G);
        Assert.True(crimsonBody.R > crimsonBody.B);

        // 5. Monochrome Graphite neutralizes chroma cleanly
        Assert.True(IconTintEngine.TryParseTintHex("#737373", out var gHue, out var gSat, out _, out _, out _));
        var graphite = IconTintEngine.TintRgbaPixel(96, 165, 250, 255, gHue, gSat);
        int spread = Math.Max(graphite.R, Math.Max(graphite.G, graphite.B)) - Math.Min(graphite.R, Math.Min(graphite.G, graphite.B));
        Assert.True(spread <= 15, $"Expected desaturated graphite spread <= 15, got {spread}.");
    }

    [Fact]
    public void IconPackTintService_DefaultCopiesExactBytes_AndCustomTintWritesValid7FrameIcoFiles()
    {
        var packDir = Path.Combine(new PortablePathResolver().AppRoot, "CustomIcons", "pack");
        var subsetSrc = Path.Combine(_tempDir, "src");
        var defaultDest = Path.Combine(_tempDir, "default");
        var tintedDest = Path.Combine(_tempDir, "violet");
        Directory.CreateDirectory(subsetSrc);

        string[] sampleIcons = ["folder.ico", "control-panel.ico", "explorer.ico", "shortcut-overlay.ico", "edge.ico"];
        foreach (var name in sampleIcons)
        {
            File.Copy(Path.Combine(packDir, name), Path.Combine(subsetSrc, name));
        }

        int defCount = IconPackTintService.StageIconPack(subsetSrc, defaultDest, "Default");
        Assert.Equal(sampleIcons.Length, defCount);
        foreach (var name in sampleIcons)
        {
            Assert.Equal(
                File.ReadAllBytes(Path.Combine(subsetSrc, name)),
                File.ReadAllBytes(Path.Combine(defaultDest, name)));
        }

        int tintedCount = IconPackTintService.StageIconPack(subsetSrc, tintedDest, "#8B5CF6");
        Assert.Equal(sampleIcons.Length, tintedCount);
        foreach (var name in sampleIcons)
        {
            var srcBytes = File.ReadAllBytes(Path.Combine(subsetSrc, name));
            var dstBytes = File.ReadAllBytes(Path.Combine(tintedDest, name));

            Assert.NotEqual(srcBytes, dstBytes);
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(dstBytes.AsSpan(0, 2)));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(dstBytes.AsSpan(2, 2)));
            Assert.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(dstBytes.AsSpan(4, 2)));

            // Validate every embedded PNG frame offset, size, signature, IHDR, and IEND
            byte[] pngSig = [137, 80, 78, 71, 13, 10, 26, 10];
            for (int i = 0; i < 7; i++)
            {
                int dirOff = 6 + i * 16;
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(dstBytes.AsSpan(dirOff + 8, 4));
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(dstBytes.AsSpan(dirOff + 12, 4));
                Assert.True(offset + size <= (uint)dstBytes.Length);
                var frame = dstBytes.AsSpan((int)offset, (int)size);
                Assert.True(frame[..8].SequenceEqual(pngSig));
                Assert.True(frame.Slice(12, 4).SequenceEqual("IHDR"u8));
                Assert.True(frame[^8..^4].SequenceEqual("IEND"u8));
            }
        }
    }

    [Fact]
    public void WallpaperAssetResolver_FormatsCleanHumanNames()
    {
        Assert.Equal("Obsidian Bloom", WallpaperAssetResolver.FormatDisplayName(@"D:\Project Zero\wallpapers\1.png"));
        Assert.Equal("Graphite Wave", WallpaperAssetResolver.FormatDisplayName(@"D:\Project Zero\wallpapers\2.png"));
        Assert.Equal("Alpine Lake Cabin Oeschinen", WallpaperAssetResolver.FormatDisplayName("alpine-lake-cabin-oeschinen.jpg"));
        Assert.Equal("Black Copper Abstract Curves", WallpaperAssetResolver.FormatDisplayName(@"C:\tmp\black_copper_abstract-curves.png"));
        Assert.Equal("Windows default", WallpaperAssetResolver.FormatDisplayName(null));
    }

    [Fact]
    public void UiXamlStaticResources_AllReferencedKeysExistInThemeOrAppResources()
    {
        var root = new PortablePathResolver().AppRoot;
        string[] xamlFiles =
        [
            Path.Combine(root, "src", "ZeroBuilder.UI", "Themes", "ObsidianTheme.xaml"),
            Path.Combine(root, "src", "ZeroBuilder.UI", "App.xaml"),
            Path.Combine(root, "src", "ZeroBuilder.UI", "MainWindow.xaml")
        ];

        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        var definedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in xamlFiles)
        {
            var doc = XDocument.Load(path);
            foreach (var attr in doc.Descendants().Select(e => e.Attribute(xNs + "Key")).Where(a => a is not null))
            {
                definedKeys.Add(attr!.Value);
            }
        }

        var missing = new List<string>();
        var refRegex = new Regex(@"\{StaticResource\s+([A-Za-z0-9_]+)\}", RegexOptions.Compiled);
        foreach (var path in xamlFiles)
        {
            var content = File.ReadAllText(path);
            foreach (Match m in refRegex.Matches(content))
            {
                var key = m.Groups[1].Value;
                if (!definedKeys.Contains(key))
                {
                    missing.Add($"{Path.GetFileName(path)}: '{key}'");
                }
            }
        }

        Assert.True(missing.Count == 0, $"Missing StaticResource key(s): {string.Join(", ", missing)}");
    }

    [Fact]
    public void IconPackTintService_RejectsOversizedPngDimensionsSafely()
    {
        // Craft a minimal ICO header + malformed PNG IHDR claiming 65535x65535 RGBA
        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]); // PNG signature
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), 65535);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), 65535);
        ihdr[8] = 8; // 8-bit
        ihdr[9] = 6; // RGBA
        Span<byte> len4 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len4, 13);
        png.Write(len4);
        png.Write("IHDR"u8);
        png.Write(ihdr);
        png.Write(new byte[4]); // dummy CRC
        var pngBytes = png.ToArray();

        using var ico = new MemoryStream();
        using var bw = new BinaryWriter(ico);
        bw.Write((ushort)0);
        bw.Write((ushort)1);
        bw.Write((ushort)1);
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((ushort)1);
        bw.Write((ushort)32);
        bw.Write((uint)pngBytes.Length);
        bw.Write((uint)22);
        bw.Write(pngBytes);

        var input = ico.ToArray();
        var output = IconPackTintService.TintIcoBytes(input, 270.0, 0.8);
        Assert.Equal(input, output);
    }

    [Fact]
    public async Task DismRunner_RejectsEmbeddedQuotesInArguments()
    {
        using var logger = new StructuredLogger(Path.Combine(_tempDir, "logs"));
        var dism = new DismRunner(logger);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            dism.GetWimInfoSummaryAsync("install.wim\" /Apply-Image /ImageFile:\"evil.wim", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            dism.RemoveProvisionedAppxPackageAsync(@"D:\mount", "App\r\nBad", CancellationToken.None));
    }

    [Fact]
    public void GitHubWallpaperCatalogService_EnforcesStrictUrlAndPathValidation()
    {
        Assert.True(GitHubWallpaperCatalogService.TryBuildSafeRawUrl("images/dark/obsidian wall.png", out var rawUrl, out var cacheFile));
        Assert.Equal("https://raw.githubusercontent.com/ilyamiro/shell-wallpapers/master/images/dark/obsidian%20wall.png", rawUrl);
        Assert.Equal("dark_obsidian_wall.png", cacheFile);
        Assert.True(GitHubWallpaperCatalogService.IsAllowedDownloadUri(rawUrl));

        Assert.False(GitHubWallpaperCatalogService.TryBuildSafeRawUrl("images/preview.png", out _, out _));
        Assert.False(GitHubWallpaperCatalogService.TryBuildSafeRawUrl("images/../secret.png", out _, out _));
        Assert.False(GitHubWallpaperCatalogService.TryBuildSafeRawUrl("README.md", out _, out _));
        Assert.False(GitHubWallpaperCatalogService.TryBuildSafeRawUrl("images/payload.exe", out _, out _));
        Assert.False(GitHubWallpaperCatalogService.IsAllowedDownloadUri("http://raw.githubusercontent.com/ilyamiro/shell-wallpapers/master/images/a.png"));
        Assert.False(GitHubWallpaperCatalogService.IsAllowedDownloadUri("https://evil.example.com/ilyamiro/shell-wallpapers/master/images/a.png"));
    }

    [Fact]
    public void OfflineRegistryServicer_ComputesExactArgbColorizationAnd32ByteAccentPalette()
    {
        // #EF4444 (Red): R=239 (0xEF), G=68 (0x44), B=68 (0x44)
        Assert.True(OfflineRegistryServicer.TryHexToAbgrDword("#EF4444", out var abgr));
        Assert.Equal(unchecked((int)0xFF4444EFu), abgr);

        Assert.True(OfflineRegistryServicer.TryHexToArgbDword("#EF4444", out var argb));
        Assert.Equal(unchecked((int)0xC4EF4444u), argb);

        Assert.True(OfflineRegistryServicer.TryBuildAccentPaletteBytes("#EF4444", out var palette));
        Assert.Equal(32, palette.Length);
        // Index 3 (offset 12..15) is the exact base color (239, 68, 68, 0)
        Assert.Equal((byte)0xEF, palette[12]);
        Assert.Equal((byte)0x44, palette[13]);
        Assert.Equal((byte)0x44, palette[14]);
        Assert.Equal((byte)0x00, palette[15]);
        // Index 0 is lighter than base, Index 7 is darker than base
        Assert.True(palette[0] >= palette[12]);
        Assert.True(palette[28] < palette[12]);
    }

    [Fact]
    public void StyleAndOobeSettings_DefaultsCompactOsAndReservedStorageEnabledAndRoundTrips()
    {
        var def = new ZeroBuilder.Core.Models.StyleAndOobeSettings();
        Assert.True(def.EnableCompactOs);
        Assert.True(def.DisableReservedStorage);

        var custom = def with { EnableCompactOs = false, DisableReservedStorage = false };
        var json = System.Text.Json.JsonSerializer.Serialize(custom);
        var back = System.Text.Json.JsonSerializer.Deserialize<ZeroBuilder.Core.Models.StyleAndOobeSettings>(json);
        Assert.NotNull(back);
        Assert.False(back!.EnableCompactOs);
        Assert.False(back.DisableReservedStorage);
    }

    [Fact]
    public void SourceTree_ContainsZeroHardcodedDeveloperMachinePathsOrLocalWallpaperAutoScan()
    {
        var srcRoot = Path.Combine(new PortablePathResolver().AppRoot, "src");
        string[] exts = [".cs", ".xaml", ".cpp", ".h"];
        foreach (var file in Directory.EnumerateFiles(srcRoot, "*.*", SearchOption.AllDirectories))
        {
            if (file.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) ||
                file.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!exts.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
            var text = File.ReadAllText(file);
            Assert.DoesNotContain(@"D:\Project Zero", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"C:\Users\carol", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("DetectDefaultCustomWallpaperFolder", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void SetupArtwork_IncludesMatchingUpdatesIllustration()
    {
        var updatesArt = Path.Combine(new PortablePathResolver().AppRoot, "Assets", "Setup", "art-updates.png");
        Assert.True(File.Exists(updatesArt), $"Expected {updatesArt}");
        Assert.True(new FileInfo(updatesArt).Length > 10_000);
    }

    [Fact]
    public void All46PackIcons_Contain7ValidRgbaPngFrames_AndTintCleanly()
    {
        var packDir = Path.Combine(new PortablePathResolver().AppRoot, "CustomIcons", "pack");
        var icoFiles = Directory.GetFiles(packDir, "*.ico").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(46, icoFiles.Length);

        byte[] pngSig = [137, 80, 78, 71, 13, 10, 26, 10];
        int[] expectedSizes = [16, 24, 32, 48, 64, 128, 256];

        foreach (var path in icoFiles)
        {
            var data = File.ReadAllBytes(path);
            Assert.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4, 2)));
            var foundSizes = new int[7];
            for (int i = 0; i < 7; i++)
            {
                int dir = 6 + i * 16;
                int w = data[dir] == 0 ? 256 : data[dir];
                foundSizes[i] = w;
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(dir + 8, 4));
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(dir + 12, 4));
                Assert.True(offset + size <= (uint)data.Length);
                var frame = data.AsSpan((int)offset, (int)size);
                Assert.True(frame[..8].SequenceEqual(pngSig), $"{Path.GetFileName(path)} frame {w} is not PNG.");
                Assert.Equal((byte)8, frame[24]); // bit depth 8
                Assert.Equal((byte)6, frame[25]); // color type RGBA
                Assert.Equal((byte)0, frame[28]); // non-interlaced
            }
            Assert.Equal(expectedSizes, foundSizes);
        }

        // Verify tinting recolors every frame of file-pdf.ico and file-iso.ico
        foreach (var name in new[] { "file-pdf.ico", "file-iso.ico" })
        {
            var src = File.ReadAllBytes(Path.Combine(packDir, name));
            var tinted = IconPackTintService.TintIcoBytes(src, 195.0, 0.85);
            Assert.NotEqual(src, tinted);
            Assert.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(tinted.AsSpan(4, 2)));
            for (int i = 0; i < 7; i++)
            {
                int dir = 6 + i * 16;
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(tinted.AsSpan(dir + 8, 4));
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(tinted.AsSpan(dir + 12, 4));
                Assert.True(tinted.AsSpan((int)offset, 8).SequenceEqual(pngSig));
                Assert.True(size > 100);
            }
        }
    }

    [Fact]
    public async Task DismRunner_ThrowsImmediatelyWhenCancellationAlreadyRequested()
    {
        using var logger = new StructuredLogger(Path.Combine(_tempDir, "logs"));
        var dism = new DismRunner(logger);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            dism.GetMountedWimInfoAsync(cts.Token));
    }
}
