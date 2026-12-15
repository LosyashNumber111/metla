using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Metla.Core;

public sealed class InstalledProgram : Observable
{
    public string RegKey { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Uninstall { get; init; } = "";
    public string? Folder { get; init; }
    public DateTime? Installed { get; init; }
    public bool IsComponent { get; init; }
    public bool SizeFromRegistry { get; init; }

    private long _size;
    public long Size { get => _size; set { if (Set(ref _size, value)) Raise(nameof(SizeText)); } }

    public DateTime? LastUsed { get; set; }
    private string _source = "";
    public string Source { get => Loc.T(_source); set => _source = value; }
    public string? FolderKey { get; set; }
    public bool SharedFolder { get; set; }

    public int? Days => LastUsed is { } d ? Math.Max(0, (int)(DateTime.Now - d).TotalDays) : null;
    public string Drive => Folder is { Length: >= 2 } f && f[1] == ':' ? f[..2].ToUpperInvariant() : "—";
    public string SizeText => Size > 0 ? Fmt.Size(Size) : "—";
    public string LastText => LastUsed is { } d ? Fmt.Date(d) : Loc.T("нет данных");
    public string DaysText => Days is { } v ? v.ToString() : "—";
    public string InstalledText => Fmt.Date(Installed);
    public string Level => IsComponent ? "component" : Days is null ? "none" : Days >= 180 ? "old" : Days >= 90 ? "mid" : "ok";
    public string DisplayName => IsComponent ? Name + (Loc.En ? "  · component" : "  · компонент") : Name;
    public long SortSize => Size;
    public int SortDays => Days ?? -1;
    public long SortLast => LastUsed?.Ticks ?? 0;
    public long SortInstalled => Installed?.Ticks ?? 0;
}

public sealed record UsageStats(int UserAssist, int Bam, int Prefetch, int Steam, bool ATime, int ATimeIgnored, bool Admin,
                                Dictionary<string, List<string>> Nested);

internal static class Programs
{
    private static readonly Regex ComponentRe = new(
        @"visual c\+\+|redistributable|redist|runtime|\.net |\.net$|net framework|directx|driver|драйвер|" +
        @"\bsdk\b|webview2|update health|microsoft edge|windows (sdk|driver|app cert|software development)|" +
        @"vcredist|physx|chipset|realtek|intel\(r\)|\bintel\b|amd software|radeon|nvidia (graphics|hd audio|" +
        @"physx|frameview|usbc|install|update|app|geforce)|java\(tm\)|openjdk|\bjdk\b|\bjre\b|" +
        @"microsoft (update|office click|gameinput|xna)|windows pc health|teams machine-wide|" +
        @"vulkan|openal|xinput|ue4 prerequisites|epic online services|steamworks common|python launcher|git credential",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] NotUsageWords =
        { "unins", "uninst", "setup", "install", "update", "crash", "report", "service", "helper",
          "elevat", "broker", "container", "telemetry", "agent", "notif", "bootstrap", "maintenance" };

    private static HashSet<string>? _badDirs;

    private static HashSet<string> BadDirs => _badDirs ??= new[]
    {
        Dirs.Windows, Dirs.J(Dirs.Windows, "System32"), Dirs.J(Dirs.Windows, "SysWOW64"), Dirs.J(Dirs.Windows, "Installer"),
        Dirs.ProgramFiles, Dirs.ProgramFilesX86, Dirs.ProgramData, Dirs.User, Dirs.Local, Dirs.Roaming, Dirs.J(Dirs.Local, "Programs"),
        Dirs.J(Dirs.ProgramFiles, "Common Files"), Dirs.J(Dirs.ProgramFilesX86, "Common Files"), Dirs.J(Dirs.Local, "Package Cache"),
        Dirs.J(Dirs.ProgramData, "Microsoft", "Windows", "Start Menu"), Dirs.J(Dirs.ProgramData, "Package Cache"),
    }.Select(p => p.TrimEnd('\\').ToLowerInvariant()).ToHashSet();

    private static bool AbsPath(string? p) => p != null && p.Length > 3 && p[1] == ':' && p[2] == '\\';

    private static bool IsUsageExe(string path)
    {
        var b = Path.GetFileName(path).ToLowerInvariant();
        return b.EndsWith(".exe") && !NotUsageWords.Any(b.Contains);
    }

    private static bool IsSquirrelLauncher(string path)
    {
        if (!Path.GetFileName(path).Equals("update.exe", StringComparison.OrdinalIgnoreCase)) return false;
        try { return Directory.EnumerateDirectories(Path.GetDirectoryName(path)!, "app-*").Any(); }
        catch { return false; }
    }

    // ── Список установленных программ
    public static List<InstalledProgram> List()
    {
        var res = new List<InstalledProgram>();
        var seen = new HashSet<string>();
        var hives = new (RegistryHive hive, RegistryView view)[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Default),
        };
        foreach (var (hive, view) in hives)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (root == null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(sub);
                if (k == null) continue;
                string? S(string n) { try { return k.GetValue(n)?.ToString(); } catch { return null; } }
                var name = S("DisplayName")?.Trim();
                var unin = S("UninstallString");
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(unin)) continue;
                if (S("SystemComponent") == "1" || !string.IsNullOrEmpty(S("ParentKeyName"))) continue;
                var rel = (S("ReleaseType") ?? "").ToLowerInvariant();
                if (rel is "update" or "hotfix" or "security update" or "service pack") continue;
                var ver = S("DisplayVersion") ?? "";
                if (!seen.Add(name.ToLowerInvariant() + "|" + ver)) continue;
                var pub = (S("Publisher") ?? "").Trim();
                long size = 0;
                if (long.TryParse(S("EstimatedSize"), out var kb)) size = kb * 1024;
                DateTime? inst = null;
                var raw = S("InstallDate") ?? "";
                if (raw.Length == 8 && DateTime.TryParseExact(raw, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var dt)) inst = dt;
                var folder = FolderOf(S("InstallLocation"), S("DisplayIcon"), unin);
                if (inst == null && folder != null)
                {
                    try { inst = Directory.GetCreationTime(folder); } catch { }
                }
                res.Add(new InstalledProgram
                {
                    RegKey = sub, Name = name, Version = ver, Publisher = pub, Uninstall = unin,
                    Folder = folder, Size = size, SizeFromRegistry = size > 0,
                    Installed = inst,
                    IsComponent = ComponentRe.IsMatch(name) || pub.StartsWith("Intel", StringComparison.OrdinalIgnoreCase)
                                  || pub.StartsWith("Realtek", StringComparison.OrdinalIgnoreCase)
                                  || pub.StartsWith("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase),
                });
            }
        }
        return res;
    }

    private static string? ExePath(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = Environment.ExpandEnvironmentVariables(s.Trim());
        string p;
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            p = end > 0 ? s.Substring(1, end - 1) : s[1..];
        }
        else
        {
            int idx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            p = idx >= 0 ? s[..(idx + 4)] : s.Split(',')[0];
        }
        p = p.Split(',')[0].Trim();
        return AbsPath(p) ? p : null;
    }

    private static string? FolderOf(string? loc, string? icon, string unin)
    {
        var cands = new List<string>();
        if (!string.IsNullOrWhiteSpace(loc)) cands.Add(Environment.ExpandEnvironmentVariables(loc.Trim().Trim('"')));
        foreach (var s in new[] { icon, unin })
        {
            var p = ExePath(s);
            if (p != null && Path.GetFileName(p).ToLowerInvariant() is not ("msiexec.exe" or "rundll32.exe"))
                cands.Add(Path.GetDirectoryName(p) ?? "");
        }
        foreach (var c in cands)
        {
            if (!AbsPath(c.TrimEnd('\\') + "\\x")) continue;
            string n;
            try { n = Path.GetFullPath(c).TrimEnd('\\').ToLowerInvariant(); } catch { continue; }
            if (n.Length <= 3 || BadDirs.Contains(n)) continue;
            if (Safety.Under(n, new[] { Dirs.J(Dirs.ProgramData, "Package Cache").ToLowerInvariant(), Dirs.J(Dirs.Windows, "Installer").ToLowerInvariant() })) continue;
            if (Directory.Exists(c)) return Path.GetFullPath(c).TrimEnd('\\');
        }
        return null;
    }

    // ── Источники истории запусков
    private static readonly Dictionary<string, string> KnownFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Dirs.ProgramFiles,
        ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Dirs.ProgramFilesX86,
        ["{905E63B6-C1BF-494E-B29C-65B732D3D21A}"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Dirs.Windows,
        ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Dirs.J(Dirs.Windows, "System32"),
        ["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = Dirs.J(Dirs.Windows, "SysWOW64"),
        ["{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"] = Dirs.Local,
        ["{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}"] = Dirs.Roaming,
        ["{62AB5D82-FDC1-4DC3-A9DD-070D1D495D97}"] = Dirs.ProgramData,
        ["{0762D272-C50A-4BB0-A382-697DCD729B80}"] = Dirs.J(Dirs.SystemDrive, "Users"),
        ["{A77F5D77-2E2B-44C3-A6A2-ABA601054A51}"] = Dirs.J(Dirs.Roaming, "Microsoft", "Windows", "Start Menu", "Programs"),
        ["{0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8}"] = Dirs.J(Dirs.ProgramData, "Microsoft", "Windows", "Start Menu", "Programs"),
        ["{9E3995AB-1F9C-4F13-B827-48B24B6C7174}"] = Dirs.J(Dirs.Roaming, "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned"),
        ["{B4BFCC3A-DB2C-424C-B029-7FE99A87C641}"] = Dirs.Desktop,
        ["{C4AA340D-F20F-4863-AFEF-F87EF2E6BA25}"] = Dirs.J(Dirs.SystemDrive, "Users", "Public", "Desktop"),
    };

    private static string Rot13(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch is >= 'a' and <= 'z') sb.Append((char)('a' + (ch - 'a' + 13) % 26));
            else if (ch is >= 'A' and <= 'Z') sb.Append((char)('A' + (ch - 'A' + 13) % 26));
            else sb.Append(ch);
        }
        return sb.ToString();
    }

    private static DateTime? FromFileTime(long ft)
    {
        if (ft <= 0) return null;
        try { var d = DateTime.FromFileTime(ft); return d.Year > 1990 && d < DateTime.Now.AddDays(2) ? d : null; }
        catch { return null; }
    }

    /// <summary>Минимальный разбор .lnk: локальный путь цели.</summary>
    public static string? LnkTarget(string path) => Lnk(path).target;

    /// <summary>Разбор .lnk (MS-SHLLINK): локальный путь цели и аргументы командной строки.</summary>
    public static (string? target, string? args) Lnk(string path)
    {
        try
        {
            var data = new byte[65536];
            int len;
            using (var fs = File.OpenRead(path)) len = fs.Read(data, 0, data.Length);
            if (len < 0x4E || BitConverter.ToUInt32(data, 0) != 0x4C) return (null, null);
            uint flags = BitConverter.ToUInt32(data, 0x14);
            bool unicode = (flags & 0x80) != 0;
            int pos = 0x4C;
            if ((flags & 1) != 0) pos += 2 + BitConverter.ToUInt16(data, pos);
            string? target = null;
            if ((flags & 2) != 0 && pos + 0x20 <= len)
            {
                int liSize = (int)BitConverter.ToUInt32(data, pos);
                uint hdr = BitConverter.ToUInt32(data, pos + 4);
                uint liFlags = BitConverter.ToUInt32(data, pos + 8);
                if ((liFlags & 1) != 0)
                {
                    if (hdr >= 0x24 && BitConverter.ToUInt32(data, pos + 0x1C) is var off && off != 0)
                    {
                        int start = pos + (int)off, end = start;
                        while (end + 1 < len && !(data[end] == 0 && data[end + 1] == 0)) end += 2;
                        target = Encoding.Unicode.GetString(data, start, Math.Max(0, end - start));
                    }
                    else
                    {
                        int s = pos + (int)BitConverter.ToUInt32(data, pos + 0x10);
                        int e = Array.IndexOf(data, (byte)0, s, len - s);
                        if (e > s)
                        {
                            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                            target = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage).GetString(data, s, e - s);
                        }
                    }
                    if (!AbsPath(target)) target = null;
                }
                pos += liSize;
            }
            // StringData: NAME, RELATIVE_PATH, WORKING_DIR, ARGUMENTS, ICON_LOCATION — по порядку, если есть флаг
            string? args = null;
            foreach (uint bit in new uint[] { 0x4, 0x8, 0x10, 0x20 })
            {
                if ((flags & bit) == 0) continue;
                if (pos + 2 > len) break;
                int chars = BitConverter.ToUInt16(data, pos);
                pos += 2;
                int bytes = unicode ? chars * 2 : chars;
                if (pos + bytes > len) break;
                var str = unicode ? Encoding.Unicode.GetString(data, pos, bytes) : Encoding.Default.GetString(data, pos, bytes);
                pos += bytes;
                if (bit == 0x20) args = str;
            }
            return (target, args);
        }
        catch { return (null, null); }
    }

    private static Dictionary<string, DateTime> UserAssist()
    {
        var res = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        using var root = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist");
        if (root == null) return res;
        foreach (var guid in root.GetSubKeyNames())
        {
            using var ck = root.OpenSubKey(guid + @"\Count");
            if (ck == null) continue;
            foreach (var name in ck.GetValueNames())
            {
                if (ck.GetValue(name) is not byte[] data || data.Length < 68) continue;
                var path = Rot13(name);
                if (path.StartsWith('{'))
                {
                    int close = path.IndexOf('}');
                    if (close < 0 || !KnownFolders.TryGetValue(path[..(close + 1)], out var baseDir)) continue;
                    path = baseDir + path[(close + 1)..];
                }
                if (!AbsPath(path)) continue;
                var t = FromFileTime(BitConverter.ToInt64(data, 60));
                if (t == null) continue;
                if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    path = LnkTarget(path) ?? "";
                    if (path.Length == 0) continue;
                }
                if (!res.TryGetValue(path, out var old) || t > old) res[path] = t.Value;
            }
        }
        return res;
    }

    private static Dictionary<string, DateTime> Bam()
    {
        var res = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var dev = Native.DeviceMap();
        foreach (var sub in new[] { @"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings", @"SYSTEM\CurrentControlSet\Services\bam\UserSettings" })
        {
            using var root = Registry.LocalMachine.OpenSubKey(sub);
            if (root == null) continue;
            foreach (var sid in root.GetSubKeyNames())
            {
                try
                {
                    using var k = root.OpenSubKey(sid);
                    if (k == null) continue;
                    foreach (var name in k.GetValueNames())
                    {
                        if (k.GetValue(name) is not byte[] data || data.Length < 8 || !name.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (var (d, letter) in dev)
                        {
                            if (!name.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                            var path = letter + name[d.Length..];
                            var t = FromFileTime(BitConverter.ToInt64(data, 0));
                            if (t != null && (!res.TryGetValue(path, out var old) || t > old)) res[path] = t.Value;
                            break;
                        }
                    }
                }
                catch { }
            }
            break;
        }
        return res;
    }

    private static Dictionary<string, DateTime> Prefetch()
    {
        var res = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var f in new DirectoryInfo(Dirs.J(Dirs.Windows, "Prefetch")).EnumerateFiles("*.pf"))
            {
                int dash = f.Name.LastIndexOf('-');
                if (dash <= 0) continue;
                var exe = f.Name[..dash];
                if (!res.TryGetValue(exe, out var old) || f.LastWriteTime > old) res[exe] = f.LastWriteTime;
            }
        }
        catch { /* без прав администратора папка закрыта */ }
        return res;
    }

    private static Dictionary<string, DateTime> Steam()
    {
        var res = new Dictionary<string, DateTime>();
        string? sp = null;
        try { sp = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath")?.ToString(); } catch { }
        if (string.IsNullOrEmpty(sp)) return res;
        sp = Path.GetFullPath(sp.Replace('/', '\\'));
        var libs = new List<string> { sp };
        try
        {
            var vdf = File.ReadAllText(Path.Combine(sp, "steamapps", "libraryfolders.vdf"));
            libs.AddRange(Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\"").Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
        }
        catch { }
        foreach (var lib in libs.Select(l => l.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] manifests;
            try { manifests = Directory.GetFiles(Path.Combine(lib, "steamapps"), "appmanifest_*.acf"); } catch { continue; }
            foreach (var m in manifests)
            {
                try
                {
                    var txt = File.ReadAllText(m);
                    var id = Regex.Match(txt, "\"appid\"\\s+\"(\\d+)\"");
                    var lp = Regex.Match(txt, "\"LastPlayed\"\\s+\"(\\d+)\"");
                    var sz = Regex.Match(txt, "\"SizeOnDisk\"\\s+\"(\\d+)\"");
                    if (id.Success && sz.Success && long.TryParse(sz.Groups[1].Value, out var bytes) && bytes > 0)
                        SteamSizes[id.Groups[1].Value] = bytes;
                    if (id.Success && lp.Success && long.TryParse(lp.Groups[1].Value, out var unix) && unix > 0)
                        res[id.Groups[1].Value] = DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime;
                }
                catch { }
            }
        }
        return res;
    }

    /// <summary>Размеры игр Steam из манифестов (заполняется вместе с датами запуска).</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> SteamSizes = new();

    private static bool LastAccessEnabled()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
            return k?.GetValue("NtfsDisableLastAccessUpdate") is int v && (v & 1) == 0;
        }
        catch { return false; }
    }

    private static List<FileInfo> Exes(string folder, int maxDepth = 3, int maxEntries = 4000)
    {
        var res = new List<FileInfo>();
        int seen = 0;
        var stack = new Stack<(DirectoryInfo d, int depth)>();
        stack.Push((new DirectoryInfo(folder), 0));
        while (stack.Count > 0 && seen < maxEntries)
        {
            var (d, depth) = stack.Pop();
            try
            {
                foreach (var it in d.EnumerateFileSystemInfos("*", Walk.Shallow))
                {
                    seen++;
                    if (it is DirectoryInfo di) { if (depth < maxDepth) stack.Push((di, depth + 1)); }
                    else if (it.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) res.Add((FileInfo)it);
                }
            }
            catch { }
        }
        return res;
    }

    private static T Safe<T>(Func<T> f, T fallback)
    {
        try { return f(); } catch { return fallback; }
    }

    private const int ATimeBurst = 6; // столько программ «за один час» — значит, это сканер, а не человек

    /// <summary>Заполняет LastUsed. Запуск засчитывается только программе с самой глубокой подходящей папкой.</summary>
    public static UsageStats FillLastUsed(List<InstalledProgram> progs, IProgress<(int, int, string)>? progress)
    {
        var ua = Safe(UserAssist, new()).Where(kv => IsUsageExe(kv.Key) || IsSquirrelLauncher(kv.Key)).ToList();
        var bam = Safe(Bam, new()).Where(kv => IsUsageExe(kv.Key)).ToList();
        var pf = Safe(Prefetch, new());
        var steam = Safe(Steam, new());
        bool atime = Safe(LastAccessEnabled, false);

        var folders = new Dictionary<string, List<InstalledProgram>>();
        foreach (var p in progs)
        {
            if (p.Folder == null) continue;
            var key = p.Folder.TrimEnd('\\').ToLowerInvariant();
            p.FolderKey = key;
            if (!folders.TryGetValue(key, out var l)) folders[key] = l = new();
            l.Add(p);
        }

        string? Owner(string path)
        {
            var d = Path.GetDirectoryName(path.ToLowerInvariant());
            while (!string.IsNullOrEmpty(d))
            {
                if (folders.ContainsKey(d)) return d;
                var parent = Path.GetDirectoryName(d);
                if (parent == d) break;
                d = parent;
            }
            return null;
        }

        var best = new Dictionary<string, (DateTime t, string src)>();
        void Credit(string? folder, DateTime? t, string src)
        {
            if (folder == null || t == null) return;
            if (!best.TryGetValue(folder, out var cur) || t > cur.t) best[folder] = (t.Value, src);
        }

        foreach (var (path, t) in ua) Credit(Owner(path), t, "история запусков");
        foreach (var (path, t) in bam) Credit(Owner(path), t, "BAM");

        var folderExes = new Dictionary<string, List<FileInfo>>();
        int i = 0;
        foreach (var f in folders.Keys)
        {
            progress?.Report((i++, folders.Count, folders[f][0].Name));
            folderExes[f] = Exes(f).Where(x => Owner(x.FullName) == f && IsUsageExe(x.FullName)).ToList();
        }

        string Key29(string path) { var n = Path.GetFileName(path).ToUpperInvariant(); return n.Length > 29 ? n[..29] : n; }
        var nameCount = folderExes.Values.SelectMany(x => x).GroupBy(x => Key29(x.FullName)).ToDictionary(g => g.Key, g => g.Count());
        var atimes = new Dictionary<string, List<DateTime>>();
        foreach (var (f, exes) in folderExes)
        {
            foreach (var x in exes)
            {
                var k = Key29(x.FullName);
                if (nameCount[k] == 1 && pf.TryGetValue(k, out var t)) Credit(f, t, "Prefetch");
            }
            if (!atime) continue;
            var installed = folders[f].Max(p => p.Installed) ?? DateTime.MinValue;
            var list = new List<DateTime>();
            foreach (var x in exes)
            {
                try
                {
                    var a = x.LastAccessTime;
                    if (installed > DateTime.MinValue && a < installed.AddDays(2)) continue;
                    if ((a - x.LastWriteTime).TotalDays > 1) list.Add(a);
                }
                catch { }
            }
            if (list.Count > 0) atimes[f] = list.OrderByDescending(x => x).ToList();
        }
        static long Hour(DateTime d) => d.Ticks / TimeSpan.TicksPerHour;
        var bursts = atimes.Values.GroupBy(v => Hour(v[0])).Where(g => g.Count() >= ATimeBurst).Select(g => g.Key).ToHashSet();
        int ignored = 0;
        foreach (var (f, list) in atimes)
        {
            var good = list.FirstOrDefault(t => !bursts.Contains(Hour(t)));
            if (good != list[0]) ignored++;
            if (good != default) Credit(f, good, "доступ к файлу (≈)");
        }

        foreach (var p in progs)
        {
            DateTime? t = null;
            string src = "";
            if (p.RegKey.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase) && steam.TryGetValue(p.RegKey[10..].Trim(), out var st))
            {
                t = st; src = "Steam";
            }
            if (p.FolderKey != null && best.TryGetValue(p.FolderKey, out var b) && (t == null || b.t > t))
            {
                t = b.t;
                src = b.src + (folders[p.FolderKey].Count > 1 ? " · общая папка" : "");
            }
            p.LastUsed = t;
            p.Source = src;
            p.SharedFolder = p.FolderKey != null && folders[p.FolderKey].Count > 1;
        }
        var nested = folders.Keys.ToDictionary(f => f, f => folders.Keys.Where(g => g != f && g.StartsWith(f + "\\")).ToList());
        return new UsageStats(ua.Count, bam.Count, pf.Count, steam.Count, atime, ignored, Safety.IsAdmin, nested);
    }

    public static (string exe, string args) SplitCommand(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd.Substring(1, end - 1), cmd[(end + 1)..].Trim());
        }
        int idx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) return (cmd[..(idx + 4)], cmd[(idx + 4)..].Trim());
        int sp = cmd.IndexOf(' ');
        return sp < 0 ? (cmd, "") : (cmd[..sp], cmd[(sp + 1)..]);
    }

    /// <summary>Запускает родной деинсталлятор. MsiExec /I заменяется на /X, чтобы удаление не стало «восстановлением».
    /// wait — дождаться окончания (для очереди удаления).</summary>
    public static bool RunUninstaller(string cmd, bool wait = false)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        var (exe, args) = SplitCommand(cmd);
        if (Path.GetFileName(exe).ToLowerInvariant() is "msiexec" or "msiexec.exe")
            args = Regex.Replace(args, @"(^|\s)[/-]i(?=\s*\{)", "$1/X", RegexOptions.IgnoreCase);
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
            if (wait && p != null) { p.WaitForExit(); WaitTempUninstallers(); }
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740 || ex.NativeErrorCode == 1223)
        {
            if (ex.NativeErrorCode != 740 || !Shell.RunElevated(exe, args, wait)) return false;
            if (wait) WaitTempUninstallers();
            return true;
        }
    }

    // NSIS и Inno Setup копируют деинсталлятор во временную папку и сразу выходят — ждём и эти копии
    // shortcut: распознаём по известным именам копий, другие «прыгающие» деинсталляторы не ждём
    private static readonly string[] TempUninstallers = { "Au_", "Un_A", "Un_", "_iu14D2N", "_iu14D2N.tmp" };

    private static void WaitTempUninstallers()
    {
        Thread.Sleep(1500);
        var until = DateTime.Now.AddHours(1);
        while (DateTime.Now < until && TempUninstallers.Any(n => Process.GetProcessesByName(n).Length > 0)) Thread.Sleep(1000);
    }

    /// <summary>Есть ли ещё запись программы в списке установленных.</summary>
    public static bool StillInstalled(InstalledProgram p)
    {
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32),
                                             (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            using var bk = RegistryKey.OpenBaseKey(hive, view);
            using var k = bk.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{p.RegKey}");
            if (k?.GetValue("DisplayName")?.ToString()?.Trim() == p.Name) return true;
        }
        return false;
    }

    // ── Остатки после удаления
    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "windows", "google", "intel", "nvidia", "amd", "common files", "programs", "packages", "temp", "cache", "apple",
        "mozilla", "adobe", "steam", "microsoft shared", "windowsapps", "installer", "app", "update", "updater", "tools", "games",
    };

    /// <summary>«Чистое» имя: без версии, разрядности и скобок.</summary>
    internal static string CleanName(string name)
    {
        var n = Regex.Replace(name, @"\(.*?\)|\[.*?\]", " ");
        n = Regex.Replace(n, @"\b(v(ersion)?\s*)?\d+(\.\d+)+\w*\b|\b(x64|x86|64-bit|32-bit|amd64)\b", " ", RegexOptions.IgnoreCase);
        return Regex.Replace(n, @"\s+", " ").Trim(' ', '-', '_', '.');
    }

    /// <summary>Папки и ключи реестра, названные как удалённая программа. Сама программа должна быть уже удалена.</summary>
    public static List<Leftover> Leftovers(InstalledProgram p, List<InstalledProgram> installed)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clean = CleanName(p.Name);
        names.Add(clean);
        names.Add(clean.Replace(" ", ""));
        if (p.Folder != null) names.Add(Path.GetFileName(p.Folder.TrimEnd('\\')));
        names.RemoveWhere(n => n.Length < 4 || GenericNames.Contains(n));
        // имена и папки программ, которые остались установленными, не трогаем
        var busy = installed.Where(i => !ReferenceEquals(i, p) && i.Name != p.Name)
            .SelectMany(i => new[] { CleanName(i.Name), CleanName(i.Name).Replace(" ", ""), i.Folder == null ? "" : Path.GetFileName(i.Folder) })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var busyFolders = installed.Where(i => !ReferenceEquals(i, p) && i.Folder != null).Select(i => i.Folder!.TrimEnd('\\')).ToList();
        names.ExceptWith(busy);
        var pub = CleanName(p.Publisher.Split(',')[0]);
        var res = new List<Leftover>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Dir(string path)
        {
            if (!Directory.Exists(path) || !seen.Add(path)) return;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return;
            if (busyFolders.Any(b => b.Equals(path, StringComparison.OrdinalIgnoreCase) || b.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)
                                     || path.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase))) return;
            bool prot = Safety.IsProtected(path);
            res.Add(new Leftover("папка", path, Walk.Size(path), !prot, prot ? "системная папка — удалите вручную, если уверены" : ""));
        }
        if (p.Folder != null) Dir(p.Folder);
        var roots = new[] { Dirs.ProgramFiles, Dirs.ProgramFilesX86, Dirs.Roaming, Dirs.Local, Dirs.J(Dirs.User, "AppData", "LocalLow"), Dirs.ProgramData };
        foreach (var r in roots)
            foreach (var n in names)
            {
                Dir(Path.Combine(r, n));
                if (pub.Length >= 3 && !GenericNames.Contains(pub)) Dir(Path.Combine(r, pub, n));
            }

        void Key(RegistryKey hive, string sub, bool canDelete)
        {
            try
            {
                using var k = hive.OpenSubKey(sub);
                if (k == null) return;
                var full = hive.Name + "\\" + sub;
                if (seen.Add(full))
                    res.Add(new Leftover("реестр", full, 0, canDelete, canDelete ? "" : "раздел HKLM — только просмотр"));
            }
            catch { }
        }
        foreach (var n in names)
        {
            Key(Registry.CurrentUser, $@"Software\{n}", true);
            if (pub.Length >= 3 && !GenericNames.Contains(pub)) Key(Registry.CurrentUser, $@"Software\{pub}\{n}", true);
            Key(Registry.LocalMachine, $@"SOFTWARE\{n}", false);
            Key(Registry.LocalMachine, $@"SOFTWARE\WOW6432Node\{n}", false);
        }
        return res;
    }

    private static string BackupDir => Path.Combine(Dirs.AppData, "registry-backup");

    /// <summary>Папка — в корзину; ключ HKCU — сначала копия в .reg, потом удаление.</summary>
    public static void RemoveLeftover(Leftover l)
    {
        if (!l.CanDelete) throw new InvalidOperationException("Этот остаток Метла не удаляет.");
        if (l.Kind == "папка")
        {
            if (Safety.IsProtected(l.Path)) throw new InvalidOperationException("Защищённый путь.");
            Native.SendToRecycleBin(new[] { l.Path });
            if (Directory.Exists(l.Path)) throw new IOException("Папка занята или нет прав.");
            return;
        }
        const string hkcu = "HKEY_CURRENT_USER\\";
        if (!l.Path.StartsWith(hkcu, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Удаляются только ключи HKCU.");
        Directory.CreateDirectory(BackupDir);
        var file = Path.Combine(BackupDir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Regex.Replace(Path.GetFileName(l.Path), @"[^\w.-]", "_")}.reg");
        var r = Shell.Capture("reg.exe", $"export \"{l.Path}\" \"{file}\" /y", 30000, oem: true);
        if (r.code != 0 || !File.Exists(file)) throw new IOException("Не удалось сохранить копию раздела: " + r.output.Trim());
        Registry.CurrentUser.DeleteSubKeyTree(l.Path[hkcu.Length..], throwOnMissingSubKey: false);
    }
}

public sealed record Leftover(string Kind, string Path, long Size, bool CanDelete, string Note)
{
    public string KindText => Loc.T(Kind);
    public string SizeText => Kind == "папка" ? Fmt.Size(Size) : "";
    public string NoteText => Loc.T(Note);
}
