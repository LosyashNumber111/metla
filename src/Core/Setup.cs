using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Metla.Core;

/// <summary>
/// Установка и удаление без внешнего установщика: Metla-Setup.exe — это та же Метла, она копирует себя
/// в %LOCALAPPDATA%\Programs\Metla. Без IExpress и PowerShell, на которые срабатывают эвристики антивирусов.
/// </summary>
internal static class Setup
{
    public static readonly string Dest = Path.Combine(Dirs.Local, "Programs", "Metla");
    private static readonly string DestExe = Path.Combine(Dest, "Metla.exe");
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Metla";

    /// <summary>Файл назван Metla-Setup*.exe (как в выпуске) или передан --install.</summary>
    public static bool IsSetupRun(string[] args) =>
        args.Contains("--install") ||
        (args.Length == 0 && Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "").StartsWith("Metla-Setup", StringComparison.OrdinalIgnoreCase));

    public static void Install()
    {
        var self = Environment.ProcessPath ?? throw new InvalidOperationException("Не найден путь к программе");
        if (!Dialog.Confirm(null, "Установка Метлы", Loc.T("Метла будет установлена для текущего пользователя в папку:") + "\n" + Dest + "\n\n" + Loc.T("Права администратора не нужны."), "Установить")) return;

        foreach (var p in Process.GetProcessesByName("Metla"))
        {
            try
            {
                if (!string.Equals(p.MainModule?.FileName, DestExe, StringComparison.OrdinalIgnoreCase)) continue;
                p.CloseMainWindow();
                if (!p.WaitForExit(3000)) p.Kill();
            }
            catch { }
        }
        Directory.CreateDirectory(Dest);
        if (!string.Equals(Path.GetFullPath(self), DestExe, StringComparison.OrdinalIgnoreCase)) File.Copy(self, DestExe, true);

        bool ru = !Loc.En;
        var name = ru ? "Метла.lnk" : "Metla.lnk";
        CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), name), DestExe);
        CreateShortcut(Path.Combine(Dirs.Desktop, name), DestExe);

        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", ru ? "Метла — уборка и защита диска" : "Metla — disk cleanup & protection");
            k.SetValue("DisplayVersion", FileVersionInfo.GetVersionInfo(DestExe).ProductVersion ?? "");
            k.SetValue("Publisher", "DokkiTheOne");
            k.SetValue("DisplayIcon", DestExe + ",0");
            k.SetValue("InstallLocation", Dest);
            k.SetValue("UninstallString", $"\"{DestExe}\" --uninstall");
            k.SetValue("URLInfoAbout", "https://metla-cleaners.web.app/");
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            k.SetValue("EstimatedSize", (int)(new FileInfo(DestExe).Length / 1024), RegistryValueKind.DWord);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }

        if (Dialog.Confirm(null, "Установка Метлы", "Метла установлена. Ярлыки — в меню «Пуск» и на рабочем столе.\n\nЗапустить сейчас?", "Запустить", cancel: "Закрыть"))
            Process.Start(new ProcessStartInfo(DestExe) { UseShellExecute = true });
    }

    public static void Uninstall()
    {
        if (!Dialog.Confirm(null, "Удаление Метлы", "Удалить Метлу с компьютера?", "Удалить", danger: true)) return;

        int me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("Metla"))
            try { if (p.Id != me) p.Kill(); } catch { }

        try { Integration.UnscheduleAutoClean(); } catch { }
        try { Integration.RemoveContextMenu(); } catch { }
        // задачи «всегда администратор» созданы с наивысшими правами — удалить их можно только так же
        if (Elevation.TaskExists(@"Metla\Elevated") || Elevation.TaskExists(@"Metla\Autostart"))
            try { Elevation.Apply(false, false); } catch { }
        try { using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true); run?.DeleteValue("Metla", false); } catch { }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Programs), Dirs.Desktop })
            foreach (var n in new[] { "Метла.lnk", "Metla.lnk" })
                try { File.Delete(Path.Combine(dir, n)); } catch { }

        if (Directory.Exists(Dirs.AppData) &&
            Dialog.Confirm(null, "Удаление Метлы", Loc.T("Удалить также настройки, историю и КАРАНТИН?") + "\n" + Dirs.AppData + "\n\n" + Loc.T("Файлы из карантина будут удалены насовсем."), "Удалить", danger: true, cancel: "Оставить"))
            try { Directory.Delete(Dirs.AppData, true); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Metla", false); } catch { }

        // запущенный exe не может удалить сам себя: папку убирает cmd после нашего выхода
        var self = Environment.ProcessPath ?? "";
        if (string.Equals(Path.GetDirectoryName(self), Dest, StringComparison.OrdinalIgnoreCase))
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{Dest}\"") { CreateNoWindow = true, UseShellExecute = false });
        Dialog.Info(null, "Удаление Метлы", "Метла удалена.");
    }

    /// <summary>Ярлык через IShellLink — без PowerShell.</summary>
    public static void CreateShortcut(string lnk, string target)
    {
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(target);
        link.SetWorkingDirectory(Path.GetDirectoryName(target) ?? "");
        link.SetIconLocation(target, 0);
        link.SetDescription("Metla");
        ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(lnk, true);
        Marshal.ReleaseComObject(link);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
