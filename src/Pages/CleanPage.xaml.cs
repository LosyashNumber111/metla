using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Metla.Core;

namespace Metla.Pages;

public sealed class CleanGroup : Observable
{
    public string Name { get; init; } = "";
    public ObservableCollection<CleanItem> Items { get; } = new();
    private bool _updating;

    public bool? AllOn
    {
        get => Items.All(i => i.On) ? true : Items.Any(i => i.On) ? null : false;
        set
        {
            // щелчок по заголовку: если отмечено всё — снять всё, иначе отметить всё
            _updating = true;
            bool v = !Items.All(i => i.On);
            foreach (var i in Items) i.On = v;
            _updating = false;
            Changed();
        }
    }

    public long Total => Items.Sum(i => i.Found);
    public string TotalText => Items.All(i => i.Scanned) ? (Total > 0 ? Fmt.Size(Total) : "пусто") : "…";

    public void Changed()
    {
        if (_updating) return;
        Raise(nameof(AllOn));
        Raise(nameof(Total));
        Raise(nameof(TotalText));
    }
}

public partial class CleanPage : UserControl, IPage, IRefreshable, IHideable, IBusy
{
    private readonly List<CleanItem> _items = Cleaner.Categories();
    private readonly List<CleanGroup> _groups = new();
    private readonly TaskCompletionSource _ready = new();
    private bool _busy, _scannedOnce;
    private CancellationTokenSource? _cts;

    public Task Ready => _ready.Task;
    public bool IsBusy => _busy;

    public CleanPage()
    {
        InitializeComponent();
        Cleaner.LoadSelection(_items);
        foreach (var g in _items.GroupBy(i => i.Group))
        {
            var grp = new CleanGroup { Name = g.Key };
            foreach (var it in g)
            {
                it.OnChanged = () => { grp.Changed(); UpdateTotal(); _selectionDirty = true; };
                grp.Items.Add(it);
            }
            _groups.Add(grp);
        }
        GroupsList.ItemsSource = _groups;
        RebootLocked.Visibility = Safety.IsAdmin ? Visibility.Visible : Visibility.Collapsed;
        RestorePoint.Visibility = RebootLocked.Visibility;
        RestorePoint.IsChecked = Safety.IsAdmin && AppSettings.Current.RestorePointBeforeClean;
    }

    private bool _selectionDirty;

    public void Shown()
    {
        CheckLowSpace();
        if (!_scannedOnce) _ = Scan(false);
    }

    public void RefreshPage() => _ = Scan(false);

    public void Hidden() => SaveSelectionIfNeeded();

    private void CheckLowSpace()
    {
        try
        {
            var d = new DriveInfo(Dirs.SystemDrive);
            double share = (double)d.AvailableFreeSpace / d.TotalSize;
            bool low = share < 0.10 || d.AvailableFreeSpace < 10L * 1024 * 1024 * 1024;
            LowSpace.Visibility = low ? Visibility.Visible : Visibility.Collapsed;
            if (low)
                LowSpaceText.Text = $"На системном диске {d.Name.TrimEnd('\\')} свободно {Fmt.Size(d.AvailableFreeSpace)} ({share:P0}). " +
                                    "Windows начинает тормозить, когда места меньше 10%. Очистите кэши ниже, а крупное поищите во вкладке «Анализ диска».";
        }
        catch { LowSpace.Visibility = Visibility.Collapsed; }
    }

    private void SaveSelectionIfNeeded()
    {
        if (!_selectionDirty) return;
        _selectionDirty = false;
        Cleaner.SaveSelection(_items);
    }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string preset }) Cleaner.ApplyPreset(_items, preset);
        SaveSelectionIfNeeded();
    }

    private void RestorePoint_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.RestorePointBeforeClean = RestorePoint.IsChecked == true;
        AppSettings.Save();
    }

    private void History_Click(object sender, RoutedEventArgs e)
    {
        var h = Cleaner.History();
        long total = h.Sum(x => x.Bytes);
        ListWindow.Show(Window.GetWindow(this), "История очисток",
            h.Count == 0 ? "Очисток ещё не было." : $"Очисток: {h.Count}, всего освобождено {Fmt.Size(total)}.", h,
            new[] { new ListWindow.Column("Дата", "WhenText", 120), new ListWindow.Column("Освобождено", "SizeText", 100, true),
                    new ListWindow.Column("Подробности", "Details") });
    }

    private void UpdateTotal()
    {
        long sel = _items.Where(i => i.On).Sum(i => i.Found);
        if (_busy) return;
        TotalCaption.Text = "Выбрано:";
        TotalText.Text = Fmt.Size(sel);
        CleanButton.IsEnabled = _items.Any(i => i.On && i.HasSomething);
    }

    private void Exclusions_Click(object sender, RoutedEventArgs e)
    {
        var box = new TextBox
        {
            Text = string.Join(Environment.NewLine, Exclusions.List), AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            Height = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        };
        var win = new Window
        {
            Owner = Window.GetWindow(this), Title = Loc.T("Исключения"), Width = 560, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), FontSize = 12,
        };
        win.SetResourceReference(Window.BackgroundProperty, "Bg");
        win.SetResourceReference(Window.ForegroundProperty, "Fg");
        win.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(win);
        var ok = new Button { Content = Loc.T("Сохранить"), IsDefault = true, MinWidth = 84 };
        var cancel = new Button { Content = Loc.T("Отмена"), IsCancel = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
        ok.Click += (_, _) => { win.DialogResult = true; };
        var body = new StackPanel { Margin = new Thickness(14) };
        body.Children.Add(new TextBlock { Text = Loc.T("Папки и файлы, которые очистка не трогает никогда. По одному пути в строке."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        body.Children.Add(box);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Children = { ok, cancel } });
        win.Content = body;
        if (win.ShowDialog() != true) return;
        Exclusions.Save(box.Text.Split('\n'));
        _ = Scan(false);
    }

    private void SetBusy(bool busy, string caption)
    {
        _busy = busy;
        Bar.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        CleanButton.IsEnabled = !busy;
        RescanButton.IsEnabled = !busy;
        if (busy) { TotalCaption.Text = caption; TotalText.Text = "…"; }
    }

    private async Task Scan(bool delete)
    {
        if (_busy) return;
        _scannedOnce = true;
        SetBusy(true, delete ? "Очистка…" : "Анализ…");
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            // план: развернуть шаблоны и убрать пересечения (одни файлы — одна категория)
            await Task.Run(() => Cleaner.Plan(_items));
            var targets = delete ? _items.Where(i => i.On).ToList() : _items.ToList();
            Bar.IsIndeterminate = false;
            Bar.Maximum = Math.Max(1, targets.Count);
            Bar.Value = 0;

            if (!delete)
            {
                // подсчёт — параллельно, по 4 категории
                using var gate = new SemaphoreSlim(4);
                var tasks = targets.Select(async it =>
                {
                    await gate.WaitAsync(ct).ConfigureAwait(true);
                    try
                    {
                        it.Status = "";
                        var r = await Task.Run(() => Cleaner.Process(it, false, ct));
                        it.Found = r.Found;
                        it.Files = r.Files;
                        it.Scanned = true;
                        Bar.Value++;
                        StatusText.Text = "Анализ: " + it.Name;
                        foreach (var g in _groups) g.Changed();
                    }
                    finally { gate.Release(); }
                });
                try { await Task.WhenAll(tasks); } catch (OperationCanceledException) { }
                SetBusy(false, "");
                UpdateTotal();
                var last = Cleaner.LastCleanup();
                StatusText.Text = "Анализ завершён. Двойной щелчок по строке — список файлов." +
                                  (last is { } l ? $"  Последняя очистка: {Fmt.Date(l.when)}, {Fmt.Size(l.bytes)}." : "");
                _ready.TrySetResult();
                return;
            }

            SaveSelectionIfNeeded();
            if (RestorePoint.IsChecked == true && Safety.IsAdmin)
            {
                StatusText.Text = "Создание точки восстановления…";
                Bar.IsIndeterminate = true;
                var (ok, msg) = await Task.Run(Integration.CreateRestorePoint);
                Bar.IsIndeterminate = false;
                if (!ok && !Dialog.Confirm(Window.GetWindow(this), "Точку восстановления создать не удалось",
                                           msg + "\n\nВозможно, защита системы выключена. Продолжить очистку без неё?", "Продолжить"))
                {
                    SetBusy(false, "");
                    UpdateTotal();
                    StatusText.Text = "Очистка отменена.";
                    return;
                }
            }
            // удаление — последовательно, чтобы диск не захлёбывался
            bool schedule = RebootLocked.IsChecked == true;
            long removedTotal = 0, lockedTotal = 0;
            int scheduledTotal = 0;
            long freeBefore = FreeOnSystem();
            var parts = new List<(string, long)>();
            var results = new List<(CleanItem it, Cleaner.Result r)>();
            foreach (var it in targets)
            {
                if (ct.IsCancellationRequested) break;
                StatusText.Text = "Очистка: " + it.Name;
                var prog = new Progress<string>(m => StatusText.Text = $"{it.Name}: {Loc.T(m)}");
                var r = await Task.Run(() => Cleaner.Process(it, true, ct, schedule, ((IProgress<string>)prog).Report));
                results.Add((it, r));
                removedTotal += r.Removed;
                lockedTotal += r.LockedBytes;
                scheduledTotal += r.Scheduled;
                parts.Add((it.Name, r.Removed));
                long left = Math.Max(0, r.Found - r.Removed);
                it.Found = left;
                it.Files = 0;
                it.Status = r.Note.Length > 0 && it.IsAction ? Loc.T(r.Note)
                          : r.Locked == 0 ? (r.Removed > 0 ? $"удалено {Fmt.Size(r.Removed)}" : "")
                          : r.Scheduled > 0 ? $"удалено {Fmt.Size(r.Removed)}, ещё {r.Scheduled} файлов — при перезагрузке"
                          : $"удалено {Fmt.Size(r.Removed)}, занято: {r.Locked} ({Fmt.Size(r.LockedBytes)})";
                Bar.Value++;
                foreach (var g in _groups) g.Changed();
            }
            SetBusy(false, "");
            UpdateTotal();
            Cleaner.LogCleanup(removedTotal, parts);
            long freeAfter = FreeOnSystem();
            var drive = Dirs.SystemDrive.TrimEnd('\\');
            StatusText.Text = $"Очищено {Fmt.Size(removedTotal)}. Свободно на {drive} {Fmt.Size(freeBefore)} → {Fmt.Size(freeAfter)}." +
                              (scheduledTotal > 0 ? $" {scheduledTotal} занятых файлов удалятся при перезагрузке."
                               : lockedTotal > (1L << 20) ? $" Занятые файлы ({Fmt.Size(lockedTotal)}) пропущены — закройте программы и повторите." : "");
            MainWindow.Instance?.RefreshDrives();
            CheckLowSpace();
            ShowSummary(results, removedTotal, freeBefore, freeAfter);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            try { File.AppendAllText(Path.Combine(Dirs.AppData, "errors.log"), $"{DateTime.Now:u} clean: {ex}\n\n"); } catch { }
            Dialog.Info(Window.GetWindow(this), "Ошибка", ex.Message);
        }
        finally
        {
            if (_busy) { SetBusy(false, ""); UpdateTotal(); }
            _ready.TrySetResult();
        }
    }

    public sealed record SummaryRow(string What, long Freed, int Locked, int Scheduled, string Note)
    {
        public string FreedText => Freed > 0 ? Fmt.Size(Freed) : "—";
        public string LockedText => Locked > 0 ? Fmt.Count(Locked) : "";
        public string ScheduledText => Scheduled > 0 ? Fmt.Count(Scheduled) : "";
    }

    /// <summary>Итоги: освобождено по группам, пропущенные занятые файлы, удаление при перезагрузке, сообщения действий.</summary>
    private void ShowSummary(List<(CleanItem it, Cleaner.Result r)> results, long removed, long freeBefore, long freeAfter)
    {
        if (results.Count == 0) return;
        var rows = results.Where(x => !x.it.IsAction).GroupBy(x => x.it.Group)
            .Select(g => new SummaryRow(g.Key, g.Sum(x => x.r.Removed), g.Sum(x => x.r.Locked), g.Sum(x => x.r.Scheduled),
                                        string.Join("; ", g.Where(x => x.r.Note.Length > 0).Select(x => $"{x.it.Name}: {Loc.T(x.r.Note)}"))))
            .Concat(results.Where(x => x.it.IsAction).Select(x => new SummaryRow(x.it.Name, x.r.Removed, 0, 0, Loc.T(x.r.Note))))
            .ToList();
        int locked = results.Sum(x => x.r.Locked), sched = results.Sum(x => x.r.Scheduled);
        ListWindow.Show(Window.GetWindow(this), "Итоги очистки",
            $"Освобождено {Fmt.Size(removed)}, свободно {Fmt.Size(freeBefore)} → {Fmt.Size(freeAfter)}. Пропущено занятых файлов: {Fmt.Count(locked - sched)}, удалятся при перезагрузке: {Fmt.Count(sched)}.",
            rows,
            new[] { new ListWindow.Column("Что", "What", 220), new ListWindow.Column("Освобождено", "FreedText", 100, true),
                    new ListWindow.Column("Занято", "LockedText", 70, true), new ListWindow.Column("При перезагрузке", "ScheduledText", 110, true),
                    new ListWindow.Column("Примечание", "Note") });
    }

    private async void Item_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext: CleanItem it }) return;
        if (it.Id == "recycle") { Shell.Open("shell:RecycleBinFolder"); return; }
        if (it.IsAction) { Dialog.Info(Window.GetWindow(this), it.Name, string.Join("\n\n", new[] { it.Note, it.Why, it.Warn }.Where(t => t.Length > 0))); return; }
        if (it.Id == "leftovers")
        {
            if (it.Roots.Count == 0) { StatusText.Text = "Остатков программ не найдено."; return; }
            StatusText.Text = "Сбор списка файлов…";
            var dirs = await Task.Run(() => it.Roots.Select(d => new PreviewRow(System.IO.Path.GetFileName(d), System.IO.Path.GetDirectoryName(d) ?? "",
                                                                                 Walk.Size(d), Directory.GetLastWriteTime(d))).ToList());
            StatusText.Text = "";
            ListWindow.Show(Window.GetWindow(this), it.Name,
                "Папки переместятся в корзину. Нужные добавьте в «Исключения».", dirs,
                new[] { new ListWindow.Column("Папка", "Name"), new ListWindow.Column("Где", "Folder"),
                        new ListWindow.Column("Изменён", "DateText", 100), new ListWindow.Column("Размер", "SizeText", 80, true) },
                "Открыть папку", o => { if (o is PreviewRow r) Shell.Open(System.IO.Path.Combine(r.Folder, r.Name)); });
            return;
        }
        if (it.Roots.Count == 0) { StatusText.Text = $"{it.Name}: папок не найдено."; return; }
        StatusText.Text = "Сбор списка файлов…";
        var files = await Task.Run(() => Cleaner.Preview(it));
        StatusText.Text = "";
        var rows = files.Select(f => new PreviewRow(f.Name, f.DirectoryName ?? "", f.Length, f.LastWriteTime)).ToList();
        ListWindow.Show(Window.GetWindow(this), it.Name,
            $"Показаны {rows.Count} самых крупных из {Fmt.Count(it.Files)} файлов. Папки: {string.Join(", ", it.Roots.Take(3))}{(it.Roots.Count > 3 ? "…" : "")}",
            rows,
            new[] { new ListWindow.Column("Файл", "Name"), new ListWindow.Column("Папка", "Folder"),
                    new ListWindow.Column("Изменён", "DateText", 100), new ListWindow.Column("Размер", "SizeText", 80, true) },
            "Открыть папку", o => { if (o is PreviewRow r) Shell.Reveal(System.IO.Path.Combine(r.Folder, r.Name)); else Shell.Open(it.Roots[0]); });
    }

    public sealed record PreviewRow(string Name, string Folder, long Size, DateTime Modified)
    {
        public string SizeText => Fmt.Size(Size);
        public string DateText => Fmt.Date(Modified);
    }

    private static long FreeOnSystem()
    {
        try { return new DriveInfo(Dirs.SystemDrive).AvailableFreeSpace; } catch { return 0; }
    }

    private void Rescan_Click(object sender, RoutedEventArgs e) => _ = Scan(false);

    private void Clean_Click(object sender, RoutedEventArgs e)
    {
        var sel = _items.Where(i => i.On).ToList();
        if (sel.Count == 0) return;
        long total = sel.Sum(i => i.Found);
        var lines = string.Join("\n", sel.Select(i => $"{i.Group} / {i.Name}: {i.SizeText}"));
        bool recycle = sel.Any(i => i.Id == "recycle");
        var warns = sel.Where(i => i.Warn.Length > 0).Select(i => $"• {i.Name}: {i.Warn}").ToList();
        if (sel.Any(i => i.NeedsAdmin && !Safety.IsAdmin)) warns.Add(Loc.T("Пункты, которым нужны права администратора, будут пропущены."));
        var note = recycle
            ? "\n\nВнимание: корзина очищается безвозвратно."
            : "\n\nЛичные файлы не затрагиваются.";
        if (warns.Count > 0) note += "\n\n" + string.Join("\n", warns);
        if (!Dialog.Confirm(Window.GetWindow(this), $"Удалить {Fmt.Size(total)}?", lines + note, "Очистить", danger: recycle || warns.Count > 0)) return;
        _ = Scan(true);
    }
}
