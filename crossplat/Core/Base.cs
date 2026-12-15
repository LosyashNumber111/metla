using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Metla.Core;

public enum Os { Mac, Linux, Other }

/// <summary>Платформа: папки, запуск команд, права администратора.</summary>
public static class Plat
{
    public static readonly Os Current = OperatingSystem.IsMacOS() ? Os.Mac : OperatingSystem.IsLinux() ? Os.Linux : Os.Other;
    public static bool Mac => Current == Os.Mac;
    public static bool Linux => Current == Os.Linux;
    public static string Name => Current switch { Os.Mac => "macOS", Os.Linux => "Linux", _ => Environment.OSVersion.Platform.ToString() };

    public static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string J(params string[] p) => Path.Combine(p);

    /// <summary>Настройки и резервные копии отключённой автозагрузки.</summary>
    public static readonly string Data = Current switch
    {
        Os.Mac => J(Home, "Library", "Application Support", "Metla"),
        Os.Linux => J(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } x ? x : J(Home, ".config"), "metla"),
        _ => J(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MetlaX"),
    };

    private static readonly string[] ExtraPath = { "/opt/homebrew/bin", "/usr/local/bin", "/usr/sbin", "/sbin", "/usr/bin", "/bin", "/snap/bin" };

    /// <summary>Полный путь к программе в PATH или null.</summary>
    public static string? Which(string tool)
    {
        if (Current == Os.Other) return null;
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries).Concat(ExtraPath);
        foreach (var d in dirs)
        {
            var p = Path.Combine(d, tool);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>Запускает программу без оболочки; возвращает (код, вывод). Код -1 — программа не найдена или не завершилась.</summary>
    public static (int code, string output) Run(string tool, IEnumerable<string> args, int timeoutMs = 20000, CancellationToken ct = default)
    {
        var exe = tool.Contains('/') ? tool : Which(tool);
        if (exe == null) return (-1, "");
        try
        {
            var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            // английский вывод для разборщиков, но UTF-8 — иначе osascript портит кириллические пути
            psi.Environment["LC_ALL"] = Mac ? "en_US.UTF-8" : "C.UTF-8";
            using var p = Process.Start(psi)!;
            using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
            var err = p.StandardError.ReadToEndAsync();
            var outp = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs < 0 ? int.MaxValue : timeoutMs)) { try { p.Kill(true); } catch { } return (-1, outp.IsCompleted ? outp.Result : ""); }
            return (p.ExitCode, outp.Result + err.Result);
        }
        catch { return (-1, ""); }
    }

    public static (int code, string output) Run(string tool, params string[] args) => Run(tool, (IEnumerable<string>)args);

    /// <summary>Одинарные кавычки для sh.</summary>
    public static string Q(string s) => "'" + s.Replace("'", "'\\''") + "'";

    /// <summary>
    /// Выполняет сценарий sh от имени root — только по явному действию пользователя.
    /// Linux: pkexec (окно polkit), macOS: osascript «with administrator privileges».
    /// </summary>
    public static (int code, string output) RunAdmin(string script)
    {
        if (Linux) return Run("pkexec", new[] { "/bin/sh", "-c", script }, -1);
        if (Mac)
        {
            var esc = script.Replace("\\", "\\\\").Replace("\"", "\\\"");
            return Run("/usr/bin/osascript", new[] { "-e", $"do shell script \"{esc}\" with administrator privileges" }, -1);
        }
        return (-1, "");
    }

    /// <summary>Показывает файл или папку в Finder / файловом менеджере.</summary>
    public static void Reveal(string path)
    {
        try
        {
            if (Mac) Run("/usr/bin/open", File.Exists(path) || Directory.Exists(path) ? new[] { "-R", path } : new[] { Path.GetDirectoryName(path) ?? Home }, 5000);
            else if (Linux) Start("xdg-open", Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? Home);
            else Process.Start(new ProcessStartInfo("explorer.exe", Directory.Exists(path) ? $"\"{path}\"" : $"/select,\"{path}\"") { UseShellExecute = false });
        }
        catch { }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            if (Mac) Start("/usr/bin/open", url);
            else if (Linux) Start("xdg-open", url);
            else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private static void Start(string tool, string arg)
    {
        var exe = tool.Contains('/') ? tool : Which(tool);
        if (exe == null) return;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        psi.ArgumentList.Add(arg);
        Process.Start(psi);
    }

    public static bool IsRoot => Current != Os.Other && Environment.UserName == "root";
}

/// <summary>Числа и даты без ICU (приложение собрано с InvariantGlobalization).</summary>
public static class Fmt
{
    public static string Size(long bytes)
    {
        double n = bytes;
        string[] units = Loc.En ? new[] { "B", "KB", "MB", "GB", "TB" } : new[] { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        int i = 0;
        while (Math.Abs(n) >= 1024 && i < units.Length - 1) { n /= 1024; i++; }
        if (i == 0) return $"{bytes} {units[0]}";
        var s = n.ToString(n >= 100 ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture);
        return (Loc.En ? s : s.Replace('.', ',')) + " " + units[i];
    }

    public static string Count(long n)
    {
        var s = n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && (s.Length - i) % 3 == 0 && s[i - 1] != '-') sb.Append(Loc.En ? ',' : ' ');
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    public static string Date(DateTime d) => d.Year > 1980 ? d.ToString(Loc.En ? "yyyy-MM-dd" : "dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture) : "—";
}

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Обход файлов без перехода по символическим ссылкам.</summary>
public static class Walk
{
    public static readonly EnumerationOptions Shallow = new()
    {
        IgnoreInaccessible = true, RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false,
    };

    /// <summary>Самое позднее из времени изменения и создания.</summary>
    public static DateTime Touched(FileSystemInfo f) => f.CreationTime > f.LastWriteTime ? f.CreationTime : f.LastWriteTime;

    public static bool IsLink(FileSystemInfo f) => (f.Attributes & FileAttributes.ReparsePoint) != 0 || f.LinkTarget != null;

    /// <summary>Псевдо-ФС, которые нельзя обходить при анализе с корня.</summary>
    public static readonly HashSet<string> Virtual = new() { "/proc", "/sys", "/dev", "/run", "/System/Volumes", "/Volumes", "/private/var/vm", "/snap" };

    public static IEnumerable<FileInfo> Files(string root, CancellationToken ct = default, Func<DirectoryInfo, bool>? skipDir = null)
    {
        if (File.Exists(root))
        {
            var fi = new FileInfo(root);
            if (!IsLink(fi)) yield return fi;
            yield break;
        }
        if (!Directory.Exists(root)) yield break;
        DirectoryInfo top;
        try { top = new DirectoryInfo(root); if (IsLink(top)) yield break; } catch { yield break; }
        var stack = new Stack<DirectoryInfo>();
        stack.Push(top);
        while (stack.Count > 0)
        {
            if (ct.IsCancellationRequested) yield break;
            var d = stack.Pop();
            List<FileSystemInfo> items;
            try { items = d.EnumerateFileSystemInfos("*", Shallow).ToList(); } catch { continue; }
            foreach (var it in items)
            {
                if (it is DirectoryInfo di) { if (!Virtual.Contains(di.FullName) && (skipDir == null || !skipDir(di))) stack.Push(di); }
                else if (it is FileInfo f) yield return f;
            }
        }
    }

    public static long Size(string root, CancellationToken ct = default)
    {
        long s = 0;
        foreach (var f in Files(root, ct)) { try { s += f.Length; } catch { } }
        return s;
    }

    /// <summary>Удаляет пустые подпапки (сама папка остаётся).</summary>
    public static void PruneEmpty(string root, TimeSpan minAge)
    {
        void Prune(DirectoryInfo d, bool isRoot)
        {
            try { foreach (var sub in d.EnumerateDirectories("*", Shallow)) Prune(sub, false); } catch { return; }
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
}

/// <summary>Что можно и что нельзя удалять.</summary>
public static class Safety
{
    private static readonly char Sep = Path.DirectorySeparatorChar;
    public static string N(string p) => Path.GetFullPath(p).TrimEnd(Sep);

    public static bool Under(string p, string root) =>
        p.Equals(root, StringComparison.OrdinalIgnoreCase) || p.StartsWith(root + Sep, StringComparison.OrdinalIgnoreCase);

    private static string H(params string[] p) => N(Path.Combine(new[] { Plat.Home }.Concat(p).ToArray()));

    /// <summary>Личные папки: очистка сюда не заходит, но отдельные файлы внутри можно убрать в Корзину вручную.</summary>
    private static readonly string[] Personal =
        { H("Documents"), H("Desktop"), H("Downloads"), H("Pictures"), H("Movies"), H("Music"), H("Videos"), H("Public") };

    /// <summary>Ключи, почта, профили, сохранения и настройки Метлы: не трогаются ни очисткой, ни вручную.</summary>
    private static readonly string[] AppState =
    {
        H("Library", "Keychains"), H("Library", "Mail"), H("Library", "Messages"), H("Library", "Cookies"), H("Library", "Safari"),
        H("Library", "Mobile Documents"), H("Library", "Photos"), H("Library", "Accounts"), H("Library", "Preferences"),
        H("Library", "Application Support", "AddressBook"), H("Library", "Application Support", "MobileSync"), H("Library", "Calendars"),
        H(".ssh"), H(".gnupg"), H(".password-store"), H(".local", "share", "keyrings"), H(".local", "share", "kwalletd"),
        H(".thunderbird"), H(".mozilla", "firefox"), H(".local", "share", "Steam", "userdata"), H(".steam", "steam", "userdata"),
        H(".minecraft"), H(".local", "share", "evolution"), Plat.Data,
    };

    /// <summary>macOS: обход этих папок вызывает запросы доступа (TCC) — анализ и поиск в них не заходят.</summary>
    public static bool Protected(string path)
    {
        if (!Plat.Mac) return false;
        var p = N(path);
        foreach (var f in AppState) if (Under(p, f)) return true;
        if (Under(p, H("Library", "Group Containers"))) return true;
        var c = H("Library", "Containers") + Sep;
        return p.StartsWith(c, StringComparison.OrdinalIgnoreCase) && p.Length > c.Length; // чужие песочницы: «доступ к данным других приложений»
    }

    /// <summary>Сами эти папки удалять нельзя (только содержимое подпапок-кэшей).</summary>
    private static readonly HashSet<string> Exact = new(new[]
    {
        "/", "/Library", "/Library/Caches", "/System", "/Users", "/home", "/var", "/var/log", "/var/cache", "/private", "/private/var", "/private/var/log",
        "/usr", "/etc", "/opt", "/tmp", "/private/tmp",
        Plat.Home, H("Library"), H("Library", "Caches"), H("Library", "Logs"), H("Library", "Application Support"), H("Library", "Containers"),
        H("Library", "Group Containers"), H("Library", "Developer"), H(".cache"), H(".config"), H(".local"), H(".local", "share"),
        H(".local", "share", "Trash"), H(".Trash"),
    }.Select(N), StringComparer.OrdinalIgnoreCase);

    /// <summary>Папки, где допускается очистка от имени root (только через сценарий администратора).</summary>
    private static readonly string[] SystemRoots = { "/Library/Caches", "/private/var/log", "/var/log", "/var/cache", "/var/lib/systemd/coredump", "/var/lib/snapd/snaps" };

    /// <summary>Имена, которые содержат пароли, сессии и историю — пропускаются даже внутри кэша.</summary>
    private static readonly HashSet<string> SensitiveNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cookies", "Cookies-journal", "Login Data", "Login Data-journal", "Web Data", "History", "History-journal", "Local Storage",
        "Session Storage", "Sessions", "IndexedDB", "logins.json", "key4.db", "key3.db", "cert9.db", "places.sqlite", "cookies.sqlite",
        "formhistory.sqlite", "sessionstore.jsonlz4", "Bookmarks", "Preferences", "Secure Preferences", "keychain-2.db",
    };

    public static bool Sensitive(string path)
    {
        foreach (var part in path.Split(Sep, StringSplitOptions.RemoveEmptyEntries))
            if (SensitiveNames.Contains(part) || part.EndsWith(".keychain-db", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool Excluded(string path)
    {
        var p = N(path);
        foreach (var e in Settings.Current.Exclusions)
            if (e.Length > 1 && Under(p, N(e))) return true;
        return false;
    }

    /// <summary>Можно ли чистить эту папку кэша (или удалить этот файл кэша).</summary>
    public static bool CleanAllowed(string path)
    {
        string p;
        try { p = N(path); } catch { return false; }
        if (Exact.Contains(p) || Sensitive(p) || Excluded(p)) return false;
        foreach (var f in Personal.Concat(AppState)) if (Under(p, f)) return false;
        if (Under(p, Plat.Home)) return true;
        foreach (var r in SystemRoots) if (Under(p, r)) return true;
        return false;
    }

    /// <summary>Можно ли вручную отправить это в Корзину (анализ диска, дубликаты, большие файлы).</summary>
    public static bool TrashAllowed(string path)
    {
        string p;
        try { p = N(path); } catch { return false; }
        if (!Under(p, Plat.Home) || Exact.Contains(p) || Excluded(p)) return false;
        foreach (var x in Personal) if (x.Equals(p, StringComparison.OrdinalIgnoreCase)) return false; // саму папку — нет, файлы внутри — да
        foreach (var f in AppState) if (Under(p, f) || f.StartsWith(p + Sep, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var e in Exact) if (e.StartsWith(p + Sep, StringComparison.OrdinalIgnoreCase)) return false;
        return p != N(Environment.ProcessPath ?? "/");
    }
}

/// <summary>Корзина: macOS — ~/.Trash, Linux — спецификация freedesktop (files + info).</summary>
public static class Trash
{
    public static string Dir => Plat.Mac ? Plat.J(Plat.Home, ".Trash")
        : Plat.J(Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } x ? x : Plat.J(Plat.Home, ".local", "share"), "Trash");

    public static string[] ContentDirs => Plat.Mac ? new[] { Dir } : new[] { Plat.J(Dir, "files"), Plat.J(Dir, "info") };

    /// <summary>Текст .trashinfo (путь кодируется как URL, как в спецификации).</summary>
    public static string InfoText(string fullPath, DateTime when)
    {
        var enc = string.Join("/", fullPath.Split('/').Select(Uri.EscapeDataString));
        return $"[Trash Info]\nPath={enc}\nDeletionDate={when:yyyy-MM-ddTHH:mm:ss}\n";
    }

    /// <summary>Перемещает в Корзину. Возвращает null при успехе или текст ошибки.</summary>
    public static string? Move(string path)
    {
        if (Plat.Current == Os.Other) return Loc.T("Корзина поддерживается только в macOS и Linux");
        var full = Safety.N(path);
        var name = Path.GetFileName(full);
        bool isDir = Directory.Exists(full);
        if (!isDir && !File.Exists(full)) return null;
        try
        {
            if (Plat.Mac)
            {
                try
                {
                    Directory.CreateDirectory(Dir);
                    MoveRaw(full, Unique(Dir, name, null), isDir);
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException)
                {
                    // ~/.Trash закрыт защитой TCC или файл на другом томе — просим Finder (спросит разрешение на управление Finder)
                    var (code, outp) = Plat.Run("/usr/bin/osascript", "-e", $"tell application \"Finder\" to delete (POSIX file \"{full.Replace("\\", "\\\\").Replace("\"", "\\\"")}\")");
                    if (code != 0) return outp.Trim().Length > 0 ? outp.Trim() : e.Message;
                }
                return null;
            }
            var files = Plat.J(Dir, "files");
            var info = Plat.J(Dir, "info");
            Directory.CreateDirectory(files);
            Directory.CreateDirectory(info);
            var tname = Path.GetFileName(Unique(files, name, info));
            var infoPath = Plat.J(info, tname + ".trashinfo");
            using (var fs = new FileStream(infoPath, FileMode.CreateNew)) // атомарно резервируем имя, как требует спецификация
                fs.Write(Encoding.UTF8.GetBytes(InfoText(full, DateTime.Now)));
            try { MoveRaw(full, Plat.J(files, tname), isDir); }
            catch
            {
                File.Delete(infoPath);
                // другой раздел: пусть gio сам найдёт .Trash-uid на том диске
                var (code, _) = Plat.Run("gio", "trash", full);
                if (code != 0) throw;
            }
            return null;
        }
        catch (Exception e) { return e.Message; }
    }

    private static void MoveRaw(string from, string to, bool isDir)
    {
        if (isDir) Directory.Move(from, to); else File.Move(from, to);
    }

    private static string Unique(string dir, string name, string? infoDir)
    {
        var ext = Path.GetExtension(name);
        var stem = ext.Length > 0 && ext.Length < name.Length ? name[..^ext.Length] : name;
        if (ext.Length == name.Length) ext = "";
        for (int i = 1; ; i++)
        {
            var n = i == 1 ? name : $"{stem} {i}{ext}";
            var p = Plat.J(dir, n);
            if (!File.Exists(p) && !Directory.Exists(p) && (infoDir == null || !File.Exists(Plat.J(infoDir, n + ".trashinfo")))) return p;
        }
    }
}

public sealed class Settings
{
    public string Language { get; set; } = "";
    public List<string> Exclusions { get; set; } = new();
    public Dictionary<string, bool> Clean { get; set; } = new();
    public string DupKeep { get; set; } = "newest";

    private static string FilePath => Plat.J(Plat.Data, "settings.json");
    private static Settings? _current;

    public static Settings Current
    {
        get
        {
            if (_current != null) return _current;
            try { _current = JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.Settings); } catch { }
            _current ??= new Settings();
            _current.Exclusions ??= new();
            _current.Clean ??= new();
            return _current;
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Plat.Data);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, SettingsJson.Default.Settings));
        }
        catch { }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(List<Disabled>))]
internal partial class SettingsJson : JsonSerializerContext { }
