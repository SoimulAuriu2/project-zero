using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ZeroBuilder.UI.Helpers;

/// <summary>
/// Applies native Windows 11 dark-mode window frame attributes (rounded corners and subtle border)
/// via DwmSetWindowAttribute, degrading gracefully on older builds.
/// </summary>
public static class WindowNativeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;

    public static void ApplyDarkWindowChrome(Window window)
    {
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
            }
            catch
            {
                // Non-fatal on older Windows versions.
            }
        };
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
