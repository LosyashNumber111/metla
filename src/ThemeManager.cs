using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Metla.Core;
using Microsoft.Win32;

namespace Metla;

public enum ThemeMode { System, Light, Dark }

/// <summary>Светлая/тёмная тема, акцентный цвет Windows и тёмный заголовок окна.</summary>
internal static class ThemeManager
{
    public static ThemeMode Mode { get; private set; } = ThemeMode.System;
    public static bool IsDark { get; private set; }

    public static void Init(ThemeMode? forced = null)
    {
        var mode = Enum.TryParse<ThemeMode>(AppSettings.Current.Theme, out var m) ? m : ThemeMode.System;
        Apply(forced ?? mode, save: false);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (Mode == ThemeMode.System && e.Category == UserPreferenceCategory.General)
                Application.Current?.Dispatcher.BeginInvoke(() => Apply(ThemeMode.System, save: false));
        };
    }

    public static void Apply(ThemeMode mode, bool save = true)
    {
        Mode = mode;
        IsDark = mode == ThemeMode.Dark || (mode == ThemeMode.System && SystemIsDark());
        var res = Application.Current.Resources;
        var dict = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Metla;component/Themes/{(IsDark ? "Dark" : "Light")}.xaml"),
        };
        if (res.MergedDictionaries.Count > 0) res.MergedDictionaries[0] = dict;
        else res.MergedDictionaries.Add(dict);

        var accent = Readable(SystemAccent(), IsDark);
        var panel = IsDark ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White;
        res["Accent"] = Freeze(new SolidColorBrush(accent));
        res["AccentHover"] = Freeze(new SolidColorBrush(Mix(accent, IsDark ? Colors.White : Colors.Black, 0.15)));
        res["AccentFg"] = Freeze(new SolidColorBrush(Luma(accent) > 0.6 ? Colors.Black : Colors.White));
        res["Sel"] = Freeze(new SolidColorBrush(Mix(panel, accent, IsDark ? 0.38 : 0.22)));

        foreach (Window w in Application.Current.Windows) ApplyTitleBar(w);
        if (save)
        {
            AppSettings.Current.Theme = mode.ToString();
            AppSettings.Save();
        }
    }

    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    private static bool SystemIsDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    private static Color SystemAccent()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (k?.GetValue("AccentColor") is int abgr)
            {
                uint u = unchecked((uint)abgr);
                return Color.FromRgb((byte)(u & 0xFF), (byte)((u >> 8) & 0xFF), (byte)((u >> 16) & 0xFF));
            }
        }
        catch { }
        return Color.FromRgb(0x00, 0x67, 0xC0);
    }

    private static double Luma(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    /// <summary>Подгоняет акцент, чтобы он читался на фоне темы.</summary>
    private static Color Readable(Color c, bool dark)
    {
        for (int i = 0; i < 8 && dark && Luma(c) < 0.42; i++) c = Mix(c, Colors.White, 0.18);
        for (int i = 0; i < 8 && !dark && Luma(c) > 0.45; i++) c = Mix(c, Colors.Black, 0.18);
        return c;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Тёмный заголовок окна (Windows 10 2004+ и Windows 11).</summary>
    public static void ApplyTitleBar(Window w)
    {
        try
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            int v = IsDark ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, 20, ref v, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref v, sizeof(int));
        }
        catch { }
    }
}
