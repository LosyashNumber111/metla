using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Metla.Core;

namespace Metla.Pages;

public sealed class FolderRow
{
    public DirNode? Node { get; init; }
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public long Files { get; init; }
    public double Share { get; init; }
    public bool Muted { get; init; }
    public string SizeText => Fmt.Size(Size);
    public string FilesText => Files > 0 ? Fmt.Count(Files) : "";
    public double BarWidth => Math.Max(1, Share * 62);
    public string ShareText => Share >= 0.001 ? (Share * 100).ToString(Share >= 0.1 ? "0" : "0.0") + "%" : "";
}

public sealed class SideRow
{
    public string Group { get; init; } = "";
    public string GroupHint { get; init; } = "";
    public string GroupTotal { get; init; } = "";
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public string Extra { get; init; } = "";
    public string SizeText => Fmt.Size(Size);
}

public partial class AnalyzePage : UserControl, IPage, IRefreshable, IBusy
{
    private AnalysisResult? _res;
    private DirNode? _current;
    private CancellationTokenSource? _cts;
    private string? _customFolder;
    private DataGrid? _lastGrid;
    private readonly TaskCompletionSource _ready = new();
    private bool _busy;

    public Task Ready => _ready.Task;
    public bool IsBusy => _busy;

    public AnalyzePage()
    {
        InitializeComponent();
        BuildChips();
        _lastGrid = FolderGrid;
    }

    public void Shown()
    {
        // для снимка экрана сразу смотрим папку пользователя, чтобы страница не была пустой
        if (App.Snapshot && _res == null && !_busy)
        {
            _customFolder = Dirs.J(Dirs.User, "Documents");
            _ = Run(_customFolder);
        }
    }

    private void BuildChips()
    {
        DriveChips.Children.Clear();
        bool first = true;
        foreach (var d in DriveInfo.GetDrives())
        {
            if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady) continue;
            var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "" : " " + d.VolumeLabel;
            var rb = new RadioButton
            {
                Style = (Style)FindResource("Chip"), GroupName = "drive", Tag = d.Name, IsChecked = first,
                Content = $"{d.Name.TrimEnd('\\')}{label}",
                ToolTip = $"занято {Fmt.Size(d.TotalSize - d.AvailableFreeSpace)} из {Fmt.Size(d.TotalSize)}",
            };
            rb.Checked += (_, _) => _customFolder = null;
            DriveChips.Children.Add(rb);
            first = false;
        }
    }

    private string? Target()
    {
        if (_customFolder != null) return _customFolder;
        return DriveChips.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        var path = FolderPicker.Pick(Window.GetWindow(this), "Какую папку посмотреть?");
        if (path == null) return;
        _customFolder = path;
        foreach (var rb in DriveChips.Children.OfType<RadioButton>()) rb.IsChecked = false;
        InfoText.Text = "Выбрана папка: " + path;
    }

    private void Go_Click(object sender, RoutedEventArgs e)
    {
        var t = Target();
        if (t == null || !Directory.Exists(t)) { Dialog.Info(Window.GetWindow(this), "Не выбрано", "Выберите диск или папку."); return; }
        _ = Run(t);
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private async Task Run(string root)
    {
        if (_busy) return;
        _busy = true;
        _cts = new CancellationTokenSource();
        GoButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        Bar.Visibility = Visibility.Visible;
        FolderGrid.ItemsSource = null;
        SideGrid.ItemsSource = null;
        InfoText.Text = "Сканирование " + root + "…";
        var progress = new Progress<(long files, string path)>(p => InfoText.Text = $"{Fmt.Count(p.files)} файлов · {p.path}");
        var ct = _cts.Token;
        try
        {
            _res = await Task.Run(() => DiskAnalyzer.Run(root, progress, ct));
        }
        finally
        {
            _busy = false;
            GoButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            Bar.Visibility = Visibility.Hidden;
        }
        _lastRoot = root;
        var r = _res!;
        InfoText.Text = $"{Fmt.Size(r.Root.Size)} в {Fmt.Count(r.FileCount)} файлах · {r.Elapsed.TotalSeconds:0} с" +
                        (r.Stopped ? " · остановлено, данные неполные" : "");
        Open(r.Root);
        ShowSide();
        _ready.TrySetResult();
    }

    private void Open(DirNode node)
    {
        _current = node;
        UpButton.IsEnabled = node.Parent != null;
        long total = Math.Max(1, node.Size);
        var rows = node.Children.Take(800).Select(c => new FolderRow
        {
            Node = c, Name = c.Name, Path = c.Path, Size = c.Size, Files = c.Files, Share = (double)c.Size / total, Muted = c.Protected,
        }).ToList();
        if (node.Own > 0 && node.Children.Count > 0)
            rows.Add(new FolderRow { Name = "[файлы]", Path = node.Path, Size = node.Own, Share = (double)node.Own / total, Muted = true });
        else if (node.Children.Count == 0 && node.Own > 0)
            rows.Add(new FolderRow { Name = "[файлы]", Path = node.Path, Size = node.Own, Share = 1, Muted = true });
        FolderGrid.ItemsSource = rows;
        DrawMap();
        // хлебные крошки
        Crumbs.Children.Clear();
        var chain = new List<DirNode>();
        for (var n = node; n != null; n = n.Parent) chain.Add(n);
        chain.Reverse();
        for (int i = 0; i < chain.Count; i++)
        {
            var n = chain[i];
            if (i > 0) Crumbs.Children.Add(new TextBlock { Text = " › ", VerticalAlignment = VerticalAlignment.Center });
            var isLast = i == chain.Count - 1;
            if (isLast)
                Crumbs.Children.Add(new TextBlock { Text = $"{n.Name.TrimEnd('\\')} ({Fmt.Size(n.Size)})", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            else
            {
                var b = new Button { Style = (Style)FindResource("Quiet"), Content = n.Name.TrimEnd('\\'), Tag = n };
                b.Click += (s, _) => Open((DirNode)((Button)s).Tag);
                Crumbs.Children.Add(b);
            }
        }
    }

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_current?.Parent != null) Open(_current.Parent);
    }

    private void FolderGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FolderGrid.SelectedItem is FolderRow { Node: { } n } && n.Children.Count > 0) Open(n);
        else if (FolderGrid.SelectedItem is FolderRow fr) Shell.Reveal(fr.Path);
    }

    private void FolderGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back && _current?.Parent != null) { Open(_current.Parent); e.Handled = true; }
        else if (e.Key == Key.Enter && FolderGrid.SelectedItem is FolderRow { Node: { } n } && n.Children.Count > 0) { Open(n); e.Handled = true; }
    }

    private void Side_Checked(object sender, RoutedEventArgs e) => ShowSide();

    private void ShowSide()
    {
        if (_res == null || SideGrid == null) return;
        List<SideRow> rows;
        bool grouped = false;
        if (TabTips.IsChecked == true)
        {
            rows = _res.Findings.SelectMany(f => f.Items.Take(300).Select(it => new SideRow
            {
                Group = f.Title, GroupHint = f.Hint, GroupTotal = Fmt.Size(f.Total), Name = System.IO.Path.GetFileName(it.path),
                Path = it.path, Size = it.size,
            })).ToList();
            grouped = true;
            SideEmpty.Text = rows.Count == 0 ? "Ничего похожего на мусор не найдено." : "";
        }
        else if (TabOld.IsChecked == true)
        {
            rows = _res.OldFiles.Select(b => new SideRow
            {
                Name = System.IO.Path.GetFileName(b.path), Path = b.path, Size = b.size, Extra = SafeDate(b.path),
            }).ToList();
            SideEmpty.Text = rows.Count == 0 ? "Крупных файлов, не менявшихся больше года, нет." : "";
        }
        else if (TabEmpty.IsChecked == true)
        {
            rows = _res.EmptyDirs.Select(p => new SideRow { Name = System.IO.Path.GetFileName(p), Path = p, Extra = System.IO.Path.GetDirectoryName(p) ?? "" }).ToList();
            SideEmpty.Text = rows.Count == 0 ? "Пустых папок нет." : $"Пустых папок: {rows.Count}. Папки в AppData и системные не показываются.";
        }
        else if (TabBig.IsChecked == true)
        {
            rows = _res.Biggest.Select(b => new SideRow
            {
                Name = System.IO.Path.GetFileName(b.path), Path = b.path, Size = b.size,
                Extra = System.IO.Path.GetExtension(b.path).TrimStart('.').ToLowerInvariant(),
            }).ToList();
            SideEmpty.Text = "";
        }
        else
        {
            long total = Math.Max(1, _res.Root.Size);
            rows = _res.Types.Select(t => new SideRow
            {
                Name = string.IsNullOrEmpty(t.ext) ? "без расширения" : t.ext.ToLowerInvariant(), Size = t.size,
                Extra = $"{Fmt.Count(t.count)} шт · {(double)t.size / total:P0}",
            }).ToList();
            SideEmpty.Text = "";
        }
        SideEmpty.Visibility = SideEmpty.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawTypes();
        var view = new ListCollectionView(rows);
        if (grouped) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SideRow.Group)));
        SideGrid.ItemsSource = view;
    }

    // ── Карта (treemap) и диаграмма типов
    private static readonly Brush[] Palette = new[] { "#4C8BF5", "#34A853", "#F29900", "#E8710A", "#A142F4", "#12A4B8", "#D93F87", "#7CB342", "#8D6E63", "#5C6BC0" }
        .Select(c => { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return (Brush)b; }).ToArray();
    private static readonly Brush Gray = Frozen(Color.FromRgb(0x8A, 0x8A, 0x8A));

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private void View_Checked(object sender, RoutedEventArgs e)
    {
        if (MapBorder == null) return;
        bool map = ViewMap.IsChecked == true;
        MapBorder.Visibility = map ? Visibility.Visible : Visibility.Collapsed;
        FolderGrid.Visibility = map ? Visibility.Collapsed : Visibility.Visible;
        DrawMap();
    }

    private void MapCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMap();

    private void MapCanvas_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (_current?.Parent != null) Open(_current.Parent);
    }

    private void DrawMap()
    {
        if (MapCanvas == null || MapBorder.Visibility != Visibility.Visible) return;
        MapCanvas.Children.Clear();
        if (_current == null) return;
        // папки и «[файлы]» этой папки; мелочь меньше 1/2000 не рисуем
        var items = _current.Children.Where(c => c.Size > 0).Take(300).Select(c => (node: (DirNode?)c, name: c.Name, size: c.Size)).ToList();
        if (_current.Own > 0) items.Add((null, Loc.T("[файлы]"), _current.Own));
        items = items.OrderByDescending(x => x.size).Where(x => x.size * 2000 >= _current.Size).ToList();
        var rects = DiskAnalyzer.Squarify(items.Select(x => (double)x.size).ToList(), new Rect(0, 0, MapCanvas.ActualWidth, MapCanvas.ActualHeight));
        foreach (var (i, r) in rects)
        {
            var (node, name, size) = items[i];
            var label = new TextBlock
            {
                Text = $"{name}\n{Fmt.Size(size)}", Foreground = Brushes.White, FontSize = 11, Margin = new Thickness(4, 2, 2, 2),
                TextTrimming = TextTrimming.CharacterEllipsis, Visibility = r.Width > 46 && r.Height > 30 ? Visibility.Visible : Visibility.Collapsed,
            };
            var cell = new Border
            {
                Width = Math.Max(0, r.Width - 1), Height = Math.Max(0, r.Height - 1), Child = label,
                Background = node == null || node.Protected ? Gray : Palette[i % Palette.Length],
                ToolTip = $"{node?.Path ?? _current.Path}\n{Fmt.Size(size)} · {(double)size / Math.Max(1, _current.Size):P1}",
                Cursor = node is { Children.Count: > 0 } ? Cursors.Hand : Cursors.Arrow,
            };
            cell.MouseEnter += (_, _) => cell.Opacity = 0.85;
            cell.MouseLeave += (_, _) => cell.Opacity = 1;
            cell.MouseLeftButtonUp += (_, ev) =>
            {
                if (node is { Children.Count: > 0 }) Open(node);
                else if (ev.ClickCount == 1) StatusText.Text = node?.Path ?? _current.Path;
            };
            Canvas.SetLeft(cell, r.X);
            Canvas.SetTop(cell, r.Y);
            MapCanvas.Children.Add(cell);
        }
    }

    private void DrawTypes()
    {
        bool show = _res != null && TabTypes.IsChecked == true;
        TypeChart.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        TypeBar.ColumnDefinitions.Clear();
        TypeBar.Children.Clear();
        TypeLegend.Children.Clear();
        var cats = DiskAnalyzer.Categories(_res!);
        long total = Math.Max(1, cats.Sum(c => c.size));
        for (int i = 0; i < cats.Count; i++)
        {
            var (cat, size) = cats[i];
            var brush = cat == "Прочее" ? Gray : Palette[i % Palette.Length];
            TypeBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(size, GridUnitType.Star) });
            var seg = new Border { Background = brush, ToolTip = $"{Loc.T(cat)}: {Fmt.Size(size)}" };
            Grid.SetColumn(seg, i);
            TypeBar.Children.Add(seg);
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 2) };
            item.Children.Add(new Border { Width = 10, Height = 10, Background = brush, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
            item.Children.Add(new TextBlock { Text = $"{Loc.T(cat)} {Fmt.Size(size)} ({(double)size / total:P0})" });
            TypeLegend.Children.Add(item);
        }
    }

    private void SideGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SideGrid.SelectedItem is SideRow { Path.Length: > 0 } r) Shell.Reveal(r.Path);
    }

    private void Grid_GotFocus(object sender, RoutedEventArgs e) => _lastGrid = sender as DataGrid;

    private List<string> SelectedPaths()
    {
        var g = _lastGrid ?? FolderGrid;
        if (g == FolderGrid)
            return FolderGrid.SelectedItems.OfType<FolderRow>().Where(r => r.Node != null).Select(r => r.Path).ToList();
        return SideGrid.SelectedItems.OfType<SideRow>().Where(r => r.Path.Length > 0).Select(r => r.Path).ToList();
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        var p = SelectedPaths().FirstOrDefault();
        if (p != null) Shell.Reveal(p);
    }

    private void Recycle_Click(object sender, RoutedEventArgs e) => _ = Delete(false);
    private void DeleteForever_Click(object sender, RoutedEventArgs e) => _ = Delete(true);

    private long SizeOf(string path)
    {
        if (File.Exists(path)) { try { return new FileInfo(path).Length; } catch { return 0; } }
        if (_res?.JunkNodes.TryGetValue(path, out var jn) == true) return jn.Size;
        var n = Find(_res?.Root, path);
        return n?.Size ?? 0;
    }

    private static DirNode? Find(DirNode? root, string path)
    {
        if (root == null) return null;
        var n = root;
        while (n != null)
        {
            if (n.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) return n;
            n = n.Children.FirstOrDefault(c => path.StartsWith(c.Path + "\\", StringComparison.OrdinalIgnoreCase)
                                               || c.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private async Task Delete(bool forever)
    {
        var w = Window.GetWindow(this);
        var paths = SelectedPaths();
        if (paths.Count == 0) { StatusText.Text = "Сначала выделите файлы или папки."; return; }
        var blocked = paths.Where(Safety.IsProtected).ToList();
        paths = paths.Except(blocked).ToList();
        paths = paths.Where(p => !paths.Any(q => q != p && p.StartsWith(q + "\\", StringComparison.OrdinalIgnoreCase))).ToList();
        if (blocked.Count > 0)
            Dialog.Info(w, "Эти пути защищены", "Метла не удаляет системные папки, профиль, документы, сохранения игр и миры Minecraft:\n\n" +
                                                 string.Join("\n", blocked.Take(10)));
        if (paths.Count == 0) return;
        // данные сканирования могли устареть: «пустая» папка уже не пустая — такое не удаляем
        if (TabEmpty.IsChecked == true && _lastGrid == SideGrid)
        {
            var notEmpty = paths.Where(p => { try { return Directory.Exists(p) && Directory.EnumerateFileSystemEntries(p).Any(); } catch { return true; } }).ToList();
            if (notEmpty.Count > 0)
            {
                paths = paths.Except(notEmpty).ToList();
                Dialog.Info(w, "Папки уже не пустые", "С момента сканирования в них что-то появилось, они пропущены:\n\n" + string.Join("\n", notEmpty.Take(10)));
                if (paths.Count == 0) return;
            }
        }
        StatusText.Text = "Подсчёт размера…";
        // размер считаем заново с диска, а не по старому сканированию
        long total = await Task.Run(() => paths.Sum(p =>
        {
            try { return File.Exists(p) ? new FileInfo(p).Length : Walk.Size(p); } catch { return 0L; }
        }));
        StatusText.Text = "";
        var list = string.Join("\n", paths.Take(10)) + (paths.Count > 10 ? $"\n…и ещё {paths.Count - 10}" : "");
        bool ok = forever
            ? Dialog.Confirm(w, $"Удалить насовсем {Fmt.Size(total)}?", list + "\n\nВосстановить будет нельзя.", "Удалить", danger: true)
            : Dialog.Confirm(w, $"Переместить в корзину {Fmt.Size(total)}?", list + "\n\nМесто освободится, когда очистите корзину.", "В корзину");
        if (!ok) return;
        StatusText.Text = "Удаляю…";
        var failed = await Task.Run(() =>
        {
            if (forever)
            {
                foreach (var p in paths) { try { Walk.DeleteForever(p); } catch { } }
            }
            else Native.SendToRecycleBin(paths);
            return paths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        });
        var gone = paths.Except(failed).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // убираем удалённое из дерева и списков
        if (_res != null)
        {
            foreach (var p in gone)
            {
                var n = Find(_res.Root, p);
                if (n?.Parent != null)
                {
                    n.Parent.Children.Remove(n);
                    for (var a = n.Parent; a != null; a = a.Parent) { a.Size -= n.Size; a.Files -= n.Files; }
                }
                foreach (var f in _res.Findings) f.Items.RemoveAll(x => gone.Contains(x.path));
                _res.Biggest.RemoveAll(x => gone.Contains(x.path));
                _res.OldFiles.RemoveAll(x => gone.Contains(x.path));
                _res.EmptyDirs.RemoveAll(x => gone.Contains(x));
            }
            if (_current != null) Open(_current);
            ShowSide();
        }
        MainWindow.Instance?.RefreshDrives();
        StatusText.Text = failed.Count == 0 ? $"Готово: удалено {gone.Count}." : $"Удалено {gone.Count}, не получилось {failed.Count} — файлы заняты или нет прав.";
    }

    private static string SafeDate(string path)
    {
        try { return Fmt.Date(File.GetLastWriteTime(path)); } catch { return ""; }
    }

    private string? _lastRoot;

    public void RefreshPage()
    {
        var t = Target() ?? _lastRoot;
        if (t != null && Directory.Exists(t)) _ = Run(t);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Delete && (FolderGrid.IsKeyboardFocusWithin || SideGrid.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            _ = Delete(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_res == null || _current == null) { StatusText.Text = "Сначала просканируйте диск."; return; }
        var rows = new List<string[]>();
        foreach (var c in _current.Children)
            rows.Add(new[] { "папка", c.Path, (c.Size / 1048576.0).ToString("0.0"), c.Files.ToString(), "" });
        if (SideGrid.ItemsSource is System.Collections.IEnumerable side)
            foreach (var r in side.OfType<SideRow>())
                rows.Add(new[] { r.Group.Length > 0 ? r.Group : (TabBig.IsChecked == true ? "крупный файл" : TabOld.IsChecked == true ? "старый файл" : TabEmpty.IsChecked == true ? "пустая папка" : "тип"),
                                 r.Path.Length > 0 ? r.Path : r.Name, (r.Size / 1048576.0).ToString("0.0"), "", r.Extra });
        var file = Csv.Save(Window.GetWindow(this), "Анализ диска.csv", new[] { "Что", "Путь", "Размер, МБ", "Файлов", "Примечание" }, rows);
        if (file != null) StatusText.Text = "Сохранено: " + file;
    }
}
