using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Metla;

public partial class App : Application
{
    public WindowIcon? Icon { get; private set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Metla/Assets/icon.png")));
        ApplyAccent();
        if (PlatformSettings != null) PlatformSettings.ColorValuesChanged += (_, _) => ApplyAccent();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Акцент берётся из системы, как в Windows-версии (ThemeManager): подгоняется под фон темы, из него же цвет выделения.</summary>
    private void ApplyAccent()
    {
        Color sys;
        try { sys = PlatformSettings?.GetColorValues().AccentColor1 ?? default; } catch { return; }
        if (sys.A == 0) return;
        foreach (var (variant, dark) in new[] { (ThemeVariant.Light, false), (ThemeVariant.Dark, true) })
        {
            if (!Resources.ThemeDictionaries.TryGetValue(variant, out var p) || p is not IResourceDictionary d) continue;
            var accent = Readable(sys, dark);
            var panel = dark ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White;
            d["Accent"] = new SolidColorBrush(accent);
            d["AccentHover"] = new SolidColorBrush(Mix(accent, dark ? Colors.White : Colors.Black, 0.15));
            d["AccentFg"] = new SolidColorBrush(Luma(accent) > 0.6 ? Colors.Black : Colors.White);
            d["Sel"] = new SolidColorBrush(Mix(panel, accent, dark ? 0.38 : 0.22));
        }
    }

    private static double Luma(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static Color Readable(Color c, bool dark)
    {
        for (int i = 0; i < 8 && dark && Luma(c) < 0.42; i++) c = Mix(c, Colors.White, 0.18);
        for (int i = 0; i < 8 && !dark && Luma(c) > 0.45; i++) c = Mix(c, Colors.Black, 0.18);
        return c;
    }
}
