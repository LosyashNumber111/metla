using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Metla;

/// <summary>Простое окно со списком: просмотр файлов категории, история очисток.</summary>
internal static class ListWindow
{
    public sealed record Column(string Header, string Path, double Width = 0, bool Right = false);

    public static void Show(Window? owner, string title, string summary, IEnumerable items, IEnumerable<Column> columns,
                            string? actionText = null, Action<object?>? action = null)
    {
        bool hasOwner = owner != null && owner.IsVisible;
        title = Core.Loc.T(title); summary = Core.Loc.T(summary); actionText = actionText == null ? null : Core.Loc.T(actionText);
        var win = new Window
        {
            Owner = hasOwner ? owner : null,
            Title = title,
            Width = 860,
            Height = 540,
            MinWidth = 500,
            MinHeight = 300,
            ShowInTaskbar = !hasOwner,
            WindowStartupLocation = hasOwner ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            UseLayoutRounding = true,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 12,
        };
        win.SetResourceReference(Window.BackgroundProperty, "Bg");
        win.SetResourceReference(Window.ForegroundProperty, "Fg");
        win.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(win);

        var dock = new DockPanel { Margin = new Thickness(10) };
        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = true };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var close = new Button { Content = Core.Loc.T("Закрыть"), MinWidth = 84, IsCancel = true, Margin = new Thickness(6, 0, 0, 0) };
        close.Click += (_, _) => win.Close();
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(close);

        var grid = new DataGrid { SelectionMode = DataGridSelectionMode.Single };
        foreach (var c in columns)
        {
            var col = new DataGridTextColumn
            {
                Header = Core.Loc.T(c.Header),
                Binding = new Binding(c.Path),
                Width = c.Width > 0 ? new DataGridLength(c.Width) : new DataGridLength(1, DataGridLengthUnitType.Star),
                SortMemberPath = c.Path,
            };
            var st = new Style(typeof(TextBlock));
            st.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            if (c.Right) st.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right));
            col.ElementStyle = st;
            grid.Columns.Add(col);
        }
        grid.ItemsSource = items;
        if (actionText != null && action != null)
        {
            var b = new Button { Content = actionText, Margin = new Thickness(6, 0, 0, 0) };
            b.Click += (_, _) => action(grid.SelectedItem);
            DockPanel.SetDock(b, Dock.Right);
            bottom.Children.Add(b);
            grid.MouseDoubleClick += (_, _) => action(grid.SelectedItem);
        }
        var sum = new TextBlock { Text = summary, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        sum.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        bottom.Children.Add(sum);

        dock.Children.Add(bottom);
        dock.Children.Add(grid);
        win.Content = dock;
        win.ShowDialog();
    }
}
