using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ZeroBuilder.UI.Helpers;

/// <summary>
/// Applies native Windows 11 dark-mode window frame attributes (rounded corners and subtle border)
/// via DwmSetWindowAttribute and explicitly binds Win32 taskbar/Alt-Tab icons via WM_SETICON.
/// </summary>
public static class WindowNativeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;

    private const uint WmSetIcon = 0x0080;
    private static readonly IntPtr IconSmall = IntPtr.Zero;
    private static readonly IntPtr IconBig = new(1);

    public static void ApplyDarkWindowChrome(Window window)
    {
        IntPtr hLarge = IntPtr.Zero;
        IntPtr hSmall = IntPtr.Zero;

        window.SourceInitialized += (_, _) =>
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                var darkMode = 1;
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

                var cornerPref = DwmwcpRound;
                DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

                // COLORREF 0x00BBGGRR for #232733
                var borderColor = 0x00332723;
                DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));

                // Explicitly set WM_SETICON from the executable's embedded icon so custom WindowChrome
                // windows always show reliably on the Windows taskbar and Alt-Tab switcher.
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    var largeArr = new IntPtr[1];
                    var smallArr = new IntPtr[1];
                    uint extracted = ExtractIconExW(exePath, 0, largeArr, smallArr, 1);
                    if (extracted > 0 && extracted != uint.MaxValue)
                    {
                        if (largeArr[0] != IntPtr.Zero)
                        {
                            hLarge = largeArr[0];
                            SendMessageW(hwnd, WmSetIcon, IconBig, hLarge);
                        }
                        if (smallArr[0] != IntPtr.Zero)
                        {
                            hSmall = smallArr[0];
                            SendMessageW(hwnd, WmSetIcon, IconSmall, hSmall);
                        }
                    }
                }
            }
            catch
            {
                // Non-fatal on older Windows versions.
            }
        };

        window.Closed += (_, _) =>
        {
            if (hLarge != IntPtr.Zero)
            {
                DestroyIcon(hLarge);
                hLarge = IntPtr.Zero;
            }
            if (hSmall != IntPtr.Zero)
            {
                DestroyIcon(hSmall);
                hSmall = IntPtr.Zero;
            }
        };
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        [Out] IntPtr[] phiconLarge,
        [Out] IntPtr[] phiconSmall,
        uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
