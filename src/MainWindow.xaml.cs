using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Metla.Core;
using Metla.Pages;

namespace Metla;

public interface IPage
{
    /// <summary>Вызывается при каждом показе страницы.</summary>
    void Shown();

    /// <summary>Задача «страница наполнена данными» — для снимков экрана.</summary>
    Task Ready { get; }
}

/// <summary>Страница умеет обновиться по F5.</summary>
public interface IRefreshable { void RefreshPage(); }

/// <summary>Страница хочет знать, что её скрыли (сохранить настройки).</summary>
public interface IHideable { void Hidden(); }

/// <summary>Страница выполняет действие, которое не стоит прерывать (удаление, проверка).</summary>
public interface IBusy { bool IsBusy { get; } }

public partial class MainWindow : Window
{
    private readonly Dictionary<string, UserControl> _pages = new();
    public static MainWindow? Instance { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(Width, wa.Width - 30);
        Height = Math.Min(Height, wa.Height - 30);
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        bool admin = Safety.IsAdmin;
        ModeText.Text = admin ? "администратор" : "обычный режим";
        MenuAdmin.IsEnabled = !admin;
        if (admin) Title = "Метла (администратор)";
        SyncThemeMenu();
        RefreshDrives();
        InputBindings.Add(new KeyBinding(new RelayCommand(RefreshCurrent), Key.F5, ModifierKeys.None));
        for (int i = 0; i < 6; i++)
        {
            int idx = i;
            InputBindings.Add(new KeyBinding(new RelayCommand(() => Tabs.SelectedIndex = idx), Key.D1 + i, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new RelayCommand(() => Tabs.SelectedIndex = idx), Key.NumPad1 + i, ModifierKeys.Control));
        }
        AllowDrop = true;
        Drop += Window_Drop;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Closing += (_, e) =>
        {
            // крестик — в трей: работа (проверка, очистка, монитор сети) продолжается
            if (!App.Snapshot && !Tray.Exiting && AppSettings.Current.CloseToTray) { e.Cancel = true; Hide(); Tray.HiddenHint(); return; }
            if (!App.Snapshot && !ConfirmInterrupt("закрыть программу")) { e.Cancel = true; Tray.Exiting = false; return; }
            foreach (var p in _pages.Values.OfType<IHideable>()) p.Hidden();
        };
        Closed += (_, _) => Tray.Dispose();
        MenuTray.IsChecked = AppSettings.Current.CloseToTray;
        MenuAlwaysAdmin.IsChecked = AppSettings.Current.AlwaysAdmin;
        MenuAutostart.IsChecked = AppSettings.Current.Autostart;
        LangRu.IsChecked = !Loc.En;
        LangEn.IsChecked = Loc.En;
        Loc.Apply(this);
        Tabs.SelectedIndex = 0;
    }

    private void Lang_Click(object sender, RoutedEventArgs e)
    {
        var lang = (string)((MenuItem)sender).Tag;
        LangRu.IsChecked = lang == "ru";
        LangEn.IsChecked = lang == "en";
        if (AppSettings.Current.Language == lang || (lang == "en") == Loc.En && AppSettings.Current.Language == "") { AppSettings.Current.Language = lang; AppSettings.Save(); return; }
        AppSettings.Current.Language = lang;
        AppSettings.Save();
        var q = lang == "en" ? "The language will change after a restart. Restart now?" : "Язык сменится после перезапуска. Перезапустить сейчас?";
        if (Dialog.Confirm(this, lang == "en" ? "Language" : "Язык", q, lang == "en" ? "Restart" : "Перезапустить") && ConfirmInterrupt("перезапустить программу"))
            App.Restart();
    }

    public static void Status(string text)
    {
        if (Instance != null) Instance.StatusText.Text = Loc.T(text);
    }

    public UserControl Page(string tag)
    {
        if (!_pages.TryGetValue(tag, out var page))
        {
            page = tag switch
            {
                "clean" => new CleanPage(),
                "analyze" => new AnalyzePage(),
                "dups" => new DuplicatesPage(),
                "programs" => new ProgramsPage(),
                "protect" => new ProtectPage(),
                _ => new ToolsPage(),
            };
            _pages[tag] = page;
        }
        return page;
    }

    public void Navigate(string tag)
    {
        var item = Tabs.Items.OfType<TabItem>().First(t => (string)t.Tag == tag);
        if (Tabs.SelectedItem != item) Tabs.SelectedItem = item;
        else Show(item);
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == Tabs && Tabs.SelectedItem is TabItem item) Show(item);
    }

    private UserControl? _shown;

    private void Show(TabItem item)
    {
        var page = Page((string)item.Tag);
        if (_shown != null && _shown != page && _shown is IHideable h) h.Hidden();
        _shown = page;
        if (item.Content != page) { item.Content = page; Loc.Apply(page); }
        (page as IPage)?.Shown();
    }

    private void RefreshCurrent()
    {
        RefreshDrives();
        (_shown as IRefreshable)?.RefreshPage();
    }

    /// <summary>Перетащили файлы или папки в окно — проверяем их на вирусы.</summary>
    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) ScanPaths(paths);
    }

    public void ScanPaths(IReadOnlyList<string> paths)
    {
        Navigate("protect");
        if (Page("protect") is ProtectPage p) p.ScanPaths(paths);
    }

    public void RefreshDrives()
    {
        DrivesPanel.Children.Clear();
        foreach (var d in DriveInfo.GetDrives())
        {
            if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady) continue;
            double used = 1 - (double)d.AvailableFreeSpace / Math.Max(1, d.TotalSize);
            var t = new TextBlock
            {
                Text = $"{d.Name.TrimEnd('\\')} {Fmt.Size(d.AvailableFreeSpace)}",
                Margin = new Thickness(12, 0, 0, 0),
                ToolTip = $"{d.Name} {d.VolumeLabel} — свободно {Fmt.Size(d.AvailableFreeSpace)} из {Fmt.Size(d.TotalSize)}",
            };
            t.SetResourceReference(TextBlock.ForegroundProperty, used > 0.92 ? "Bad" : used > 0.85 ? "Warn" : "Muted");
            DrivesPanel.Children.Add(t);
        }
    }

    private void SyncThemeMenu()
    {
        ThemeSystem.IsChecked = ThemeManager.Mode == ThemeMode.System;
        ThemeLight.IsChecked = ThemeManager.Mode == ThemeMode.Light;
        ThemeDark.IsChecked = ThemeManager.Mode == ThemeMode.Dark;
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag }) ThemeManager.Apply(Enum.Parse<ThemeMode>(tag));
        SyncThemeMenu();
    }

    /// <summary>true — можно прервать (ничего не идёт или пользователь согласен).</summary>
    public bool ConfirmInterrupt(string what)
    {
        if (!_pages.Values.OfType<IBusy>().Any(p => p.IsBusy)) return true;
        return Dialog.Confirm(this, "Идёт работа", $"Сейчас идёт очистка или проверка. Если {what}, она прервётся на середине. Продолжить?", "Прервать", danger: true);
    }

    private void Admin_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmInterrupt("перезапустить программу")) return;
        if (Shell.RelaunchAsAdmin()) Application.Current.Shutdown();
    }

    private void Shortcut_Click(object sender, RoutedEventArgs e)
    {
        try { Status("Ярлык создан: " + Shell.CreateDesktopShortcut()); }
        catch (Exception ex) { Dialog.Info(this, "Ярлык не создан", ex.Message); }
    }

    private void AppFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Dirs.AppData);
        Shell.Open(Dirs.AppData);
    }

    private void RefreshDrives_Click(object sender, RoutedEventArgs e) => RefreshCurrent();

    private void ScanFile_Click(object sender, RoutedEventArgs e)
    {
        var dir = FolderPicker.Pick(this, "Что проверить? (файлы можно просто перетащить в окно)");
        if (dir != null) ScanPaths(new[] { dir });
    }

    private void Keys_Click(object sender, RoutedEventArgs e) => Dialog.Info(this, "Горячие клавиши",
        "Ctrl+1 … Ctrl+6 — вкладки\nF5 — обновить текущую вкладку\nDelete — в корзину (анализ, дубликаты)\nShift+Delete — удалить без корзины\n" +
        "Backspace — на уровень вверх (анализ)\n\nФайлы и папки можно перетащить в окно — Метла проверит их на вирусы.");
    private void Exit_Click(object sender, RoutedEventArgs e) { Tray.Exiting = true; Close(); }

    private void Tray_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.CloseToTray = MenuTray.IsChecked;
        AppSettings.Save();
    }

    /// <summary>«Всегда от администратора» и «вместе с Windows»: задачи Планировщика создаются с одним запросом UAC.</summary>
    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        bool admin = MenuAlwaysAdmin.IsChecked, auto = MenuAutostart.IsChecked;
        if (!Elevation.Apply(admin, auto))
        {
            MenuAlwaysAdmin.IsChecked = AppSettings.Current.AlwaysAdmin;
            MenuAutostart.IsChecked = AppSettings.Current.Autostart;
            Dialog.Info(this, "Настройка не применена", "Windows не дала создать задачу Планировщика — вероятно, запрос прав администратора был отклонён.");
            return;
        }
        AppSettings.Current.AlwaysAdmin = admin;
        AppSettings.Current.Autostart = auto;
        AppSettings.Save();
        Status(admin && !Safety.IsAdmin ? "Готово. Со следующего запуска Метла откроется от администратора без вопросов." : "Настройки запуска сохранены.");
    }
    private void Defender_Click(object sender, RoutedEventArgs e) => Shell.Open("windowsdefender:");

    private void About_Click(object sender, RoutedEventArgs e)
    {
        var v = typeof(MainWindow).Assembly.GetName().Version;
        Dialog.Info(this, "О программе",
            $"Метла {v?.Major}.{v?.Minor}\n\n" +
            "Очистка кэшей, анализ диска, поиск дубликатов, список давно не используемых программ и проверка на вирусы.\n\n" +
            "Файлы проверяются антивирусным движком, установленным в Windows (обычно это Защитник), через AMSI. " +
            "Своих вирусных баз у Метлы нет.\n\n" +
            $"Настройки, карантин и журнал ошибок: {Dirs.AppData}");
    }
}

internal sealed class RelayCommand : ICommand
{
    private readonly Action _a;
    public RelayCommand(Action a) => _a = a;
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => _a();
}
