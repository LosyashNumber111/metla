using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Metla.Core;

namespace Metla.Pages;

public partial class DuplicatesPage : UserControl, IPage, IRefreshable, IBusy
{
    private List<List<DupFile>> _groups = new();
    private CancellationTokenSource? _cts;
    private readonly TaskCompletionSource _ready = new();
    private bool _busy;

    public Task Ready => _ready.Task;
    public bool IsBusy => _busy;

    public DuplicatesPage()
    {
        InitializeComponent();
        PathBox.Text = Dirs.User;
        // правило «папка» не сохраняется: папку выбирают каждый раз
        (AppSettings.Current.DupKeep switch { "newest" => KeepNewest, "shortest" => KeepShortest, _ => KeepOldest }).IsChecked = true;
    }

    public void Shown()
    {
        if (App.Snapshot && !_busy && _groups.Count == 0)
        {
            PathBox.Text = Dirs.J(Dirs.User, "Documents");
            _ = Run();
        }
        else _ready.TrySetResult();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var p = FolderPicker.Pick(Window.GetWindow(this), "Где искать дубликаты?");
        if (p != null) PathBox.Text = p;
    }

    private void Go_Click(object sender, RoutedEventArgs e) => _ = Run();
    private void Stop_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private async Task Run()
    {
        if (_busy) return;
        var root = PathBox.Text.Trim();
        if (!Directory.Exists(root)) { Dialog.Info(Window.GetWindow(this), "Папка не найдена", root); return; }
        double mb = double.TryParse(MinBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? Math.Max(0, v) : 1;
        long min = Math.Max(1, (long)(mb * 1024 * 1024));
        _busy = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        GoButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        Bar.Visibility = Visibility.Visible;
        Grid.ItemsSource = null;
        _groups = new();
        UpdateMarked();
        var progress = new Progress<string>(s => InfoText.Text = s);
        try
        {
            _groups = await Task.Run(() => Duplicates.Find(root, min, progress, ct));
        }
        finally
        {
            _busy = false;
            GoButton.IsEnabled = true;
            StopButton.IsEnabled = false;
            Bar.Visibility = Visibility.Hidden;
        }
        long waste = _groups.Sum(g => g[0].Size * (g.Count - 1));
        InfoText.Text = _groups.Count == 0
            ? (ct.IsCancellationRequested ? "Поиск остановлен." : "Дубликатов не найдено.")
            : $"Найдено групп: {_groups.Count}, лишние копии занимают {Fmt.Size(waste)}." + (ct.IsCancellationRequested ? " Поиск остановлен — список неполный." : "");
        Bind();
        _ready.TrySetResult();
    }

    private void Bind()
    {
        var view = new ListCollectionView(_groups.SelectMany(g => g).ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DupFile.Group)));
        Grid.ItemsSource = view;
        UpdateMarked();
    }

    private void UpdateMarked()
    {
        var marked = _groups.SelectMany(g => g).Where(f => f.Marked).ToList();
        MarkedText.Text = marked.Count == 0 ? "" : $"Отмечено: {marked.Count} ({Fmt.Size(marked.Sum(f => f.Size))})";
    }

    private void Mark_Click(object sender, RoutedEventArgs e) => UpdateMarked();

    private void AutoMark_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        // в каждой группе оставляем одну копию по выбранному правилу, остальные отмечаем
        var rule = KeepFolder.IsChecked == true ? "folder" : AppSettings.Current.DupKeep;
        if (rule == "folder" && _keepFolder == null) { InfoText.Text = "Выберите папку для правила «новый в папке…»."; return; }
        int skipped = 0;
        foreach (var g in _groups)
        {
            var inFolder = rule == "folder" ? g.Where(f => f.Path.StartsWith(_keepFolder + "\\", StringComparison.OrdinalIgnoreCase)).ToList() : null;
            if (inFolder is { Count: 0 }) { skipped++; foreach (var f in g) f.Marked = false; continue; }
            var keep = rule switch
            {
                "folder" => inFolder!.OrderByDescending(f => f.Modified).First(),
                "newest" => g.OrderByDescending(f => f.Modified).First(),
                "shortest" => g.OrderBy(f => f.Path.Length).ThenBy(f => f.Modified).First(),
                _ => g.OrderBy(f => f.Modified).First(),
            };
            foreach (var f in g) f.Marked = !ReferenceEquals(f, keep);
        }
        UpdateMarked();
        if (skipped > 0) InfoText.Text = $"Групп без копии в папке {_keepFolder}: {skipped} — в них ничего не отмечено.";
    }

    private void Unmark_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        foreach (var f in _groups.SelectMany(g => g)) f.Marked = false;
        UpdateMarked();
    }

    private void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is DupFile f) Shell.Reveal(f.Path);
    }

    private void Recycle_Click(object sender, RoutedEventArgs e) => _ = Delete(false);
    private void DeleteForever_Click(object sender, RoutedEventArgs e) => _ = Delete(true);

    private static bool Unchanged(DupFile f)
    {
        try
        {
            var fi = new FileInfo(f.Path);
            return fi.Exists && fi.Length == f.Size && fi.LastWriteTime == f.Modified;
        }
        catch { return false; }
    }

    private async Task Delete(bool forever)
    {
        if (_busy) { InfoText.Text = "Дождитесь окончания поиска."; return; }
        var w = Window.GetWindow(this);
        // группа годится, только если оставляемая копия на месте и ни один файл не изменился после поиска
        var stale = _groups.Where(g => g.Any(f => f.Marked) && (!g.Any(f => !f.Marked && Unchanged(f)) || g.Any(f => f.Marked && !Unchanged(f)))).ToList();
        if (stale.Count > 0 && !_groups.All(g => g.All(f => f.Marked)))
            Dialog.Info(w, "Часть групп пропущена", $"В {stale.Count} {Fmt.Plural(stale.Count, "группе", "группах", "группах")} файлы изменились, переместились или удалены после поиска. " +
                                                     "Эти группы не трогаем — запустите поиск заново.");
        var files = _groups.Except(stale).SelectMany(g => g).Where(f => f.Marked).ToList();
        if (files.Count == 0) { InfoText.Text = "Отметьте флажками копии, которые не нужны."; return; }
        // не даём удалить все копии файла разом
        var whole = _groups.Where(g => g.All(f => f.Marked)).ToList();
        if (whole.Count > 0)
        {
            Dialog.Info(w, "Останется ноль копий", $"В {whole.Count} {Fmt.Plural(whole.Count, "группе", "группах", "группах")} отмечены все файлы. " +
                                                  "Оставьте хотя бы один — иначе файл пропадёт совсем.");
            return;
        }
        files = files.Where(f => !Safety.IsProtected(f.Path)).ToList();
        if (files.Count == 0) { InfoText.Text = "Удалять нечего: отмеченные файлы защищены или изменились."; return; }
        long total = files.Sum(f => f.Size);
        var list = string.Join("\n", files.Take(10).Select(f => f.Path)) + (files.Count > 10 ? $"\n…и ещё {files.Count - 10}" : "");
        bool ok = forever
            ? Dialog.Confirm(w, $"Удалить насовсем {Fmt.Size(total)}?", list + "\n\nВосстановить будет нельзя.", "Удалить", danger: true)
            : Dialog.Confirm(w, $"В корзину {files.Count} {Fmt.Plural(files.Count, "файл", "файла", "файлов")}?", list, "В корзину");
        if (!ok) return;
        var paths = files.Select(f => f.Path).ToList();
        var failed = await Task.Run(() =>
        {
            if (forever) foreach (var p in paths) { try { Walk.DeleteForever(p); } catch { } }
            else Native.SendToRecycleBin(paths);
            return paths.Where(File.Exists).ToHashSet(StringComparer.OrdinalIgnoreCase);
        });
        var gone = paths.Where(p => !failed.Contains(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var g in _groups) g.RemoveAll(f => gone.Contains(f.Path));
        _groups.RemoveAll(g => g.Count < 2);
        Bind();
        MainWindow.Instance?.RefreshDrives();
        InfoText.Text = failed.Count == 0 ? $"Готово: убрано {paths.Count}." : $"Убрано {paths.Count - failed.Count}, не получилось {failed.Count}.";
    }

    private string? _keepFolder;

    private void KeepFolder_Click(object sender, RoutedEventArgs e)
    {
        var p = FolderPicker.Pick(Window.GetWindow(this), "Копии из какой папки оставлять?");
        if (p != null) _keepFolder = p.TrimEnd('\\');
        KeepFolder.Content = _keepFolder == null ? Loc.T("новый в папке…") : $"{Loc.T("новый в")} {System.IO.Path.GetFileName(_keepFolder)}";
        KeepFolder.ToolTip = _keepFolder;
    }

    // ── Просмотр картинок
    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".heic" };

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Grid.SelectedItem is not DupFile f || !ImageExt.Contains(System.IO.Path.GetExtension(f.Path)))
        {
            PreviewPane.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
            return;
        }
        PreviewPane.Visibility = Visibility.Visible;
        PreviewText.Text = $"{f.Name}\n{f.SizeText} · {f.DateText}\n{f.Folder}";
        try
        {
            // OnLoad — файл не остаётся открытым, его можно удалить
            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 480;
            bmp.UriSource = new Uri(f.Path);
            bmp.EndInit();
            bmp.Freeze();
            PreviewImage.Source = bmp;
        }
        catch
        {
            PreviewImage.Source = null;
            PreviewText.Text += "\n" + Loc.T("Не удалось показать картинку.");
        }
    }

    private void Keep_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: "folder" }) return;
        if (sender is RadioButton { Tag: string t } && AppSettings.Current.DupKeep != t)
        {
            AppSettings.Current.DupKeep = t;
            AppSettings.Save();
        }
    }

    public void RefreshPage() => _ = Run();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Delete && Grid.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            _ = Delete(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        }
        else if (e.Key == Key.Space && Grid.IsKeyboardFocusWithin && Grid.SelectedItems.Count > 0)
        {
            // пробел — отметить/снять выделенные строки
            e.Handled = true;
            var sel = Grid.SelectedItems.OfType<DupFile>().ToList();
            bool v = !sel.All(f => f.Marked);
            foreach (var f in sel) f.Marked = v;
            UpdateMarked();
        }
    }
}
