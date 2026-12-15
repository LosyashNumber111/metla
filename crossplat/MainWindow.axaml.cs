using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Metla.Core;

namespace Metla;

public partial class MainWindow : Window
{
    // METLA_PREVIEW_OS=mac|linux — показать список другой ОС (только для --smoke/--snap; очистка на Windows всё равно заблокирована)
    private static readonly bool Preview = Program.Smoke || Program.SnapDir != null;
    private readonly List<CleanItem> _items = Cleaner.Categories(Preview && Plat.Current == Os.Other
        ? (Environment.GetEnvironmentVariable("METLA_PREVIEW_OS") == "linux" ? Os.Linux : Os.Mac) : Plat.Current);
    private readonly List<CleanGroup> _groups;
    private CancellationTokenSource? _cts;
    private DirNode? _diskNode;
    private List<List<FileRow>> _dupGroups = new();

    public const string Site = "https://metla-cleaners.web.app";
    public const string Donate = "https://dalink.to/dokkitheone";

    public MainWindow()
    {
        InitializeComponent();
        Cleaner.LoadSelection(_items);
        // как в Windows-версии: заголовок группы с общим флажком, под ним категории
        _groups = _items.GroupBy(c => c.Group).Select(g => new CleanGroup { Name = g.Key, Items = g.ToList() }).ToList();
        CleanList.ItemsSource = _groups.SelectMany(g => new object[] { g }.Concat(g.Items)).ToList();
        foreach (var g in _groups)
            foreach (var c in g.Items)
                c.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is not (nameof(CleanItem.On) or nameof(CleanItem.Found))) return;
                    g.Refresh();
                    UpdateCleanSummary();
                };
        UpdateCleanSummary();
        DiskRoot.Text = Plat.Home;
        DupRoot.Text = Plat.Home;
        (Settings.Current.DupKeep == "oldest" ? DupOldest : DupNewest).IsChecked = true;
        ShowLang(Loc.En);
        ExclList.ItemsSource = Settings.Current.Exclusions.ToList();
        DisabledList.ItemsSource = Guard.DisabledList();
        if (Guard.ClamScan == null) { ClamBtn.IsEnabled = false; ClamMenu.IsEnabled = false; ClamHint.Text = Loc.T(Guard.ClamHint); }
        else ClamHint.Text = Loc.T("ClamAV найден: ") + Guard.ClamScan;
        var ver = typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
        AboutTitle.Text = $"{Loc.T("Метла")} {ver}";
        About.Text = $"{Loc.T("Бесплатная очистка диска и проверка автозагрузки для macOS и Linux.")}\n{Site}";
        AboutFooter.Text = $"{Loc.T("Метла")} {ver}. {Loc.T("Удаляются только кэши, журналы и Корзина — документы, пароли, cookies и история не затрагиваются.")}";
        ModeText.Text = Loc.T(Plat.IsRoot ? "режим root" : "обычный режим");
        RefreshDrives();
        Loc.Apply(this);
        if (Plat.Current == Os.Other && !Preview)
            Status.Text = Loc.T("Эта сборка рассчитана на macOS и Linux. Для Windows есть отдельная Метла.");
        Opened += (_, _) =>
        {
            if (Program.SnapDir != null) Dispatcher.UIThread.Post(SnapRun, DispatcherPriority.Background);
            else if (Program.Smoke) Dispatcher.UIThread.Post(SmokeRun, DispatcherPriority.Background);
        };
        Closing += (_, _) => Cleaner.SaveSelection(_items);
    }

    /// <summary>--snap &lt;dir&gt;: каждая вкладка в светлой и тёмной теме в PNG — для сравнения с Windows-версией (Metla.exe --snap).</summary>
    private async void SnapRun()
    {
        try
        {
            var dir = Program.SnapDir!;
            Directory.CreateDirectory(dir);
            var root = Environment.GetEnvironmentVariable("METLA_SNAP_ROOT") ?? Plat.J(Plat.Home, "Documents");
            DiskRoot.Text = DupRoot.Text = root;
            await Task.Run(() => Cleaner.Plan(_items));
            foreach (var c in _items) { var r = await Task.Run(() => Cleaner.Count(c)); c.Found = r.Found; c.Files = r.Files; }
            if (Directory.Exists(root))
            {
                ShowDisk(await Task.Run(() => DiskAnalyzer.Build(root, null, default)));
                OnDupScan(null, new RoutedEventArgs());
                await Task.Delay(100);
                while (Busy.IsVisible) await Task.Delay(100); // новая операция отменяет текущую — ждём
            }
            OnSecScan(null, new RoutedEventArgs());
            await Task.Delay(100);
            while (Busy.IsVisible) await Task.Delay(100);
            Say("Готово");
            string[] names = { "clean", "analyze", "dups", "bigold", "protect", "net", "settings" };
            foreach (var variant in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
            {
                Avalonia.Application.Current!.RequestedThemeVariant = variant;
                for (int i = 0; i < Tabs.ItemCount; i++)
                {
                    Tabs.SelectedIndex = i;
                    await Task.Delay(300);
                    var size = new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height);
                    using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(size);
                    bmp.Render(this);
                    bmp.Save(Path.Combine(dir, $"{names[Math.Min(i, names.Length - 1)]}-{(variant == Avalonia.Styling.ThemeVariant.Dark ? "dark" : "light")}.png"));
                }
            }
            Console.WriteLine("SNAP OK " + dir);
        }
        catch (Exception e) { Console.WriteLine("SNAP FAIL " + e); Program.ExitCode = 1; }
        Close();
    }

    private void RefreshDrives()
    {
        DrivesPanel.Children.Clear();
        IEnumerable<DriveInfo> drives;
        try
        {
            var all = DriveInfo.GetDrives().Where(d => { try { return d.IsReady && d.TotalSize > 0; } catch { return false; } }).ToList();
            drives = Plat.Current == Os.Other ? all.Where(d => d.DriveType == DriveType.Fixed)
                : all.Where(d => d.Name == "/" || (Plat.Linux && d.Name == "/home"));
        }
        catch { return; }
        foreach (var d in drives)
        {
            var label = Plat.Current == Os.Other ? d.Name.TrimEnd('\\') : d.Name;
            var tb = new TextBlock { Text = $"{label} {Fmt.Size(d.AvailableFreeSpace)}", Margin = new Avalonia.Thickness(0, 0, 14, 0) };
            tb.Classes.Add("muted");
            ToolTip.SetTip(tb, $"{Loc.T("Свободно")} {Fmt.Size(d.AvailableFreeSpace)} {Loc.T("из")} {Fmt.Size(d.TotalSize)}");
            DrivesPanel.Children.Add(tb);
        }
    }

    private void OnRefreshDrives(object? s, RoutedEventArgs e) => RefreshDrives();
    private void OnExit(object? s, RoutedEventArgs e) => Close();
    private void OnDataFolder(object? s, RoutedEventArgs e) { Directory.CreateDirectory(Plat.Data); Plat.Reveal(Plat.Data); }
    private void OnAbout(object? s, RoutedEventArgs e) => Tabs.SelectedIndex = Tabs.ItemCount - 1;

    /// <summary>--smoke: открыть все вкладки и закрыться (проверка, что XAML и привязки живы после сборки).</summary>
    private async void SmokeRun()
    {
        try
        {
            Cleaner.Plan(_items);
            foreach (var c in _items) c.Found = Cleaner.Count(c).Found;
            var shots = Environment.GetEnvironmentVariable("METLA_SHOTS");
            for (int i = 0; i < Tabs.ItemCount; i++)
            {
                Tabs.SelectedIndex = i;
                await Task.Delay(400);
                if (shots == null) continue;
                // shortcut: снимок только для ручной проверки вида, в сборку не влияет
                using var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize((int)Bounds.Width, (int)Bounds.Height));
                bmp.Render(this);
                bmp.Save(Path.Combine(shots, $"tab{i}.png"));
            }
            Console.WriteLine($"SMOKE OK tabs={Tabs.ItemCount} categories={_items.Count}");
            Program.ExitCode = 0;
        }
        catch (Exception e) { Console.WriteLine("SMOKE FAIL " + e); Program.ExitCode = 1; }
        Close();
    }

    // ── Общие помощники

    private void Say(string text) => Status.Text = Loc.T(text);

    private async Task Work(string text, Func<CancellationToken, IProgress<string>, Task> body)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        Busy.IsVisible = CancelBtn.IsVisible = true;
        Say(text);
        var progress = new Progress<string>(s => Status.Text = s);
        try { await body(cts.Token, progress); }
        catch (Exception e) { Say(Loc.T("Ошибка: ") + e.Message); }
        finally
        {
            if (_cts == cts) { Busy.IsVisible = CancelBtn.IsVisible = false; _cts = null; }
        }
    }

    private void OnCancel(object? s, RoutedEventArgs e) { _cts?.Cancel(); Say("Отменено."); }

    private Task<bool> Confirm(string text, string ok = "Продолжить") => Dialogs.Confirm(this, Loc.T(text), Loc.T(ok));

    private async void OnPickFolder(object? s, RoutedEventArgs e)
    {
        var box = (s as Button)?.Tag as string == "DupRoot" ? DupRoot : DiskRoot;
        var path = await PickFolder();
        if (path != null) box.Text = path;
    }

    private async Task<string?> PickFolder()
    {
        try
        {
            var res = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, Title = Loc.T("Выберите папку") });
            return res.Count > 0 ? res[0].TryGetLocalPath() : null;
        }
        catch (Exception x) { Say(Loc.T("Не удалось открыть окно выбора папки: ") + x.Message); return null; } // нет портала, D-Bus или GTK
    }

    /// <summary>Перемещает файлы в Корзину после подтверждения; возвращает перемещённые.</summary>
    private async Task<List<FileRow>> TrashRows(List<FileRow> rows)
    {
        var allowed = rows.Where(r => Safety.TrashAllowed(r.Path)).ToList();
        if (allowed.Count == 0) { Say(rows.Count == 0 ? "Ничего не выбрано." : "Эти папки защищены — Метла не будет их удалять."); return new(); }
        var size = allowed.Sum(r => r.Size);
        var skipped = rows.Count - allowed.Count;
        var text = $"{Loc.T("Переместить в Корзину")}: {allowed.Count} ({Fmt.Size(size)})?"
                   + (allowed.Count <= 5 ? "\n\n" + string.Join("\n", allowed.Select(r => r.Path)) : "")
                   + (skipped > 0 ? $"\n\n{Loc.T("Защищённые пропущены")}: {skipped}" : "");
        if (!await Dialogs.Confirm(this, text, Loc.T("В Корзину"))) return new();
        var done = new List<FileRow>();
        string? err = null;
        await Work("Перемещение в Корзину…", (ct, p) => Task.Run(() =>
        {
            foreach (var r in allowed)
            {
                if (ct.IsCancellationRequested) break;
                var e = Trash.Move(r.Path);
                if (e == null) done.Add(r); else err = e;
            }
        }));
        Say($"{Loc.T("В Корзине")}: {done.Count} ({Fmt.Size(done.Sum(r => r.Size))})" + (err != null ? $". {Loc.T("Ошибка")}: {err}" : ""));
        return done;
    }

    // ── Очистка

    private void OnPreset(object? s, RoutedEventArgs e)
    {
        Cleaner.ApplyPreset(_items, (s as Button)?.Tag as string ?? "none");
        UpdateCleanSummary();
    }

    private void UpdateCleanSummary()
    {
        var sel = _items.Where(c => c.On).ToList();
        CleanSummary.Text = sel.Count == 0 || sel.Any(c => c.Found < 0) ? "—" :Fmt.Size(sel.Where(c => c.Found > 0).Sum(c => c.Found));
    }

    private async void OnCleanScan(object? s, RoutedEventArgs e) => await CleanScan();

    private async Task CleanScan()
    {
        await Work("Анализ…", async (ct, p) =>
        {
            foreach (var c in _items) { c.Found = -1; c.Status = ""; }
            await Task.Run(() => Cleaner.Plan(_items), ct);
            foreach (var c in _items)
            {
                if (ct.IsCancellationRequested) break;
                c.RaiseRoots();
                ((IProgress<string>)p).Report(Loc.T("Анализ: ") + c.Name);
                var r = await Task.Run(() => Cleaner.Count(c, ct), ct);
                c.Found = r.Found;
                c.Files = r.Files;
                if (c.Command != null && c.Command() == null) c.Status = Loc.T("недоступно на этой системе");
            }
            UpdateCleanSummary();
            Say(Loc.T("Анализ завершён. Двойной щелчок по строке — список файлов."));
        });
    }

    private async void OnCleanPreview(object? s, Avalonia.Input.TappedEventArgs e)
    {
        if (CleanList.SelectedItem is not CleanItem c || e.Source is CheckBox) return;
        if (c.Roots.Count == 0) Cleaner.Plan(_items);
        var files = await Task.Run(() => Cleaner.Preview(c));
        await Dialogs.List(this, c.Name, c.RootsTip, files.Select(f => $"{Fmt.Size(f.Length),10}   {f.FullName}").ToList());
    }

    private async void OnClean(object? s, RoutedEventArgs e)
    {
        if (Plat.Current == Os.Other) { Say("Эта сборка рассчитана на macOS и Linux. Для Windows есть отдельная Метла."); return; }
        if (_items.Any(c => c.Found < 0)) await CleanScan();
        var sel = _items.Where(c => c.On).ToList();
        var admin = sel.Where(c => c.Admin).ToList();
        if (admin.Count > 0 && AllowAdmin.IsChecked != true)
        {
            foreach (var c in admin) c.Status = Loc.T("пропущено: включите пункты администратора");
            sel = sel.Except(admin).ToList();
            admin.Clear();
        }
        if (sel.Count == 0) { Say("Ничего не выбрано."); return; }
        bool permanent = Permanent.IsChecked == true;
        var lines = new List<string>
        {
            $"{Loc.T("Категорий")}: {sel.Count}, {Loc.T("примерно")} {Fmt.Size(sel.Where(c => c.Found > 0).Sum(c => c.Found))}.",
            permanent ? Loc.T("Кэши будут удалены безвозвратно, журналы — перемещены в Корзину.") : Loc.T("Файлы будут перемещены в Корзину."),
        };
        if (sel.Any(c => c.Kind == Kind.Trash)) lines.Add(Loc.T("Корзина будет очищена безвозвратно."));
        if (admin.Count > 0) lines.Add(Loc.T("Для пунктов администратора система запросит пароль: ") + string.Join(", ", admin.Select(c => c.Name)));
        if (!await Confirm(string.Join("\n\n", lines), "Очистить")) return;

        long total = 0;
        await Work("Очистка…", async (ct, p) =>
        {
            foreach (var c in sel.Except(admin))
            {
                if (ct.IsCancellationRequested) break;
                ((IProgress<string>)p).Report(Loc.T("Очистка: ") + c.Name);
                var r = await Task.Run(() => Cleaner.Clean(c, permanent, ct), ct);
                total += r.Removed;
                c.Status = r.Message.Length > 0 ? r.Message : $"{Loc.T("освобождено")} {Fmt.Size(r.Removed)}" + (r.Failed > 0 ? $", {Loc.T("не удалось")}: {r.Failed}" : "");
                var after = await Task.Run(() => Cleaner.Count(c, ct));
                c.Found = after.Found;
            }
            if (admin.Count > 0 && !ct.IsCancellationRequested)
            {
                var scripts = admin.Select(Cleaner.AdminScript).Where(x => x != null).ToList();
                if (scripts.Count > 0)
                {
                    var before = admin.Sum(c => Math.Max(0, c.Found));
                    var (code, outp) = await Task.Run(() => Plat.RunAdmin(string.Join("; ", scripts)));
                    foreach (var c in admin)
                    {
                        var r = await Task.Run(() => Cleaner.Count(c));
                        c.Status = code == 0 ? $"{Loc.T("освобождено")} {Fmt.Size(Math.Max(0, c.Found - r.Found))}" : Loc.T("отменено или ошибка");
                        c.Found = r.Found;
                    }
                    total += Math.Max(0, before - admin.Sum(c => Math.Max(0, c.Found)));
                }
            }
            UpdateCleanSummary();
            Say($"{Loc.T("Готово. Освобождено")} {Fmt.Size(total)}" + (permanent ? "." : $". {Loc.T("Чтобы освободить место окончательно, очистите Корзину.")}"));
        });
        Cleaner.SaveSelection(_items);
    }

    // ── Анализ диска

    private async void OnDiskScan(object? s, RoutedEventArgs e)
    {
        var root = DiskRoot.Text?.Trim() ?? "";
        if (!Directory.Exists(root)) { Say("Папка не найдена."); return; }
        await Work(Loc.T("Сканирование…"), async (ct, p) =>
        {
            var node = await Task.Run(() => DiskAnalyzer.Build(root, p, ct), ct);
            if (ct.IsCancellationRequested) return;
            ShowDisk(node);
            Say($"{root}: {Fmt.Size(node.Size)}");
        });
    }

    private void ShowDisk(DirNode n)
    {
        _diskNode = n;
        DiskList.ItemsSource = DiskAnalyzer.Rows(n);
        DiskPath.Text = $"{n.Path}  ·  {Fmt.Size(n.Size)}";
    }

    private void OnDiskOpen(object? s, Avalonia.Input.TappedEventArgs e)
    {
        if (DiskList.SelectedItem is FileRow { Node: { } n }) ShowDisk(n);
    }

    private void OnDiskUp(object? s, RoutedEventArgs e)
    {
        if (_diskNode?.Parent is { } p) ShowDisk(p);
    }

    private void OnDiskReveal(object? s, RoutedEventArgs e)
    {
        if (DiskList.SelectedItem is FileRow r) Plat.Reveal(r.Path);
        else if (_diskNode != null) Plat.Reveal(_diskNode.Path);
    }

    private async void OnDiskTrash(object? s, RoutedEventArgs e)
    {
        if (DiskList.SelectedItem is not FileRow r || _diskNode == null) { Say("Выберите строку."); return; }
        var node = _diskNode;
        if ((await TrashRows(new() { r })).Count > 0) { DiskAnalyzer.Remove(node, r); ShowDisk(node); }
    }

    // ── Дубликаты

    private async void OnDupScan(object? s, RoutedEventArgs e)
    {
        var root = DupRoot.Text?.Trim() ?? "";
        if (!Directory.Exists(root)) { Say("Папка не найдена."); return; }
        long min = (long)((double.TryParse(DupMin.Text?.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mb) ? Math.Clamp(mb, 0, 100000) : 1) * 1024 * 1024);
        await Work(Loc.T("Поиск дубликатов…"), async (ct, p) =>
        {
            _dupGroups = await Task.Run(() => Duplicates.Find(root, Math.Max(1, min), p, ct), ct);
            Duplicates.Mark(_dupGroups, Settings.Current.DupKeep);
            ShowDups();
            var extra = _dupGroups.Sum(g => g.Skip(1).Sum(r => r.Size));
            DupSummary.Text = $"{Loc.T("Найдено групп")}: {_dupGroups.Count}, {Loc.T("лишние копии занимают")} {Fmt.Size(extra)}.";
            Say(DupSummary.Text);
        });
    }

    private void ShowDups() => DupList.ItemsSource = _dupGroups.SelectMany(g => new object[]
    {
        new GroupRow { Title = $"{g[0].Name}  —  {g.Count} {Loc.T("шт. по")} {Fmt.Size(g[0].Size)}, {Loc.T("лишнее")}: {Fmt.Size(g.Skip(1).Sum(r => r.Size))}" },
    }.Concat(g)).ToList();

    private void OnDupKeep(object? s, RoutedEventArgs e)
    {
        Settings.Current.DupKeep = (s as Control)?.Tag as string == "oldest" ? "oldest" : "newest";
        Settings.Save();
        Duplicates.Mark(_dupGroups, Settings.Current.DupKeep);
    }

    private void OnDupReveal(object? s, RoutedEventArgs e) { if (DupList.SelectedItem is FileRow r) Plat.Reveal(r.Path); }

    private async void OnDupTrash(object? s, RoutedEventArgs e)
    {
        // в каждой группе должна остаться хотя бы одна копия
        var marked = _dupGroups.SelectMany(g => g.All(r => r.Marked) ? g.Skip(1).Where(r => r.Marked) : g.Where(r => r.Marked)).ToList();
        var done = await TrashRows(marked);
        if (done.Count == 0) return;
        _dupGroups = _dupGroups.Select(g => g.Except(done).ToList()).Where(g => g.Count > 1).ToList();
        ShowDups();
    }

    // ── Большие и старые

    private async void OnBigScan(object? s, RoutedEventArgs e)
    {
        await Work(Loc.T("Поиск больших и старых файлов…"), async (ct, p) =>
        {
            var rows = await Task.Run(() => BigOld.Find(Plat.Home, p, ct), ct);
            BigList.ItemsSource = rows;
            BigSummary.Text = $"{Loc.T("Найдено")}: {rows.Count}, {Fmt.Size(rows.Sum(r => r.Size))}";
            Say(BigSummary.Text);
        });
    }

    private void OnBigReveal(object? s, RoutedEventArgs e) { if (BigList.SelectedItem is FileRow r) Plat.Reveal(r.Path); }

    private async void OnBigTrash(object? s, RoutedEventArgs e)
    {
        if (BigList.ItemsSource is not List<FileRow> rows) return;
        var done = await TrashRows(rows.Where(r => r.Marked).ToList());
        if (done.Count > 0) BigList.ItemsSource = rows.Except(done).ToList();
    }

    // ── Безопасность

    private async void OnSecScan(object? s, RoutedEventArgs e)
    {
        await Work(Loc.T("Проверка автозагрузки…"), async (ct, p) =>
        {
            var list = await Task.Run(() => Guard.Scan(p), ct);
            SecList.ItemsSource = list;
            int bad = list.Count(i => i.Level == 2), note = list.Count(i => i.Level == 1);
            Say($"{Loc.T("Проверено записей")}: {list.Count}. {Loc.T("Подозрительно")}: {bad}, {Loc.T("на заметку")}: {note}.");
        });
    }

    private void OnSecReveal(object? s, RoutedEventArgs e)
    {
        if (SecList.SelectedItem is SecItem { Path.Length: > 0 } it) Plat.Reveal(it.Path);
    }

    private async void OnSecDisable(object? s, RoutedEventArgs e)
    {
        if (SecList.SelectedItem is not SecItem it) { Say("Выберите строку."); return; }
        if (!it.CanDisable) { Say("Эту запись нельзя отключить отсюда — откройте её расположение."); return; }
        var text = $"{Loc.T("Отключить автозапуск")} «{it.Title}»?\n\n{it.Path}\n\n" + Loc.T("Файл будет перенесён в резервную папку Метлы, его можно вернуть.")
                   + (it.Admin ? "\n" + Loc.T("Система запросит пароль администратора.") : "");
        if (!await Confirm(text, "Отключить")) return;
        var err = await Task.Run(() => { try { return Guard.Disable(it); } catch (Exception x) { return x.Message; } });
        if (err != null) { Say(Loc.T("Не удалось: ") + err); return; }
        if (SecList.ItemsSource is List<SecItem> l) SecList.ItemsSource = l.Where(x => x != it).ToList();
        DisabledList.ItemsSource = Guard.DisabledList();
        Say("Отключено. Вернуть можно в списке «Отключённые записи».");
    }

    private async void OnRestore(object? s, RoutedEventArgs e)
    {
        if (DisabledList.SelectedItem is not Disabled d) { Say("Выберите строку."); return; }
        var err = await Task.Run(() => { try { return Guard.Restore(d); } catch (Exception x) { return x.Message; } });
        DisabledList.ItemsSource = Guard.DisabledList();
        Say(err == null ? "Возвращено." : Loc.T("Не удалось: ") + err);
    }

    private async void OnClam(object? s, RoutedEventArgs e)
    {
        if (Guard.ClamScan == null) { Say(Guard.ClamHint); return; }
        var folder = await PickFolder();
        if (folder == null) return;
        string result = "";
        await Work(Loc.T("ClamAV проверяет папку… это может занять много времени."), async (ct, p) => result = await Task.Run(() => Guard.Clam(folder, ct)));
        await Dialogs.List(this, "ClamAV", folder, result.Split('\n').ToList());
        Say(result.Split('\n')[0]);
    }

    // ── Сеть

    private async void OnNet(object? s, RoutedEventArgs e)
    {
        if (Plat.Current == Os.Other) { Say("Эта сборка рассчитана на macOS и Linux. Для Windows есть отдельная Метла."); return; }
        await Work(Loc.T("Сбор подключений…"), async (ct, p) =>
        {
            var list = await Task.Run(Guard.Connections, ct);
            NetList.ItemsSource = list;
            NetSummary.Text = $"{Loc.T("Подключений")}: {list.Count}, {Loc.T("отмечено")}: {list.Count(c => c.Level > 0)}";
            Say(NetSummary.Text);
        });
    }

    // ── Настройки

    private void ShowLang(bool en)
    {
        LangRu.IsChecked = !en;
        LangRuOpt.IsChecked = !en;
        LangEn.IsChecked = en;
        LangEnOpt.IsChecked = en;
    }

    private void OnLang(object? s, RoutedEventArgs e)
    {
        var lang = (s as Control)?.Tag as string == "en" ? "en" : "ru";
        ShowLang(lang == "en");
        Settings.Current.Language = lang;
        Settings.Save();
        if (lang != (Loc.En ? "en" : "ru"))
            Status.Text = LangNote.Text = lang == "en" ? "Restart Metla to apply." : "Перезапустите Метлу, чтобы применить.";
    }

    private async void OnExclAdd(object? s, RoutedEventArgs e)
    {
        var p = await PickFolder();
        if (p == null || Settings.Current.Exclusions.Contains(p)) return;
        Settings.Current.Exclusions.Add(p);
        Settings.Save();
        ExclList.ItemsSource = Settings.Current.Exclusions.ToList();
    }

    private void OnExclRemove(object? s, RoutedEventArgs e)
    {
        if (ExclList.SelectedItem is not string p) return;
        Settings.Current.Exclusions.Remove(p);
        Settings.Save();
        ExclList.ItemsSource = Settings.Current.Exclusions.ToList();
    }

    private void OnSite(object? s, RoutedEventArgs e) => Plat.OpenUrl(Site);
    private void OnDonate(object? s, RoutedEventArgs e) => Plat.OpenUrl(Donate);
}
