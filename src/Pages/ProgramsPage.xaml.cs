using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Metla.Core;

namespace Metla.Pages;

public partial class ProgramsPage : UserControl, IPage, IRefreshable
{
    private List<InstalledProgram> _all = new();
    private ListCollectionView? _view;
    private int _filter = 90;
    private bool _loading, _loaded;
    private readonly TaskCompletionSource _ready = new();

    public Task Ready => _ready.Task;

    public ProgramsPage() => InitializeComponent();

    public void Shown()
    {
        if (!_loaded && !_loading) _ = Load();
    }

    private async Task Load()
    {
        _loading = true;
        Bar.Visibility = Visibility.Visible;
        Bar.IsIndeterminate = true;
        InfoText.Text = "Чтение реестра и истории запусков…";
        try
        {
            var progress = new Progress<(int i, int n, string name)>(p =>
            {
                Bar.IsIndeterminate = false;
                Bar.Maximum = Math.Max(1, p.n);
                Bar.Value = p.i;
                InfoText.Text = $"Поиск запусков: {p.name}";
            });
            var (list, stats) = await Task.Run(() =>
            {
                var l = Programs.List();
                var s = Programs.FillLastUsed(l, progress);
                return (l, s);
            });
            _all = list;
            _view = new ListCollectionView(_all) { Filter = Matches };
            _view.SortDescriptions.Add(new SortDescription(nameof(InstalledProgram.SortDays), ListSortDirection.Descending));
            Grid.ItemsSource = _view;
            _loaded = true;
            SourcesText.Text = Sources(stats);
            UpdateInfo();
            _ready.TrySetResult();

            BuildDriveChips();
            // размеры: игры Steam — из манифестов, остальное — параллельный подсчёт папок (одна папка — один подсчёт).
            // EstimatedSize из реестра часто устаревший — у программы со своей папкой берём реальный размер папки
            var steamSized = new HashSet<InstalledProgram>();
            foreach (var p in _all.Where(p => p.RegKey.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase)))
                if (Programs.SteamSizes.TryGetValue(p.RegKey[10..].Trim(), out var ss)) { p.Size = ss; steamSized.Add(p); }
            var missing = _all.Where(p => p.FolderKey != null && !steamSized.Contains(p) && (p.Size == 0 || !p.SharedFolder))
                              .GroupBy(p => p.FolderKey!).ToList();
            Bar.IsIndeterminate = false;
            Bar.Maximum = Math.Max(1, missing.Count);
            Bar.Value = 0;
            int done = 0;
            using var gate = new SemaphoreSlim(3);
            var tasks = missing.Select(async g =>
            {
                await gate.WaitAsync();
                try
                {
                    var skip = stats.Nested.TryGetValue(g.Key, out var n) ? n : new List<string>();
                    var folder = g.First().Folder!;
                    long size = await Task.Run(() => Walk.Size(folder, skip));
                    if (size > 0) foreach (var p in g) p.Size = size;
                }
                finally
                {
                    gate.Release();
                    done++;
                    Bar.Value = done;
                    InfoText.Text = $"Подсчёт размеров папок: {done} / {missing.Count}";
                }
            });
            await Task.WhenAll(tasks);
            UpdateInfo();
        }
        catch (Exception ex)
        {
            InfoText.Text = "Ошибка чтения списка программ: " + ex.Message;
        }
        finally
        {
            _loading = false;
            Bar.Visibility = Visibility.Hidden;
        }
    }

    private static string Sources(UsageStats s)
    {
        var parts = new List<string> { $"Steam ({s.Steam})", $"история Windows ({s.UserAssist})" };
        if (s.Bam > 0) parts.Add($"BAM ({s.Bam})");
        parts.Add(s.Prefetch > 0 ? $"Prefetch ({s.Prefetch})" : "Prefetch (нужны права администратора)");
        if (s.ATime) parts.Add("время доступа к файлам" + (s.ATimeIgnored > 0 ? $", отброшено искажённых: {s.ATimeIgnored}" : ""));
        return "Источники: " + string.Join(", ", parts);
    }

    private string _drive = "";

    private void BuildDriveChips()
    {
        DriveChips.Children.Clear();
        var drives = _all.Select(p => p.Drive).Where(d => d != "—").Distinct().OrderBy(d => d).ToList();
        void Add(string label, string tag, bool check)
        {
            var rb = new RadioButton { Style = (Style)FindResource("Chip"), Content = label, Tag = tag, GroupName = "pdrive", IsChecked = check };
            rb.Checked += (s, _) => { _drive = (string)((RadioButton)s).Tag; Refresh(); };
            DriveChips.Children.Add(rb);
        }
        Add("все", "", _drive == "");
        foreach (var d in drives)
        {
            Add($"{d} ({_all.Count(p => p.Drive == d)})", d, _drive == d);
        }
        if (_all.Any(p => p.Drive == "—")) Add("папка неизвестна", "—", _drive == "—");
        Loc.Apply(DriveChips);
    }

    private bool Matches(object o)
    {
        if (o is not InstalledProgram p) return false;
        if (_drive.Length > 0 && p.Drive != _drive) return false;
        if (p.IsComponent && ShowComponents.IsChecked != true) return false;
        var q = Search.Text.Trim();
        if (q.Length > 0 && !p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) && !p.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase))
            return false;
        if (_filter == 0) return true;
        if (_filter == -1) return p.Days == null;
        // недавно установленные не считаем заброшенными
        if (p.Installed is { } inst && (DateTime.Now - inst).TotalDays < _filter) return false;
        return p.Days is { } d && d >= _filter;
    }

    private void UpdateInfo()
    {
        if (_view == null) return;
        var shown = _view.Cast<InstalledProgram>().ToList();
        long total = shown.GroupBy(p => p.FolderKey ?? p.Name).Sum(g => g.First().Size);
        InfoText.Text = $"Показано: {shown.Count} из {_all.Count}, размер ≈ {Fmt.Size(total)}";
    }

    private void Refresh()
    {
        _view?.Refresh();
        UpdateInfo();
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string t }) _filter = int.Parse(t);
        if (IsLoaded) Refresh();
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e) => Refresh();
    private void ShowComponents_Click(object sender, RoutedEventArgs e) => Refresh();

    public void RefreshPage() => Reload_Click(this, new RoutedEventArgs());

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (!_loading) { _loaded = false; _ = Load(); }
    }

    private void Grid_DoubleClick(object sender, MouseButtonEventArgs e) => OpenFolder_Click(sender, e);

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is not InstalledProgram p) return;
        if (p.Folder != null && Directory.Exists(p.Folder)) Shell.Open(p.Folder);
        else Dialog.Info(Window.GetWindow(this), p.Name, "Программа не сообщила, где она установлена.");
    }

    private bool _uninstalling;

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var w = Window.GetWindow(this);
        var sel = Grid.SelectedItems.OfType<InstalledProgram>().ToList();
        if (sel.Count == 0) { MainWindow.Status("Выберите программу в списке."); return; }
        if (_uninstalling) { MainWindow.Status("Дождитесь окончания удаления."); return; }
        string text;
        if (sel.Count == 1)
        {
            var p = sel[0];
            text = $"Последний запуск: {Fmt.DaysAgo(p.Days)}.\nРазмер: {(p.Size > 0 ? Fmt.Size(p.Size) : "неизвестен")}.\nПапка: {p.Folder ?? "—"}";
        }
        else text = string.Join("\n", sel.Take(12).Select(p => $"• {p.Name}" + (p.Size > 0 ? $" ({Fmt.Size(p.Size)})" : ""))) +
                    (sel.Count > 12 ? $"\n…и ещё {sel.Count - 12}" : "");
        if (sel.Any(p => p.IsComponent))
            text += "\n\nСреди выбранного есть библиотеки или драйверы. Ими пользуются другие программы и игры (например, Visual C++ и Java нужны играм и Minecraft). Удаляйте, только если точно знаете зачем.";
        text += sel.Count == 1 ? "\n\nЗапустится деинсталлятор самой программы — дальше следуйте его шагам."
                               : "\n\nДеинсталляторы запустятся по очереди: следующий — после того, как закроется предыдущий.";
        var title = sel.Count == 1 ? $"Удалить {sel[0].Name}?" : $"Удалить {sel.Count} {Fmt.Plural(sel.Count, "программу", "программы", "программ")}?";
        if (!Dialog.Confirm(w, title, text, "Удалить", danger: true)) return;
        _uninstalling = true;
        var removed = new List<InstalledProgram>();
        var failed = new List<string>();
        try
        {
            for (int i = 0; i < sel.Count; i++)
            {
                var p = sel[i];
                MainWindow.Status(sel.Count > 1 ? $"Удаление {i + 1} из {sel.Count}: {p.Name}" : $"Запущен деинсталлятор: {p.Name}");
                try
                {
                    if (!await Task.Run(() => Programs.RunUninstaller(p.Uninstall, wait: true))) { failed.Add(p.Name); continue; }
                }
                catch (Exception ex) { failed.Add($"{p.Name} — {ex.Message}"); continue; }
                if (!await Task.Run(() => Programs.StillInstalled(p))) removed.Add(p);
                else failed.Add(p.Name);
            }
        }
        finally { _uninstalling = false; }
        MainWindow.Status($"Удалено программ: {removed.Count} из {sel.Count}.");
        if (failed.Count > 0 && sel.Count > 1)
            Dialog.Info(w, "Не всё удалено", "Остались установленными или удаление отменено:\n\n" + string.Join("\n", failed.Take(15)) +
                                            "\n\nПопробуйте удалить их через «Параметры → Приложения».");
        if (removed.Count > 0 && Dialog.Confirm(w, "Поискать остатки?", "После удаления часто остаются папки с настройками и ключи реестра. Показать, что осталось?", "Показать", cancel: "Не надо"))
            await ShowLeftovers(removed);
        foreach (var p in removed) _all.Remove(p);
        Refresh();
    }

    private async void Leftovers_Click(object sender, RoutedEventArgs e)
    {
        if (Grid.SelectedItem is not InstalledProgram p) { MainWindow.Status("Выберите программу в списке."); return; }
        if (await Task.Run(() => Programs.StillInstalled(p)))
        {
            Dialog.Info(Window.GetWindow(this), p.Name, "Программа ещё установлена. Сначала удалите её — иначе можно повредить рабочую программу.");
            return;
        }
        await ShowLeftovers(new List<InstalledProgram> { p });
    }

    private async Task ShowLeftovers(List<InstalledProgram> removed)
    {
        var w = Window.GetWindow(this);
        MainWindow.Status("Поиск остатков…");
        var rest = _all.Except(removed).ToList();
        var found = await Task.Run(() => removed.SelectMany(p => Programs.Leftovers(p, rest)).ToList());
        MainWindow.Status("");
        if (found.Count == 0) { Dialog.Info(w, "Остатков не найдено", "Папок и ключей реестра с именем программы не осталось."); return; }
        var items = new System.Collections.ObjectModel.ObservableCollection<Leftover>(found);
        ListWindow.Show(w, "Остатки после удаления",
            $"Найдено: {found.Count}. Папки удаляются в корзину, ключи реестра — с копией в папке Метлы. Проверьте каждый пункт перед удалением.",
            items, new[]
            {
                new ListWindow.Column("Что", "KindText", 60), new ListWindow.Column("Путь", "Path"),
                new ListWindow.Column("Размер", "SizeText", 80, true), new ListWindow.Column("Примечание", "NoteText", 200),
            }, "Удалить выбранное", o =>
            {
                if (o is not Leftover l) return;
                if (!l.CanDelete) { Dialog.Info(w, "Не удаляется", l.NoteText); return; }
                if (!Dialog.Confirm(w, "Удалить?", l.Path + (l.Kind == "папка" ? "\n\nПапка попадёт в корзину." : "\n\nКопия раздела сохранится в папке Метлы (registry-backup)."), "Удалить", danger: true)) return;
                try { Programs.RemoveLeftover(l); items.Remove(l); MainWindow.Instance?.RefreshDrives(); }
                catch (Exception ex) { Dialog.Info(w, "Не получилось", ex.Message); }
            });
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_view == null) return;
        var rows = _view.Cast<InstalledProgram>().Select(p => new[]
        {
            p.Name, p.Version, p.Publisher, p.Drive, p.Folder ?? "", p.LastUsed?.ToString("yyyy-MM-dd") ?? "", p.Days?.ToString() ?? "",
            p.Size > 0 ? (p.Size / 1048576).ToString() : "", p.Installed?.ToString("yyyy-MM-dd") ?? "", p.Source,
        });
        var file = Csv.Save(Window.GetWindow(this), "Программы.csv",
            new[] { "Программа", "Версия", "Издатель", "Диск", "Папка", "Последний запуск", "Дней", "Размер, МБ", "Установлена", "Источник даты" }, rows);
        if (file != null) MainWindow.Status("Сохранено: " + file);
    }
}
