using System.Buffers.Binary;
using System.IO.Compression;
using ZeroBuilder.Core.Services;

namespace ZeroBuilder.Infrastructure.Servicing;

/// <summary>
/// Pure .NET stdlib multi-resolution .ico recoloring pipeline for Project Zero.
/// Recolors embedded 32-bit RGBA PNG frames (16..256 px) using IconTintEngine
/// with zero WPF or System.Drawing dependencies.
/// </summary>
public static class IconPackTintService
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrc32Table();

    public static int StageIconPack(string sourcePackDir, string destPackDir, string? iconTintHex)
    {
        if (string.IsNullOrWhiteSpace(sourcePackDir) || !Directory.Exists(sourcePackDir))
        {
            return 0;
        }

        var icoFiles = Directory.GetFiles(sourcePackDir, "*.ico");
        if (icoFiles.Length == 0)
        {
            return 0;
        }

        Directory.CreateDirectory(destPackDir);

        if (!IconTintEngine.TryParseTintHex(iconTintHex, out var targetHue, out var targetSat, out _, out _, out _))
        {
            foreach (var src in icoFiles)
            {
                File.Copy(src, Path.Combine(destPackDir, Path.GetFileName(src)), overwrite: true);
            }
            return icoFiles.Length;
        }

        var originalsDir = Path.Combine(destPackDir, "Originals");
        Directory.CreateDirectory(originalsDir);

        Parallel.ForEach(icoFiles, src =>
        {
            var fileName = Path.GetFileName(src);
            var dest = Path.Combine(destPackDir, fileName);
            var origDest = Path.Combine(originalsDir, fileName);
            var srcBytes = File.ReadAllBytes(src);
            File.WriteAllBytes(origDest, srcBytes);
            var tinted = TintIcoBytes(srcBytes, targetHue, targetSat);
            File.WriteAllBytes(dest, tinted);
        });

        return icoFiles.Length;
    }

    public static byte[] TintIcoBytes(byte[] icoBytes, double targetHue, double targetSat)
    {
        if (icoBytes.Length < 6 ||
            BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(0, 2)) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(2, 2)) != 1)
        {
            return icoBytes;
        }

        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(4, 2));
        if (count == 0 || icoBytes.Length < 6 + count * 16)
        {
            return icoBytes;
        }

        var entries = new (byte W, byte H, byte ColorCount, byte Reserved, ushort Planes, ushort Bpp, byte[] Payload)[count];
        for (int i = 0; i < count; i++)
        {
            int dirOffset = 6 + i * 16;
            byte w = icoBytes[dirOffset];
            byte h = icoBytes[dirOffset + 1];
            byte cc = icoBytes[dirOffset + 2];
            byte res = icoBytes[dirOffset + 3];
            ushort planes = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(dirOffset + 4, 2));
            ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(dirOffset + 6, 2));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.AsSpan(dirOffset + 8, 4));
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.AsSpan(dirOffset + 12, 4));

            if (offset + size > (uint)icoBytes.Length)
            {
                return icoBytes;
            }

            var frameBytes = icoBytes.AsSpan((int)offset, (int)size);
            var processed = TryTintPngFrame(frameBytes, targetHue, targetSat) ?? frameBytes.ToArray();
            entries[i] = (w, h, cc, res, planes, bpp, processed);
        }

        using var ms = new MemoryStream(icoBytes.Length + 4096);
        using var bw = new BinaryWriter(ms);
        bw.Write((ushort)0);
        bw.Write((ushort)1);
        bw.Write(count);

        uint nextOffset = (uint)(6 + count * 16);
        foreach (var e in entries)
        {
            bw.Write(e.W);
            bw.Write(e.H);
            bw.Write(e.ColorCount);
            bw.Write(e.Reserved);
            bw.Write(e.Planes);
            bw.Write(e.Bpp);
            bw.Write((uint)e.Payload.Length);
            bw.Write(nextOffset);
            nextOffset += (uint)e.Payload.Length;
        }

        foreach (var e in entries)
        {
            bw.Write(e.Payload);
        }

        return ms.ToArray();
    }

    private static byte[]? TryTintPngFrame(ReadOnlySpan<byte> pngBytes, double targetHue, double targetSat)
    {
        if (pngBytes.Length < 8 + 25 || !pngBytes[..8].SequenceEqual(PngSignature))
        {
            return null;
        }

        int width = 0;
        int height = 0;
        bool hasIhdr = false;
        using var compressedIdat = new MemoryStream();

        int pos = 8;
        while (pos + 12 <= pngBytes.Length)
        {
            uint chunkLen = BinaryPrimitives.ReadUInt32BigEndian(pngBytes.Slice(pos, 4));
            var chunkType = pngBytes.Slice(pos + 4, 4);
            int dataStart = pos + 8;
            if (dataStart + chunkLen + 4L > pngBytes.Length)
            {
                return null;
            }

            var data = pngBytes.Slice(dataStart, (int)chunkLen);
            if (chunkType.SequenceEqual("IHDR"u8))
            {
                if (chunkLen < 13) return null;
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(data[..4]);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4));
                byte bitDepth = data[8];
                byte colorType = data[9];
                byte compression = data[10];
                byte filterMethod = data[11];
                byte interlace = data[12];
                // Only modify standard non-interlaced 8-bit RGBA PNG frames up to 1024x1024
                if (width <= 0 || height <= 0 || width > 1024 || height > 1024 ||
                    bitDepth != 8 || colorType != 6 ||
                    compression != 0 || filterMethod != 0 || interlace != 0)
                {
                    return null;
                }
                hasIhdr = true;
            }
            else if (chunkType.SequenceEqual("IDAT"u8))
            {
                if (compressedIdat.Length + data.Length > 4 * 1024 * 1024)
                {
                    return null;
                }
                compressedIdat.Write(data);
            }
            else if (chunkType.SequenceEqual("IEND"u8))
            {
                break;
            }

            pos = dataStart + (int)chunkLen + 4;
        }

        if (!hasIhdr || compressedIdat.Length == 0)
        {
            return null;
        }

        compressedIdat.Position = 0;
        int stride = width * 4;
        int rawScanlineSize = height * (1 + stride);
        byte[] raw = new byte[rawScanlineSize];
        using (var zlib = new ZLibStream(compressedIdat, CompressionMode.Decompress, leaveOpen: true))
        {
            int readTotal = 0;
            while (readTotal < rawScanlineSize)
            {
                int n = zlib.Read(raw, readTotal, rawScanlineSize - readTotal);
                if (n <= 0) break;
                readTotal += n;
            }
            if (readTotal != rawScanlineSize)
            {
                return null;
            }
        }

        byte[] rgba = new byte[height * stride];
        UnfilterPng(raw, rgba, width, height);

        // Recolor pixels in-place while preserving alpha, white chalk, and deep shadows
        for (int i = 0; i + 3 < rgba.Length; i += 4)
        {
            byte a = rgba[i + 3];
            if (a == 0) continue;
            var (tr, tg, tb, ta) = IconTintEngine.TintRgbaPixel(rgba[i], rgba[i + 1], rgba[i + 2], a, targetHue, targetSat);
            rgba[i] = tr;
            rgba[i + 1] = tg;
            rgba[i + 2] = tb;
            rgba[i + 3] = ta;
        }

        // Re-encode with Sub filter (type 1) or None filter (type 0) + Optimal ZLib compression
        byte[] outRaw = new byte[rawScanlineSize];
        for (int y = 0; y < height; y++)
        {
            int outRowStart = y * (1 + stride);
            int srcRowStart = y * stride;
            outRaw[outRowStart] = 0; // None filter for guaranteed fast & compliant encoding
            rgba.AsSpan(srcRowStart, stride).CopyTo(outRaw.AsSpan(outRowStart + 1, stride));
        }

        byte[] recompressed;
        using (var idatOut = new MemoryStream())
        {
            using (var zlibOut = new ZLibStream(idatOut, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlibOut.Write(outRaw, 0, outRaw.Length);
            }
            recompressed = idatOut.ToArray();
        }

        using var outPng = new MemoryStream(recompressed.Length + 64);
        outPng.Write(PngSignature, 0, PngSignature.Length);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(4, 4), height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 6;  // RGBA
        ihdr[10] = 0; // deflate
        ihdr[11] = 0; // adaptive filter
        ihdr[12] = 0; // non-interlaced
        WriteChunk(outPng, "IHDR"u8, ihdr);
        WriteChunk(outPng, "IDAT"u8, recompressed);
        WriteChunk(outPng, "IEND"u8, ReadOnlySpan<byte>.Empty);

        return outPng.ToArray();
    }

    private static void UnfilterPng(byte[] raw, byte[] rgba, int width, int height)
    {
        int stride = width * 4;
        const int bpp = 4;

        for (int y = 0; y < height; y++)
        {
            int rawRow = y * (1 + stride);
            byte filter = raw[rawRow];
            int dstRow = y * stride;
            int prevRow = (y - 1) * stride;

            for (int x = 0; x < stride; x++)
            {
                byte xByte = raw[rawRow + 1 + x];
                byte a = x >= bpp ? rgba[dstRow + x - bpp] : (byte)0;
                byte b = y > 0 ? rgba[prevRow + x] : (byte)0;
                byte c = (x >= bpp && y > 0) ? rgba[prevRow + x - bpp] : (byte)0;

                byte recon = filter switch
                {
                    0 => xByte,
                    1 => unchecked((byte)(xByte + a)),
                    2 => unchecked((byte)(xByte + b)),
                    3 => unchecked((byte)(xByte + ((a + b) >> 1))),
                    4 => unchecked((byte)(xByte + PaethPredictor(a, b, c))),
                    _ => xByte
                };

                rgba[dstRow + x] = recon;
            }
        }
    }

    private static byte PaethPredictor(byte a, byte b, byte c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type4, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, (uint)data.Length);
        output.Write(lenBuf);
        output.Write(type4);
        if (!data.IsEmpty)
        {
            output.Write(data);
        }

        uint crc = 0xFFFFFFFFu;
        crc = UpdateCrc(crc, type4);
        crc = UpdateCrc(crc, data);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        output.Write(crcBuf);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }
        return crc;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            }
            table[n] = c;
        }
        return table;
    }
}
