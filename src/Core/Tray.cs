using System.Windows;
using WF = System.Windows.Forms;

namespace Metla.Core;

/// <summary>Значок в области уведомлений: окно закрывается в трей, Метла продолжает работать.</summary>
internal static class Tray
{
    private static WF.NotifyIcon? _icon;
    private static bool _hinted;
    /// <summary>true — пользователь выбрал «Выход», закрывать по-настоящему.</summary>
    public static bool Exiting { get; set; }

    public static void Init(MainWindow w)
    {
        if (_icon != null) return;
        var m = new WF.ContextMenuStrip();
        m.Items.Add(Loc.T("Открыть Метлу"), null, (_, _) => Show(w));
        m.Items.Add(Loc.T("Очистка"), null, (_, _) => { Show(w); w.Navigate("clean"); });
        m.Items.Add(Loc.T("Защита"), null, (_, _) => { Show(w); w.Navigate("protect"); });
        m.Items.Add(new WF.ToolStripSeparator());
        m.Items.Add(Loc.T("Выход"), null, (_, _) => { Exiting = true; Show(w); w.Close(); });
        _icon = new WF.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = Safety.IsAdmin ? Loc.T("Метла (администратор)") : Loc.T("Метла"),
            ContextMenuStrip = m,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == WF.MouseButtons.Left) Show(w); };
    }

    public static void Show(Window w)
    {
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    /// <summary>Один раз за запуск подсказываем, куда делось окно.</summary>
    public static void HiddenHint()
    {
        if (_hinted || _icon == null) return;
        _hinted = true;
        _icon.ShowBalloonTip(4000, Loc.T("Метла"), Loc.T("Метла работает в трее. Чтобы выйти, щёлкните значок правой кнопкой."), WF.ToolTipIcon.Info);
    }

    public static void Dispose()
    {
        if (_icon == null) return;
        _icon.Visible = false;
        _icon.Dispose();
        _icon = null;
    }
}
