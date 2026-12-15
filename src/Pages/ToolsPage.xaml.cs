using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Metla.Core;

namespace Metla.Pages;

public partial class ToolsPage : UserControl, IPage
{
    public Task Ready => Task.CompletedTask;

    private Window? Owner => Window.GetWindow(this);

    public ToolsPage()
    {
        InitializeComponent();
        bool admin = Safety.IsAdmin;
        _ = Task.Run(SystemTools.RecordFreeSpace); // замеры для прогноза свободного места
        Row("Права администратора",
            admin ? "Программа запущена от администратора."
                  : "Нужны для очистки Windows\\Temp и кэша обновлений, а также для чтения Prefetch.",
            admin ? null : "Перезапустить", () => { if (Shell.RelaunchAsAdmin()) Application.Current.Shutdown(); }, primary: !admin);

        Section("Приватность и файлы");
        Row("Очистка следов", "Недавние документы, списки переходов, история «Выполнить» и адресной строки, недавние файлы Office, журнал действий, буфер обмена, кэш DNS. Перед очисткой видно, что найдено.",
            "Открыть…", () => _ = Privacy());
        Row("Шредер файлов", "Перезаписывает файл случайными данными 1–3 раза, переименовывает и удаляет — восстановить программами нельзя. Системные и защищённые пути не принимаются.",
            "Выбрать файлы…", Shredder);

        Section("Состояние компьютера");
        Row("Здоровье дисков", "Состояние SSD и HDD по данным Windows (Get-PhysicalDisk), температура, износ и ошибки (нужны права администратора), прогноз заполнения дисков.",
            "Проверить", () => _ = DiskHealth());
        if (SystemTools.HasBattery)
            Row("Отчёт о батарее", "powercfg /batteryreport: ёмкость при покупке и сейчас, износ, история зарядки. Откроется в браузере.",
                "Создать", () => _ = Battery());
        Row("Память", "Какие программы занимают оперативную память, сколько занято всего. Можно сжать память самой Метлы.",
            "Показать", () => _ = Memory());
        Row("Автозапуск: влияние", "Оценка, насколько каждая программа из автозагрузки замедляет включение компьютера: размер файла, подпись, известные «тяжёлые» программы.",
            "Оценить", () => _ = Startup());

        Section("Обслуживание");
        Row("Ярлык на рабочем столе", "Создаёт ярлык «Метла» на рабочем столе.", "Создать", () =>
        {
            try { Dialog.Info(Owner, "Ярлык готов", Shell.CreateDesktopShortcut()); }
            catch (Exception ex) { Dialog.Info(Owner, "Не получилось", ex.Message); }
        });
        // автоочистка по расписанию
        Button? auto = null;
        TextBlock? autoText = null;
        void SyncAuto(bool on)
        {
            if (auto != null) auto.Content = Loc.T("Настроить…");
            if (autoText != null) autoText.Text = on ? Describe(Integration.LoadSchedule()) : Loc.T("Выключена. Метла тихо очистит выбранные на вкладке «Очистка» категории (без корзины и Telegram). Результат — в истории очисток.");
        }
        auto = Row("Автоочистка по расписанию", "…", "Настроить…", () =>
        {
            ScheduleWindow();
            SyncAuto(Integration.AutoCleanScheduled());
        });
        autoText = ((auto!.Parent as Grid)!.Children[0] as StackPanel)!.Children[1] as TextBlock;
        _ = Task.Run(Integration.AutoCleanScheduled).ContinueWith(t => Dispatcher.Invoke(() => SyncAuto(t.Result)));

        Button? menu = null;
        void SyncMenu() { if (menu != null) menu.Content = Integration.ContextMenuInstalled() ? "Убрать" : "Добавить"; }
        menu = Row("«Проверить Метлой» в меню проводника",
            "Пункт в контекстном меню файлов и папок: щёлкните правой кнопкой — и Метла проверит выбранное на вирусы.",
            "…", () =>
            {
                try
                {
                    if (Integration.ContextMenuInstalled()) Integration.RemoveContextMenu(); else Integration.InstallContextMenu();
                }
                catch (Exception ex) { Dialog.Info(Owner, "Не получилось", ex.Message); }
                SyncMenu();
            });
        SyncMenu();

        Row("Точка восстановления", admin ? "Снимок системных файлов и реестра, к которому можно откатиться через «Восстановление системы»."
                                          : "Нужны права администратора. Можно включить автосоздание перед очисткой на вкладке «Очистка».",
            "Создать", async () =>
            {
                if (!admin) { Shell.RunElevated("powershell.exe", "-NoProfile -Command \"Checkpoint-Computer -Description 'Metla' -RestorePointType MODIFY_SETTINGS; pause\""); return; }
                MainWindow.Status("Создание точки восстановления…");
                var (ok, msg) = await Task.Run(Integration.CreateRestorePoint);
                MainWindow.Status(ok ? "Готово: " + msg : "Ошибка: " + msg);
                if (!ok) Dialog.Info(Owner, "Точка восстановления не создана", msg + "\n\nПроверьте, что защита системы включена: Панель управления → Система → Защита системы.");
            });
        Row("Точки восстановления", admin ? "Список созданных точек: дата и описание." : "Список созданных точек. Windows показывает его только администратору.",
            "Список", () => _ = RestorePoints());
        Row("История очисток", "Когда и сколько места освобождено — вручную и по расписанию.", "Открыть", () =>
        {
            var h = Cleaner.History();
            ListWindow.Show(Owner, "История очисток",
                h.Count == 0 ? "Очисток ещё не было." : $"Очисток: {h.Count}, всего освобождено {Fmt.Size(h.Sum(x => x.Bytes))}.", h,
                new[] { new ListWindow.Column("Дата", "WhenText", 120), new ListWindow.Column("Освобождено", "SizeText", 100, true),
                        new ListWindow.Column("Подробности", "Details") });
        });

        var hiber = Path.Combine(Dirs.SystemDrive, "hiberfil.sys");
        string hiberSize = "";
        try { if (File.Exists(hiber)) hiberSize = $" ({Fmt.Size(new FileInfo(hiber).Length)})"; } catch { }
        Row("Отключить гибернацию", $"Удаляет файл hiberfil.sys{hiberSize}. Пропадут режим «Гибернация» и быстрый запуск. Вернуть: powercfg -h on.",
            "Отключить", () =>
            {
                if (Dialog.Confirm(Owner, "Отключить гибернацию?", "Откроется окно Windows с запросом прав администратора.", "Отключить"))
                    Shell.RunElevated("powercfg.exe", "-h off");
            });
        Row("Очистка компонентов Windows", "DISM /StartComponentCleanup — удаляет старые версии системных файлов после обновлений. 5–20 минут.",
            "Запустить", () =>
            {
                if (Dialog.Confirm(Owner, "Запустить очистку компонентов?", "Команда: Dism /Online /Cleanup-Image /StartComponentCleanup", "Запустить"))
                    Shell.RunElevated("cmd.exe", "/k Dism.exe /Online /Cleanup-Image /StartComponentCleanup");
            });
        Row("Очистка диска Windows", "cleanmgr.exe. Для удаления Windows.old нажмите в ней «Очистить системные файлы».",
            "Открыть", () => Shell.Open("cleanmgr.exe"));
        Row("Приложения Windows", "Удаление программ и приложений из Microsoft Store.", "Открыть", () => Shell.Open("ms-settings:appsfeatures"));
        Row("Контроль памяти", "Автоматическая очистка временных файлов и корзины средствами Windows.", "Открыть", () => Shell.Open("ms-settings:storagesense"));
        Row("Безопасность Windows", "Настройки Защитника, журнал угроз, исключения.", "Открыть", () => Shell.Open("windowsdefender:"));
        Row("Папка Метлы", "Настройки, карантин, журнал ошибок, копия удалённых записей автозагрузки.", "Открыть", () =>
        {
            Directory.CreateDirectory(Dirs.AppData);
            Shell.Open(Dirs.AppData);
        });
        var ver = typeof(ToolsPage).Assembly.GetName().Version;
        AboutText.Text = $"Метла {ver?.Major}.{ver?.Minor}. Антивирусная проверка выполняется движком Защитника Windows через AMSI.";
    }

    public void Shown() { }

    // ── Очистка следов
    private async Task Privacy()
    {
        MainWindow.Status("Поиск следов…");
        var items = await Task.Run(SystemTools.PrivacyItems);
        var (win, body, buttons) = ToolWindow("Очистка следов", 560);
        body.Children.Add(Small("Удаляются только списки «недавнего» и журналы — сами документы и программы не трогаются. Ярлыки и записи удаляются без корзины."));
        foreach (var it in items)
        {
            var cb = new CheckBox { Margin = new Thickness(0, 8, 0, 0), DataContext = it };
            cb.SetBinding(CheckBox.IsCheckedProperty, new Binding(nameof(PrivacyItem.On)));
            var sp = new StackPanel();
            var head = new TextBlock { FontWeight = FontWeights.SemiBold };
            head.Inlines.Add(new System.Windows.Documents.Run(it.Name));
            var prev = new System.Windows.Documents.Run();
            prev.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Muted");
            prev.SetBinding(System.Windows.Documents.Run.TextProperty, new Binding(nameof(PrivacyItem.Preview)) { Mode = BindingMode.OneWay });
            head.Inlines.Add(new System.Windows.Documents.Run("  "));
            head.Inlines.Add(prev);
            sp.Children.Add(head);
            sp.Children.Add(Small(it.Note));
            cb.Content = sp;
            body.Children.Add(cb);
        }
        static string Preview((int n, long b) r) => r.n < 0 ? "" : r.n == 0 ? Loc.T("пусто") :
            $"{Fmt.Count(r.n)} {Loc.T(Fmt.Plural(r.n, "запись", "записи", "записей"))}" + (r.b > 0 ? $", {Fmt.Size(r.b)}" : "");
        async Task Measure()
        {
            foreach (var it in items)
                it.Preview = Preview(it.NeedsUi ? SystemTools.Measure(it) : await Task.Run(() => SystemTools.Measure(it)));
        }
        var go = Btn("Очистить выбранное", primary: true);
        go.Click += async (_, _) =>
        {
            var sel = items.Where(i => i.On).ToList();
            if (sel.Count == 0) return;
            if (!Dialog.Confirm(win, "Очистить выбранное?", string.Join("\n", sel.Select(i => i.Name)) + "\n\n" + Loc.T("Записи удаляются без корзины."), "Очистить", danger: true)) return;
            go.IsEnabled = false;
            int total = 0; long bytes = 0;
            foreach (var it in sel)
            {
                var r = it.NeedsUi ? SystemTools.Wipe(it) : await Task.Run(() => SystemTools.Wipe(it));
                total += r.count; bytes += r.bytes;
            }
            Cleaner.LogCleanup(bytes, new[] { (Loc.T("Очистка следов"), bytes) });
            MainWindow.Status($"Следы очищены: {total} {Fmt.Plural(total, "запись", "записи", "записей")}.");
            await Measure();
            go.IsEnabled = true;
        };
        buttons.Children.Insert(0, go);
        win.Loaded += async (_, _) => { await Measure(); MainWindow.Status(""); };
        win.ShowDialog();
    }

    // ── Шредер
    private void Shredder()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Loc.T("Какие файлы уничтожить?") };
        if (dlg.ShowDialog(Owner) != true) return;
        var refused = dlg.FileNames.Select(f => (f, why: SystemTools.ShredRefusal(f))).Where(x => x.why != null).ToList();
        var files = dlg.FileNames.Except(refused.Select(r => r.f)).ToList();
        if (refused.Count > 0)
            Dialog.Info(Owner, "Эти файлы пропущены", string.Join("\n", refused.Take(10).Select(r => $"{r.f} — {Loc.T(r.why)}")));
        if (files.Count == 0) return;
        long total = files.Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
        var (win, body, buttons) = ToolWindow("Шредер файлов", 520);
        body.Children.Add(new TextBlock
        {
            Text = string.Join("\n", files.Take(8)) + (files.Count > 8 ? $"\n…{Loc.T("и ещё")} {files.Count - 8}" : ""),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
        });
        body.Children.Add(new TextBlock { Text = Loc.T("Число проходов:"), Margin = new Thickness(0, 0, 0, 4) });
        var passes = new StackPanel { Orientation = Orientation.Horizontal };
        int chosen = 1;
        foreach (var n in new[] { 1, 2, 3 })
        {
            var rb = new RadioButton { Style = (Style)FindResource("Chip"), Content = n.ToString(), GroupName = "passes", IsChecked = n == 1 };
            rb.Checked += (_, _) => chosen = n;
            passes.Children.Add(rb);
        }
        body.Children.Add(passes);
        body.Children.Add(Small("Одного прохода достаточно для современных дисков. На SSD перезапись не гарантирует уничтожения: контроллер пишет данные в другие ячейки, а старые стирает сам (TRIM). Для SSD надёжнее шифрование диска (BitLocker)."));
        var go = Btn($"Уничтожить {Fmt.Size(total)}", danger: true);
        go.Click += async (_, _) =>
        {
            if (!Dialog.Confirm(win, "Уничтожить файлы безвозвратно?", "Их нельзя будет восстановить ни из корзины, ни программами восстановления.", "Уничтожить", danger: true)) return;
            go.IsEnabled = false;
            var failed = new List<string>();
            int p = chosen;
            await Task.Run(() =>
            {
                foreach (var f in files)
                {
                    try { SystemTools.Shred(f, p); } catch (Exception ex) { failed.Add($"{f} — {ex.Message}"); }
                }
            });
            win.Close();
            MainWindow.Status($"Уничтожено файлов: {files.Count - failed.Count}.");
            if (failed.Count > 0) Dialog.Info(Owner, "Не все файлы уничтожены", string.Join("\n", failed.Take(10)) + "\n\nФайл может быть открыт в другой программе.");
        };
        buttons.Children.Insert(0, go);
        win.ShowDialog();
    }

    // ── Здоровье дисков и прогноз места
    private async Task DiskHealth()
    {
        MainWindow.Status("Опрос дисков…");
        var ((disks, err), fc) = await Task.Run(() => (SystemTools.Disks(), SystemTools.Forecast()));
        MainWindow.Status("");
        var sys = fc.FirstOrDefault(f => Dirs.SystemDrive.StartsWith(f.Drive, StringComparison.OrdinalIgnoreCase));
        var summary = (disks.Count == 0 ? Loc.T("Windows не сообщила состояние дисков") + (err.Length > 0 ? ": " + err : ".") :
                          disks.All(d => d.Health == Loc.T("исправен")) ? Loc.T("Все диски исправны.") : Loc.T("Есть диски с предупреждением — сделайте копию важных файлов!"))
                      + (sys != null ? $" {sys.Drive} {sys.TrendText}, {sys.ForecastText}." : "")
                      + (Safety.IsAdmin ? "" : " " + Loc.T("Температура и износ — только с правами администратора."));
        ListWindow.Show(Owner, "Здоровье дисков", summary, disks, new[]
        {
            new ListWindow.Column("Диск", "Name"), new ListWindow.Column("Тип", "Media", 50), new ListWindow.Column("Состояние", "Health", 110),
            new ListWindow.Column("Объём", "SizeText", 70, true), new ListWindow.Column("Темп.", "Temp", 60, true),
            new ListWindow.Column("Износ", "Wear", 60, true), new ListWindow.Column("Ошибки", "Errors", 60, true),
            new ListWindow.Column("Часов работы", "Hours", 90, true),
        }, "Прогноз места…", _ => ListWindow.Show(Owner, "Прогноз свободного места",
            "Метла записывает свободное место при каждом открытии «Инструментов» (не чаще двух раз в сутки) и считает тренд за 120 дней.", fc, new[]
            {
                new ListWindow.Column("Диск", "Drive", 60), new ListWindow.Column("Свободно", "FreeText", 90, true),
                new ListWindow.Column("Тренд", "TrendText", 130), new ListWindow.Column("Прогноз", "ForecastText"),
            }));
    }

    private async Task Battery()
    {
        MainWindow.Status("Создание отчёта о батарее…");
        var (ok, msg) = await Task.Run(SystemTools.BatteryReport);
        MainWindow.Status(ok ? "Отчёт о батарее открыт в браузере." : "");
        if (!ok) Dialog.Info(Owner, "Отчёт не создан", msg);
    }

    private async Task Memory()
    {
        var (list, (total, used)) = await Task.Run(() => (SystemTools.TopProcesses(), SystemTools.Ram()));
        var summary = total > 0 ? $"{Loc.T("Занято")} {Fmt.Size(used)} {Loc.T("из")} {Fmt.Size(total)} ({used * 100 / total}%)." : "";
        ListWindow.Show(Owner, "Память", summary, list, new[]
        {
            new ListWindow.Column("Программа", "Name"), new ListWindow.Column("Процессов", "Count", 80, true),
            new ListWindow.Column("Память", "SizeText", 100, true),
        }, "Сжать память Метлы", _ => MainWindow.Status($"Метла освободила {Fmt.Size(SystemTools.TrimSelf())} памяти."));
    }

    private async Task Startup()
    {
        MainWindow.Status("Оценка автозапуска…");
        var list = await Task.Run(SystemTools.StartupImpact);
        MainWindow.Status("");
        int high = list.Count(e => !e.Disabled && e.Score >= 60);
        ListWindow.Show(Owner, "Автозапуск: влияние",
            $"{Loc.T("Записей")}: {list.Count}, {Loc.T("с высоким влиянием")}: {high}. {Loc.T("Это оценка, а не замер. Отключить можно на вкладке «Защита» или в Диспетчере задач.")}",
            list, new[]
            {
                new ListWindow.Column("Влияние", "ImpactText", 80), new ListWindow.Column("Баллы", "SortScore", 50, true),
                new ListWindow.Column("Программа", "Name", 170), new ListWindow.Column("Размер", "SizeText", 70, true),
                new ListWindow.Column("Подпись", "SignedText", 60), new ListWindow.Column("Почему", "Reason"),
                new ListWindow.Column("Где", "Where", 100),
            }, "Показать файл", o => { if (o is StartupEntry e) Shell.Reveal(e.Path); });
    }

    private async Task RestorePoints()
    {
        MainWindow.Status("Чтение точек восстановления…");
        var (list, err) = await Task.Run(SystemTools.RestorePoints);
        MainWindow.Status("");
        var summary = list.Count > 0 ? $"{Loc.T("Точек")}: {list.Count}." :
            Safety.IsAdmin ? Loc.T("Точек восстановления нет или защита системы выключена.") + (err.Length > 0 ? " " + err : "")
                           : Loc.T("Список доступен только администратору — перезапустите Метлу с правами администратора.");
        ListWindow.Show(Owner, "Точки восстановления", summary, list, new[]
        {
            new ListWindow.Column("Создана", "WhenText", 130), new ListWindow.Column("Описание", "Description"), new ListWindow.Column("№", "Seq", 50, true),
        }, "Восстановление системы…", _ => Shell.Open("rstrui.exe"));
    }

    // ── Расписание автоочистки
    private static string Describe(Integration.Schedule s) =>
        Loc.T("Включена") + ": " + Loc.T(s.Freq switch { "daily" => "каждый день в 12:00", "monthly" => "1-го числа каждого месяца в 12:00", _ => "по воскресеньям в 12:00" })
        + (s.LowSpaceGb > 0 ? $", {Loc.T("только когда на системном диске меньше")} {s.LowSpaceGb} {Loc.T("ГБ")}" : "") + ".";

    private void ScheduleWindow()
    {
        var cur = Integration.LoadSchedule();
        bool on = Integration.AutoCleanScheduled();
        var (win, body, buttons) = ToolWindow("Автоочистка по расписанию", 460);
        body.Children.Add(Small("Метла тихо очистит выбранные на вкладке «Очистка» категории (без корзины и Telegram). Если компьютер был выключен — при следующем включении."));
        var freq = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 8) };
        string f = cur.Freq;
        foreach (var (tag, text) in new[] { ("daily", "каждый день"), ("weekly", "раз в неделю"), ("monthly", "раз в месяц") })
        {
            var rb = new RadioButton { Style = (Style)FindResource("Chip"), Content = Loc.T(text), GroupName = "freq", IsChecked = tag == f };
            rb.Checked += (_, _) => f = tag;
            freq.Children.Add(rb);
        }
        body.Children.Add(freq);
        var low = new StackPanel { Orientation = Orientation.Horizontal };
        var lowCb = new CheckBox { Content = Loc.T("Только когда на системном диске свободно меньше"), IsChecked = cur.LowSpaceGb > 0, VerticalAlignment = VerticalAlignment.Center };
        var gb = new TextBox { Width = 40, Text = (cur.LowSpaceGb > 0 ? cur.LowSpaceGb : 10).ToString(), Margin = new Thickness(6, 0, 4, 0), TextAlignment = TextAlignment.Right };
        low.Children.Add(lowCb); low.Children.Add(gb); low.Children.Add(new TextBlock { Text = Loc.T("ГБ"), VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(low);
        var save = Btn(on ? "Сохранить" : "Включить", primary: true);
        save.Click += (_, _) =>
        {
            int g = lowCb.IsChecked == true && int.TryParse(gb.Text, out var v) ? Math.Clamp(v, 1, 10000) : 0;
            var (ok, msg) = Integration.ScheduleAutoClean(f, g);
            if (!ok) { Dialog.Info(win, "Не получилось", msg); return; }
            MainWindow.Status(Describe(Integration.LoadSchedule()));
            win.Close();
        };
        buttons.Children.Insert(0, save);
        if (on)
        {
            var off = Btn("Выключить");
            off.Click += (_, _) =>
            {
                var (ok, msg) = Integration.UnscheduleAutoClean();
                if (!ok) { Dialog.Info(win, "Не получилось", msg); return; }
                MainWindow.Status("Автоочистка выключена.");
                win.Close();
            };
            buttons.Children.Insert(1, off);
        }
        win.ShowDialog();
    }

    // ── Построение интерфейса
    private TextBlock Small(string text) =>
        new() { Text = Loc.T(text), Style = (Style)FindResource("Small"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };

    private Button Btn(string text, bool primary = false, bool danger = false)
    {
        var b = new Button { Content = Loc.T(text), MinWidth = 84, Margin = new Thickness(0, 0, 8, 0) };
        if (primary) b.Style = (Style)FindResource("Primary");
        if (danger) b.Style = (Style)FindResource("Danger");
        return b;
    }

    /// <summary>Окно в цветах темы: тело сверху, кнопки внизу справа (последняя — «Закрыть»).</summary>
    private (Window win, StackPanel body, StackPanel buttons) ToolWindow(string title, double width)
    {
        bool hasOwner = Owner is { IsVisible: true };
        var win = new Window
        {
            Owner = hasOwner ? Owner : null, Title = Loc.T(title), Width = width, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = !hasOwner, WindowStartupLocation = hasOwner ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            UseLayoutRounding = true, FontFamily = new FontFamily("Segoe UI"), FontSize = 12,
        };
        win.SetResourceReference(Window.BackgroundProperty, "Bg");
        win.SetResourceReference(Window.ForegroundProperty, "Fg");
        win.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(win);
        var dock = new DockPanel();
        var bar = new Border { Padding = new Thickness(12, 10, 4, 10), BorderThickness = new Thickness(0, 1, 0, 0) };
        bar.SetResourceReference(Border.BackgroundProperty, "Toolbar");
        bar.SetResourceReference(Border.BorderBrushProperty, "Line");
        DockPanel.SetDock(bar, Dock.Bottom);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var close = Btn("Закрыть");
        close.IsCancel = true;
        close.Click += (_, _) => win.Close();
        buttons.Children.Add(close);
        bar.Child = buttons;
        dock.Children.Add(bar);
        var body = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        dock.Children.Add(new ScrollViewer { Content = body, MaxHeight = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        win.Content = dock;
        return (win, body, buttons);
    }

    private void Section(string title)
    {
        var t = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold };
        Rows.Children.Add(new Border { Style = (Style)FindResource("GroupHeader"), Child = t });
    }

    private Button? Row(string title, string text, string? button, Action action, bool primary = false)
    {
        Button? created = null;
        var border = new Border { Style = (Style)FindResource("Hairline"), Padding = new Thickness(12, 9, 12, 9) };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sp = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
        sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
        sp.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Small"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        grid.Children.Add(sp);
        if (button != null)
        {
            var b = new Button { Content = button, VerticalAlignment = VerticalAlignment.Center, MinWidth = 110 };
            if (primary) b.Style = (Style)FindResource("Primary");
            b.Click += (_, _) => action();
            Grid.SetColumn(b, 1);
            grid.Children.Add(b);
            created = b;
        }
        border.Child = grid;
        Rows.Children.Add(border);
        return created;
    }
}
