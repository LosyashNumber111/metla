using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Metla;

public partial class App : Application
{
    /// <summary>Режим снимков экрана для проверки дизайна (--snap).</summary>
    public static bool Snapshot { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            ex.Handled = true;
            try
            {
                Directory.CreateDirectory(Core.Dirs.AppData);
                File.AppendAllText(Path.Combine(Core.Dirs.AppData, "errors.log"), $"{DateTime.Now:u} {ex.Exception}\n\n");
            }
            catch { }
            if (MainWindow is Window w && w.IsVisible)
                Dialog.Info(w, "Ошибка", ex.Exception.Message);
            else if (!Snapshot)
                Shutdown();
        };

        Core.Loc.Init();
        var args = e.Args;
        if (Core.Setup.IsSetupRun(args) || args.Contains("--uninstall"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ThemeManager.Init();
            try { if (args.Contains("--uninstall")) Core.Setup.Uninstall(); else Core.Setup.Install(); }
            catch (Exception ex) { Dialog.Info(null, "Метла", ex.Message); }
            Shutdown();
            return;
        }
        // тихая очистка по расписанию: без окна
        if (args.Contains("--autoclean"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { await Task.Run(Core.Cleaner.AutoClean); } catch { }
            Shutdown();
            return;
        }
        int snap = Array.IndexOf(args, "--snap");
        if (snap >= 0 && snap + 1 < args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Snapshot = true;
            int only = Array.IndexOf(args, "--pages");
            var pages = only >= 0 && only + 1 < args.Length ? args[only + 1].Split(',') : null;
            try
            {
                ThemeManager.Init(ThemeMode.Light);
                await Snapshots(args[snap + 1], pages);
            }
            catch (Exception ex)
            {
                try { File.AppendAllText(Path.Combine(Core.Dirs.AppData, "errors.log"), $"{DateTime.Now:u} snap: {ex}\n\n"); } catch { }
            }
            finally { Shutdown(); }
            return;
        }
        // «всегда от администратора»: обычный запуск без аргументов передаём задаче с наивысшими правами
        if (args.Length == 0 && Core.Elevation.HandOffToTask()) { Shutdown(); return; }
        // один экземпляр: если Метла уже открыта, передаём ей пути для проверки и выходим
        _single = new Mutex(true, "Local\\Metla.Single", out bool first);
        int scan = Array.IndexOf(args, "--scan");
        var scanPaths = scan >= 0 && scan + 1 < args.Length ? args.Skip(scan + 1).ToArray() : Array.Empty<string>();
        if (!first)
        {
            SendToRunning(scanPaths);
            Shutdown();
            return;
        }
        try
        {
            ThemeManager.Init();
            var win = new MainWindow();
            MainWindow = win;
            Core.Tray.Init(win);
            if (!args.Contains("--tray")) win.Show(); // автозапуск с Windows — сразу в трей
            if (scanPaths.Length > 0) win.ScanPaths(scanPaths);
            _ = ListenForOtherInstances();
        }
        catch (Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Core.Dirs.AppData);
                File.AppendAllText(Path.Combine(Core.Dirs.AppData, "errors.log"), $"{DateTime.Now:u} startup: {ex}\n\n");
            }
            catch { }
            Dialog.Info(null, "Метла не запустилась", ex.Message);
            Shutdown();
        }
    }

    private static Mutex? _single;

    /// <summary>Перезапуск (смена языка): отпускаем «единственный экземпляр» и запускаем себя заново.</summary>
    public static void Restart()
    {
        try { _single?.ReleaseMutex(); _single?.Dispose(); _single = null; } catch { }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true });
        Current.Shutdown();
    }
    private const string PipeName = "Metla.Single.Pipe";

    /// <summary>Отправляет пути уже запущенной Метле (пустой список — просто показать окно).</summary>
    private static void SendToRunning(string[] paths)
    {
        try
        {
            using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", PipeName, System.IO.Pipes.PipeDirection.Out);
            pipe.Connect(3000);
            using var w = new StreamWriter(pipe, new System.Text.UTF8Encoding(false));
            w.Write(string.Join("\n", paths));
        }
        catch { }
    }

    private async Task ListenForOtherInstances()
    {
        while (true)
        {
            try
            {
                using var pipe = new System.IO.Pipes.NamedPipeServerStream(PipeName, System.IO.Pipes.PipeDirection.In, 1,
                    System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var r = new StreamReader(pipe, System.Text.Encoding.UTF8);
                var text = await r.ReadToEndAsync();
                var paths = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
                if (MainWindow is MainWindow w)
                {
                    Core.Tray.Show(w);
                    if (paths.Length > 0) w.ScanPaths(paths);
                }
            }
            catch { await Task.Delay(1000); }
        }
    }

    /// <summary>Режим проверки дизайна: каждая страница в светлой и тёмной теме сохраняется в PNG.</summary>
    private async Task Snapshots(string dir, string[]? pages)
    {
        Directory.CreateDirectory(dir);
        var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false, Width = 1120, Height = 720 };
        MainWindow = w;
        w.Show();
        var known = new[] { "clean", "analyze", "dups", "programs", "protect", "net", "tools" };
        foreach (var tag in (pages ?? known).Where(known.Contains))
        {
            var pageTag = tag == "net" ? "protect" : tag;
            w.Navigate(pageTag);
            if (w.Page(pageTag) is IPage p) await Task.WhenAny(p.Ready, Task.Delay(TimeSpan.FromMinutes(4)));
            if (tag == "net" && w.Page(pageTag) is FrameworkElement pe && pe.FindName("TabNet") is System.Windows.Controls.RadioButton rb)
            {
                rb.IsChecked = true;   // вкладка «Сеть»: даём собрать историю трафика и соединения
                await Task.Delay(8000);
            }
            foreach (var theme in new[] { ThemeMode.Light, ThemeMode.Dark })
            {
                ThemeManager.Apply(theme, save: false);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(300);
                var root = (FrameworkElement)w.Content;
                root.UpdateLayout();
                var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using var fs = File.Create(Path.Combine(dir, $"{tag}-{theme.ToString().ToLowerInvariant()}.png"));
                enc.Save(fs);
            }
            ThemeManager.Apply(ThemeMode.Light, save: false);
        }
        w.Close();
    }
}
