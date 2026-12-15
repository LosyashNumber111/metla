using Microsoft.Win32;

namespace Metla.Core;

/// <summary>Связь с Windows: расписание автоочистки, пункт в меню проводника, точка восстановления.</summary>
internal static class Integration
{
    private const string TaskName = "Metla AutoClean";

    private static string Exe => Environment.ProcessPath ?? throw new InvalidOperationException("Не найден путь к программе");

    // ── Автоочистка по расписанию (задача Планировщика для текущего пользователя, без прав администратора)
    public static bool AutoCleanScheduled() => Shell.Capture("schtasks.exe", $"/query /tn \"{TaskName}\"", 15000).code == 0;

    /// <summary>Настройки расписания: частота и порог «только когда мало места» (0 — всегда). Хранятся рядом с настройками.</summary>
    public sealed record Schedule(string Freq, int LowSpaceGb);

    private static string CfgFile => Path.Combine(Dirs.AppData, "autoclean.cfg");

    public static Schedule LoadSchedule()
    {
        try
        {
            var p = File.ReadAllText(CfgFile).Trim().Split('|');
            if (p.Length == 2 && p[0] is "daily" or "weekly" or "monthly" && int.TryParse(p[1], out var gb)) return new(p[0], Math.Max(0, gb));
        }
        catch { }
        return new("weekly", 0);
    }

    /// <summary>В 12:00 ежедневно / по воскресеньям / 1-го числа; если компьютер был выключен — при следующей возможности.
    /// С порогом задача запускает Метлу через PowerShell, только когда на системном диске свободно меньше lowSpaceGb ГБ.</summary>
    public static (bool ok, string output) ScheduleAutoClean(string freq = "weekly", int lowSpaceGb = 0)
    {
        var sc = freq switch { "daily" => "/sc DAILY", "monthly" => "/sc MONTHLY /d 1", _ => "/sc WEEKLY /d SUN" };
        var tr = lowSpaceGb > 0
            ? $"powershell.exe -NoProfile -WindowStyle Hidden -Command \\\"if((Get-PSDrive {Dirs.SystemDrive[0]}).Free -lt {lowSpaceGb}GB){{& '{Exe.Replace("'", "''")}' --autoclean}}\\\""
            : $"\\\"{Exe}\\\" --autoclean";
        var r = Shell.Capture("schtasks.exe", $"/create /tn \"{TaskName}\" /tr \"{tr}\" {sc} /st 12:00 /f", 20000, oem: true);
        if (r.code == 0)
        {
            try { Directory.CreateDirectory(Dirs.AppData); File.WriteAllText(CfgFile, $"{freq}|{lowSpaceGb}"); } catch { }
        }
        return (r.code == 0, r.output.Trim());
    }

    public static (bool ok, string output) UnscheduleAutoClean()
    {
        var r = Shell.Capture("schtasks.exe", $"/delete /tn \"{TaskName}\" /f", 20000, oem: true);
        return (r.code == 0, r.output.Trim());
    }

    // ── «Проверить Метлой» в контекстном меню проводника (HKCU — без прав администратора)
    private static readonly string[] MenuRoots = { @"Software\Classes\*\shell\MetlaScan", @"Software\Classes\Directory\shell\MetlaScan" };

    public static bool ContextMenuInstalled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(MenuRoots[0] + @"\command");
        return k?.GetValue("")?.ToString()?.Contains(Exe, StringComparison.OrdinalIgnoreCase) == true;
    }

    public static void InstallContextMenu()
    {
        foreach (var root in MenuRoots)
        {
            using var k = Registry.CurrentUser.CreateSubKey(root);
            k.SetValue("MUIVerb", "Проверить Метлой");
            k.SetValue("Icon", $"\"{Exe}\",0");
            using var cmd = k.CreateSubKey("command");
            cmd.SetValue("", $"\"{Exe}\" --scan \"%1\"");
        }
    }

    public static void RemoveContextMenu()
    {
        foreach (var root in MenuRoots)
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
    }

    // ── Точка восстановления (нужны права администратора и включённая защита системы)
    public static (bool ok, string message) CreateRestorePoint()
    {
        var (code, output) = Shell.Capture("powershell.exe",
            "-NoProfile -ExecutionPolicy Bypass -Command \"Checkpoint-Computer -Description 'Metla' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop\"",
            240000);
        var msg = output.Trim();
        if (code == 0 && msg.Contains("1111")) // Windows создаёт не больше одной точки в сутки
            return (true, "точка за последние сутки уже есть — Windows не создаёт новую");
        return (code == 0, code == 0 ? "точка восстановления создана" : (msg.Length > 400 ? msg[..400] : msg));
    }
}
