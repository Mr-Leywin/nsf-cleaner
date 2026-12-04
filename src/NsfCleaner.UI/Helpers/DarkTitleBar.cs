using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace NsfCleaner.UI.Helpers;

/// <summary>
/// Makes the native title bar match the current theme while keeping the
/// standard window chrome (snap layouts, keyboard shortcuts, accessibility).
/// </summary>
internal static class DarkTitleBar
{
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;   // Windows 11+
    private const int DwmwaCaptionColor = 35;  // Windows 11+

    public static void Apply(Window window, Color caption, Color border, bool dark = true)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var enabled = dark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
        {
            // Windows 10 builds before 20H1 used a different attribute id.
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int));
        }

        // Custom caption/border colours are Windows 11 only; Windows 10 returns an error we can ignore.
        var captionRef = ToColorRef(caption);
        DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionRef, sizeof(int));

        var borderRef = ToColorRef(border);
        DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderRef, sizeof(int));
    }

    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
