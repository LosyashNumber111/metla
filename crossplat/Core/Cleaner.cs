using System.Text.RegularExpressions;

namespace Metla.Core;

public enum Kind { Cache, Log, Trash }

/// <summary>Одна категория мусора: только то, что программы пересоздают сами.</summary>
public sealed class CleanItem : Observable
{
    public string Id { get; init; } = "";
    private string _group = "", _name = "", _note = "";
    public string Group { get => Loc.T(_group); init => _group = value; }
    public string Name { get => Loc.T(_name); init => _name = value; }
    public string Note { get => Loc.T(_note); init => _note = value; }
    public string[] Paths { get; init; } = Array.Empty<string>();
    public bool Admin { get; init; }
    public Kind Kind { get; init; } = Kind.Cache;
    public double MinAgeHours { get; init; }
    /// <summary>Только файлы с такими именами (шаблоны sh: *.gz, *.[0-9]).</summary>
    public string[]? Names { get; init; }
    /// <summary>Фильтр развёрнутых папок (например, исключить com.apple.*).</summary>
    public Func<string, bool>? Accept { get; init; }
    /// <summary>Вместо удаления файлов выполняется команда (null — команда недоступна на этой системе).</summary>
    public Func<string?>? Command { get; init; }
    /// <summary>Свой способ оценки размера (journalctl --disk-usage, snap list).</summary>
    public Func<long>? Probe { get; init; }
    /// <summary>Разбирается после остальных категорий, чтобы конкретные кэши достались своим категориям.</summary>
    public bool Generic { get; init; }
    public bool DefaultOn { get; set; }

    private bool _on;
    public bool On { get => _on; set => Set(ref _on, value); }

    private long _found = -1;
    public long Found { get => _found; set { if (Set(ref _found, value)) { Raise(nameof(SizeText)); Raise(nameof(IsEmpty)); } } }
    public bool IsEmpty => _found <= 0;
    private int _files;
    public int Files { get => _files; set { if (Set(ref _files, value)) Raise(nameof(FilesText)); } }
    public string FilesText => _files > 0 ? Fmt.Count(_files) : "";
    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    public string SizeText => Found < 0 ? "…" : Found == 0 ? (Command != null && Probe == null && Paths.Length == 0 ? Loc.T("размер неизвестен") : Loc.T("пусто")) : Fmt.Size(Found);
    public string Badge => Admin ? Loc.T("администратор") : Kind == Kind.Trash ? Loc.T("безвозвратно") : "";
    public bool HasBadge => Badge.Length > 0;
    public string Details => string.Join(" · ", new[] { Group, Note }.Where(s => s.Length > 0));

    public List<string> Roots { get; set; } = new();
    public string RootsTip => Roots.Count == 0 ? Loc.T("папок не найдено") : string.Join("\n", Roots.Take(15)) + (Roots.Count > 15 ? $"\n… +{Roots.Count - 15}" : "");
    public void RaiseRoots() => Raise(nameof(RootsTip));
}

/// <summary>Заголовок группы в списке очистки: флажок на всю группу и сумма.</summary>
public sealed class CleanGroup : Observable
{
    public string Name { get; init; } = "";
    public List<CleanItem> Items { get; init; } = new();

    public bool? AllOn
    {
        get => Items.All(i => i.On) ? true : Items.Any(i => i.On) ? null : false;
        set { bool on = value ?? false; foreach (var i in Items) i.On = on; Refresh(); }
    }

    public string TotalText => Items.Any(i => i.Found < 0) ? "" : Items.Sum(i => Math.Max(0, i.Found)) is var s and > 0 ? Fmt.Size(s) : Loc.T("пусто");
    public void Refresh() { Raise(nameof(AllOn)); Raise(nameof(TotalText)); }
}

/// <summary>Заголовок группы в плоском списке (дубликаты).</summary>
public sealed class GroupRow
{
    public string Title { get; init; } = "";
}

public static class Cleaner
{
    private static string H(params string[] p) => Path.Combine(new[] { Plat.Home }.Concat(p).ToArray());
    private static string NameOf(string p) => Path.GetFileName(p.TrimEnd(Path.DirectorySeparatorChar));

    public static List<CleanItem> Categories(Os os)
    {
        var list = os switch { Os.Mac => Mac(), Os.Linux => Linux(), _ => new List<CleanItem>() };
        foreach (var c in list) c.DefaultOn = c.On;
        return list;
    }

    // Chromium-браузеры: только кэши, никогда — Cookies, History, Login Data, Local Storage
    private static string[] Chromium(string cacheRoot, string profileRoot) => new[]
    {
        Path.Combine(cacheRoot, "*", "Cache"), Path.Combine(cacheRoot, "*", "Code Cache"), Path.Combine(cacheRoot, "*", "GPUCache"),
        Path.Combine(profileRoot, "*", "Cache"), Path.Combine(profileRoot, "*", "Code Cache"), Path.Combine(profileRoot, "*", "GPUCache"),
        Path.Combine(profileRoot, "*", "Service Worker", "CacheStorage"), Path.Combine(profileRoot, "*", "DawnCache"),
        Path.Combine(profileRoot, "*", "DawnGraphiteCache"), Path.Combine(profileRoot, "GrShaderCache"), Path.Combine(profileRoot, "ShaderCache"),
        Path.Combine(profileRoot, "GraphiteDawnCache"),
    };

    private static string[] Electron(string root) => new[]
    {
        Path.Combine(root, "Cache"), Path.Combine(root, "Code Cache"), Path.Combine(root, "GPUCache"),
        Path.Combine(root, "Service Worker", "CacheStorage"), Path.Combine(root, "DawnCache"), Path.Combine(root, "logs"),
    };

    // ~/Library/Caches: всё, что начинается с com.apple., оставляем системе (часть этих кэшей защищена SIP или нужна iCloud)
    private static readonly HashSet<string> MacKeep = new(StringComparer.OrdinalIgnoreCase)
        { "CloudKit", "FamilyCircle", "GameKit", "GeoServices", "PassKit", "Metla", "com.metla.cleaner", "storeassetd", "SiriTTS", "familycircled",
          "huggingface", "pypoetry", "JetBrains", "pre-commit", "bazel", "obexd" }; // токены, venv, Local History — не кэш

    private static bool MacCacheOk(string p)
    {
        var n = NameOf(p);
        return !n.StartsWith("com.apple.", StringComparison.OrdinalIgnoreCase) && !MacKeep.Contains(n) && Directory.Exists(p);
    }

    private static List<CleanItem> Mac()
    {
        var appSup = H("Library", "Application Support");
        var caches = H("Library", "Caches");
        return new List<CleanItem>
        {
            new() { Id = "mcaches", Group = "macOS", Name = "Кэши программ", Note = "~/Library/Caches, кроме системных com.apple.*; файлы старше суток",
                    Paths = new[] { Path.Combine(caches, "*") }, Accept = MacCacheOk, MinAgeHours = 24, On = true, Generic = true },
            new() { Id = "mlogs", Group = "macOS", Name = "Журналы программ", Note = "~/Library/Logs, старше 7 дней", Kind = Kind.Log,
                    Paths = new[] { H("Library", "Logs", "*") }, Accept = p => NameOf(p) != "DiagnosticReports", MinAgeHours = 24 * 7, On = true, Generic = true },
            new() { Id = "mcrash", Group = "macOS", Name = "Отчёты о сбоях", Note = "~/Library/Logs/DiagnosticReports", Kind = Kind.Log,
                    Paths = new[] { H("Library", "Logs", "DiagnosticReports") }, On = true },
            new() { Id = "msyscache", Group = "macOS", Name = "Системные кэши программ", Note = "/Library/Caches, кроме com.apple.*", Admin = true,
                    Paths = new[] { "/Library/Caches/*" }, Accept = MacCacheOk, MinAgeHours = 24 * 7 },
            new() { Id = "msyslog", Group = "macOS", Name = "Старые системные журналы", Note = "/private/var/log: *.gz, *.bz2, старше 7 дней", Admin = true, Kind = Kind.Log,
                    Paths = new[] { "/private/var/log" }, Names = new[] { "*.gz", "*.bz2", "*.[0-9]", "*.old" }, MinAgeHours = 24 * 7 },
            new() { Id = "mcores", Group = "macOS", Name = "Дампы ядра", Note = "/cores/core.*", Admin = true, Kind = Kind.Log,
                    Paths = new[] { "/cores" }, Names = new[] { "core.*" } },
            new() { Id = "trash", Group = "macOS", Name = "Корзина", Note = "~/.Trash — очищается безвозвратно", Kind = Kind.Trash, Paths = Trash.ContentDirs },

            new() { Id = "safari", Group = "Браузеры", Name = "Safari", Note = "только кэш; история и cookies не затрагиваются", On = true,
                    Paths = new[] { Path.Combine(caches, "com.apple.Safari"), H("Library", "Containers", "com.apple.Safari", "Data", "Library", "Caches") } },
            new() { Id = "chrome", Group = "Браузеры", Name = "Google Chrome", Note = "Cache, Code Cache, GPUCache", On = true,
                    Paths = Chromium(Path.Combine(caches, "Google", "Chrome"), Path.Combine(appSup, "Google", "Chrome")) },
            new() { Id = "edge", Group = "Браузеры", Name = "Microsoft Edge", Note = "Cache, Code Cache, GPUCache", On = true,
                    Paths = Chromium(Path.Combine(caches, "Microsoft Edge"), Path.Combine(appSup, "Microsoft Edge")) },
            new() { Id = "brave", Group = "Браузеры", Name = "Brave", Note = "Cache, Code Cache, GPUCache", On = true,
                    Paths = Chromium(Path.Combine(caches, "BraveSoftware", "Brave-Browser"), Path.Combine(appSup, "BraveSoftware", "Brave-Browser")) },
            new() { Id = "firefox", Group = "Браузеры", Name = "Firefox", Note = "cache2", On = true,
                    Paths = new[] { Path.Combine(caches, "Firefox", "Profiles", "*", "cache2") } },

            new() { Id = "telegram", Group = "Программы", Name = "Telegram (медиа)", Note = "кэш медиа Telegram Desktop; закройте Telegram, переписка не удаляется",
                    Paths = new[] { Path.Combine(appSup, "Telegram Desktop", "tdata", "user_data") } },
            new() { Id = "discord", Group = "Программы", Name = "Discord", Note = "Cache, Code Cache, GPUCache", On = true, Paths = Electron(Path.Combine(appSup, "discord")) },
            new() { Id = "slack", Group = "Программы", Name = "Slack", Note = "Cache, Code Cache, GPUCache", On = true, Paths = Electron(Path.Combine(appSup, "Slack")) },
            new() { Id = "zoom", Group = "Программы", Name = "Zoom", Note = "кэш и журналы", On = true,
                    Paths = new[] { Path.Combine(caches, "us.zoom.xos"), H("Library", "Logs", "zoom.us") } },

            new() { Id = "xderived", Group = "Xcode", Name = "DerivedData", Note = "промежуточные файлы сборки; Xcode пересоберёт", On = true,
                    Paths = new[] { H("Library", "Developer", "Xcode", "DerivedData", "*") } },
            new() { Id = "xdevsupport", Group = "Xcode", Name = "iOS DeviceSupport", Note = "символы устройств; скачаются при подключении", On = true,
                    Paths = new[] { H("Library", "Developer", "Xcode", "iOS DeviceSupport", "*"), H("Library", "Developer", "Xcode", "watchOS DeviceSupport", "*") }, MinAgeHours = 24 * 30 },
            new() { Id = "xsimcache", Group = "Xcode", Name = "Кэши симуляторов", Note = "CoreSimulator/Caches", On = true,
                    Paths = new[] { H("Library", "Developer", "CoreSimulator", "Caches") } },
            new() { Id = "xarchives", Group = "Xcode", Name = "Архивы Xcode", Note = "Archives — нужны для символикации сбоев опубликованных версий", Kind = Kind.Log,
                    Paths = new[] { H("Library", "Developer", "Xcode", "Archives", "*") } },
            new() { Id = "brew", Group = "Для разработчиков", Name = "Homebrew", Note = "brew cleanup --prune=all",
                    Paths = new[] { Path.Combine(caches, "Homebrew") }, Command = () => Plat.Which("brew") is { } b ? $"{Plat.Q(b)} cleanup --prune=all" : null },
            new() { Id = "npm", Group = "Для разработчиков", Name = "npm, yarn, pnpm", Note = "~/.npm/_cacache, Yarn, pnpm",
                    Paths = new[] { H(".npm", "_cacache"), Path.Combine(caches, "Yarn"), Path.Combine(caches, "pnpm"), H("Library", "pnpm", "store") } },
            new() { Id = "pip", Group = "Для разработчиков", Name = "pip", Note = "~/Library/Caches/pip", Paths = new[] { Path.Combine(caches, "pip") } },
            new() { Id = "gradle", Group = "Для разработчиков", Name = "Gradle", Note = "~/.gradle/caches",
                    Paths = new[] { H(".gradle", "caches") } },
            new() { Id = "maven", Group = "Для разработчиков", Name = "Maven", Note = "~/.m2/repository — только в Корзину: артефакты mvn install больше нигде нет", Kind = Kind.Log,
                    Paths = new[] { H(".m2", "repository") } },
            new() { Id = "cargo", Group = "Для разработчиков", Name = "Cargo и Go", Note = "~/.cargo/registry/cache, кэш сборки Go",
                    Paths = new[] { H(".cargo", "registry", "cache"), Path.Combine(caches, "go-build") } },
            new() { Id = "nuget", Group = "Для разработчиков", Name = "NuGet", Note = "~/.nuget/packages", Paths = new[] { H(".nuget", "packages") } },
        };
    }

    // ~/.cache: пропускаем почту, ключи и базы, которые долго восстанавливаются или хранят настройки
    private static readonly string[] LinuxKeep =
        { "metla", "dconf", "evolution", "thunderbird", "geary", "kmail2", "akonadi", "keyring", "gnupg", "kwallet", "ibus", "tracker", "tracker3", "flatpak", "gnome-software",
          "huggingface", "pypoetry", "jetbrains", "pre-commit", "bazel", "obexd" };

    private static bool LinuxCacheOk(string p)
    {
        var n = NameOf(p).ToLowerInvariant();
        return Directory.Exists(p) && !LinuxKeep.Any(k => n.StartsWith(k, StringComparison.Ordinal));
    }

    /// <summary>Файл — дамп памяти ELF (e_type = ET_CORE), а не папка или проект с именем core.</summary>
    public static bool IsElfCore(string p)
    {
        try
        {
            if (!File.Exists(p)) return false;
            using var f = File.OpenRead(p);
            var b = new byte[18];
            if (f.Read(b, 0, 18) < 18) return false;
            return b[0] == 0x7f && b[1] == (byte)'E' && b[2] == (byte)'L' && b[3] == (byte)'F' && (b[5] == 1 ? b[16] : b[17]) == 4;
        }
        catch { return false; }
    }

    private static (string tool, string script, string[] paths)? PackageManager()
    {
        if (Plat.Which("apt-get") != null) return ("APT", "apt-get clean", new[] { "/var/cache/apt/archives" });
        if (Plat.Which("dnf") != null) return ("DNF", "dnf clean packages", new[] { "/var/cache/dnf", "/var/cache/libdnf5" });
        if (Plat.Which("pacman") != null)
            return ("Pacman", Plat.Which("paccache") != null ? "paccache -rk2" : "pacman -Sc --noconfirm", new[] { "/var/cache/pacman/pkg" });
        if (Plat.Which("zypper") != null) return ("Zypper", "zypper clean --all", new[] { "/var/cache/zypp/packages" });
        return null;
    }

    public static long ParseSize(string s)
    {
        var m = Regex.Match(s, @"([\d.]+)\s*([KMGT]?)i?B?\b", RegexOptions.IgnoreCase);
        if (!m.Success || !double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) return 0;
        int pow = "BKMGT".IndexOf(char.ToUpperInvariant(m.Groups[2].Value.FirstOrDefault('B')));
        return (long)(v * Math.Pow(1024, Math.Max(pow, 0)));
    }

    private static long JournalSize()
    {
        var (code, outp) = Plat.Run("journalctl", "--disk-usage");
        var m = Regex.Match(outp, @"take up ([\d.]+\s*[KMGT]?)");
        return code == 0 && m.Success ? ParseSize(m.Groups[1].Value) : 0;
    }

    /// <summary>Отключённые ревизии snap: (имя, ревизия).</summary>
    public static List<(string name, string rev)> SnapDisabled(string? listing = null)
    {
        listing ??= Plat.Run("snap", "list", "--all").output;
        var res = new List<(string, string)>();
        foreach (var line in listing.Split('\n').Skip(1))
        {
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 3 && line.Contains("disabled")) res.Add((p[0], p[2]));
        }
        return res;
    }

    private static List<CleanItem> Linux()
    {
        var cache = H(".cache");
        var config = H(".config");
        var pm = PackageManager();
        return new List<CleanItem>
        {
            new() { Id = "lcache", Group = "Linux", Name = "Кэши программ", Note = "~/.cache, по папке на программу; файлы старше суток",
                    Paths = new[] { Path.Combine(cache, "*") }, Accept = LinuxCacheOk, MinAgeHours = 24, On = true, Generic = true },
            new() { Id = "thumbs", Group = "Linux", Name = "Эскизы", Note = "~/.cache/thumbnails", On = true, Paths = new[] { Path.Combine(cache, "thumbnails") } },
            new() { Id = "ucores", Group = "Linux", Name = "Дампы памяти в домашней папке", Note = "~/core, ~/core.* (только настоящие дампы ELF)", Kind = Kind.Log, On = true,
                    Paths = new[] { H("core"), H("core.*") }, Accept = IsElfCore },
            new() { Id = "trash", Group = "Linux", Name = "Корзина", Note = "~/.local/share/Trash — очищается безвозвратно", Kind = Kind.Trash, Paths = Trash.ContentDirs },
            new() { Id = "journal", Group = "Linux", Name = "Журнал systemd", Note = "journalctl --vacuum-size=100M --vacuum-time=2weeks", Admin = true, Kind = Kind.Log,
                    Probe = JournalSize, Command = () => Plat.Which("journalctl") != null ? "journalctl --vacuum-size=100M --vacuum-time=2weeks" : null },
            new() { Id = "varlog", Group = "Linux", Name = "Старые системные журналы", Note = "/var/log: *.gz, *.1, *.old — старше 7 дней", Admin = true, Kind = Kind.Log,
                    Paths = new[] { "/var/log" }, Names = new[] { "*.gz", "*.xz", "*.bz2", "*.[0-9]", "*.old" }, MinAgeHours = 24 * 7 },
            new() { Id = "syscores", Group = "Linux", Name = "Системные дампы памяти", Note = "/var/lib/systemd/coredump", Admin = true, Kind = Kind.Log,
                    Paths = new[] { "/var/lib/systemd/coredump" } },
            new() { Id = "pkg", Group = "Linux", Name = "Кэш пакетов", Note = pm is { } p0 ? $"{p0.tool}: {p0.script}" : "менеджер пакетов не найден", Admin = true,
                    Paths = pm?.paths ?? Array.Empty<string>(), Command = () => pm?.script },
            new() { Id = "snap", Group = "Linux", Name = "Отключённые версии snap", Note = "snap remove --revision для старых ревизий", Admin = true,
                    Probe = () => SnapDisabled().Sum(s => { try { return new FileInfo($"/var/lib/snapd/snaps/{s.name}_{s.rev}.snap").Length; } catch { return 0L; } }),
                    Command = () => Plat.Which("snap") != null ? "snap list --all | awk '/disabled/{print $1, $3}' | while read n r; do snap remove \"$n\" --revision=\"$r\"; done" : null },
            new() { Id = "flatpak", Group = "Linux", Name = "Неиспользуемые среды Flatpak", Note = "flatpak uninstall --unused",
                    Command = () => Plat.Which("flatpak") != null ? "flatpak uninstall --unused -y --noninteractive" : null },

            new() { Id = "chrome", Group = "Браузеры", Name = "Google Chrome", Note = "Cache, Code Cache, GPUCache", On = true,
                    Paths = Chromium(Path.Combine(cache, "google-chrome"), Path.Combine(config, "google-chrome")) },
            new() { Id = "chromium", Group = "Браузеры", Name = "Chromium", Note = "Cache, Code Cache, GPUCache", On = true,
                    Paths = Chromium(Path.Combine(cache, "chromium"), Path.Combine(config, "chromium"))
                        .Concat(Chromium(H("snap", "chromium", "common", ".cache", "chromium"), H("snap", "chromium", "common", "chromium"))).ToArray() },
            new() { Id = "brave", Group = "Браузеры", Name = "Brave", Note = "Cache, Code Cache, GPUCache", On = true,
                    Paths = Chromium(Path.Combine(cache, "BraveSoftware", "Brave-Browser"), Path.Combine(config, "BraveSoftware", "Brave-Browser")) },
            new() { Id = "firefox", Group = "Браузеры", Name = "Firefox", Note = "cache2 (обычный, snap и flatpak)", On = true,
                    Paths = new[] { Path.Combine(cache, "mozilla", "firefox", "*", "cache2"), H("snap", "firefox", "common", ".cache", "mozilla", "firefox", "*", "cache2"),
                                    H(".var", "app", "org.mozilla.firefox", "cache", "mozilla", "firefox", "*", "cache2") } },

            new() { Id = "telegram", Group = "Программы", Name = "Telegram (медиа)", Note = "кэш медиа Telegram Desktop; закройте Telegram, переписка не удаляется",
                    Paths = new[] { H(".local", "share", "TelegramDesktop", "tdata", "user_data") } },
            new() { Id = "discord", Group = "Программы", Name = "Discord", Note = "Cache, Code Cache, GPUCache", On = true, Paths = Electron(Path.Combine(config, "discord")) },
            new() { Id = "slack", Group = "Программы", Name = "Slack", Note = "Cache, Code Cache, GPUCache", On = true, Paths = Electron(Path.Combine(config, "Slack")) },

            new() { Id = "npm", Group = "Для разработчиков", Name = "npm, yarn, pnpm", Note = "~/.npm/_cacache, ~/.cache/yarn, pnpm store",
                    Paths = new[] { H(".npm", "_cacache"), Path.Combine(cache, "yarn"), Path.Combine(cache, "pnpm"), H(".local", "share", "pnpm", "store") } },
            new() { Id = "pip", Group = "Для разработчиков", Name = "pip", Note = "~/.cache/pip", Paths = new[] { Path.Combine(cache, "pip") } },
            new() { Id = "gradle", Group = "Для разработчиков", Name = "Gradle", Note = "~/.gradle/caches",
                    Paths = new[] { H(".gradle", "caches") } },
            new() { Id = "maven", Group = "Для разработчиков", Name = "Maven", Note = "~/.m2/repository — только в Корзину: артефакты mvn install больше нигде нет", Kind = Kind.Log,
                    Paths = new[] { H(".m2", "repository") } },
            new() { Id = "cargo", Group = "Для разработчиков", Name = "Cargo и Go", Note = "~/.cargo/registry/cache, ~/.cache/go-build",
                    Paths = new[] { H(".cargo", "registry", "cache"), Path.Combine(cache, "go-build") } },
            new() { Id = "nuget", Group = "Для разработчиков", Name = "NuGet", Note = "~/.nuget/packages", Paths = new[] { H(".nuget", "packages") } },
        };
    }

    // ── Пресеты
    private static readonly HashSet<string> QuickSet = new()
        { "safari", "chrome", "chromium", "edge", "brave", "firefox", "thumbs", "mcrash", "discord", "slack", "zoom" };
    private static readonly HashSet<string> NeverAuto = new() { "trash", "telegram", "xarchives", "maven" };

    /// <summary>quick — самое безопасное; normal — по умолчанию; deep — всё, кроме корзины, Telegram, архивов и пунктов администратора.</summary>
    public static void ApplyPreset(IEnumerable<CleanItem> items, string preset)
    {
        foreach (var c in items)
            c.On = preset switch
            {
                "quick" => QuickSet.Contains(c.Id),
                "normal" => c.DefaultOn,
                "deep" => !NeverAuto.Contains(c.Id) && !c.Admin,
                _ => false,
            };
    }

    public static bool GlobMatch(string name, string glob)
    {
        var re = new System.Text.StringBuilder("^");
        foreach (var ch in glob)
            re.Append(ch switch { '*' => ".*", '?' => ".", '[' => "[", ']' => "]", _ => Regex.Escape(ch.ToString()) });
        return Regex.IsMatch(name, re.Append('$').ToString());
    }

    /// <summary>Разворачивает шаблоны вида ~/.cache/*/Cache в существующие пути.</summary>
    public static IEnumerable<string> Expand(string pattern)
    {
        var sep = Path.DirectorySeparatorChar;
        if (!pattern.Contains('*') && !pattern.Contains('?'))
        {
            if (Directory.Exists(pattern) || File.Exists(pattern)) yield return pattern;
            yield break;
        }
        var parts = pattern.Split(sep);
        IEnumerable<string> cur = new[] { parts[0].Length == 0 ? sep.ToString() : parts[0] + sep };
        for (int i = 1; i < parts.Length; i++)
        {
            var part = parts[i];
            bool last = i == parts.Length - 1;
            var next = new List<string>();
            foreach (var c in cur)
            {
                if (!Directory.Exists(c)) continue;
                if (part.Contains('*') || part.Contains('?'))
                {
                    try
                    {
                        next.AddRange(last ? Directory.EnumerateFileSystemEntries(c, part, Walk.Shallow) : Directory.EnumerateDirectories(c, part, Walk.Shallow));
                    }
                    catch { }
                }
                else next.Add(Path.Combine(c, part));
            }
            cur = next;
        }
        foreach (var p in cur)
            if (Directory.Exists(p) || File.Exists(p)) yield return p;
    }

    /// <summary>Разворачивает шаблоны и убирает пересечения: каждая папка достаётся одной категории.</summary>
    public static void Plan(IEnumerable<CleanItem> items)
    {
        var taken = new List<string>();
        bool Overlaps(string p) => taken.Any(t => Safety.Under(p, t) || Safety.Under(t, p));
        foreach (var c in items.Where(c => !c.Generic).Concat(items.Where(c => c.Generic)))
        {
            var roots = new List<string>();
            foreach (var p in c.Paths.SelectMany(Expand))
            {
                string full;
                try { full = Safety.N(p); } catch { continue; }
                if (c.Accept != null && !c.Accept(full)) continue;
                if (c.Kind != Kind.Trash && !Safety.CleanAllowed(full)) continue;
                if (Linked(full)) continue;
                if (Overlaps(full)) continue;
                taken.Add(full);
                roots.Add(full);
            }
            c.Roots = roots;
        }
    }

    /// <summary>Корень или его папка внутри Home — ссылка: очистка ушла бы в чужое место, которое Safety не проверял.</summary>
    private static bool Linked(string full)
    {
        try
        {
            for (var d = new DirectoryInfo(full); d != null && Safety.Under(d.FullName, Plat.Home) && !Safety.N(d.FullName).Equals(Safety.N(Plat.Home), StringComparison.OrdinalIgnoreCase); d = d.Parent)
                if (d.Exists && Walk.IsLink(d)) return true;
            if (File.Exists(full) && Walk.IsLink(new FileInfo(full))) return true;
            return false;
        }
        catch { return true; }
    }

    public sealed record Result(long Found, int Files, long Removed, int Failed, string Message = "");

    private static bool FileOk(CleanItem c, FileInfo f, DateTime now)
    {
        if (c.Names != null && !c.Names.Any(g => GlobMatch(f.Name, g))) return false;
        if (c.MinAgeHours > 0 && (now - Walk.Touched(f)).TotalHours < c.MinAgeHours) return false;
        return c.Kind == Kind.Trash || (!Safety.Sensitive(f.FullName) && !Safety.Excluded(f.FullName));
    }

    /// <summary>Подсчёт без удаления.</summary>
    public static Result Count(CleanItem c, CancellationToken ct = default)
    {
        if (c.Probe != null) { long v = 0; try { v = c.Probe(); } catch { } return new Result(v, 0, 0, 0); }
        long found = 0; int files = 0;
        var now = DateTime.Now;
        foreach (var root in c.Roots)
            foreach (var f in Walk.Files(root, ct))
            {
                try { if (!FileOk(c, f, now)) continue; found += f.Length; files++; } catch { }
            }
        return new Result(found, files, 0, 0);
    }

    /// <summary>Сценарий sh для пунктов администратора (выполняется одним запросом пароля). null — нечего делать.</summary>
    public static string? AdminScript(CleanItem c)
    {
        if (!c.Admin) return null;
        if (c.Command != null) return c.Command();
        var lines = new List<string>();
        foreach (var r in c.Roots.Where(Safety.CleanAllowed))
        {
            var names = c.Names == null ? "" : "\\( " + string.Join(" -o ", c.Names.Select(n => "-name " + Plat.Q(n))) + " \\) ";
            var age = c.MinAgeHours > 0 ? $"-mmin +{(int)(c.MinAgeHours * 60)} " : "";
            lines.Add($"find {Plat.Q(r)} -xdev -type f {names}{age}-delete");
            if (c.Names == null) lines.Add($"find {Plat.Q(r)} -xdev -mindepth 1 -type d -empty -delete");
        }
        return lines.Count == 0 ? null : string.Join("; ", lines);
    }

    /// <summary>
    /// Очистка категории без прав администратора. Кэши — в Корзину или (permanent) безвозвратно;
    /// журналы — всегда в Корзину; сама Корзина — безвозвратно.
    /// </summary>
    public static Result Clean(CleanItem c, bool permanent, CancellationToken ct = default)
    {
        if (c.Admin) return new Result(0, 0, 0, 0, Loc.T("нужны права администратора"));
        if (c.Command != null)
        {
            var cmd = c.Command();
            if (cmd == null) return new Result(0, 0, 0, 0, Loc.T("команда недоступна"));
            var before = Count(c).Found;
            var (code, outp) = Plat.Run("/bin/sh", new[] { "-c", cmd }, 30 * 60 * 1000);
            var after = Count(c).Found;
            return new Result(before, 0, Math.Max(0, before - after), code == 0 ? 0 : 1, code == 0 ? "" : outp.Trim().Split('\n').LastOrDefault() ?? "");
        }
        var now = DateTime.Now;
        long found = 0, removed = 0; int files = 0, failed = 0;
        bool forever = c.Kind == Kind.Trash || (permanent && c.Kind == Kind.Cache);
        foreach (var root in c.Roots)
        {
            if (ct.IsCancellationRequested) break;
            if (c.Kind != Kind.Trash && !Safety.CleanAllowed(root)) continue; // повторная проверка прямо перед удалением
            if (Linked(root)) continue;
            if (forever)
            {
                foreach (var f in Walk.Files(root, ct))
                {
                    long len;
                    try { if (!FileOk(c, f, now)) continue; len = f.Length; } catch { continue; }
                    found += len; files++;
                    try { f.Delete(); removed += len; } catch { failed++; }
                }
                Walk.PruneEmpty(root, TimeSpan.FromHours(c.MinAgeHours));
            }
            else
            {
                // в Корзину уходят целые подпапки кэша, а не тысячи отдельных файлов
                IEnumerable<FileSystemInfo> entries;
                if (File.Exists(root)) entries = new[] { new FileInfo(root) };
                else { try { entries = new DirectoryInfo(root).EnumerateFileSystemInfos("*", Walk.Shallow).ToList(); } catch { continue; } }
                foreach (var e in entries)
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        if (Safety.Sensitive(e.FullName) || Safety.Excluded(e.FullName)) continue;
                        if (c.MinAgeHours > 0 && (now - Walk.Touched(e)).TotalHours < c.MinAgeHours) continue;
                        if (c.Names != null && (e is not FileInfo || !c.Names.Any(g => GlobMatch(e.Name, g)))) continue;
                        long len = e is FileInfo fi ? fi.Length : Walk.Size(e.FullName, ct);
                        int n = e is FileInfo ? 1 : Walk.Files(e.FullName, ct).Count();
                        found += len; files += n;
                        if (Trash.Move(e.FullName) == null) removed += len; else failed++;
                    }
                    catch { failed++; }
                }
            }
        }
        return new Result(found, files, removed, failed);
    }

    /// <summary>Самые крупные файлы категории — для просмотра перед удалением.</summary>
    public static List<FileInfo> Preview(CleanItem c, int max = 300)
    {
        var top = new PriorityQueue<FileInfo, long>();
        var now = DateTime.Now;
        foreach (var root in c.Roots)
            foreach (var f in Walk.Files(root))
            {
                try
                {
                    if (!FileOk(c, f, now)) continue;
                    top.Enqueue(f, f.Length);
                    if (top.Count > max) top.Dequeue();
                }
                catch { }
            }
        var res = new List<FileInfo>();
        while (top.TryDequeue(out var f, out _)) res.Add(f);
        res.Reverse();
        return res;
    }

    public static void LoadSelection(IEnumerable<CleanItem> items)
    {
        foreach (var c in items)
            if (Settings.Current.Clean.TryGetValue(c.Id, out var on)) c.On = on;
    }

    public static void SaveSelection(IEnumerable<CleanItem> items)
    {
        // пункты администратора и корзина не запоминаются включёнными — каждый раз явный выбор
        Settings.Current.Clean = items.ToDictionary(c => c.Id, c => c.On && !c.Admin && c.Kind != Kind.Trash);
        Settings.Save();
    }
}
