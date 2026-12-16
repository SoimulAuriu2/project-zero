using System.Globalization;

namespace ZeroBuilder.Core.Services;

/// <summary>
/// Pure .NET anodized metallic tint engine for Project Zero's 45 Titanium-Slate &amp; Prism icons.
/// Preserves pure white chalk glyphs, deep shadows, and alpha edges while shifting anodized
/// titanium surfaces and prism accents smoothly to any hue and chroma intensity.
/// </summary>
public static class IconTintEngine
{
    public static bool TryParseTintHex(string? hex, out double hueDeg, out double sat, out byte r, out byte g, out byte b)
    {
        hueDeg = 217.0;
        sat = 0.0;
        r = 0;
        g = 0;
        b = 0;

        if (string.IsNullOrWhiteSpace(hex) || hex.Trim().Equals("Default", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var clean = hex.Trim().TrimStart('#');
        if (clean.Length != 6 ||
            !byte.TryParse(clean[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r) ||
            !byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g) ||
            !byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b))
        {
            return false;
        }

        RgbToHsl(r, g, b, out hueDeg, out sat, out _);
        return true;
    }

    public static string FormatHexFromHueSat(double hueDeg, double sat)
    {
        double clampedSat = Math.Clamp(sat, 0.0, 1.0);
        if (clampedSat < 0.03)
        {
            return "#808080";
        }

        double wrappedHue = ((hueDeg % 360.0) + 360.0) % 360.0;
        HslToRgb(wrappedHue, clampedSat, 0.56, out var r, out var g, out var b);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    public static (byte R, byte G, byte B, byte A) TintRgbaPixel(
        byte r, byte g, byte b, byte a, double targetHue, double targetSat)
    {
        if (a == 0)
        {
            return (r, g, b, a);
        }

        RgbToHsl(r, g, b, out _, out var srcS, out var srcL);

        // Protect pure white Chalk glyphs (L >= 0.90) and deep shadows (L <= 0.08)
        double weight;
        if (srcL >= 0.90 || srcL <= 0.08)
        {
            weight = 0.0;
        }
        else if (srcL > 0.80)
        {
            weight = (0.90 - srcL) / 0.10;
        }
        else if (srcL < 0.14)
        {
            weight = (srcL - 0.08) / 0.06;
        }
        else
        {
            weight = 1.0;
        }

        if (weight <= 0.0)
        {
            return (r, g, b, a);
        }

        if (targetSat < 0.06)
        {
            double monoS = srcS * (1.0 - 0.95 * weight);
            RgbToHsl(r, g, b, out var srcH, out _, out _);
            HslToRgb(srcH, monoS, srcL, out var mr, out var mg, out var mb);
            return (mr, mg, mb, a);
        }

        double newSat;
        if (srcS <= 0.45)
        {
            double metalSat = Math.Clamp(0.16 + targetSat * 0.42, 0.14, 0.56);
            newSat = srcS + (metalSat - srcS) * weight;
        }
        else
        {
            double accentSat = Math.Clamp(0.55 + targetSat * 0.35, 0.50, 0.92);
            newSat = srcS + (accentSat - srcS) * weight;
        }

        double outHue = ((targetHue % 360.0) + 360.0) % 360.0;
        HslToRgb(outHue, Math.Clamp(newSat, 0.0, 1.0), srcL, out var outR, out var outG, out var outB);
        return (outR, outG, outB, a);
    }

    public static void TintBgra32Buffer(
        ReadOnlySpan<byte> srcBgra, Span<byte> dstBgra, double targetHue, double targetSat)
    {
        if (srcBgra.Length != dstBgra.Length)
        {
            throw new ArgumentException("Source and destination BGRA buffers must match in length.");
        }

        for (int i = 0; i + 3 < srcBgra.Length; i += 4)
        {
            byte b = srcBgra[i];
            byte g = srcBgra[i + 1];
            byte r = srcBgra[i + 2];
            byte a = srcBgra[i + 3];

            if (a == 0)
            {
                dstBgra[i] = b;
                dstBgra[i + 1] = g;
                dstBgra[i + 2] = r;
                dstBgra[i + 3] = 0;
                continue;
            }

            // WPF BGRA32 images from BitmapDecoder are straight-alpha or premultiplied depending on format;
            // callers should ensure PixelFormats.Bgra32 (straight alpha) before passing into this buffer helper.
            var (tr, tg, tb, ta) = TintRgbaPixel(r, g, b, a, targetHue, targetSat);
            dstBgra[i] = tb;
            dstBgra[i + 1] = tg;
            dstBgra[i + 2] = tr;
            dstBgra[i + 3] = ta;
        }
    }

    public static void RgbToHsl(byte r, byte g, byte b, out double hueDeg, out double sat, out double light)
    {
        double rf = r / 255.0;
        double gf = g / 255.0;
        double bf = b / 255.0;

        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        light = (max + min) * 0.5;

        double delta = max - min;
        if (delta < 1e-6)
        {
            hueDeg = 0.0;
            sat = 0.0;
            return;
        }

        sat = light > 0.5
            ? delta / (2.0 - max - min)
            : delta / (max + min);

        double h;
        if (Math.Abs(max - rf) < 1e-9)
        {
            h = (gf - bf) / delta + (gf < bf ? 6.0 : 0.0);
        }
        else if (Math.Abs(max - gf) < 1e-9)
        {
            h = (bf - rf) / delta + 2.0;
        }
        else
        {
            h = (rf - gf) / delta + 4.0;
        }

        hueDeg = (h * 60.0) % 360.0;
        if (hueDeg < 0) hueDeg += 360.0;
    }

    public static void HslToRgb(double hueDeg, double sat, double light, out byte r, out byte g, out byte b)
    {
        if (sat <= 1e-6)
        {
            byte v = (byte)Math.Clamp(Math.Round(light * 255.0), 0, 255);
            r = g = b = v;
            return;
        }

        double h = (((hueDeg % 360.0) + 360.0) % 360.0) / 360.0;
        double q = light < 0.5 ? light * (1.0 + sat) : light + sat - light * sat;
        double p = 2.0 * light - q;

        static double HueToRgb(double pVal, double qVal, double tVal)
        {
            if (tVal < 0.0) tVal += 1.0;
            if (tVal > 1.0) tVal -= 1.0;
            if (tVal < 1.0 / 6.0) return pVal + (qVal - pVal) * 6.0 * tVal;
            if (tVal < 0.5) return qVal;
            if (tVal < 2.0 / 3.0) return pVal + (qVal - pVal) * (2.0 / 3.0 - tVal) * 6.0;
            return pVal;
        }

        r = (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h + 1.0 / 3.0) * 255.0), 0, 255);
        g = (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h) * 255.0), 0, 255);
        b = (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h - 1.0 / 3.0) * 255.0), 0, 255);
    }
}
