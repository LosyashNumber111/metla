using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Metla.Core;

namespace Metla.Pages;

public partial class ProtectPage : UserControl, IPage, IRefreshable, IHideable, IBusy
{
    private readonly ObservableCollection<Threat> _found = new();
    private List<Threat> _autoruns = new();
    private List<Threat> _hosts = new();
    private List<Threat> _processes = new();
    private List<Threat> _system = new();
    private List<Threat> _netThreats = new();
    private bool _busy, _statusLoaded, _scanned;
    private CancellationTokenSource? _cts;
    private readonly TaskCompletionSource _ready = new();

    public Task Ready => _ready.Task;
    public bool IsBusy => _busy;

    public ProtectPage()
    {
        InitializeComponent();
        ThreatGrid.ItemsSource = _found;
        NetGrid.ItemsSource = _net;
        // живая сортировка: строки обновляются на месте и сами встают по местам, прокрутка не сбрасывается
        if (System.Windows.Data.CollectionViewSource.GetDefaultView(_net) is System.Windows.Data.ListCollectionView v)
        {
            v.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(NetRow.Risk), System.ComponentModel.ListSortDirection.Descending));
            v.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(NetRow.Total), System.ComponentModel.ListSortDirection.Descending));
            v.IsLiveSorting = true;
            foreach (var prop in new[] { nameof(NetRow.Risk), nameof(NetRow.Rate), nameof(NetRow.Received), nameof(NetRow.Sent),
                                         nameof(NetRow.Total), nameof(NetRow.Connections), nameof(NetRow.Name) })
                v.LiveSortingProperties.Add(prop);
        }
        ShowTab();
    }

    /// <summary>Пути программ из автозагрузки и служб — для сетевой проверки.</summary>
    private HashSet<string> AutostartPaths() =>
        _autoruns.Where(t => t.Path.Length > 0).Select(t => t.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public void Shown()
    {
        if (!_statusLoaded) { _statusLoaded = true; _ = LoadDefender(); }
        if (App.Snapshot && !_scanned) _ = Scan(null);
        if (TabNet.IsChecked == true) StartNet();
    }

    public void Hidden() => StopNet();

    private void Dot(string key) => DefDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, key);

    private async Task LoadDefender()
    {
        var st = await Task.Run(Protection.Defender);
        if (!string.IsNullOrEmpty(st.Error) && !st.Ok)
        {
            Dot("Warn");
            DefTitle.Text = "Защитник: нет ответа";
            DefDetail.Text = "";
            DefTitle.ToolTip = "Возможно, установлен другой антивирус. Проверка через AMSI работает и с ним.";
            return;
        }
        bool fresh = st.Signatures is { } s && (DateTime.Now - s).TotalDays < 3;
        Dot(st.Ok && st.RealTime && fresh ? "Good" : st.Ok ? "Warn" : "Bad");
        DefTitle.Text = !st.Ok ? "Защитник: выключен" : !st.RealTime ? "Защитник: защита в реальном времени выключена" : "Защитник: включён";
        DefDetail.Text = "базы " + Fmt.Date(st.Signatures) + (fresh ? "" : " (устарели)");
        var tip = new List<string>();
        if (st.LastQuick != null) tip.Add("Быстрая проверка: " + Fmt.Date(st.LastQuick));
        if (st.LastFull != null) tip.Add("Полная проверка: " + Fmt.Date(st.LastFull));
        DefDetail.ToolTip = tip.Count > 0 ? string.Join("\n", tip) : null;
    }

    private void Scan_Click(object sender, RoutedEventArgs e) => _ = Scan(null);

    public void RefreshPage() => _ = Scan(null);

    /// <summary>Проверка конкретных файлов/папок (перетаскивание, меню проводника).</summary>
    public void ScanPaths(IReadOnlyList<string> paths)
    {
        if (_busy) { StatusText.Text = "Дождитесь окончания текущей проверки."; return; }
        _ = Scan(paths);
    }

    private void ScanFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = FolderPicker.Pick(Window.GetWindow(this), "Какую папку проверить?");
        if (dir != null) _ = Scan(new[] { dir });
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ScanButton.IsEnabled = FolderButton.IsEnabled = DefQuick.IsEnabled = DefFull.IsEnabled = !busy;
        StopButton.IsEnabled = busy;
        Bar.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        if (busy) Bar.IsIndeterminate = true;
    }

    /// <summary>paths == null — полная проверка системы, иначе только указанные файлы и папки.</summary>
    private async Task Scan(IReadOnlyList<string>? paths)
    {
        if (_busy) return;
        SetBusy(true);
        _scanned = true;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _found.Clear();
        TabFound.IsChecked = true;
        ShowTab();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int filesChecked = 0;
        try
        {
            using var amsi = new AmsiScanner();
            StatusText.Text = amsi.Available ? "" : "AMSI недоступен: проверяются только подписи и расположение файлов.";
            var p1 = new Progress<string>(s => InfoText.Text = s);
            var p2 = new Progress<(int done, int total, string path)>(p =>
            {
                Bar.IsIndeterminate = false;
                Bar.Maximum = Math.Max(1, p.total);
                Bar.Value = p.done;
                filesChecked = p.total;
                InfoText.Text = $"Файлы: {p.done} / {p.total}  {p.path}";
            });
            List<Threat> files;
            if (paths != null)
            {
                InfoText.Text = "Сбор файлов: " + string.Join(", ", paths.Take(3));
                files = await Task.Run(() => Protection.ScanPaths(paths, amsi, p2, ct));
            }
            else
            {
                var autoruns = await Task.Run(() => Protection.Autoruns(amsi, p1, ct));
                var services = await Task.Run(() => Protection.Services(amsi, p1, ct));
                _autoruns = autoruns.Concat(services).OrderByDescending(t => t.Risk).ThenBy(t => t.Kind).ThenBy(t => t.Title).ToList();
                _processes = await Task.Run(() => Protection.Processes(amsi, p1, ct));
                _system = await Task.Run(() => Protection.SystemChecks(p1));
                _hosts = await Task.Run(Protection.CheckHosts);
                var autostart = AutostartPaths();
                try { _netThreats = await Task.Run(() => NetMonitor.Scan(p1, out _, 7, autostart)); }
                catch { _netThreats = new(); }
                files = await Task.Run(() => Protection.ScanFiles(amsi, p2, ct));
            }
            var all = paths != null ? files : _autoruns.Concat(_processes).Concat(_system).Concat(_hosts).Concat(_netThreats).Concat(files);
            var minRisk = paths != null ? Risk.Info : Risk.Suspicious;
            foreach (var t in all.Where(t => t.Risk >= minRisk).OrderByDescending(t => t.Risk))
                _found.Add(t);
            int danger = _found.Count(t => t.Risk == Risk.Danger), susp = _found.Count(t => t.Risk == Risk.Suspicious);
            var scope = paths != null
                ? $"{(paths.Count == 1 ? paths[0] : paths.Count + " объектов")}, файлов: {filesChecked}"
                : $"автозагрузка и службы: {_autoruns.Count}, процессов: {_processes.Count}, файлов: {filesChecked}";
            var stopped = ct.IsCancellationRequested ? " Проверка остановлена, результат неполный." : "";
            InfoText.Text = (danger + susp == 0 ? "Угроз не найдено. " : $"Опасных: {danger}, подозрительных: {susp}. ")
                            + $"Проверено — {scope}, {sw.Elapsed.TotalSeconds:0} с.{stopped}";
            if (danger + susp > 0)
                StatusText.Text = "Подозрительное не обязательно вредное — смотрите колонку «Причина». Для второго мнения есть кнопка VirusTotal.";
        }
        catch (Exception ex)
        {
            InfoText.Text = "Ошибка проверки: " + ex.Message;
        }
        finally
        {
            SetBusy(false);
            ShowTab();
            _ready.TrySetResult();
        }
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) ShowTab();
    }

    private void ShowTab()
    {
        if (ThreatGrid == null) return;
        bool q = TabQuarantine.IsChecked == true, net = TabNet.IsChecked == true;
        ThreatGrid.Visibility = q || net ? Visibility.Collapsed : Visibility.Visible;
        QuarantineGrid.Visibility = q ? Visibility.Visible : Visibility.Collapsed;
        NetPanel.Visibility = net ? Visibility.Visible : Visibility.Collapsed;
        ThreatActions.Visibility = q || net ? Visibility.Collapsed : Visibility.Visible;
        QuarantineActions.Visibility = q ? Visibility.Visible : Visibility.Collapsed;
        NetActions.Visibility = net ? Visibility.Visible : Visibility.Collapsed;
        if (net) { StartNet(); NetEmpty(); return; }
        StopNet();
        KillButton.Visibility = TabProcess.IsChecked == true || TabFound.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        EnableButton.Visibility = TabAutorun.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        DisableButton.Visibility = TabProcess.IsChecked == true || TabSystem.IsChecked == true || TabHosts.IsChecked == true
            ? Visibility.Collapsed : Visibility.Visible;
        string empty = "";
        string notYet = _busy ? "Идёт проверка…" : "Список появится после проверки.";
        if (q)
        {
            var list = Quarantine.List();
            QuarantineGrid.ItemsSource = list;
            if (list.Count == 0) empty = "Карантин пуст.";
        }
        else if (TabFound.IsChecked == true)
        {
            ThreatGrid.ItemsSource = _found;
            if (!_scanned) empty = "Проверка ещё не запускалась. Нажмите «Проверить».";
            else if (_found.Count == 0) empty = _busy ? "Идёт проверка…" : "Угроз не найдено.";
        }
        else if (TabAutorun.IsChecked == true)
        {
            ThreatGrid.ItemsSource = _autoruns;
            if (_autoruns.Count == 0) empty = notYet;
        }
        else if (TabProcess.IsChecked == true)
        {
            ThreatGrid.ItemsSource = _processes;
            if (_processes.Count == 0) empty = notYet;
        }
        else if (TabSystem.IsChecked == true)
        {
            ThreatGrid.ItemsSource = _system;
            if (_system.Count == 0) empty = _scanned && !_busy ? "Перехватов, отключённой защиты и подменённых ярлыков не найдено." : notYet;
        }
        else
        {
            ThreatGrid.ItemsSource = _hosts;
            if (!_scanned || _busy) empty = notYet;
            else if (_hosts.Count == 0) empty = "В файле hosts нет записей.";
        }
        EmptyText.Text = empty;
        EmptyText.Visibility = empty.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Kill_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected().Where(t => t.CanKill && !t.Done).ToList();
        if (sel.Count == 0) { StatusText.Text = "Выделите процесс во вкладке «Процессы» или «Найдено»."; return; }
        var list = string.Join("\n", sel.Select(t => $"{t.Title}  —  {t.Path}"));
        if (!Dialog.Confirm(Window.GetWindow(this), "Завершить процесс?", list + "\n\nНесохранённые данные в этих программах пропадут.", "Завершить", danger: true))
            return;
        var errors = new List<string>();
        foreach (var t in sel)
        {
            try { Protection.KillProcess(t.Pid, t.Path); t.Done = true; }
            catch (Exception ex) { errors.Add($"{t.Title}: {ex.Message}"); }
        }
        StatusText.Text = errors.Count == 0 ? $"Завершено: {sel.Count}. Теперь файл можно отправить в карантин." : $"Не удалось завершить: {errors.Count}.";
        if (errors.Count > 0) Dialog.Info(Window.GetWindow(this), "Не всё получилось", string.Join("\n", errors) + "\n\nДля системных процессов нужны права администратора.");
    }

    private async void VirusTotal_Click(object sender, RoutedEventArgs e)
    {
        var t = Selected().FirstOrDefault(x => x.HasFile);
        if (t == null) { StatusText.Text = "Выделите строку с существующим файлом."; return; }
        StatusText.Text = "Считаю SHA-256…";
        var hash = await Task.Run(() => Protection.Sha256(t.Path));
        if (hash == null) { StatusText.Text = "Не удалось прочитать файл."; return; }
        StatusText.Text = $"SHA-256: {hash}";
        Shell.Open("https://www.virustotal.com/gui/file/" + hash);
    }

    private List<Threat> Selected() => ThreatGrid.SelectedItems.OfType<Threat>().ToList();

    private void ThreatGrid_DoubleClick(object sender, MouseButtonEventArgs e) => Reveal_Click(sender, e);

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        var t = Selected().FirstOrDefault();
        if (t != null) Shell.Reveal(t.Path);
    }

    private void Quarantine_Click(object sender, RoutedEventArgs e)
    {
        var w = Window.GetWindow(this);
        var sel = Selected().Where(t => !t.Done).ToList();
        var ok = sel.Where(t => t.CanQuarantine).ToList();
        if (ok.Count == 0)
        {
            StatusText.Text = sel.Count == 0 ? "Выделите строки в списке." : "Эти записи нельзя переместить: файла нет, он в системной папке, или это запись hosts.";
            return;
        }
        var list = string.Join("\n", ok.Select(t => $"·  {t.Path}"));
        if (!Dialog.Confirm(w, $"Убрать в карантин {ok.Count} {Fmt.Plural(ok.Count, "файл", "файла", "файлов")}?",
                            list + "\n\nФайлы перестанут запускаться. Если что-то сломается — верните их во вкладке «Карантин».", "В карантин", danger: true))
            return;
        int done = 0;
        var errors = new List<string>();
        foreach (var t in ok)
        {
            try
            {
                // сначала убираем запись автозагрузки (ярлык или значение реестра), потом сам файл
                if (t.Autorun is { Kind: "reg" or "file" } a) Protection.DisableAutorun(a, t.Command);
                if (File.Exists(t.Path)) Quarantine.Put(t.Path, t.Detail);
                t.Done = true;
                done++;
            }
            catch (Exception ex) { errors.Add($"{t.Title}: {ex.Message}"); }
        }
        StatusText.Text = $"В карантине: {done}." + (errors.Count > 0 ? $" Не получилось: {errors.Count}." : "");
        if (errors.Count > 0) Dialog.Info(w, "Не всё получилось", string.Join("\n", errors) + "\n\nЗанятые файлы закройте или запустите Метлу от администратора.");
    }

    private void Disable_Click(object sender, RoutedEventArgs e)
    {
        var w = Window.GetWindow(this);
        var sel = Selected().Where(t => t.CanDisable && !t.Done).ToList();
        if (sel.Count == 0)
        {
            StatusText.Text = Selected().Any(t => t.Autorun?.Kind == "task")
                ? "Задачи планировщика отключаются в «Планировщике заданий» Windows."
                : "Выделите записи автозагрузки.";
            return;
        }
        var list = string.Join("\n", sel.Select(t => $"·  {t.Title}"));
        if (!Dialog.Confirm(w, "Убрать из автозагрузки?", list + "\n\nПрограммы останутся на компьютере, просто не будут стартовать вместе с Windows. " +
                                                          "Копия записей сохранится в папке Метлы.", "Убрать"))
            return;
        var errors = new List<string>();
        foreach (var t in sel)
        {
            try { Protection.DisableAutorun(t.Autorun!, t.Command); t.Done = true; }
            catch (Exception ex) { errors.Add($"{t.Title}: {ex.Message}"); }
        }
        StatusText.Text = errors.Count == 0 ? $"Убрано из автозагрузки: {sel.Count}." : $"Не получилось: {errors.Count}.";
        if (errors.Count > 0) Dialog.Info(w, "Не всё получилось", string.Join("\n", errors));
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        var sel = QuarantineGrid.SelectedItems.OfType<QuarantineEntry>().ToList();
        if (sel.Count == 0) return;
        foreach (var q in sel)
        {
            try { Quarantine.Restore(q); }
            catch (Exception ex) { Dialog.Info(Window.GetWindow(this), "Не удалось вернуть", ex.Message); }
        }
        StatusText.Text = "Возвращено. Если это была программа из автозагрузки, добавьте её туда заново в её настройках.";
        ShowTab();
    }

    private void QDelete_Click(object sender, RoutedEventArgs e)
    {
        var sel = QuarantineGrid.SelectedItems.OfType<QuarantineEntry>().ToList();
        if (sel.Count == 0) return;
        if (!Dialog.Confirm(Window.GetWindow(this), "Удалить из карантина насовсем?", string.Join("\n", sel.Select(q => q.Original)), "Удалить", danger: true)) return;
        foreach (var q in sel) { try { Quarantine.Delete(q); } catch { } }
        ShowTab();
    }

    private void DefQuick_Click(object sender, RoutedEventArgs e) => _ = RunDefender(1);
    private void DefFull_Click(object sender, RoutedEventArgs e) => _ = RunDefender(2);

    private async Task RunDefender(int type)
    {
        if (_busy) return;
        var w = Window.GetWindow(this);
        if (type == 2 && !Dialog.Confirm(w, "Полная проверка Защитником", "Проверяется каждый файл на всех дисках. Это может занять час и больше, компьютер будет работать медленнее.", "Начать"))
            return;
        if (!File.Exists(Protection.DefenderPath)) { Dialog.Info(w, "Защитник не найден", Protection.DefenderPath); return; }
        SetBusy(true);
        InfoText.Text = type == 1 ? "Быстрая проверка Защитником Windows…" : "Полная проверка Защитником Windows…";
        _cts = new CancellationTokenSource();
        try
        {
            var (code, output) = await Protection.RunDefenderScan(type, _cts.Token);
            // MpCmdRun: 0 — угроз нет, 2 — найдены угрозы
            if (code == 0)
                InfoText.Text = "Защитник Windows: угроз не найдено.";
            else if (code == 2)
            {
                InfoText.Text = "Защитник нашёл угрозы и уже обезвредил их. Подробности — в журнале угроз.";
                Dialog.Info(w, "Защитник нашёл угрозы", "Он обезвредил их сам. Откройте «журнал угроз», чтобы посмотреть, что это было.");
            }
            else
                InfoText.Text = $"Защитник завершился с кодом {code}. " + output.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim();
        }
        catch (OperationCanceledException) { InfoText.Text = "Проверка остановлена."; }
        catch (Exception ex) { InfoText.Text = "Не удалось запустить проверку: " + ex.Message; }
        finally
        {
            SetBusy(false);
            _ = LoadDefender();
        }
    }

    private void DefHistory_Click(object sender, RoutedEventArgs e) => Shell.Open("windowsdefender://threathistory");

    private void Enable_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected().Where(t => t.CanEnable && !t.Done).ToList();
        if (sel.Count == 0) { StatusText.Text = "Выделите записи с типом «Отключено» во вкладке «Автозагрузка и службы»."; return; }
        var errors = new List<string>();
        foreach (var t in sel)
        {
            try { Protection.EnableAutorun(t.Autorun!); t.Done = true; }
            catch (Exception ex) { errors.Add($"{t.Title}: {ex.Message}"); }
        }
        StatusText.Text = errors.Count == 0 ? $"Включено обратно: {sel.Count}." : $"Не удалось: {errors.Count}.";
        if (errors.Count > 0) Dialog.Info(Window.GetWindow(this), "Не всё получилось", string.Join("\n", errors));
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (TabNet.IsChecked == true)
        {
            var nf = Csv.Save(Window.GetWindow(this), "Сеть.csv", new[] { "Программа", "Файл", "Получено, байт", "Отправлено, байт", "Соединений", "Риск", "Подробности" },
                _net.Select(r => new[] { r.Name, r.Path, r.Received.ToString(), r.Sent.ToString(), r.Connections.ToString(), r.RiskText, r.Detail }));
            if (nf != null) StatusText.Text = "Сохранено: " + nf;
            return;
        }
        if (TabQuarantine.IsChecked == true)
        {
            var q = Quarantine.List();
            var qf = Csv.Save(Window.GetWindow(this), "Карантин.csv", new[] { "Файл", "Исходный путь", "Причина", "Дата", "Размер, байт" },
                q.Select(x => new[] { x.Name, x.Original, x.Reason, x.When.ToString("yyyy-MM-dd HH:mm"), x.Size.ToString() }));
            if (qf != null) StatusText.Text = "Сохранено: " + qf;
            return;
        }
        if (ThreatGrid.ItemsSource is not IEnumerable<Threat> items) return;
        var file = Csv.Save(Window.GetWindow(this), "Проверка.csv", new[] { "Оценка", "Тип", "Имя", "Причина", "Файл", "Команда", "Издатель" },
            items.Select(t => new[] { t.RiskText, t.Kind, t.Title, t.Detail, t.Path, t.Command, t.Publisher }));
        if (file != null) StatusText.Text = "Сохранено: " + file;
    }

    // ════════ Вкладка «Сеть»

    private readonly ObservableCollection<NetRow> _net = new();
    private List<AppUsage>? _history, _historyToday;
    private string? _historyError;
    private int _historyDays;
    private DateTime _historyAt;
    private HashSet<string> _blocked = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherTimer? _netTimer;
    private EtwNetwork? _etw;
    private Dictionary<int, (long rx, long tx)>? _etwPrev;
    private DateTime _etwPrevAt;
    private (long rx, long tx) _ifPrev;
    private DateTime _ifPrevAt;
    private bool _netBusy, _netLoaded;

    private int NetDays => PerToday.IsChecked == true ? 1 : Per30.IsChecked == true ? 30 : 7;

    private void StartNet()
    {
        if (_netTimer == null)
        {
            _netTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            _netTimer.Tick += (_, _) => _ = NetTick(false);
        }
        bool admin = Safety.IsAdmin;
        AdminHint.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
        if (admin && _etw == null)
        {
            _etw = new EtwNetwork();
            if (!_etw.Start())
            {
                StatusText.Text = Loc.T("Не удалось включить замер скорости программ") + ": " + _etw.Error;
                _etw.Dispose();
                _etw = null;
            }
            _etwPrev = null;
        }
        RateColumn.Visibility = _etw != null ? Visibility.Visible : Visibility.Collapsed;
        if (NetAuto.IsChecked == true) _netTimer.Start();
        _ = NetTick(false);
    }

    private void StopNet()
    {
        _netTimer?.Stop();
        _etw?.Dispose();
        _etw = null;
        _etwPrev = null;
    }

    private void Period_Checked(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && TabNet.IsChecked == true) _ = NetTick(true);
    }

    private void NetRefresh_Click(object sender, RoutedEventArgs e) => _ = NetTick(true);

    private void NetAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (_netTimer == null) return;
        if (NetAuto.IsChecked == true && TabNet.IsChecked == true && IsVisible) _netTimer.Start();
        else _netTimer.Stop();
    }

    private void NetAdmin_Click(object sender, RoutedEventArgs e)
    {
        if (MainWindow.Instance is { } w && !w.ConfirmInterrupt("перезапустить программу")) return;
        if (Shell.RelaunchAsAdmin()) Application.Current.Shutdown();
    }

    /// <summary>Обновление вкладки: соединения и скорость — каждый раз, история трафика — по запросу или раз в 5 минут.</summary>
    private async Task NetTick(bool reload)
    {
        if (_netBusy) return;
        _netBusy = true;
        try
        {
            int days = NetDays;
            bool reloadHistory = reload || _history == null || _historyDays != days || (DateTime.Now - _historyAt).TotalMinutes > 5;
            if (!_netLoaded) { InfoText.Text = Loc.T("Загрузка статистики трафика…"); NetEmpty(); }

            // скорость процессов по ETW: разница накопленных байтов
            Dictionary<int, (double down, double up)>? rates = null;
            if (_etw is { Running: true })
            {
                var now = DateTime.UtcNow;
                var tot = _etw.Totals();
                if (_etwPrev != null)
                {
                    double sec = Math.Max(0.5, (now - _etwPrevAt).TotalSeconds);
                    var prev = _etwPrev;
                    rates = tot.ToDictionary(kv => kv.Key, kv =>
                    {
                        prev.TryGetValue(kv.Key, out var p);
                        return ((kv.Value.rx - p.rx) / sec, (kv.Value.tx - p.tx) / sec);
                    });
                }
                _etwPrev = tot;
                _etwPrevAt = now;
            }

            var hist = _history;
            var histToday = _historyToday;
            var blocked = _blocked;
            var autostart = AutostartPaths();
            var res = await Task.Run(() =>
            {
                string? err = null;
                var h = hist;
                var td = histToday;
                var b = blocked;
                if (reloadHistory)
                {
                    h = NetMonitor.History(days, out err);
                    // за неделю или месяц всплеск сегодняшнего дня размывается — его смотрим отдельно
                    td = days > 1 ? NetMonitor.History(1, out _) : null;
                    b = NetMonitor.BlockedPaths();
                }
                var conns = NetMonitor.Connections();
                var rows = NetMonitor.Build(days, h, conns, rates, b, td, autostart);
                return (h, td, err, b, rows, speed: NetMonitor.InterfaceTotals());
            });

            if (reloadHistory)
            {
                _history = res.h;
                _historyToday = res.td;
                _historyError = res.err;
                _historyDays = days;
                _historyAt = DateTime.Now;
                _blocked = res.b;
            }
            MergeNet(res.rows);
            _netLoaded = true;

            // общая скорость адаптеров
            var t = DateTime.UtcNow;
            if (_ifPrevAt != default && res.speed.rx >= _ifPrev.rx && res.speed.tx >= _ifPrev.tx)
            {
                double sec = Math.Max(0.5, (t - _ifPrevAt).TotalSeconds);
                SpeedText.Text = $"{Loc.T("Сейчас")}:  ↓ {NetMonitor.Speed((res.speed.rx - _ifPrev.rx) / sec)}   ↑ {NetMonitor.Speed((res.speed.tx - _ifPrev.tx) / sec)}";
            }
            _ifPrev = res.speed;
            _ifPrevAt = t;

            if (TabNet.IsChecked == true && !_busy)
            {
                int danger = _net.Count(r => r.Risk == Risk.Danger), susp = _net.Count(r => r.Risk == Risk.Suspicious);
                string period = days == 1 ? Loc.T("сегодня") : days == 7 ? Loc.T("за 7 дней") : Loc.T("за 30 дней");
                var head = danger + susp == 0 ? Loc.T("Подозрительной сетевой активности нет.")
                                              : $"{Loc.T("Опасных")}: {danger}, {Loc.T("подозрительных")}: {susp}.";
                InfoText.Text = $"{head} {Loc.T("Программ с трафиком или соединениями")}: {_net.Count}, {Loc.T("трафик")} {period}."
                                + (_historyError != null && (_history == null || _history.Count == 0)
                                    ? " " + Loc.T("Статистика трафика Windows недоступна") + ": " + _historyError : "");
            }
        }
        catch (Exception ex)
        {
            InfoText.Text = Loc.T("Ошибка") + ": " + ex.Message;
        }
        finally
        {
            _netBusy = false;
            if (TabNet.IsChecked == true) NetEmpty();
        }
    }

    /// <summary>Обновляет строки на месте, чтобы не сбивать выделение и прокрутку.</summary>
    private void MergeNet(List<NetRow> fresh)
    {
        var map = fresh.ToDictionary(r => r.Key);
        for (int i = _net.Count - 1; i >= 0; i--)
            if (!map.ContainsKey(_net[i].Key)) _net.RemoveAt(i);
        var have = _net.ToDictionary(r => r.Key);
        foreach (var r in fresh)
        {
            if (have.TryGetValue(r.Key, out var old)) old.CopyFrom(r);
            else _net.Add(r);
        }
    }

    private void NetEmpty()
    {
        string empty = _net.Count > 0 ? "" : !_netLoaded ? Loc.T("Загрузка статистики трафика…") : Loc.T("Нет данных о сетевой активности.");
        EmptyText.Text = empty;
        EmptyText.Visibility = empty.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private List<NetRow> NetSelected() => NetGrid.SelectedItems.OfType<NetRow>().ToList();

    private void NetGrid_DoubleClick(object sender, MouseButtonEventArgs e) => NetReveal_Click(sender, e);

    private void NetReveal_Click(object sender, RoutedEventArgs e)
    {
        var r = NetSelected().FirstOrDefault(x => x.Path.Length > 0);
        if (r != null) Shell.Reveal(r.Path);
        else StatusText.Text = Loc.T("Выделите программу, у которой известен файл.");
    }

    private async void NetVirusTotal_Click(object sender, RoutedEventArgs e)
    {
        var r = NetSelected().FirstOrDefault(x => x.HasFile);
        if (r == null) { StatusText.Text = "Выделите строку с существующим файлом."; return; }
        StatusText.Text = "Считаю SHA-256…";
        var hash = await Task.Run(() => Protection.Sha256(r.Path));
        if (hash == null) { StatusText.Text = "Не удалось прочитать файл."; return; }
        StatusText.Text = $"SHA-256: {hash}";
        Shell.Open("https://www.virustotal.com/gui/file/" + hash);
    }

    private void NetKill_Click(object sender, RoutedEventArgs e)
    {
        var sel = NetSelected().Where(r => r.Pid > 4 && r.Path.Length > 0 && !r.IsSystem).ToList();
        if (sel.Count == 0) { StatusText.Text = Loc.T("Выделите запущенную программу (у неё есть соединения или скорость)."); return; }
        var list = string.Join("\n", sel.Select(r => $"{r.Name}  —  {r.Path}"));
        if (!Dialog.Confirm(Window.GetWindow(this), "Завершить процесс?", list + "\n\nНесохранённые данные в этих программах пропадут.", "Завершить", danger: true))
            return;
        var errors = new List<string>();
        foreach (var r in sel)
        {
            try { Protection.KillProcess(r.Pid, r.Path); }
            catch (Exception ex) { errors.Add($"{r.Name}: {ex.Message}"); }
        }
        StatusText.Text = errors.Count == 0 ? $"{Loc.T("Завершено")}: {sel.Count}." : $"Не удалось завершить: {errors.Count}.";
        if (errors.Count > 0) Dialog.Info(Window.GetWindow(this), "Не всё получилось", string.Join("\n", errors) + "\n\nДля системных процессов нужны права администратора.");
        _ = NetTick(false);
    }

    private void NetBlock_Click(object sender, RoutedEventArgs e) => _ = Firewall(true);
    private void NetUnblock_Click(object sender, RoutedEventArgs e) => _ = Firewall(false);

    // Windows\Temp и подобные папки — не компоненты Windows, такие программы блокировать можно
    private static bool IsWindowsFile(NetRow r) => r.IsSystem || NetMonitor.IsSystemPath(r.Path);

    /// <summary>Правило брандмауэра «Metla: имя.exe» — запрет исходящих соединений программы.</summary>
    private async Task Firewall(bool block)
    {
        var w = Window.GetWindow(this);
        var all = NetSelected().Where(r => r.HasFile && (block ? !r.Blocked : r.Blocked)).ToList();
        var sel = block ? all.Where(r => !IsWindowsFile(r)).ToList() : all;
        if (sel.Count == 0)
        {
            StatusText.Text = block && all.Count > 0 ? Loc.T("Компоненты Windows блокировать нельзя — пропадёт интернет или обновления.")
                            : block ? Loc.T("Выделите программу, у которой известен файл.") : Loc.T("Выделите программу, заблокированную Метлой.");
            return;
        }
        var list = string.Join("\n", sel.Select(r => "·  " + r.Path));
        if (block && !Dialog.Confirm(w, Loc.T("Запретить выход в интернет?"),
                list + "\n\n" + Loc.T("В брандмауэре Windows появится правило «Metla: …». Снять запрет можно кнопкой «Разблокировать»."),
                Loc.T("Заблокировать"), danger: true))
            return;
        bool admin = Safety.IsAdmin;
        var errors = new List<string>();
        // все команды — одним вызовом netsh -f: без прав администратора это один запрос UAC, а не по одному на программу
        var script = Path.Combine(Path.GetTempPath(), $"metla-fw-{Guid.NewGuid():N}.txt");
        int? code;
        try
        {
            File.WriteAllLines(script, sel.Select(r => block ? NetMonitor.BlockArgs(r.Path) : NetMonitor.UnblockArgs(r.Path)));
            code = await Task.Run(() => RunNetsh($"-f \"{script}\"", admin));
        }
        catch (Exception ex) { code = -1; errors.Add(ex.Message); }
        finally { try { File.Delete(script); } catch { } }
        if (code == null) errors.Add(Loc.T("Нужны права администратора. Перезапустите Метлу от администратора."));
        _blocked = await Task.Run(NetMonitor.BlockedPaths);
        // сколько получилось — по правилам брандмауэра, а не по коду выхода
        int ok = sel.Count(r => _blocked.Contains(r.Path) == block);
        if (code != null && ok < sel.Count)
            errors.AddRange(sel.Where(r => _blocked.Contains(r.Path) != block).Select(r => $"{r.Name}: netsh {code}"));
        StatusText.Text = block ? $"{Loc.T("Заблокировано в брандмауэре")}: {ok}." : $"{Loc.T("Разблокировано")}: {ok}.";
        if (errors.Count > 0) Dialog.Info(w, "Не всё получилось", string.Join("\n", errors));
        _ = NetTick(false);
    }

    /// <summary>Код выхода netsh; null — пользователь отказал в повышении прав.</summary>
    private static int? RunNetsh(string args, bool admin)
    {
        try
        {
            var psi = admin
                ? new System.Diagnostics.ProcessStartInfo("netsh", args) { UseShellExecute = false, CreateNoWindow = true }
                : new System.Diagnostics.ProcessStartInfo("netsh", args) { UseShellExecute = true, Verb = "runas", WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return null;
            p.WaitForExit(30000);
            return p.HasExited ? p.ExitCode : -1;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
        catch { return -1; }
    }
}
