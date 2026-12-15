using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Metla.Core;

namespace Metla;

/// <summary>Простые окна подтверждения и просмотра списка.</summary>
public static class Dialogs
{
    private static Window Make(string title, double w, double h) => new()
    {
        Title = title, Width = w, Height = h, CanResize = true, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        ShowInTaskbar = false, Icon = (Application.Current as App)?.Icon,
    };

    public static async Task<bool> Confirm(Window owner, string text, string okText)
    {
        var win = Make(Loc.T("Метла"), 520, 300);
        win.SizeToContent = SizeToContent.Height;
        bool result = false;
        var ok = new Button { Content = okText, Classes = { "primary" }, MinWidth = 90, IsDefault = true };
        var cancel = new Button { Content = Loc.T("Отмена"), IsCancel = true, MinWidth = 90 };
        ok.Click += (_, _) => { result = true; win.Close(); };
        cancel.Click += (_, _) => win.Close();
        win.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 16,
            Children =
            {
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
            },
        };
        await win.ShowDialog(owner);
        return result;
    }

    public static async Task List(Window owner, string title, string header, List<string> lines)
    {
        var win = Make(title, 820, 520);
        var close = new Button { Content = Loc.T("Закрыть"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => win.Close();
        var dock = new DockPanel { Margin = new Thickness(16) };
        var head = new TextBlock { Text = header, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 8), MaxHeight = 120 };
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(close, Dock.Bottom);
        close.Margin = new Thickness(0, 8, 0, 0);
        dock.Children.Add(head);
        dock.Children.Add(close);
        dock.Children.Add(new ListBox
        {
            ItemsSource = lines.Count > 0 ? lines : new List<string> { Loc.T("Файлов нет.") },
            FontFamily = new FontFamily("Menlo, DejaVu Sans Mono, Consolas, monospace"), FontSize = 12,
        });
        win.Content = dock;
        await win.ShowDialog(owner);
    }
}
