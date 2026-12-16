using System.Buffers.Binary;
using Xunit;
using ZeroBuilder.Core.Services;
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

        string[] sampleIcons = ["folder.ico", "control-panel.ico", "explorer.ico", "shortcut-overlay.ico"];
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
}
