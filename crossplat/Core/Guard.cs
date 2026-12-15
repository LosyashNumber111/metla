using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Metla.Core;

/// <summary>Строка «Автозагрузки и безопасности».</summary>
public sealed class SecItem : Observable
{
    public string Source { get; init; } = "";
    public string Name { get; init; } = "";
    public string Command { get; init; } = "";
    public string Path { get; init; } = "";
    public int Level { get; set; }
    public List<string> Reasons { get; } = new();
    /// <summary>launchd, login, desktop, desktop-system, systemd; пусто — отключить нельзя.</summary>
    public string DisableKind { get; init; } = "";
    public bool Admin { get; init; }
    public bool CanDisable => DisableKind.Length > 0;
    public string LevelText => Loc.T(Level switch { 2 => "подозрительно", 1 => "на заметку", _ => "обычно" });
    public string ReasonText => string.Join("; ", Reasons.Select(Loc.T));
    public bool IsBad => Level == 2;
    public bool IsPlain => Level == 0;
    public string SourceText => Loc.T(Source);
    public string Title => string.IsNullOrEmpty(Name) ? Command : Name;
    public string Sub => string.Join("  ·  ", new[] { Loc.T(Source), Command, ReasonText }.Where(s => s.Length > 0));
}

public sealed class Disabled
{
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Original { get; set; } = "";
    public string Backup { get; set; } = "";
    public bool Admin { get; set; }
    public DateTime When { get; set; }
    public string Title => $"{Name}  ·  {Fmt.Date(When)}  ·  {Original}";
}

public sealed class Conn
{
    public string Proto { get; init; } = "";
    public string Local { get; init; } = "";
    public string Remote { get; init; } = "";
    public string State { get; init; } = "";
    public string Process { get; init; } = "";
    public int Pid { get; init; }
    public string Flag { get; set; } = "";
    public int Level { get; set; }
    public string LevelText => Level == 0 ? "" : Loc.T(Flag);
    public bool Flagged => Level > 0;
    public string Title => $"{(Process.Length > 0 ? Process : "?")} {(Pid > 0 ? "(" + Pid + ")" : "")}";
    public string Sub => $"{Proto}  {Local} → {(Remote.Length > 0 ? Remote : "*")}  {State}";
}

public static class Guard
{
    // ── Признаки
    private static readonly (Regex re, string why, int level)[] LinePatterns =
    {
        (new(@"(curl|wget)[^|;\n]*\|\s*(sudo\s+)?(ba|z|da)?sh\b", RegexOptions.IgnoreCase), "скачивает и сразу выполняет сценарий", 2),
        (new(@"base64\s+(-d|--decode|-D)[^|\n]*\|\s*(ba|z)?sh", RegexOptions.IgnoreCase), "выполняет закодированный base64 код", 2),
        (new(@"nohup\s+.*(/tmp/|/dev/shm/|/var/tmp/)", RegexOptions.IgnoreCase), "фоновый запуск из временной папки", 2),
        (new(@"xmrig|stratum\+(tcp|ssl)|cpuminer|minerd|nicehash|cryptonight", RegexOptions.IgnoreCase), "признаки майнера", 2),
        (new(@"python[23]?\s+-c\s+.*(socket|exec\(|base64)", RegexOptions.IgnoreCase), "встроенный код Python", 1),
        (new(@"osascript\s+-e", RegexOptions.IgnoreCase), "запускает AppleScript", 1),
        (new(@"(/dev/tcp/|nc\s+-e|ncat\s+-e)", RegexOptions.IgnoreCase), "обратное подключение к сети", 2),
    };

    private static readonly string[] TempDirs = { "/tmp/", "/var/tmp/", "/dev/shm/", "/private/tmp/", "/private/var/tmp/", "/Users/Shared/" };
    private static readonly HashSet<string> NormalHidden = new(StringComparer.OrdinalIgnoreCase)
        { ".local", ".config", ".cargo", ".npm", ".nvm", ".deno", ".bun", ".dotnet", ".volta", ".rbenv", ".pyenv", ".sdkman", ".rustup", ".vscode", ".docker", ".linuxbrew", ".nix-profile", ".asdf", ".pnpm" };

    /// <summary>Оценка строки запуска и исполняемого файла. Чистая функция — проверяется в --selftest.</summary>
    public static (int level, List<string> reasons) Judge(string command, string? binary, bool checkFile = true)
    {
        var reasons = new List<string>();
        int level = 0;
        void Add(int l, string why) { level = Math.Max(level, l); if (!reasons.Contains(why)) reasons.Add(why); }
        foreach (var (re, why, l) in LinePatterns) if (re.IsMatch(command)) Add(l, why);
        if (!string.IsNullOrEmpty(binary))
        {
            if (TempDirs.Any(t => binary.StartsWith(t, StringComparison.Ordinal))) Add(2, "запускается из временной папки");
            if (binary.StartsWith(Plat.Home + "/", StringComparison.Ordinal))
            {
                var rel = binary[(Plat.Home.Length + 1)..].Split('/');
                if (rel.Take(rel.Length - 1).Any(s => s.StartsWith('.') && !NormalHidden.Contains(s)) || rel[^1].StartsWith('.'))
                    Add(1, "лежит в скрытой папке");
            }
            if (checkFile && binary.StartsWith('/') && !File.Exists(binary)) Add(1, "файл программы не найден");
        }
        return (level, reasons);
    }

    // ── Разбор форматов (чистые функции)

    public sealed record LaunchInfo(string Label, string Program, string[] Args, bool RunAtLoad, bool KeepAlive);

    public static LaunchInfo ParsePlist(string xml)
    {
        var dict = XDocument.Parse(xml).Root?.Element("dict");
        string label = "", program = "";
        var args = new List<string>();
        bool run = false, keep = false;
        if (dict != null)
        {
            var els = dict.Elements().ToList();
            for (int i = 0; i + 1 < els.Count; i++)
            {
                if (els[i].Name != "key") continue;
                var v = els[i + 1];
                switch (els[i].Value)
                {
                    case "Label": label = v.Value; break;
                    case "Program": program = v.Value; break;
                    case "ProgramArguments": args = v.Elements("string").Select(e => e.Value).ToList(); break;
                    case "RunAtLoad": run = v.Name == "true"; break;
                    case "KeepAlive": keep = v.Name != "false"; break;
                }
            }
        }
        if (program.Length == 0 && args.Count > 0) program = args[0];
        return new LaunchInfo(label, program, args.ToArray(), run, keep);
    }

    public sealed record DesktopInfo(string Name, string Exec, bool Hidden);

    public static DesktopInfo ParseDesktop(string text)
    {
        string name = "", exec = "";
        bool hidden = false, inMain = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { inMain = line == "[Desktop Entry]"; continue; }
            if (!inMain) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var k = line[..eq].Trim();
            var v = line[(eq + 1)..].Trim();
            if (k == "Name") name = v;
            else if (k == "Exec") exec = v;
            else if ((k == "Hidden" && v.Equals("true", StringComparison.OrdinalIgnoreCase)) || (k == "X-GNOME-Autostart-enabled" && v.Equals("false", StringComparison.OrdinalIgnoreCase))) hidden = true;
        }
        return new DesktopInfo(name, exec, hidden);
    }

    /// <summary>Первое слово команды, найденное в PATH.</summary>
    public static string FirstWord(string cmd)
    {
        var m = Regex.Match(cmd.Trim(), "^(\"[^\"]+\"|'[^']+'|\\S+)");
        var w = m.Success ? m.Value.Trim('"', '\'') : "";
        if (w is "env" or "/usr/bin/env" or "sh" or "bash" or "/bin/sh" or "/bin/bash")
        {
            var rest = cmd.Trim()[m.Length..].Trim();
            if (w.EndsWith("env")) { while (Regex.IsMatch(rest, @"^\S+=\S*\s")) rest = Regex.Replace(rest, @"^\S+=\S*\s+", ""); return rest.Length > 0 ? FirstWord(rest) : w; }
        }
        if (w.Length > 0 && !w.Contains('/')) w = Plat.Which(w) ?? w;
        return w;
    }

    // ── Сетевые порты: майнинг-пулы, Tor, IRC
    private static readonly HashSet<int> MinerPorts = new() { 3333, 3334, 3357, 4444, 5555, 5556, 7777, 9999, 14433, 14444, 45560, 45700 };
    private static readonly HashSet<int> TorPorts = new() { 9001, 9030, 9050, 9051, 9150 };

    public static void FlagConn(Conn c)
    {
        var port = PortOf(c.Remote);
        if (port == 0) return;
        if (MinerPorts.Contains(port)) { c.Flag = "порт майнинг-пулов"; c.Level = 1; }
        else if (TorPorts.Contains(port)) { c.Flag = "порт сети Tor"; c.Level = 1; }
        else if (port is >= 6660 and <= 6669 or 6697 or 7000) { c.Flag = "порт IRC"; c.Level = 1; }
        var (l, why) = Judge(c.Process, null, false);
        if (l > 0) { c.Flag = string.Join("; ", why); c.Level = 2; }
    }

    public static int PortOf(string addr)
    {
        int i = addr.LastIndexOf(':');
        return i >= 0 && int.TryParse(addr[(i + 1)..], out var p) ? p : 0;
    }

    /// <summary>Строка «ss -tunpH»: Netid State Recv-Q Send-Q Local Peer [users:(("name",pid=1,fd=3))].</summary>
    public static Conn? ParseSs(string line)
    {
        var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length < 6) return null;
        var proc = Regex.Match(line, "users:\\(\\(\"([^\"]+)\",pid=(\\d+)");
        return new Conn
        {
            Proto = p[0], State = p[1], Local = p[4], Remote = p[5] is "*:*" or "0.0.0.0:*" or "[::]:*" ? "" : p[5],
            Process = proc.Success ? proc.Groups[1].Value : "", Pid = proc.Success ? int.Parse(proc.Groups[2].Value) : 0,
        };
    }

    /// <summary>Строка «lsof -i -n -P»: COMMAND PID USER FD TYPE DEVICE SIZE/OFF NODE NAME.</summary>
    public static Conn? ParseLsof(string line)
    {
        var m = Regex.Match(line, @"^(\S+)\s+(\d+)\s+\S+\s+\S+\s+IPv[46]\s+\S+\s+\S+\s+(TCP|UDP)\s+(\S+)(?:\s+\((\w+)\))?");
        if (!m.Success) return null;
        var name = m.Groups[4].Value;
        var parts = name.Split("->");
        return new Conn
        {
            Process = m.Groups[1].Value.Replace("\\x20", " "), Pid = int.Parse(m.Groups[2].Value), Proto = m.Groups[3].Value.ToLowerInvariant(),
            Local = parts[0], Remote = parts.Length > 1 ? parts[1] : "", State = m.Groups[5].Value,
        };
    }

    public static List<Conn> Connections()
    {
        var res = new List<Conn>();
        if (Plat.Linux)
            foreach (var l in Plat.Run("ss", "-tunapH").output.Split('\n')) { if (ParseSs(l) is { } c) res.Add(c); }
        else if (Plat.Mac)
            foreach (var l in Plat.Run("lsof", "-i", "-n", "-P").output.Split('\n').Skip(1)) { if (ParseLsof(l) is { } c) res.Add(c); }
        foreach (var c in res) FlagConn(c);
        return res.OrderByDescending(c => c.Level).ThenBy(c => c.Process).ToList();
    }

    // ── Проверка автозагрузки, процессов и портов

    public static List<SecItem> Scan(IProgress<string>? progress)
    {
        var list = new List<SecItem>();
        if (Plat.Mac) ScanMac(list, progress);
        else if (Plat.Linux) ScanLinux(list, progress);
        progress?.Report(Loc.T("Профили оболочки…"));
        ScanProfiles(list);
        progress?.Report(Loc.T("Процессы…"));
        ScanProcesses(list);
        progress?.Report(Loc.T("Открытые порты…"));
        ScanPorts(list);
        return list.OrderByDescending(i => i.Level).ThenBy(i => i.Source).ToList();
    }

    private static SecItem Item(string source, string name, string cmd, string path, string? binary, string disable = "", bool admin = false)
    {
        var (level, reasons) = Judge(cmd, binary);
        var it = new SecItem { Source = source, Name = name, Command = cmd, Path = path, Level = level, DisableKind = disable, Admin = admin };
        it.Reasons.AddRange(reasons);
        return it;
    }

    private static void MacSignature(SecItem it, string binary)
    {
        if (!File.Exists(binary)) return;
        var (code, outp) = Plat.Run("/usr/bin/codesign", "-dv", "--verbose=2", binary);
        if (code != 0 && outp.Contains("not signed", StringComparison.OrdinalIgnoreCase))
        {
            it.Reasons.Add("не подписан");
            bool userPlace = binary.StartsWith(Plat.Home + "/", StringComparison.Ordinal) || TempDirs.Any(t => binary.StartsWith(t, StringComparison.Ordinal));
            it.Level = Math.Max(it.Level, userPlace ? 2 : 1);
        }
        else if (Regex.Match(outp, @"Authority=([^\n]+)") is { Success: true } m) it.Reasons.Add("подпись: " + m.Groups[1].Value.Trim());
        if (Plat.Run("/usr/bin/xattr", "-p", "com.apple.quarantine", binary).code == 0)
        {
            it.Reasons.Add("скачан из интернета (карантин)");
            it.Level = Math.Max(it.Level, 1);
        }
    }

    private static void ScanMac(List<SecItem> list, IProgress<string>? progress)
    {
        var dirs = new[]
        {
            (Path.Combine(Plat.Home, "Library", "LaunchAgents"), false), ("/Library/LaunchAgents", true), ("/Library/LaunchDaemons", true),
        };
        foreach (var (dir, admin) in dirs)
        {
            progress?.Report(dir);
            string[] files;
            try { files = Directory.GetFiles(dir, "*.plist"); } catch { continue; }
            foreach (var f in files)
            {
                LaunchInfo info;
                try { info = ParsePlist(Plat.Run("/usr/bin/plutil", "-convert", "xml1", "-o", "-", f).output); }
                catch { info = new LaunchInfo(Path.GetFileNameWithoutExtension(f), "", Array.Empty<string>(), false, false); }
                var cmd = info.Args.Length > 0 ? string.Join(' ', info.Args) : info.Program;
                var it = Item(dir.StartsWith("/Library/LaunchD") ? "Служба launchd" : "Агент launchd", info.Label.Length > 0 ? info.Label : Path.GetFileName(f),
                              cmd, f, info.Program, "launchd", admin);
                if (info.RunAtLoad || info.KeepAlive) it.Reasons.Add("запускается при входе");
                if (info.Program.Length > 0) MacSignature(it, info.Program);
                list.Add(it);
            }
        }
        progress?.Report(Loc.T("Объекты входа…"));
        var (code, outp) = Plat.Run("/usr/bin/osascript", new[] { "-e", "tell application \"System Events\" to get the path of every login item" }, 15000);
        if (code == 0)
            foreach (var p in outp.Trim().Split(", ", StringSplitOptions.RemoveEmptyEntries))
            {
                var path = p.Trim();
                var name = Path.GetFileNameWithoutExtension(path.TrimEnd('/'));
                var it = Item("Объект входа", name, path, path, null, "login");
                if (Directory.Exists(path)) MacSignature(it, path);
                list.Add(it);
            }
    }

    private static void ScanLinux(List<SecItem> list, IProgress<string>? progress)
    {
        var userDir = Path.Combine(Plat.Home, ".config", "autostart");
        foreach (var (dir, system) in new[] { (userDir, false), ("/etc/xdg/autostart", true) })
        {
            progress?.Report(dir);
            string[] files;
            try { files = Directory.GetFiles(dir, "*.desktop"); } catch { continue; }
            foreach (var f in files)
            {
                if (system && File.Exists(Path.Combine(userDir, Path.GetFileName(f)))) continue; // переопределён пользователем
                DesktopInfo d;
                try { d = ParseDesktop(File.ReadAllText(f)); } catch { continue; }
                if (d.Hidden) continue;
                var bin = FirstWord(d.Exec);
                list.Add(Item(system ? "Автозапуск (система)" : "Автозапуск", d.Name.Length > 0 ? d.Name : Path.GetFileName(f), d.Exec, f, bin.StartsWith('/') ? bin : null,
                              system ? "desktop-system" : "desktop"));
            }
        }
        progress?.Report("systemd --user");
        foreach (var line in Plat.Run("systemctl", "--user", "list-unit-files", "--state=enabled", "--no-legend", "--type=service").output.Split('\n'))
        {
            var unit = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (unit == null || !unit.EndsWith(".service") || unit.Contains('@')) continue;
            var cat = Plat.Run("systemctl", "--user", "cat", unit).output;
            var exec = Regex.Match(cat, @"^ExecStart=[-@+!:]*(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
            var file = Regex.Match(cat, @"^# (/\S+)", RegexOptions.Multiline).Groups[1].Value;
            var bin = FirstWord(exec);
            bool own = file.StartsWith(Plat.Home + "/", StringComparison.Ordinal);
            list.Add(Item(own ? "Служба systemd пользователя" : "Служба systemd (пакет)", unit, exec, file, bin.StartsWith('/') ? bin : null, "systemd"));
        }
        progress?.Report("crontab");
        var (code, cron) = Plat.Run("crontab", "-l");
        if (code == 0)
            foreach (var l in cron.Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0 && !s.StartsWith('#') && !Regex.IsMatch(s, @"^\w+=")))
            {
                var parts = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var cmd = string.Join(' ', parts.Skip(l.StartsWith('@') ? 1 : 5));
                var bin = FirstWord(cmd);
                list.Add(Item("Задание cron", "", l, "", bin.StartsWith('/') ? bin : null));
            }
    }

    private static void ScanProfiles(List<SecItem> list)
    {
        foreach (var name in new[] { ".bashrc", ".profile", ".bash_profile", ".bash_login", ".zshrc", ".zprofile", ".zshenv", ".config/fish/config.fish" })
        {
            var f = Path.Combine(Plat.Home, name);
            string[] lines;
            try { lines = File.ReadAllLines(f); } catch { continue; }
            for (int i = 0; i < lines.Length; i++)
            {
                var l = lines[i].Trim();
                if (l.StartsWith('#')) continue;
                var (level, reasons) = Judge(l, null, false);
                if (level == 0) continue;
                var it = new SecItem { Source = "Профиль оболочки", Name = $"~/{name}:{i + 1}", Command = l.Length > 200 ? l[..200] + "…" : l, Path = f, Level = level };
                it.Reasons.AddRange(reasons);
                list.Add(it);
            }
        }
    }

    private static void ScanProcesses(List<SecItem> list)
    {
        if (Plat.Linux)
        {
            string[] pids;
            try { pids = Directory.GetDirectories("/proc").Select(Path.GetFileName).Where(n => n!.All(char.IsDigit)).ToArray()!; } catch { return; }
            foreach (var pid in pids)
            {
                string exe, cmd;
                try { exe = new FileInfo($"/proc/{pid}/exe").LinkTarget ?? ""; } catch { continue; }
                if (exe.Length == 0) continue;
                try { cmd = File.ReadAllText($"/proc/{pid}/cmdline").Replace('\0', ' ').Trim(); } catch { cmd = exe; }
                bool deleted = exe.EndsWith(" (deleted)");
                var bin = deleted ? exe[..^10] : exe;
                var (level, reasons) = Judge(cmd, bin, false);
                if (deleted) { reasons.Add("исполняемый файл удалён после запуска (часто после обновления)"); level = Math.Max(level, TempDirs.Any(t => bin.StartsWith(t)) ? 2 : 1); }
                if (level == 0) continue;
                var it = new SecItem { Source = "Процесс", Name = $"{Path.GetFileName(bin)} (PID {pid})", Command = cmd, Path = bin, Level = level };
                it.Reasons.AddRange(reasons);
                list.Add(it);
            }
        }
        else if (Plat.Mac)
        {
            var comm = new Dictionary<string, string>();
            foreach (var l in Plat.Run("/bin/ps", "-axww", "-o", "pid=", "-o", "comm=").output.Split('\n'))
            {
                var m = Regex.Match(l, @"^\s*(\d+)\s+(.+)$");
                if (m.Success) comm[m.Groups[1].Value] = m.Groups[2].Value.Trim();
            }
            foreach (var l in Plat.Run("/bin/ps", "-axww", "-o", "pid=", "-o", "args=").output.Split('\n'))
            {
                var m = Regex.Match(l, @"^\s*(\d+)\s+(.+)$");
                if (!m.Success) continue;
                var bin = comm.GetValueOrDefault(m.Groups[1].Value, "");
                var (level, reasons) = Judge(m.Groups[2].Value, bin.StartsWith('/') ? bin : null, false);
                if (level == 0) continue;
                var it = new SecItem { Source = "Процесс", Name = $"{Path.GetFileName(bin)} (PID {m.Groups[1].Value})", Command = m.Groups[2].Value, Path = bin, Level = level };
                it.Reasons.AddRange(reasons);
                list.Add(it);
            }
        }
    }

    private static string ExeOf(int pid)
    {
        if (pid <= 0) return "";
        if (Plat.Linux) { try { return new FileInfo($"/proc/{pid}/exe").LinkTarget ?? ""; } catch { return ""; } }
        return Plat.Run("/bin/ps", "-p", pid.ToString(), "-o", "comm=").output.Trim();
    }

    private static readonly string[] SystemPrefixes = { "/usr/", "/bin/", "/sbin/", "/lib/", "/opt/", "/snap/", "/System/", "/Applications/", "/Library/", "/nix/", "/app/" };

    private static void ScanPorts(List<SecItem> list)
    {
        var conns = new List<Conn>();
        if (Plat.Linux)
            foreach (var l in Plat.Run("ss", "-tulpnH").output.Split('\n')) { if (ParseSs(l) is { } c) conns.Add(c); }
        else if (Plat.Mac)
            foreach (var l in Plat.Run("/usr/sbin/lsof", "-nP", "-iTCP", "-sTCP:LISTEN").output.Split('\n').Skip(1)) { if (ParseLsof(l) is { } c) conns.Add(c); }
        foreach (var c in conns.GroupBy(c => (c.Local, c.Pid)).Select(g => g.First()))
        {
            var exe = ExeOf(c.Pid);
            var it = new SecItem { Source = "Открытый порт", Name = $"{c.Proto} {c.Local}", Command = c.Pid > 0 ? $"{c.Process} (PID {c.Pid}) {exe}" : Loc.T("процесс неизвестен (нужен root)"), Path = exe };
            if (exe.Length > 0 && !SystemPrefixes.Any(p => exe.StartsWith(p, StringComparison.Ordinal)))
            {
                var (level, reasons) = Judge(exe, exe, false);
                it.Level = Math.Max(1, level);
                it.Reasons.AddRange(reasons);
                it.Reasons.Add("порт открыт программой вне системных папок");
            }
            list.Add(it);
        }
    }

    // ── Отключение автозагрузки с возможностью вернуть

    private static string BackupDir => Path.Combine(Plat.Data, "disabled");
    private static string Manifest => Path.Combine(BackupDir, "manifest.json");

    public static List<Disabled> DisabledList()
    {
        try { return JsonSerializer.Deserialize(File.ReadAllText(Manifest), SettingsJson.Default.ListDisabled) ?? new(); } catch { return new(); }
    }

    private static void SaveList(List<Disabled> l)
    {
        Directory.CreateDirectory(BackupDir);
        File.WriteAllText(Manifest, JsonSerializer.Serialize(l, SettingsJson.Default.ListDisabled));
    }

    /// <summary>Отключает запись автозагрузки. null — успех, иначе текст ошибки. Ничего не удаляет.</summary>
    public static string? Disable(SecItem it)
    {
        Directory.CreateDirectory(BackupDir);
        var rec = new Disabled { Kind = it.DisableKind, Name = it.Title, Original = it.Path, Admin = it.Admin, When = DateTime.Now };
        switch (it.DisableKind)
        {
            case "launchd":
            {
                rec.Backup = Unique(Path.GetFileName(it.Path), it.Admin ? AdminBackupDir : BackupDir);
                if (it.Admin)
                {
                    // копия системной службы хранится в папке root, иначе её мог бы подменить любой процесс пользователя
                    var d = Plat.Q(AdminBackupDir);
                    var (code, o) = Plat.RunAdmin($"mkdir -p {d} && chown root:wheel {d} && chmod 755 {d} && {{ launchctl unload {Plat.Q(it.Path)} 2>/dev/null; mv {Plat.Q(it.Path)} {Plat.Q(rec.Backup)}; }}");
                    if (code != 0) return o.Trim().Length > 0 ? o.Trim() : Loc.T("отменено");
                }
                else
                {
                    Plat.Run("/bin/launchctl", "unload", it.Path);
                    File.Move(it.Path, rec.Backup);
                }
                break;
            }
            case "login":
            {
                var (code, o) = Plat.Run("/usr/bin/osascript", "-e", $"tell application \"System Events\" to delete (every login item whose path is \"{it.Path.Replace("\"", "\\\"")}\")");
                if (code != 0) return o.Trim();
                break;
            }
            case "desktop":
                rec.Backup = Unique(Path.GetFileName(it.Path), BackupDir);
                File.Move(it.Path, rec.Backup);
                break;
            case "desktop-system":
            {
                // системный файл не трогаем: по спецификации XDG достаточно своей копии с Hidden=true
                var ov = Path.Combine(Plat.Home, ".config", "autostart", Path.GetFileName(it.Path));
                Directory.CreateDirectory(Path.GetDirectoryName(ov)!);
                File.WriteAllText(ov, File.ReadAllText(it.Path).TrimEnd() + "\nHidden=true\n");
                rec.Backup = ov;
                break;
            }
            case "systemd":
            {
                var (code, o) = Plat.Run("systemctl", "--user", "disable", "--now", it.Name);
                if (code != 0) return o.Trim();
                rec.Original = it.Name;
                break;
            }
            default: return Loc.T("эту запись нельзя отключить отсюда");
        }
        var l = DisabledList();
        l.Add(rec);
        SaveList(l);
        return null;
    }

    public static string? Restore(Disabled d)
    {
        switch (d.Kind)
        {
            case "launchd":
                if (d.Admin)
                {
                    if (!AdminRestoreOk(d)) return Loc.T("резервная копия повреждена или подменена — восстановление отменено");
                    var (code, o) = Plat.RunAdmin($"mv {Plat.Q(d.Backup)} {Plat.Q(d.Original)} && chown root:wheel {Plat.Q(d.Original)} && chmod 644 {Plat.Q(d.Original)} && launchctl load {Plat.Q(d.Original)}");
                    if (code != 0) return o.Trim().Length > 0 ? o.Trim() : Loc.T("отменено");
                }
                else { File.Move(d.Backup, d.Original); Plat.Run("/bin/launchctl", "load", d.Original); }
                break;
            case "login":
            {
                var (code, o) = Plat.Run("/usr/bin/osascript", "-e", $"tell application \"System Events\" to make login item at end with properties {{path:\"{d.Original.Replace("\"", "\\\"")}\", hidden:false}}");
                if (code != 0) return o.Trim();
                break;
            }
            case "desktop": File.Move(d.Backup, d.Original); break;
            case "desktop-system": File.Delete(d.Backup); break;
            case "systemd":
            {
                var (code, o) = Plat.Run("systemctl", "--user", "enable", "--now", d.Original);
                if (code != 0) return o.Trim();
                break;
            }
        }
        var l = DisabledList();
        l.RemoveAll(x => x.Backup == d.Backup && x.Original == d.Original && x.When == d.When);
        SaveList(l);
        return null;
    }

    private const string AdminBackupDir = "/Library/Application Support/Metla/disabled";

    /// <summary>Список отключённого лежит у пользователя: перед командой root проверяем, что пути не подменены.</summary>
    public static bool AdminRestoreOk(Disabled d)
    {
        try
        {
            var orig = Path.GetFullPath(d.Original);
            var back = Path.GetFullPath(d.Backup);
            if (orig != d.Original || back != d.Backup || !orig.EndsWith(".plist", StringComparison.Ordinal)) return false;
            if (Path.GetDirectoryName(orig) is not ("/Library/LaunchDaemons" or "/Library/LaunchAgents")) return false;
            if (Path.GetDirectoryName(back) != AdminBackupDir || File.Exists(orig)) return false;
            var fi = new FileInfo(back);
            if (!fi.Exists || Walk.IsLink(fi)) return false;
            var (code, uid) = Plat.Run("/usr/bin/stat", "-f", "%u", back);
            return code == 0 && uid.Trim() == "0";
        }
        catch { return false; }
    }

    private static string Unique(string name, string dir)
    {
        var p = Path.Combine(dir, name);
        for (int i = 2; File.Exists(p); i++) p = Path.Combine(dir, $"{i}-{name}");
        return p;
    }

    // ── ClamAV
    public static string? ClamScan => Plat.Which("clamscan");

    public static string ClamHint => Plat.Mac
        ? "ClamAV не установлен. Установите через Homebrew: brew install clamav, затем настройте freshclam (см. brew info clamav)."
        : "ClamAV не установлен. Установите пакет clamav из своего дистрибутива (например, sudo apt install clamav) и обновите базы: sudo freshclam.";

    public static string Clam(string folder, CancellationToken ct)
    {
        if (ClamScan is not { } tool) return Loc.T(ClamHint);
        var (code, outp) = Plat.Run(tool, new[] { "-r", "-i", "--no-summary", folder }, -1, ct);
        if (ct.IsCancellationRequested) return Loc.T("Отменено.");
        var found = outp.Split('\n').Where(l => l.EndsWith(" FOUND")).ToList();
        if (code == 0) return Loc.T("Угроз не найдено.");
        if (code == 1) return Loc.T("Найдено угроз: ") + found.Count + "\n" + string.Join("\n", found.Take(100));
        return Loc.T("ClamAV завершился с ошибкой: ") + outp.Trim().Split('\n').LastOrDefault();
    }
}
