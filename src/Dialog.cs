using System.Windows;
using System.Windows.Controls;

namespace Metla;

/// <summary>Простое окно-вопрос в цветах текущей темы (стандартный MessageBox всегда светлый).</summary>
internal static class Dialog
{
    public static bool Confirm(Window? owner, string title, string text, string ok = "Да", bool danger = false, string cancel = "Отмена")
        => Show(owner, title, text, ok, cancel, danger);

    public static void Info(Window? owner, string title, string text) => Show(owner, title, text, "OK", null, false);

    private static bool Show(Window? owner, string title, string text, string ok, string? cancel, bool danger)
    {
        title = Core.Loc.T(title); text = Core.Loc.T(text); ok = Core.Loc.T(ok); cancel = cancel == null ? null : Core.Loc.T(cancel);
        bool hasOwner = owner != null && owner.IsVisible;
        var win = new Window
        {
            Owner = hasOwner ? owner : null,
            Title = title,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height,
            Width = 470,
            ShowInTaskbar = !hasOwner,
            WindowStartupLocation = hasOwner ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            UseLayoutRounding = true,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 12,
        };
        win.SetResourceReference(Window.BackgroundProperty, "Bg");
        win.SetResourceReference(Window.ForegroundProperty, "Fg");
        win.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(win);

        bool result = false;
        var dock = new DockPanel();
        var bar = new Border { Padding = new Thickness(12, 10, 12, 10), BorderThickness = new Thickness(0, 1, 0, 0) };
        bar.SetResourceReference(Border.BackgroundProperty, "Toolbar");
        bar.SetResourceReference(Border.BorderBrushProperty, "Line");
        DockPanel.SetDock(bar, Dock.Bottom);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var o = new Button { Content = ok, IsDefault = true, MinWidth = 84 };
        if (danger) o.SetResourceReference(Control.ForegroundProperty, "Bad");
        o.Click += (_, _) => { result = true; win.Close(); };
        buttons.Children.Add(o);
        if (cancel != null)
        {
            var c = new Button { Content = cancel, IsCancel = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
            c.Click += (_, _) => { result = false; win.Close(); };
            buttons.Children.Add(c);
        }
        else o.IsCancel = true;
        bar.Child = buttons;
        dock.Children.Add(bar);

        var body = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        body.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var msg = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
        if (text.Length > 800)
            body.Children.Add(new ScrollViewer { Content = msg, MaxHeight = 340, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        else body.Children.Add(msg);
        dock.Children.Add(body);

        win.Content = dock;
        win.ShowDialog();
        return result;
    }
}
