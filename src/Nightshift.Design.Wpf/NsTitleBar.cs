using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Nightshift.Design.Wpf;

/// <summary>Makes the native Windows title bar follow the theme (dark caption for dark themes).</summary>
internal static class NsTitleBar
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int ImmersiveDarkModeNew = 20, ImmersiveDarkModeOld = 19;
    private static bool _hooked;

    internal static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is Window w) Apply(w);
        }));
    }

    internal static void ApplyAll()
    {
        if (Application.Current is null) return;
        foreach (Window w in Application.Current.Windows) Apply(w);
    }

    private static void Apply(Window window)
    {
        var theme = NsThemeManager.Current;
        if (theme is null) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var dark = theme.IsDark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(hwnd, ImmersiveDarkModeNew, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, ImmersiveDarkModeOld, ref dark, sizeof(int));
        }
        catch { /* older Windows: keep the default caption */ }
    }
}
