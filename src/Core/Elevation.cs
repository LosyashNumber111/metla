namespace Metla.Core;

/// <summary>
/// Запуск от администратора без окна UAC: задача Планировщика с наивысшими правами создаётся один раз
/// (с одним запросом UAC), дальше обычный запуск передаёт управление ей.
/// </summary>
internal static class Elevation
{
    private const string AdminTask = @"Metla\Elevated";   // обычный запуск → сразу администратор
    private const string AutoTask = @"Metla\Autostart";    // вход в Windows → Метла в трее, администратор
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static string Exe => Environment.ProcessPath ?? "";

    public static bool TaskExists(string name) => Shell.Capture("schtasks.exe", $"/query /tn \"{name}\"", 15000).code == 0;

    /// <summary>Создаёт или удаляет задачи. false — пользователь отказался в UAC или schtasks не сработал.</summary>
    public static bool Apply(bool alwaysAdmin, bool autostart)
    {
        var tr = $"\\\"{Exe}\\\"";
        var cmds = new List<string>
        {
            alwaysAdmin ? $"schtasks /create /tn \"{AdminTask}\" /tr \"{tr} --elevated\" /sc ONCE /st 00:00 /sd 01/01/2000 /rl HIGHEST /it /f"
                        : $"schtasks /delete /tn \"{AdminTask}\" /f",
            autostart && alwaysAdmin ? $"schtasks /create /tn \"{AutoTask}\" /tr \"{tr} --tray --elevated\" /sc ONLOGON /rl HIGHEST /it /f"
                                     : $"schtasks /delete /tn \"{AutoTask}\" /f",
        };
        var script = string.Join(" & ", cmds);
        if (Safety.IsAdmin) Shell.Capture("cmd.exe", "/c " + script, 30000);
        else if (!Shell.RunElevated("cmd.exe", "/c " + script, wait: true)) return false;
        // без «всегда администратор» автозапуск обычный — через Run, прав не нужно
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (autostart && !alwaysAdmin) k.SetValue("Metla", $"\"{Exe}\" --tray");
            else k.DeleteValue("Metla", false);
        }
        catch { }
        return TaskExists(AdminTask) == alwaysAdmin && (!autostart || !alwaysAdmin || TaskExists(AutoTask));
    }

    /// <summary>Обычный запуск без аргументов при включённой настройке: запускаем задачу и выходим.</summary>
    public static bool HandOffToTask()
    {
        if (Safety.IsAdmin || !AppSettings.Current.AlwaysAdmin) return false;
        return Shell.Capture("schtasks.exe", $"/run /tn \"{AdminTask}\"", 15000).code == 0;
    }
}
