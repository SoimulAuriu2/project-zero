using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZeroBuilder.UI.Helpers;

/// <summary>
/// Extracts authentic native Windows 11 Fluent stock icons from shell32.dll via SHGetStockIconInfo
/// so the 'Windows 11 default' preview accurately displays real Windows icons instead of custom icons.
/// </summary>
public static class NativeWindowsIconsHelper
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;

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

    [DllImport("shell32.dll", SetLastError = false)]
    private static extern int SHGetStockIconInfo(uint siid, uint uFlags, ref ShStockIconInfo psii);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static readonly (uint Siid, string Label)[] PreviewStockIds =
    [
        (94, "This PC (Windows 11)"),
        (17, "Network (Windows 11)"),
        (3,  "Folder (Windows 11)"),
        (4,  "Folder Open (Windows 11)"),
        (8,  "Local Disk (Windows 11)"),
        (7,  "USB Drive (Windows 11)"),
        (31, "Recycle Bin (Windows 11)"),
        (72, "Pictures / Media (Windows 11)"),
        (2,  "Application (Windows 11)"),
        (105,"Archive / ZIP (Windows 11)"),
        (0,  "Document (Windows 11)")
    ];

    public static IReadOnlyList<(ImageSource Image, string Label)> LoadNativePreviewIcons()
    {
        var list = new List<(ImageSource, string)>();
        if (!OperatingSystem.IsWindows()) return list;

        foreach (var (siid, label) in PreviewStockIds)
        {
            var src = TryGetStockIcon(siid);
            if (src is not null)
            {
                list.Add((src, label));
            }
        }
        return list;
    }

    private static ImageSource? TryGetStockIcon(uint siid)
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
                BitmapSizeOptions.FromWidthAndHeight(32, 32));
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
