using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZeroBuilder.UI.Helpers;

/// <summary>
/// Extracts authentic native Windows 11 Fluent stock icons directly from imageres.dll
/// (bypassing HKLM Shell Icons overrides) so the 'Windows 11 default' preview always
/// displays genuine Windows icons even on PCs with custom icons installed.
/// </summary>
public static class NativeWindowsIconsHelper
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const int ExtractSize = 64;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShStockIconInfo
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szPath;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint PrivateExtractIconsW(
        string szFileName,
        int nIconIndex,
        int cxIcon,
        int cyIcon,
        [Out] IntPtr[] phicon,
        [Out] uint[] piconid,
        uint nIcons,
        uint flags);

    [DllImport("shell32.dll", SetLastError = false)]
    private static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref ShStockIconInfo psii);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static readonly (int ImageresId, uint FallbackSiid, string Label)[] PreviewIcons =
    [
        (-109, 94,  "This PC (Windows 11)"),
        (-25,  17,  "Network (Windows 11)"),
        (-3,   3,   "Folder (Windows 11)"),
        (-4,   4,   "Folder Open (Windows 11)"),
        (-32,  8,   "Local Disk (Windows 11)"),
        (-35,  7,   "USB Drive (Windows 11)"),
        (-55,  31,  "Recycle Bin (Windows 11)"),
        (-132, 72,  "Pictures / Media (Windows 11)"),
        (-15,  2,   "Application (Windows 11)"),
        (-174, 105, "Archive / ZIP (Windows 11)"),
        (-2,   0,   "Document (Windows 11)")
    ];

    public static IReadOnlyList<(ImageSource Image, string Label)> LoadNativePreviewIcons()
    {
        var list = new List<(ImageSource, string)>();
        if (!OperatingSystem.IsWindows()) return list;

        var imageresPath = Path.Combine(Environment.SystemDirectory, "imageres.dll");
        var hasImageres = File.Exists(imageresPath);

        foreach (var (imageresId, fallbackSiid, label) in PreviewIcons)
        {
            var src = hasImageres ? TryExtractDllIcon(imageresPath, imageresId) : null;
            src ??= TryGetStockIconFallback(fallbackSiid);
            if (src is not null)
            {
                list.Add((src, label));
            }
        }
        return list;
    }

    private static ImageSource? TryExtractDllIcon(string dllPath, int resourceId)
    {
        var hIcons = new IntPtr[1];
        var iconIds = new uint[1];
        uint count;
        try
        {
            count = PrivateExtractIconsW(dllPath, resourceId, ExtractSize, ExtractSize, hIcons, iconIds, 1, 0);
        }
        catch
        {
            return null;
        }

        if (count == 0 || count == uint.MaxValue || hIcons[0] == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                hIcons[0],
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            if (bmp.CanFreeze) bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(hIcons[0]);
        }
    }

    private static ImageSource? TryGetStockIconFallback(uint siid)
    {
        var info = new ShStockIconInfo { cbSize = (uint)Marshal.SizeOf<ShStockIconInfo>() };
        var hr = SHGetStockIconInfo(siid, ShgfiIcon | ShgfiLargeIcon, ref info);
        if (hr != 0 || info.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var bmp = Imaging.CreateBitmapSourceFromHIcon(
                info.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            if (bmp.CanFreeze) bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }
}
