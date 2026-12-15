using System.Diagnostics;
using System.Globalization;

namespace Metla.Core;

/// <summary>Системные папки.</summary>
internal static class Dirs
{
    public static readonly string User = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public static readonly string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    public static readonly string ProgramFiles = Environment.GetEnvironmentVariable("ProgramW6432")
                                                 ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public static readonly string ProgramFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    public static readonly string Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public static readonly string Documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public static readonly string SystemDrive = Path.GetPathRoot(Windows) ?? @"C:\";
    public static readonly string Downloads = Path.Combine(User, "Downloads");
    public static readonly string Temp = Path.GetTempPath().TrimEnd('\\');
    public static readonly string AppData = Path.Combine(Local, "Metla");

    public static string J(params string[] parts) => Path.Combine(parts);
}

/// <summary>Числа и даты по-русски.</summary>
internal static class Fmt
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Size(long bytes)
    {
        double n = bytes;
        string[] units = Loc.En ? new[] { "B", "KB", "MB", "GB", "TB" } : new[] { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        int i = 0;
        while (Math.Abs(n) >= 1024 && i < units.Length - 1) { n /= 1024; i++; }
        var culture = Loc.En ? CultureInfo.GetCultureInfo("en-GB") : Ru;
        return i == 0 ? $"{bytes} {units[0]}" : n.ToString(n >= 100 ? "0" : "0.0", culture) + " " + units[i];
    }

    public static string Date(DateTime? d) => d is { } v && v.Year > 1980
        ? v.ToString("d MMM yyyy", Loc.En ? CultureInfo.GetCultureInfo("en-GB") : Ru).Replace(".", "") : "—";

    public static string Count(long n) => n.ToString("#,0", Loc.En ? CultureInfo.GetCultureInfo("en-GB") : Ru);

    public static string Plural(long n, string one, string few, string many)
    {
        long m10 = n % 10, m100 = n % 100;
        if (m10 == 1 && m100 != 11) return one;
        if (m10 >= 2 && m10 <= 4 && (m100 < 10 || m100 >= 20)) return few;
        return many;
    }

    public static string DaysAgo(int? days) => days switch
    {
        null => "нет данных",
        0 => "сегодня",
        1 => "вчера",
        _ => $"{days} {Plural(days.Value, "день", "дня", "дней")} назад",
    };
}

/// <summary>Что можно и что нельзя удалять.</summary>
internal static class Safety
{
    private static string N(string p) => Path.GetFullPath(p).TrimEnd('\\').ToLowerInvariant();

    public static bool Under(string p, IEnumerable<string> roots)
    {
        foreach (var r in roots)
            if (p == r || p.StartsWith(r + "\\", StringComparison.Ordinal)) return true;
        return false;
    }

    // Деревья, внутри которых ничего нельзя удалять вручную
    private static readonly string[] ProtectedTrees =
        new[] { Dirs.Windows, Dirs.ProgramFiles, Dirs.ProgramFilesX86, Dirs.ProgramData }
            .Where(p => !string.IsNullOrEmpty(p)).Select(N).Distinct().ToArray();

    // Сами эти папки (и всё, что их содержит) удалять нельзя
    private static readonly HashSet<string> ProtectedExact = new[]
    {
        Dirs.User, Dirs.Local, Dirs.Roaming, Dirs.J(Dirs.User, "AppData"), Dirs.J(Dirs.User, "AppData", "LocalLow"),
        Dirs.Desktop, Dirs.Documents, Dirs.Downloads, Dirs.J(Dirs.User, "Desktop"), Dirs.J(Dirs.User, "Documents"),
        Dirs.J(Dirs.User, "Pictures"), Dirs.J(Dirs.User, "Videos"), Dirs.J(Dirs.User, "Music"),
        Dirs.J(Dirs.User, "Saved Games"), Dirs.J(Dirs.User, ".minecraft"), Dirs.J(Dirs.Roaming, ".minecraft"),
        Dirs.J(Dirs.Roaming, "PrismLauncher", "instances"), Dirs.J(Dirs.Roaming, "ModrinthApp", "profiles"),
        Dirs.J(Dirs.SystemDrive, "Users"), Dirs.J(Dirs.SystemDrive, "Users", "Public"),
        Environment.GetEnvironmentVariable("OneDrive") ?? "",
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        Dirs.AppData,
    }.Where(p => !string.IsNullOrEmpty(p)).Select(N).ToHashSet();

    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$recycle.bin", "system volume information", "pagefile.sys", "hiberfil.sys", "swapfile.sys",
        "dumpstack.log.tmp", "bootmgr", "boot", "recovery", "efi", "config.msi",
    };

    /// <summary>Сохранения игр и миры: защищено всё содержимое, а не только сама папка.</summary>
    public static readonly string[] SubtreeProtected = new[]
    {
        Dirs.J(Dirs.User, "Saved Games"), Dirs.J(Dirs.User, ".minecraft"), Dirs.J(Dirs.Roaming, ".minecraft"),
        Dirs.J(Dirs.Roaming, "PrismLauncher", "instances"), Dirs.J(Dirs.Roaming, "ModrinthApp", "profiles"),
        Dirs.J(Dirs.Documents, "My Games"), Dirs.AppData,
    }.Select(N).Distinct().ToArray();

    /// <summary>Нельзя удалять из «Анализа» и «Дубликатов».</summary>
    public static bool IsProtected(string path)
    {
        string p;
        try { p = N(path); } catch { return true; }
        if (p.Length <= 3) return true; // корень диска
        if (ProtectedExact.Contains(p) || Under(p, ProtectedTrees) || Under(p, SubtreeProtected)) return true;
        foreach (var e in ProtectedExact)
            if (e.StartsWith(p + "\\", StringComparison.Ordinal)) return true; // содержит защищённое
        var parts = p.Split('\\');
        if (parts.Length == 2 && ProtectedNames.Contains(parts[1])) return true;
        var name = Path.GetFileName(p);
        if (name is "pagefile.sys" or "hiberfil.sys" or "swapfile.sys") return true;
        if (p == N(Environment.ProcessPath ?? "")) return true;
        return false;
    }

    // Корни, внутри которых лежат кэши, и папки, куда очистка не заходит никогда
    private static readonly string[] CleanRoots =
        new[] { Dirs.Local, Dirs.Roaming, Dirs.User, Dirs.Windows, Dirs.ProgramData, Dirs.J(Dirs.ProgramFilesX86, "Steam"),
                Dirs.J(Dirs.SystemDrive, "AMD"), Dirs.J(Dirs.SystemDrive, "NVIDIA") }
            .Select(N).ToArray();

    private static readonly string[] CleanForbidden = new[]
    {
        Dirs.J(Dirs.Windows, "System32"), Dirs.J(Dirs.Windows, "SysWOW64"), Dirs.J(Dirs.Windows, "WinSxS"),
        Dirs.Desktop, Dirs.Documents, Dirs.Downloads, Dirs.J(Dirs.User, "Pictures"), Dirs.J(Dirs.User, "Videos"),
        Dirs.J(Dirs.User, "Music"), Dirs.J(Dirs.User, "Saved Games"), Dirs.AppData,
        // вложения Outlook, которые пользователь открыл и мог отредактировать
        Dirs.J(Dirs.Local, "Microsoft", "Windows", "INetCache", "Content.Outlook"),
    }.Select(N).ToArray();

    /// <summary>Можно ли чистить эту папку кэша.</summary>
    public static bool CleanAllowed(string path)
    {
        var p = N(path);
        return Under(p, CleanRoots) && !Under(p, CleanForbidden) && !CleanRoots.Contains(p);
    }

    public static bool IsAdmin
    {
        get { try { return Native.IsUserAnAdmin(); } catch { return false; } }
    }
}

/// <summary>Быстрый обход файлов без перехода по ссылкам и точкам соединения.</summary>
internal static class Walk
{
    /// <summary>Как Shallow, но возвращает файлы-ссылки и облачные заглушки OneDrive (папки-ссылки отсекаются вручную).</summary>
    public static readonly EnumerationOptions ShallowAll = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    /// <summary>Возраст файла для очистки: самое позднее из времени создания и изменения
    /// (распаковщики сохраняют старую дату изменения, а создание — «сейчас»).</summary>
    public static DateTime Touched(FileSystemInfo f)
    {
        var w = f.LastWriteTime;
        var c = f.CreationTime;
        return c > w ? c : w;
    }

    public static readonly EnumerationOptions Shallow = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    public static IEnumerable<FileInfo> Files(string root, CancellationToken ct = default)
    {
        if (File.Exists(root))
        {
            var fi = new FileInfo(root);
            if ((fi.Attributes & FileAttributes.ReparsePoint) == 0) yield return fi;
            yield break;
        }
        if (!Directory.Exists(root)) yield break;
        try
        {
            if ((new DirectoryInfo(root).Attributes & FileAttributes.ReparsePoint) != 0) yield break;
        }
        catch { yield break; }
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0)
        {
            if (ct.IsCancellationRequested) yield break;
            var d = stack.Pop();
            IEnumerable<FileSystemInfo> items;
            try { items = d.EnumerateFileSystemInfos("*", Shallow).ToList(); }
            catch { continue; }
            foreach (var it in items)
            {
                if (it is DirectoryInfo di) stack.Push(di);
                else if (it is FileInfo f) yield return f;
            }
        }
    }

    public static long Size(string root, ICollection<string>? skip = null, CancellationToken ct = default)
    {
        long total = 0;
        if (!Directory.Exists(root)) return 0;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        while (stack.Count > 0 && !ct.IsCancellationRequested)
        {
            var d = stack.Pop();
            try
            {
                foreach (var it in d.EnumerateFileSystemInfos("*", Shallow))
                {
                    if (it is DirectoryInfo di)
                    {
                        if (skip == null || !skip.Contains(di.FullName.ToLowerInvariant())) stack.Push(di);
                    }
                    else if (it is FileInfo f) total += f.Length;
                }
            }
            catch { }
        }
        return total;
    }

    /// <summary>Удаляет пустые подпапки (сама папка остаётся). Свежие не трогает.</summary>
    public static void PruneEmpty(string root, TimeSpan minAge)
    {
        void Prune(DirectoryInfo d, bool isRoot)
        {
            try
            {
                foreach (var sub in d.EnumerateDirectories("*", Shallow)) Prune(sub, false);
            }
            catch { return; }
            if (isRoot) return;
            try
            {
                d.Refresh();
                if (DateTime.Now - Touched(d) >= minAge && !d.EnumerateFileSystemInfos().Any()) d.Delete();
            }
            catch { }
        }
        if (Directory.Exists(root)) Prune(new DirectoryInfo(root), true);
    }

    public static void DeleteForever(string path)
    {
        if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
        {
            // удаляем только обычные файлы; облачные заглушки и ссылки не трогаем
            // (рекурсивный Directory.Delete удалил бы их, а OneDrive — и облачные копии)
            foreach (var f in Files(path))
            {
                try { f.Attributes = FileAttributes.Normal; f.Delete(); } catch { }
            }
            PruneEmpty(path, TimeSpan.Zero);
            try { Directory.Delete(path, false); } catch { }
        }
        else if (Directory.Exists(path))
        {
            Directory.Delete(path, false); // ссылка: удаляем саму ссылку, не цель
        }
        else if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }
}

internal static class Shell
{
    public static void Reveal(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(Path.GetDirectoryName(path)))
                Process.Start("explorer.exe", $"\"{Path.GetDirectoryName(path)}\"");
        }
        catch { }
    }

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    public static bool RunElevated(string file, string args, bool wait = false)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, Verb = "runas" });
            if (wait) p?.WaitForExit();
            return p != null;
        }
        catch { return false; } // пользователь отказался в UAC
    }

    public static bool RelaunchAsAdmin()
    {
        var exe = Environment.ProcessPath;
        return exe != null && RunElevated(exe, "");
    }

    /// <summary>Ярлык на рабочем столе. Пути передаются через переменные окружения — без подстановки в команду.</summary>
    public static string CreateDesktopShortcut()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Не найден путь к программе");
        var lnk = Path.Combine(Dirs.Desktop, "Метла.lnk");
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList =
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                "$s=(New-Object -ComObject WScript.Shell).CreateShortcut($env:M_LNK);$s.TargetPath=$env:M_EXE;" +
                "$s.WorkingDirectory=$env:M_DIR;$s.IconLocation=$env:M_EXE+',0';$s.Description='Метла';$s.Save()",
            },
        };
        psi.Environment["M_LNK"] = lnk;
        psi.Environment["M_EXE"] = exe;
        psi.Environment["M_DIR"] = Path.GetDirectoryName(exe) ?? "";
        using var p = Process.Start(psi)!;
        p.WaitForExit(30000);
        if (!File.Exists(lnk)) throw new IOException("Ярлык не создан");
        return lnk;
    }

    /// <summary>Запускает программу и возвращает её вывод (кодировка консоли — 866).</summary>
    public static (int code, string output) Capture(string file, string args, int timeoutMs = 120000, bool oem = false)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (oem)
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            psi.StandardOutputEncoding = System.Text.Encoding.GetEncoding(866);
        }
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-1, "превышено время ожидания"); }
        return (p.ExitCode, outTask.Result + errTask.Result);
    }
}

/// <summary>Минимальная реализация INotifyPropertyChanged.</summary>
public abstract class Observable : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([System.Runtime.CompilerServices.CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}
