using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Metla.Core;

/// <summary>Расход трафика программой за период (данные Windows «Использование данных»).</summary>
public sealed record AppUsage(string Id, string Name, long Sent, long Received);

/// <summary>Сетевое соединение или открытый порт процесса.</summary>
public readonly record struct Conn(int Pid, bool Tcp, IPAddress Local, int LocalPort, IPAddress Remote, int RemotePort, int State)
{
    public bool Listening => Tcp ? State == 2 : true;
    public bool Active => Tcp && State != 2 && State != 11 && State != 1;
}

/// <summary>Строка вкладки «Сеть»: программа, её трафик, соединения и оценка.</summary>
public sealed class NetRow : Observable
{
    public string Key { get; init; } = "";
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public List<int> Pids { get; set; } = new();
    public long Received { get; set; }
    public long Sent { get; set; }
    public int Connections { get; set; }
    public int RemoteIps { get; set; }
    public string ConnTip { get; set; } = "";
    public double DownRate { get; set; }
    public double UpRate { get; set; }
    public Risk Risk { get; set; }
    public string Detail { get; set; } = "";
    public string Publisher { get; set; } = "";
    public bool Blocked { get; set; }
    public bool IsSystem { get; set; }

    public double Rate => DownRate + UpRate;
    public long Total => Received + Sent;
    public int Pid => Pids.FirstOrDefault();
    public string ReceivedText => Received > 0 ? Fmt.Size(Received) : "—";
    public string SentText => Sent > 0 ? Fmt.Size(Sent) : "—";
    public string ConnText => Connections > 0 ? (RemoteIps > 0 ? $"{Connections}  ({RemoteIps} IP)" : Connections.ToString()) : "—";
    public string RateText => Rate < 1 ? "—" : $"↓ {NetMonitor.Speed(DownRate)}   ↑ {NetMonitor.Speed(UpRate)}";
    public string RiskText => Loc.T(Risk switch
    {
        Risk.Danger => "опасно",
        Risk.Suspicious => "подозрительно",
        Risk.Info => "на заметку",
        _ => "в порядке",
    });
    public string Level => Risk.ToString().ToLowerInvariant();
    public string Tip => string.IsNullOrEmpty(Path) ? Name : Path + (Publisher.Length > 0 ? "\n" + Publisher : "");
    public bool HasFile => Path.Length > 0 && File.Exists(Path);

    /// <summary>Обновляет строку свежими данными, не пересоздавая её (сохраняется выделение).</summary>
    public void CopyFrom(NetRow r)
    {
        Name = r.Name; Path = r.Path; Pids = r.Pids; Received = r.Received; Sent = r.Sent; Connections = r.Connections;
        RemoteIps = r.RemoteIps; ConnTip = r.ConnTip; DownRate = r.DownRate; UpRate = r.UpRate; Risk = r.Risk; Detail = r.Detail;
        Publisher = r.Publisher; Blocked = r.Blocked; IsSystem = r.IsSystem;
        Raise(null);
    }

    public Threat ToThreat() => new()
    {
        Group = "network", Kind = "Сеть", Title = Pid > 0 ? $"{Name}  (PID {Pid})" : Name, Path = Path, Command = Path,
        Risk = Risk, Detail = Detail, Publisher = Publisher, Pid = Pid,
    };
}

/// <summary>Сетевая активность программ: история трафика, живые соединения, эвристики.</summary>
public static class NetMonitor
{
    public static string Speed(double bytesPerSec) => Fmt.Size((long)bytesPerSec) + Loc.T("/с");

    // ── Пороги «прожорливости» (в сутки)
    private const long HeavyUpload = 500L << 20, HeavyDownload = 2L << 30;

    // ── Порты майнинг-пулов (stratum), IRC, Tor
    private static readonly HashSet<int> MinerStrong = new() { 3333, 14433, 14444, 45560, 45700 };
    private static readonly HashSet<int> MinerWeak = new() { 4444, 5555, 7777, 8888, 9999 };
    private static readonly HashSet<int> IrcPorts = new() { 6667, 6697 };
    private static readonly HashSet<int> TorPorts = new() { 9001, 9030, 9050, 9150 };
    // порты управления популярных RAT: Quasar 4782, Remcos 2404, AsyncRAT 6606/7707/8808, njRAT 5552/1177, DarkComet 1604
    private static readonly HashSet<int> RatPorts = new() { 1177, 1604, 2404, 4782, 5552, 6606, 7707, 8808 };

    // системные утилиты, через которые работают загрузчики и бесфайловые вредоносы
    private static readonly HashSet<string> NetLolBins = new(StringComparer.OrdinalIgnoreCase)
        { "mshta.exe", "regsvr32.exe", "certutil.exe", "wscript.exe", "cscript.exe", "msbuild.exe", "installutil.exe", "bitsadmin.exe", "powershell.exe", "rundll32.exe" };

    // службы Windows, путь к которым без прав администратора может быть не узнать
    private static readonly HashSet<string> ServiceHosts = new(StringComparer.OrdinalIgnoreCase)
        { "svchost.exe", "lsass.exe", "services.exe", "wininit.exe", "spoolsv.exe", "MsMpEng.exe", "NisSrv.exe", "csrss.exe", "smss.exe", "System", "Registry" };

    // ── Программы, которым много трафика положено (имя exe без расширения)
    private static readonly Dictionary<string, string> Known = BuildKnown();

    private static Dictionary<string, string> BuildKnown()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string cat, string names) { foreach (var n in names.Split(' ', StringSplitOptions.RemoveEmptyEntries)) d[n] = cat; }
        Add("browser", "chrome msedge firefox opera opera_gx brave vivaldi browser yandex iexplore msedgewebview2 waterfox librewolf thorium " +
                       "chromium arc floorp palemoon seamonkey maxthon ucbrowser tor");
        Add("game", "steam steamwebhelper steamservice epicgameslauncher epicwebhelper battle.net blizzard origin eadesktop eabackgroundservice " +
                    "upc ubisoftconnect uplaywebcore goggalaxy galaxyclient riotclientservices riotclientux leagueclient wargaminggamecenter wgc lgc " +
                    "xboxapp gamingservices xboxpcapp rockstarservice socialclubhelper playnite itch gamecenter vkplay minecraft minecraftlauncher " +
                    "javaw prismlauncher tlauncher roblox robloxplayerbeta overwolf");
        Add("update", "googleupdate microsoftedgeupdate onedrivesetup backgrounddownload wuauclt usoclient mousocoreworker " +
                      "msiexec bitsadmin officeclicktorun nvcontainer nvdisplay.container adobearm armsvc acrotray");
        Add("cloud", "onedrive dropbox googledrivefs yandexdisk yandexdisk2 yandexdisksetup megasync icloud icloudservices icloudphotos " +
                     "nextcloud owncloud syncthing pcloud boxsync resilio-sync cloudflared");
        Add("media", "discord telegram whatsapp viber skype teams ms-teams zoom slack signal obs64 obs32 obs spotify vlc mpc-hc mpc-hc64 potplayer " +
                     "potplayermini64 streamlabs twitch aimp itunes deezer yandexmusic kinopoisk netflix anydesk teamviewer rustdesk parsec moonlight " +
                     "sunshine claude chatgpt");
        Add("dev", "git git-remote-https curl wget python pythonw node java code devenv dotnet nuget npm docker com.docker.backend wsl wslhost " +
                   "vmmem vmmemws pip conda idea64 rider64 pycharm64 studio64 gradle msbuild vs_installer vs_installershell githubdesktop");
        Add("torrent", "qbittorrent utorrent bittorrent transmission-qt transmission-daemon deluge deluged tixati biglybt vuze mediaget frostwire " +
                       "aria2c motrix fdm picotorrent halite webtorrent");
        Add("backup", "veeam acronis macrium cobian duplicati backblaze");
        return d;
    }

    private static readonly string[] GameDirs = { @"\steamapps\", @"\steamlibrary\", @"\epic games\", @"\epicgames\", @"\riot games\",
        @"\battle.net\", @"\ubisoft\", @"\gog galaxy\", @"\ea games\", @"\origin games\", @"\xboxgames\", @"\wargaming" };

    /// <summary>Файл лежит в игровой библиотеке (Steam, Epic, GOG…).</summary>
    internal static bool InGameDir(string path)
    {
        var low = path.ToLowerInvariant();
        return GameDirs.Any(low.Contains);
    }

    private static string Category(string path, string name)
    {
        var file = System.IO.Path.GetFileNameWithoutExtension(path.Length > 0 ? path : name);
        if (Known.TryGetValue(file, out var c)) return c;
        var low = path.ToLowerInvariant();
        if (low.Contains(@"\tor browser\")) return "browser";
        if (GameDirs.Any(low.Contains)) return "game";
        if (file.Contains("update", StringComparison.OrdinalIgnoreCase) || file.Contains("setup", StringComparison.OrdinalIgnoreCase)
            || file.Contains("install", StringComparison.OrdinalIgnoreCase)) return "update";
        if (file.Contains("torrent", StringComparison.OrdinalIgnoreCase)) return "torrent";
        return "";
    }

    // ── Где лежит файл
    private static readonly string[] OddDirs = new[]
    {
        Dirs.Temp, Dirs.J(Dirs.Local, "Temp"), Dirs.J(Dirs.SystemDrive, "Users", "Public"), Dirs.J(Dirs.Windows, "Temp"),
        Dirs.J(Dirs.SystemDrive, "$Recycle.Bin"), Dirs.J(Dirs.SystemDrive, "PerfLogs"),
        // папки внутри Windows, куда может писать обычный пользователь
        Dirs.J(Dirs.Windows, "Tasks"), Dirs.J(Dirs.Windows, "tracing"), Dirs.J(Dirs.Windows, "System32", "Tasks"),
        Dirs.J(Dirs.Windows, "SysWOW64", "Tasks"), Dirs.J(Dirs.Windows, "System32", "spool", "drivers", "color"),
        Dirs.J(Dirs.Windows, "Registration", "CRMLog"),
    }.Select(p => p.TrimEnd('\\').ToLowerInvariant()).Distinct().ToArray();

    private static bool InWindows(string path) => path.StartsWith(Dirs.Windows + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Файл Windows, кроме папок, куда может писать кто угодно (Windows\Temp, Tasks, tracing…).</summary>
    public static bool IsSystemPath(string path) => path.Length > 0 && InWindows(path) && !OddPlace(path);

    // установленная программа: Program Files или папка из списка «Установленные приложения» (Spotify, Discord в AppData)
    private static bool Installed(string path) =>
        path.StartsWith(Dirs.ProgramFiles + "\\", StringComparison.OrdinalIgnoreCase)
        || (Dirs.ProgramFilesX86.Length > 0 && path.StartsWith(Dirs.ProgramFilesX86 + "\\", StringComparison.OrdinalIgnoreCase))
        || (path.Length > 3 && !OddPlace(path) && Protection.IsInstalledProgram(path));

    private static bool OddPlace(string path)
    {
        var p = path.ToLowerInvariant();
        var dir = (System.IO.Path.GetDirectoryName(p) ?? "").TrimEnd('\\');
        if (OddDirs.Any(o => dir == o || dir.StartsWith(o + "\\", StringComparison.Ordinal))) return true;
        // exe прямо в корне Roaming / Local / ProgramData — так любят прятаться вредоносы
        return dir == Dirs.Roaming.ToLowerInvariant() || dir == Dirs.Local.ToLowerInvariant() || dir == Dirs.ProgramData.ToLowerInvariant();
    }

    // ── Подпись: проверка дорогая, поэтому кэш (путь + время изменения файла)
    private static readonly ConcurrentDictionary<string, (DateTime when, bool ok, string signer)> SigCache = new(StringComparer.OrdinalIgnoreCase);

    private static (bool ok, string signer) Trust(string path)
    {
        DateTime t;
        try { t = File.GetLastWriteTimeUtc(path); } catch { return (false, ""); }
        if (SigCache.TryGetValue(path, out var c) && c.when == t) return (c.ok, c.signer);
        bool ok = false; string signer = "";
        try { ok = Native.HasValidSignature(path); } catch { }
        try { signer = Protection.Signer(path); } catch { }
        SigCache[path] = (t, ok, signer);
        return (ok, signer);
    }

    // ── Красивое имя программы
    private static readonly ConcurrentDictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

    private static string NiceName(string path) => NameCache.GetOrAdd(path, p =>
    {
        var file = System.IO.Path.GetFileName(p);
        try
        {
            var d = FileVersionInfo.GetVersionInfo(p).FileDescription?.Trim();
            if (!string.IsNullOrEmpty(d) && d.Length <= 60 && !d.Equals(file, StringComparison.OrdinalIgnoreCase)) return $"{d}  ({file})";
        }
        catch { }
        return file;
    });

    // ════════ 1. История трафика по программам (без прав администратора)

    /// <summary>Трафик по программам за период: days = 1 — с полуночи, иначе последние N суток.</summary>
    public static List<AppUsage> History(int days, out string? error)
    {
        var end = DateTimeOffset.Now;
        var start = days <= 1 ? new DateTimeOffset(DateTime.Today) : end.AddDays(-days);
        List<AppUsage> raw = new();
        string? err = null;
        // WinRT требует COM-апартамент MTA — делаем запрос в отдельном потоке
        var th = new Thread(() =>
        {
            try { raw = WinRtUsage.Query(start, end, out err); }
            catch (Exception ex) { err = ex.Message; }
        }) { IsBackground = true };
        th.SetApartmentState(ApartmentState.MTA);
        th.Start();
        if (!th.Join(TimeSpan.FromSeconds(60))) err = Loc.T("Windows не ответила на запрос статистики трафика.");
        error = err;
        // суммируем по программе через все сети (Wi-Fi, Ethernet…)
        return raw.GroupBy(u => u.Id, StringComparer.OrdinalIgnoreCase)
                  .Select(g => new AppUsage(g.Key, g.First().Name, g.Sum(x => x.Sent), g.Sum(x => x.Received)))
                  .Where(u => u.Sent + u.Received > 0).ToList();
    }

    // соответствие \Device\HarddiskVolumeN → C: меняется редко — пересобираем раз в минуту
    private static Dictionary<string, string>? _devMap;
    private static long _devMapAt;

    private static Dictionary<string, string> DeviceMapCached()
    {
        var m = _devMap;
        if (m != null && Environment.TickCount64 - _devMapAt < 60_000) return m;
        m = Native.DeviceMap();
        _devMap = m;
        _devMapAt = Environment.TickCount64;
        return m;
    }

    /// <summary>\device\harddiskvolume3\… → C:\…</summary>
    private static string DevicePathToDos(string id, Dictionary<string, string> map)
    {
        foreach (var (dev, letter) in map)
            if (id.StartsWith(dev + "\\", StringComparison.OrdinalIgnoreCase))
                return letter + id[dev.Length..];
        return "";
    }

    // ════════ 2. Живые соединения (GetExtendedTcpTable / GetExtendedUdpTable)

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);

    private const int AF_INET = 2, AF_INET6 = 23;

    private static int Port(uint p) => (int)(((p & 0xFF) << 8) | ((p >> 8) & 0xFF));

    private static IntPtr Table(bool tcp, int af, out int size)
    {
        size = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var buf = size > 0 ? Marshal.AllocHGlobal(size) : IntPtr.Zero;
            uint r = tcp ? GetExtendedTcpTable(buf, ref size, false, af, 5 /* OWNER_PID_ALL */, 0)
                         : GetExtendedUdpTable(buf, ref size, false, af, 1 /* OWNER_PID */, 0);
            if (r == 0 && buf != IntPtr.Zero) return buf;
            if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
            if (r != 122 /* ERROR_INSUFFICIENT_BUFFER */ && !(r == 0 && buf == IntPtr.Zero)) return IntPtr.Zero;
            size += 4096;
        }
        return IntPtr.Zero;
    }

    private static IPAddress V6(IntPtr p)
    {
        var b = new byte[16];
        Marshal.Copy(p, b, 0, 16);
        return new IPAddress(b);
    }

    /// <summary>Все TCP-соединения и UDP-порты с PID владельца (IPv4 и IPv6).</summary>
    public static List<Conn> Connections()
    {
        var res = new List<Conn>();
        foreach (var af in new[] { AF_INET, AF_INET6 })
        {
            var t = Table(true, af, out _);
            if (t != IntPtr.Zero)
                try
                {
                    int n = Marshal.ReadInt32(t);
                    int rowSize = af == AF_INET ? 24 : 56;
                    for (int i = 0; i < n; i++)
                    {
                        var r = t + 4 + i * rowSize;
                        if (af == AF_INET)
                        {
                            uint state = (uint)Marshal.ReadInt32(r), la = (uint)Marshal.ReadInt32(r, 4), lp = (uint)Marshal.ReadInt32(r, 8),
                                 ra = (uint)Marshal.ReadInt32(r, 12), rp = (uint)Marshal.ReadInt32(r, 16);
                            int pid = Marshal.ReadInt32(r, 20);
                            res.Add(new Conn(pid, true, new IPAddress(la), Port(lp), new IPAddress(ra), Port(rp), (int)state));
                        }
                        else
                        {
                            var la = V6(r); uint lp = (uint)Marshal.ReadInt32(r, 20);
                            var ra = V6(r + 24); uint rp = (uint)Marshal.ReadInt32(r, 44);
                            int state = Marshal.ReadInt32(r, 48), pid = Marshal.ReadInt32(r, 52);
                            res.Add(new Conn(pid, true, la, Port(lp), ra, Port(rp), state));
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(t); }

            var u = Table(false, af, out _);
            if (u != IntPtr.Zero)
                try
                {
                    int n = Marshal.ReadInt32(u);
                    int rowSize = af == AF_INET ? 12 : 28;
                    for (int i = 0; i < n; i++)
                    {
                        var r = u + 4 + i * rowSize;
                        if (af == AF_INET)
                            res.Add(new Conn(Marshal.ReadInt32(r, 8), false, new IPAddress((uint)Marshal.ReadInt32(r)), Port((uint)Marshal.ReadInt32(r, 4)),
                                             IPAddress.Any, 0, 0));
                        else
                            res.Add(new Conn(Marshal.ReadInt32(r, 24), false, V6(r), Port((uint)Marshal.ReadInt32(r, 20)), IPAddress.IPv6Any, 0, 0));
                    }
                }
                finally { Marshal.FreeHGlobal(u); }
        }
        return res;
    }

    /// <summary>Адрес в интернете (не локальная сеть, не loopback, не multicast).</summary>
    public static bool IsPublic(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return false;
        if (a.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = a.GetAddressBytes();
            return !(b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224
                     || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
                     || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127));
        }
        if (a.Equals(IPAddress.IPv6Any) || a.IsIPv6LinkLocal || a.IsIPv6Multicast || a.IsIPv6SiteLocal) return false;
        var v6 = a.GetAddressBytes();
        return (v6[0] & 0xFE) != 0xFC; // fc00::/7 — локальные адреса
    }

    private static bool AnyAddress(IPAddress a) => a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any);

    // ── Общая скорость сетевых адаптеров
    public static (long rx, long tx) InterfaceTotals()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                // виртуальные адаптеры (Hyper-V, VPN) дублируют трафик физического
                if (ni.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || ni.Name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    var s = ni.GetIPStatistics();
                    rx += s.BytesReceived;
                    tx += s.BytesSent;
                }
                catch { }
            }
        }
        catch { }
        return (rx, tx);
    }

    // ── Правила брандмауэра, созданные Метлой (реестр читается без прав администратора)
    public const string RulePrefix = "Metla: ";

    public static HashSet<string> BlockedPaths()
    {
        var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules");
            if (k == null) return res;
            foreach (var name in k.GetValueNames())
            {
                if (k.GetValue(name) is not string v || !v.Contains("|Name=" + RulePrefix, StringComparison.Ordinal)) continue;
                if (!v.Contains("|Action=Block|", StringComparison.OrdinalIgnoreCase) || !v.Contains("|Active=TRUE|", StringComparison.OrdinalIgnoreCase)) continue;
                var m = System.Text.RegularExpressions.Regex.Match(v, @"\|App=([^|]+)\|");
                if (m.Success) res.Add(Environment.ExpandEnvironmentVariables(m.Groups[1].Value));
            }
        }
        catch { }
        return res;
    }

    public static string BlockArgs(string path) =>
        $"advfirewall firewall add rule name=\"{RulePrefix}{System.IO.Path.GetFileName(path)}\" dir=out action=block program=\"{path}\" enable=yes";

    public static string UnblockArgs(string path) =>
        $"advfirewall firewall delete rule name=\"{RulePrefix}{System.IO.Path.GetFileName(path)}\" program=\"{path}\"";

    // ════════ 3. Сборка строк и эвристики

    /// <summary>Собирает строки вкладки «Сеть» из истории, соединений и скоростей процессов.</summary>
    public static List<NetRow> Build(int days, IReadOnlyList<AppUsage>? history, IReadOnlyList<Conn> conns,
                                     IReadOnlyDictionary<int, (double down, double up)>? rates, ISet<string>? blocked)
        => Build(days, history, conns, rates, blocked, null, null);

    /// <summary>today — трафик с полуночи (чтобы не размазывать по неделе того, кто начал качать сегодня);
    /// autostart — пути программ из автозагрузки и служб.</summary>
    public static List<NetRow> Build(int days, IReadOnlyList<AppUsage>? history, IReadOnlyList<Conn> conns,
                                     IReadOnlyDictionary<int, (double down, double up)>? rates, ISet<string>? blocked,
                                     IReadOnlyList<AppUsage>? today, ISet<string>? autostart)
    {
        var rows = new Dictionary<string, NetRow>(StringComparer.OrdinalIgnoreCase);
        var map = DeviceMapCached();

        NetRow RowFor(AppUsage h)
        {
            if (h.Id.Length == 0)
                return Get(rows, "id:", () => new NetRow { Key = "id:", Name = Loc.T("Система Windows (службы)"), IsSystem = true });
            if (h.Id.StartsWith(@"\device\", StringComparison.OrdinalIgnoreCase))
            {
                var path = DevicePathToDos(h.Id, map);
                if (path.Length == 0) path = h.Id;
                return ByPath(rows, path);
            }
            // приложение из Microsoft Store: Имя_хэшиздателя
            var name = h.Name.Length > 0 ? h.Name : h.Id.Split('_')[0];
            return Get(rows, "id:" + h.Id, () => new NetRow { Key = "id:" + h.Id.ToLowerInvariant(), Name = name, Publisher = Loc.T("приложение из Microsoft Store") });
        }

        if (history != null)
            foreach (var h in history)
            {
                var row = RowFor(h);
                row.Received += h.Received;
                row.Sent += h.Sent;
            }
        // трафик за сегодня — только для оценки, в столбцы не добавляется (он уже входит в историю)
        var todayBy = new Dictionary<NetRow, (long s, long r)>();
        if (today != null && days > 1)
            foreach (var h in today)
            {
                var row = RowFor(h);
                todayBy.TryGetValue(row, out var v);
                todayBy[row] = (v.s + h.Sent, v.r + h.Received);
            }

        // живые соединения — по процессам
        var byPid = conns.Where(c => c.Pid > 0).GroupBy(c => c.Pid).ToDictionary(g => g.Key, g => g.ToList());
        var pids = byPid.Keys.ToHashSet();
        if (rates != null) foreach (var (pid, r) in rates) if (pid > 0 && r.down + r.up >= 1) pids.Add(pid);
        var live = new Dictionary<NetRow, List<Conn>>();
        // один снимок процессов на всё обновление (Process.GetProcessById делает снимок на каждый вызов)
        Dictionary<int, string>? procNames = null;
        foreach (var pid in pids)
        {
            byPid.TryGetValue(pid, out var list);
            list ??= new List<Conn>();
            bool hasRate = rates != null && rates.TryGetValue(pid, out var rr) && rr.down + rr.up >= 1;
            // процессы только с UDP-портами — служебный шум, если они ничего не передают
            if (!hasRate && !list.Any(c => c.Active || (c.Tcp && c.Listening && AnyAddress(c.Local)))) continue;
            NetRow row;
            if (pid == 4) row = Get(rows, "id:", () => new NetRow { Key = "id:", Name = Loc.T("Система Windows (службы)"), IsSystem = true });
            else
            {
                // службы SYSTEM без администратора не открываются — путь берём у ядра без дескриптора процесса
                var path = Native.ProcessPath(pid);
                if (string.IsNullOrEmpty(path)) path = Native.ProcessImageName(pid, map);
                if (string.IsNullOrEmpty(path))
                {
                    procNames ??= Native.ProcessSnapshot().GroupBy(p => p.pid).ToDictionary(g => g.Key, g => g.First().name);
                    if (!procNames.TryGetValue(pid, out var pname) || pname.Length == 0) continue;
                    bool host = ServiceHosts.Contains(pname);
                    if (!host && !pname.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) pname += ".exe";
                    var key = "pid:" + pname.ToLowerInvariant();
                    row = Get(rows, key, () => new NetRow { Key = key, Name = pname, IsSystem = host });
                }
                else row = ByPath(rows, path);
            }
            if (!row.Pids.Contains(pid)) row.Pids.Add(pid);
            if (rates != null && rates.TryGetValue(pid, out var rt)) { row.DownRate += rt.down; row.UpRate += rt.up; }
            if (!live.TryGetValue(row, out var all)) live[row] = all = new List<Conn>();
            all.AddRange(list);
        }

        foreach (var row in rows.Values)
        {
            live.TryGetValue(row, out var list);
            if (blocked != null && row.Path.Length > 0 && blocked.Contains(row.Path)) row.Blocked = true;
            Judge(row, Math.Max(1, days), list ?? new List<Conn>(), todayBy.TryGetValue(row, out var td) ? td : null, autostart);
        }
        return rows.Values.OrderByDescending(r => r.Risk).ThenByDescending(r => r.Rate).ThenByDescending(r => r.Received + r.Sent).ToList();
    }

    // Squirrel-программы (Discord, Slack, GitHub Desktop) живут в папках app-1.2.3 — версии считаем одной программой
    private static readonly System.Text.RegularExpressions.Regex AppVersion = new(@"\\app-[\d.]+\\", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static NetRow ByPath(Dictionary<string, NetRow> rows, string path)
    {
        var key = AppVersion.Replace(path.ToLowerInvariant(), @"\app\");
        bool exists = File.Exists(path);
        if (rows.TryGetValue(key, out var r))
        {
            if (exists && !File.Exists(r.Path)) { r.Path = path; r.Name = NiceName(path); }
            return r;
        }
        return rows[key] = new NetRow { Key = key, Path = path, Name = exists ? NiceName(path) : System.IO.Path.GetFileName(path) };
    }

    private static NetRow Get(Dictionary<string, NetRow> rows, string key, Func<NetRow> make)
    {
        if (!rows.TryGetValue(key, out var r)) rows[key] = r = make();
        return r;
    }

    private static Risk Max(Risk a, Risk b) => a > b ? a : b;

    /// <summary>Оценка программы по трафику и соединениям.</summary>
    private static void Judge(NetRow row, int days, List<Conn> conns, (long s, long r)? today, ISet<string>? autostart)
    {
        var why = new List<string>();
        var risk = Risk.Ok;
        var path = row.Path;
        bool exists = path.Length > 0 && File.Exists(path);
        bool masq = path.Length > 0 && Protection.IsMasquerade(path);
        // Windows\Temp и подобные папки внутри Windows — не «компонент Windows»: туда может писать кто угодно
        bool sys = row.IsSystem || (IsSystemPath(path) && !masq);
        bool store = row.Key.StartsWith("id:", StringComparison.Ordinal) && !row.IsSystem;
        bool odd = exists && OddPlace(path);
        // файл есть в истории или в процессах, но прочитать его нельзя: нет доступа, отключённый диск или уже удалён
        bool unknown = !sys && !store && !exists;
        bool deleted = unknown && path.Length > 2 && path[1] == ':';

        var active = conns.Where(c => c.Active).ToList();
        var inet = active.Where(c => IsPublic(c.Remote)).ToList();
        int ips = inet.Select(c => c.Remote).Distinct().Count();
        var listenAll = conns.Where(c => c.Tcp && c.Listening && AnyAddress(c.Local)).Select(c => c.LocalPort).Distinct().OrderBy(p => p).ToList();

        row.Connections = active.Count;
        row.RemoteIps = ips;
        row.ConnTip = ConnSummary(active, inet, listenAll);

        // средний за период и сегодняшний — берём больший, чтобы не пропустить того, кто начал качать сегодня
        long upDay = row.Sent / days, downDay = row.Received / days;
        bool todayWins = false;
        if (today is { } td)
        {
            if (td.s > upDay) { upDay = td.s; todayWins = true; }
            if (td.r > downDay) { downDay = td.r; todayWins = true; }
        }
        bool heavy = upDay > HeavyUpload || downDay > HeavyDownload;

        // подпись: true — подписан (или Windows/Store), false — нет, null — файл недоступен и судить нельзя.
        // Проверяется только когда от неё зависит оценка — проверка больших файлов небыстрая
        bool? signedCache = sys || store ? true : null;
        bool signedDone = sys || store || unknown;
        bool? Signed()
        {
            if (signedDone) return signedCache;
            var (ok, signer) = Trust(path);
            if (row.Publisher.Length == 0) row.Publisher = signer;
            signedCache = ok;
            signedDone = true;
            return ok;
        }
        bool IsSigned() => Signed() == true;
        bool IsUnsigned() => Signed() == false;
        if (sys && row.Publisher.Length == 0) row.Publisher = "Microsoft Windows";

        // категория по имени даёт поблажки — только подписанным или установленным программам: имя exe подделать легко
        string cat = Category(path, row.Name);
        if (cat.Length > 0 && !sys && !store && !(exists && !odd && !masq && (Installed(path) || IsSigned()))) cat = "";

        if (masq && (inet.Count > 0 || heavy))
        {
            risk = Risk.Danger;
            why.Add(Loc.T("выдаёт себя за системный процесс Windows"));
        }

        // трафик
        if (heavy)
        {
            var amount = $"↓ {Fmt.Size(downDay)}  ↑ {Fmt.Size(upDay)} {Loc.T(todayWins ? "сегодня" : "в сутки")}";
            if (cat == "torrent") { risk = Max(risk, Risk.Info); why.Add(Loc.T("торрент-клиент, большой трафик для него обычен") + ": " + amount); }
            else if (sys || store || cat.Length > 0) { risk = Max(risk, Risk.Info); why.Add(Loc.T("много трафика, но для такой программы это обычно") + ": " + amount); }
            else
            {
                // утечка данных — это отдача; много скачивает неподписанная портативная программа (yt-dlp, rclone) — ещё не «опасно»
                bool exfil = upDay > HeavyUpload && upDay > downDay;
                var sg = Signed();
                risk = Max(risk, sg == true ? Risk.Suspicious
                               : sg == null ? (deleted ? Risk.Suspicious : Risk.Info)
                               : odd || masq || exfil ? Risk.Danger : Risk.Suspicious);
                why.Add(Loc.T("большой расход трафика") + ": " + amount);
                if (deleted) why.Add(Loc.T("файл программы уже удалён"));
            }
        }
        else if (upDay > (200L << 20) && row.Sent > row.Received * 3 / 2 && !sys && !store && cat is "" or "update" && !unknown)
        {
            risk = Max(risk, Risk.Suspicious);
            why.Add(Loc.T("отправляет в сеть больше, чем получает") + $": ↑ {Fmt.Size(upDay)} {Loc.T("в сутки")}");
        }

        // порты
        var rports = inet.Select(c => c.RemotePort).ToHashSet();
        var strong = rports.Where(MinerStrong.Contains).ToList();
        var weak = rports.Where(MinerWeak.Contains).ToList();
        if (strong.Count > 0 && !sys)
        {
            var sg = Signed();
            risk = Max(risk, sg == null ? Risk.Suspicious : sg == true && !odd ? Risk.Suspicious : Risk.Danger);
            why.Add(Loc.T("соединение с портом майнинг-пула") + $" ({string.Join(", ", strong)})");
        }
        else if (weak.Count > 0 && !sys && cat is not ("browser" or "game" or "torrent" or "media" or "dev"))
        {
            var sg = Signed();
            risk = Max(risk, sg != false && !odd ? Risk.Info : Risk.Suspicious);
            why.Add(Loc.T("соединение с портом, который часто используют майнеры и трояны") + $" ({string.Join(", ", weak)})");
        }
        var rat = rports.Where(RatPorts.Contains).ToList();
        if (rat.Count > 0 && !sys && !IsSigned())
        {
            risk = Max(risk, unknown ? Risk.Info : odd ? Risk.Danger : Risk.Suspicious);
            why.Add(Loc.T("соединение с портом, который используют программы удалённого управления (RAT)") + $" ({string.Join(", ", rat)})");
        }
        if (rports.Any(IrcPorts.Contains) && !sys)
        {
            risk = Max(risk, Signed() != false && !odd ? Risk.Info : Risk.Suspicious);
            why.Add(Loc.T("соединение с IRC-сервером (так управляют ботнетами)"));
        }
        if (rports.Any(TorPorts.Contains) || listenAll.Any(TorPorts.Contains))
        {
            bool torBrowser = path.Contains(@"\Tor Browser\", StringComparison.OrdinalIgnoreCase);
            risk = Max(risk, torBrowser ? Risk.Info : odd ? Risk.Danger : Signed() != false ? Risk.Info : Risk.Suspicious);
            why.Add(torBrowser ? Loc.T("Tor Browser — анонимная сеть") : Loc.T("соединение через сеть Tor"));
        }

        // системные утилиты в интернете — так работают загрузчики (powershell -enc, mshta с .hta)
        if (sys && !row.IsSystem && inet.Count > 0 && NetLolBins.Contains(System.IO.Path.GetFileName(path)))
        {
            var f = System.IO.Path.GetFileName(path).ToLowerInvariant();
            risk = Max(risk, f is "powershell.exe" or "rundll32.exe" ? Risk.Info : Risk.Suspicious);
            why.Add(Loc.T("системная утилита выходит в интернет — так работают загрузчики вредоносов"));
        }

        // много разных адресов — черви, сканеры, DDoS-боты
        if (ips >= 100 && !sys && cat is not ("browser" or "torrent"))
        {
            risk = Max(risk, IsUnsigned() ? (ips >= 300 ? Risk.Danger : Risk.Suspicious) : Risk.Info);
            why.Add($"{Loc.T("соединения с разными адресами")}: {ips} — {Loc.T("так ведут себя черви и сканеры сети")}");
        }

        // неподписанная программа в интернете
        bool unsignedMatters = inet.Count > 0 && (odd || (!Installed(path) && cat.Length == 0)) || (listenAll.Count > 0 && !ListenOk(cat));
        if (exists && !sys && unsignedMatters && IsUnsigned())
        {
            if (inet.Count > 0 && odd)
            {
                risk = Max(risk, Risk.Suspicious);
                why.Add(Loc.T("без цифровой подписи, запущена из временной или скрытой папки и выходит в интернет"));
            }
            else if (listenAll.Count > 0 && !ListenOk(cat))
            {
                // бэкдоры с открытым портом редки, а старые установленные программы (медиасерверы, утилиты принтеров) — нет
                risk = Max(risk, odd ? Risk.Danger : Installed(path) ? Risk.Info : Risk.Suspicious);
                why.Add(Loc.T("без цифровой подписи и принимает входящие соединения из любой сети") + $" ({Loc.T("порты")} {string.Join(", ", listenAll.Take(5))})");
            }
            else if (inet.Count > 0 && !Installed(path) && cat.Length == 0)
            {
                risk = Max(risk, Risk.Info);
                why.Add(Loc.T("без цифровой подписи, выходит в интернет"));
            }
        }

        // неподписанная программа из автозагрузки постоянно на связи не по веб-портам — типичный RAT
        if (exists && !sys && autostart != null && autostart.Contains(path) && !Installed(path) && cat.Length == 0
            && inet.Any(c => c.RemotePort is not (80 or 443)) && IsUnsigned())
        {
            risk = Max(risk, Risk.Suspicious);
            why.Add(Loc.T("без подписи, стартует вместе с Windows и постоянно держит соединение"));
        }

        if (unknown && !deleted && risk > Risk.Ok)
            why.Add(Loc.T(path.Length == 0 ? "файл программы недоступен — Перезапустите Метлу от администратора" : "файл программы недоступен"));

        if (row.Blocked) why.Insert(0, Loc.T("заблокирована в брандмауэре"));
        if (why.Count == 0 || (why.Count == 1 && row.Blocked))
        {
            var info = sys ? Loc.T("компонент Windows") : row.ConnTip.Split('\n')[0];
            if (info.Length > 0) why.Add(info);
        }
        row.Risk = risk;
        row.Detail = string.Join("; ", why);
    }

    // торрент-клиенты, игры, мессенджеры (Spotify Connect, звонки), синхронизация и dev-серверы законно ждут входящих
    private static bool ListenOk(string cat) => cat is "torrent" or "game" or "dev" or "media" or "cloud";

    private static string ConnSummary(List<Conn> active, List<Conn> inet, List<int> listenAll)
    {
        var parts = new List<string>();
        if (inet.Count > 0)
        {
            var ports = inet.GroupBy(c => c.RemotePort).OrderByDescending(g => g.Count()).Take(6).Select(g => g.Key);
            parts.Add($"{Loc.T("в интернете")}: {inet.Select(c => c.Remote).Distinct().Count()} {Loc.T("адр.")}, {Loc.T("порты")} {string.Join(", ", ports)}");
        }
        int local = active.Count - inet.Count;
        if (local > 0) parts.Add($"{Loc.T("в локальной сети и на этом ПК")}: {local}");
        if (listenAll.Count > 0) parts.Add($"{Loc.T("ждёт входящих на портах")} {string.Join(", ", listenAll.Take(8))}");
        var states = active.GroupBy(c => c.State).Select(g => $"{StateName(g.Key)} {g.Count()}");
        if (active.Count > 0) parts.Add(string.Join(", ", states));
        var top = inet.GroupBy(c => c.Remote).OrderByDescending(g => g.Count()).Take(8).Select(g => $"  {g.Key}:{g.First().RemotePort}");
        if (inet.Count > 0) parts.Add(string.Join("\n", top));
        return string.Join("\n", parts);
    }

    private static string StateName(int s) => s switch
    {
        5 => "ESTABLISHED", 3 => "SYN_SENT", 4 => "SYN_RCVD", 6 => "FIN_WAIT1", 7 => "FIN_WAIT2", 8 => "CLOSE_WAIT",
        9 => "CLOSING", 10 => "LAST_ACK", 12 => "DELETE_TCB", _ => s.ToString(),
    };

    // ════════ 4. Для общей проверки: угрозы с Group = "network"

    public static List<Threat> Scan(IProgress<string>? progress, out List<NetRow> rows, int days = 7) => Scan(progress, out rows, days, null);

    /// <summary>autostart — пути программ из автозагрузки и служб (связь «стартует с Windows + всегда на связи»).</summary>
    public static List<Threat> Scan(IProgress<string>? progress, out List<NetRow> rows, int days, ISet<string>? autostart)
    {
        progress?.Report(Loc.T("Сеть: трафик программ и соединения…"));
        List<AppUsage>? hist = null, today = null;
        try { hist = History(days, out _); } catch { }
        // за неделю всплеск одного дня размывается — смотрим и на сегодняшний трафик
        if (days > 1) try { today = History(1, out _); } catch { }
        List<Conn> conns;
        try { conns = Connections(); } catch { conns = new(); }
        rows = Build(days, hist, conns, null, BlockedPaths(), today, autostart);
        return rows.Where(r => r.Risk >= Risk.Info).Select(r => r.ToThreat()).ToList();
    }
}

/// <summary>WinRT NetworkInformation без проекции C#/WinRT: прямые вызовы через таблицы методов COM.</summary>
internal static unsafe class WinRtUsage
{
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string src, int len, out IntPtr hstr);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstr);
    [DllImport("combase.dll")] private static extern char* WindowsGetStringRawBuffer(IntPtr hstr, out uint len);

    // GUID-ы интерфейсов из Windows.Networking.winmd
    private static readonly Guid IidStatics = new("5074F851-950D-4165-9C15-365619481EEA");   // INetworkInformationStatics
    private static readonly Guid IidProfile3 = new("578C2528-4CD9-4161-8045-201CFD5B115C");  // IConnectionProfile3
    private static readonly Guid IidUsage = new("F769B039-ECA2-45EB-ADE1-B0368B756C49");     // IAttributedNetworkUsage
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-C000-000000000046"); // IAsyncInfo

    private static void** V(IntPtr p) => *(void***)p;
    private static void Release(IntPtr p) { if (p != IntPtr.Zero) ((delegate* unmanaged<IntPtr, uint>)V(p)[2])(p); }

    private static IntPtr QI(IntPtr p, Guid iid)
    {
        IntPtr r;
        return ((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)V(p)[0])(p, &iid, &r) == 0 ? r : IntPtr.Zero;
    }

    private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    private static string Str(IntPtr h)
    {
        if (h == IntPtr.Zero) return "";
        var b = WindowsGetStringRawBuffer(h, out var n);
        var s = new string(b, 0, (int)n);
        WindowsDeleteString(h);
        return s;
    }

    private static uint Size(IntPtr vec) { uint n; Check(((delegate* unmanaged<IntPtr, uint*, int>)V(vec)[7])(vec, &n)); return n; }
    private static IntPtr At(IntPtr vec, uint i) { IntPtr r; Check(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)V(vec)[6])(vec, i, &r)); return r; }

    /// <summary>ConnectionProfile.GetAttributedNetworkUsageAsync по всем сетям. Вызывать из потока MTA.</summary>
    public static List<AppUsage> Query(DateTimeOffset from, DateTimeOffset to, out string? error)
    {
        error = null;
        var res = new List<AppUsage>();
        IntPtr cls = IntPtr.Zero, statics = IntPtr.Zero, profiles = IntPtr.Zero;
        try
        {
            const string name = "Windows.Networking.Connectivity.NetworkInformation";
            Check(WindowsCreateString(name, name.Length, out cls));
            var iid = IidStatics;
            Check(RoGetActivationFactory(cls, ref iid, out statics));
            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)V(statics)[6])(statics, &profiles)); // GetConnectionProfiles
            uint n = Size(profiles);
            for (uint i = 0; i < n; i++)
            {
                IntPtr prof = At(profiles, i), p3 = IntPtr.Zero, op = IntPtr.Zero, info = IntPtr.Zero, list = IntPtr.Zero;
                try
                {
                    p3 = QI(prof, IidProfile3);
                    if (p3 == IntPtr.Zero) continue;
                    // DateTime = тики FILETIME; NetworkUsageStates {Roaming, Shared} = {DoNotCare, DoNotCare} — 8 байт нулей
                    Check(((delegate* unmanaged<IntPtr, long, long, long, IntPtr*, int>)V(p3)[6])(p3, from.ToFileTime(), to.ToFileTime(), 0, &op));
                    info = QI(op, IidAsyncInfo);
                    if (info == IntPtr.Zero) continue;
                    int st = 0;
                    var sw = Stopwatch.StartNew();
                    while (true)
                    {
                        Check(((delegate* unmanaged<IntPtr, int*, int>)V(info)[7])(info, &st)); // get_Status
                        if (st != 0 || sw.ElapsedMilliseconds > 30000) break;
                        Thread.Sleep(15);
                    }
                    if (st != 1)
                    {
                        int ec = 0;
                        ((delegate* unmanaged<IntPtr, int*, int>)V(info)[8])(info, &ec);
                        error = $"0x{ec:X8}";
                        continue;
                    }
                    Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)V(op)[8])(op, &list)); // GetResults
                    uint m = Size(list);
                    for (uint j = 0; j < m; j++)
                    {
                        IntPtr it = At(list, j), u = QI(it, IidUsage);
                        try
                        {
                            if (u == IntPtr.Zero) continue;
                            ulong s, r;
                            IntPtr hid, hname;
                            Check(((delegate* unmanaged<IntPtr, ulong*, int>)V(u)[6])(u, &s));
                            Check(((delegate* unmanaged<IntPtr, ulong*, int>)V(u)[7])(u, &r));
                            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)V(u)[8])(u, &hid));
                            Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)V(u)[9])(u, &hname));
                            res.Add(new AppUsage(Str(hid), Str(hname), (long)s, (long)r));
                        }
                        finally { Release(u); Release(it); }
                    }
                }
                catch (Exception ex) { error = ex.Message; }
                finally { Release(list); Release(info); Release(op); Release(p3); Release(prof); }
            }
        }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            Release(profiles);
            Release(statics);
            if (cls != IntPtr.Zero) WindowsDeleteString(cls);
        }
        return res;
    }
}

/// <summary>Скорость каждого процесса через ETW (Microsoft-Windows-Kernel-Network). Нужны права администратора.</summary>
public sealed unsafe class EtwNetwork : IDisposable
{
    private const string SessionName = "Metla-Network";
    private static readonly Guid Provider = new("7DD42A49-5329-4832-8DFD-43D979153A88");
    private const int PropsSize = 120, NameBytes = 1024 * 2;

    private static EtwNetwork? _current;
    private readonly ConcurrentDictionary<int, long[]> _bytes = new(); // [0] — получено, [1] — отправлено
    private ulong _session, _trace = ulong.MaxValue;
    private Thread? _thread;
    private IntPtr _loggerName;
    private bool _running;

    public bool Running => _running;
    public string Error { get; private set; } = "";

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int StartTraceW(out ulong handle, string name, IntPtr props);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int ControlTraceW(ulong handle, string? name, IntPtr props, uint code);
    [DllImport("advapi32.dll")]
    private static extern int EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern ulong OpenTraceW(IntPtr logfile);
    [DllImport("advapi32.dll")] private static extern int ProcessTrace(ulong* handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")] private static extern int CloseTrace(ulong handle);

    private static IntPtr Props()
    {
        var p = (IntPtr)NativeMemory.AllocZeroed(PropsSize + NameBytes);
        Marshal.WriteInt32(p, 0, PropsSize + NameBytes); // Wnode.BufferSize
        Marshal.WriteInt32(p, 40, 1);                     // Wnode.ClientContext = QPC
        Marshal.WriteInt32(p, 44, 0x00020000);            // WNODE_FLAG_TRACED_GUID
        Marshal.WriteInt32(p, 48, 64);                    // BufferSize, КБ
        Marshal.WriteInt32(p, 64, 0x100);                 // EVENT_TRACE_REAL_TIME_MODE
        Marshal.WriteInt32(p, 68, 1);                     // FlushTimer, с
        Marshal.WriteInt32(p, 116, PropsSize);            // LoggerNameOffset
        return p;
    }

    private static void StopSession()
    {
        var p = Props();
        try { ControlTraceW(0, SessionName, p, 1 /* EVENT_TRACE_CONTROL_STOP */); }
        finally { NativeMemory.Free((void*)p); }
    }

    public bool Start()
    {
        if (_running) return true;
        if (!Safety.IsAdmin) { Error = Loc.T("Перезапустите Метлу от администратора"); return false; }
        try
        {
            var props = Props();
            int r;
            try
            {
                r = StartTraceW(out _session, SessionName, props);
                if (r == 183) // сессия осталась от прошлого запуска
                {
                    StopSession();
                    r = StartTraceW(out _session, SessionName, props);
                }
            }
            finally { NativeMemory.Free((void*)props); }
            if (r != 0) { Error = $"StartTrace: {r}"; return false; }

            var prov = Provider;
            // ключевые слова KERNEL_NETWORK_KEYWORD_IPV4 | IPV6, уровень «информация»
            r = EnableTraceEx2(_session, ref prov, 1, 4, 0x30, 0, 0, IntPtr.Zero);
            if (r != 0) { Error = $"EnableTraceEx2: {r}"; StopSession(); return false; }

            _current = this;
            _loggerName = Marshal.StringToHGlobalUni(SessionName);
            var log = (IntPtr)NativeMemory.AllocZeroed(448);              // EVENT_TRACE_LOGFILEW (x64)
            Marshal.WriteIntPtr(log, 8, _loggerName);                     // LoggerName
            Marshal.WriteInt32(log, 28, 0x100 | 0x10000000);              // REAL_TIME | EVENT_RECORD
            Marshal.WriteIntPtr(log, 424, (IntPtr)(delegate* unmanaged<IntPtr, void>)&OnEvent); // EventRecordCallback
            try { _trace = OpenTraceW(log); }
            finally { NativeMemory.Free((void*)log); }
            if (_trace == ulong.MaxValue) { Error = $"OpenTrace: {Marshal.GetLastWin32Error()}"; StopSession(); return false; }

            _running = true;
            _thread = new Thread(() =>
            {
                ulong h = _trace;
                try { ProcessTrace(&h, 1, IntPtr.Zero, IntPtr.Zero); } catch { }
                _running = false;
            }) { IsBackground = true, Name = "Metla ETW" };
            _thread.Start();
            AppDomain.CurrentDomain.ProcessExit += OnExit;
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            return false;
        }
    }

    private void OnExit(object? s, EventArgs e) => Dispose();

    [UnmanagedCallersOnly]
    private static void OnEvent(IntPtr rec)
    {
        var self = _current;
        if (self == null) return;
        // EVENT_RECORD: EventHeader.Id @40, UserDataLength @86, UserData @96
        int id = *(ushort*)(rec + 40);
        int dir = id switch { 11 or 27 or 43 or 59 => 0, 10 or 26 or 42 or 58 => 1, _ => -1 };
        if (dir < 0 || *(ushort*)(rec + 86) < 8) return;
        var data = *(IntPtr*)(rec + 96);
        int pid = *(int*)data, size = *(int*)(data + 4);
        if (pid <= 0 || size <= 0) return;
        var arr = self._bytes.GetOrAdd(pid, _ => new long[2]);
        Interlocked.Add(ref arr[dir], size);
    }

    /// <summary>Накопленные байты по PID с момента запуска.</summary>
    public Dictionary<int, (long rx, long tx)> Totals() =>
        _bytes.ToDictionary(kv => kv.Key, kv => (Interlocked.Read(ref kv.Value[0]), Interlocked.Read(ref kv.Value[1])));

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        if (_session != 0 || _running) { try { StopSession(); } catch { } }
        if (_trace != ulong.MaxValue) { try { CloseTrace(_trace); } catch { } _trace = ulong.MaxValue; }
        _thread?.Join(2000);
        _thread = null;
        _session = 0;
        _running = false;
        if (_current == this) _current = null;
        if (_loggerName != IntPtr.Zero) { Marshal.FreeHGlobal(_loggerName); _loggerName = IntPtr.Zero; }
    }
}
