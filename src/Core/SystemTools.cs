using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using static Metla.Core.Dirs;

namespace Metla.Core;

/// <summary>Пункт «Очистки следов»: файлы идут через конвейер Cleaner, записи реестра — поштучно.</summary>
public sealed class PrivacyItem : Observable
{
    private string _name = "", _note = "";
    public string Name { get => Loc.T(_name); init => _name = value; }
    public string Note { get => Loc.T(_note); init => _note = value; }
    private bool _on = true;
    public bool On { get => _on; set => Set(ref _on, value); }
    private string _preview = "…";
    public string Preview { get => _preview; set => Set(ref _preview, value); }
    internal CleanItem? Files;
    internal Func<int>? Count;   // сколько записей (−1 — неизвестно)
    internal Func<int>? Clear;   // удаляет, возвращает число
    internal bool NeedsUi;       // буфер обмена — только из UI-потока
}

public sealed record StartupEntry(string Name, string Where, string Path, long Size, bool Signed, bool Disabled, int Score, string Reason)
{
    public string ImpactText => Loc.T(Disabled ? "отключено" : Score >= 60 ? "высокое" : Score >= 30 ? "среднее" : "низкое");
    public string SizeText => Size > 0 ? Fmt.Size(Size) : "—";
    public string SignedText => Loc.T(Signed ? "есть" : "нет");
    public int SortScore => Disabled ? -1 : Score;
}

public sealed record ProcMem(string Name, int Count, long Bytes)
{
    public string SizeText => Fmt.Size(Bytes);
}

public sealed record DiskHealth(string Name, string Media, string Health, string SizeText, string Temp, string Wear, string Errors, string Hours);

public sealed record FreeForecast(string Drive, string FreeText, string TrendText, string ForecastText);

public sealed record RestorePointInfo(DateTime When, string Description, int Seq)
{
    public string WhenText => When.ToString("dd.MM.yyyy HH:mm");
}

/// <summary>Инструменты: очистка следов, шредер, здоровье диска, батарея, память, автозапуск, точки восстановления.</summary>
internal static class SystemTools
{
    // ── Очистка следов
    private static readonly string Recent = J(Roaming, "Microsoft", "Windows", "Recent");
    private const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";

    private static PrivacyItem FileItem(string id, string name, string note, params string[] paths) => new()
    {
        Name = name, Note = note,
        Files = new CleanItem { Id = id, Group = "Следы", Name = name, Paths = paths, MinAgeHours = 0 },
    };

    public static List<PrivacyItem> PrivacyItems()
    {
        var list = new List<PrivacyItem>
        {
            FileItem("priv-recent", "Недавние документы", "ярлыки в папке Recent — сами файлы не трогаются", J(Recent, "*.lnk")),
            new()
            {
                // закреплённое на панели задач живёт там же — по умолчанию выключено
                Name = "Списки переходов", On = false,
                Note = "недавние файлы в меню значков панели задач. Закреплённые пункты в списках переходов на панели задач тоже сбросятся.",
                Files = new CleanItem { Id = "priv-jump", Group = "Следы", Name = "Списки переходов", MinAgeHours = 0,
                                        Paths = new[] { J(Recent, "AutomaticDestinations"), J(Recent, "CustomDestinations") } },
            },
            new()
            {
                Name = "Адресная строка, «Выполнить» и поиск", Note = "введённые пути проводника, история Win+R и строки поиска",
                Count = () => MruValues(false).Count, Clear = () => DeleteValues(MruValues(false)),
            },
            new()
            {
                Name = "Недавние файлы Office", On = false, Note = "списки «Последние» в Word, Excel, PowerPoint и ярлыки Office\\Recent",
                Files = new CleanItem { Id = "priv-office", Name = "Office", Paths = new[] { J(Roaming, "Microsoft", "Office", "Recent", "*.lnk") }, MinAgeHours = 0 },
                Count = () => MruValues(true).Count, Clear = () => DeleteValues(MruValues(true)),
            },
            FileItem("priv-timeline", "Журнал действий Windows", "временная шкала (ActivitiesCache.db); занятые файлы пропускаются",
                     J(Local, "ConnectedDevicesPlatform", "*", "ActivitiesCache.db*")),
            new()
            {
                Name = "Буфер обмена", Note = "скопированный текст или картинка", NeedsUi = true,
                Count = () => System.Windows.Clipboard.GetDataObject()?.GetFormats().Length > 0 ? 1 : 0,
                Clear = () => { System.Windows.Clipboard.Clear(); return 1; },
            },
            new()
            {
                Name = "Кэш DNS", Note = "адреса посещённых сайтов (ipconfig /flushdns)",
                Count = () => -1, Clear = () => Shell.Capture("ipconfig.exe", "/flushdns", 15000, oem: true).code == 0 ? 1 : 0,
            },
        };
        Cleaner.Plan(list.Where(p => p.Files != null).Select(p => p.Files!).ToList());
        return list;
    }

    /// <summary>Считает записи пункта (без UI-пунктов: их считает вызывающий в UI-потоке).</summary>
    public static (int count, long bytes) Measure(PrivacyItem p)
    {
        int n = 0; long b = 0;
        if (p.Files != null) { var r = Cleaner.Process(p.Files, false, CancellationToken.None); n += r.Files; b += r.Found; }
        if (p.Count != null) { int c = p.Count(); n = c < 0 && n == 0 ? -1 : n + Math.Max(0, c); }
        return (n, b);
    }

    public static (int count, long bytes) Wipe(PrivacyItem p)
    {
        int n = 0; long b = 0;
        if (p.Files != null) { var r = Cleaner.Process(p.Files, true, CancellationToken.None); n += r.Files - r.Locked; b += r.Removed; }
        if (p.Clear != null) n += p.Clear();
        return (n, b);
    }

    /// <summary>Значения MRU (только значения — ключи остаются, Windows сама пишет в них заново).</summary>
    private static List<(string key, string value)> MruValues(bool office)
    {
        var res = new List<(string, string)>();
        void Add(string key, Func<string, bool> filter)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(key);
                if (k == null) return;
                foreach (var v in k.GetValueNames()) if (v.Length > 0 && filter(v)) res.Add((key, v));
            }
            catch { }
        }
        if (!office)
        {
            Add(Explorer + @"\TypedPaths", v => v.StartsWith("url", StringComparison.OrdinalIgnoreCase));
            Add(Explorer + @"\RunMRU", _ => true);
            Add(Explorer + @"\WordWheelQuery", _ => true);
            return res;
        }
        const string root = @"Software\Microsoft\Office";
        bool Item(string v) => v.StartsWith("Item ", StringComparison.OrdinalIgnoreCase);
        // закреплённые документы Office помечены [F00000001] — их не трогаем
        Func<string, bool> Unpinned(string key) => v =>
        {
            if (!Item(v)) return false;
            try { using var k = Registry.CurrentUser.OpenSubKey(key); return k?.GetValue(v) is not string d || !d.Contains("[F00000001]"); }
            catch { return false; }
        };
        try
        {
            using var r = Registry.CurrentUser.OpenSubKey(root);
            foreach (var ver in r?.GetSubKeyNames().Where(s => s.Contains('.')) ?? Enumerable.Empty<string>())
            {
                using var vk = r!.OpenSubKey(ver);
                foreach (var app in vk?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    var appKey = $@"{root}\{ver}\{app}";
                    foreach (var mru in new[] { "File MRU", "Place MRU" }) Add($@"{appKey}\{mru}", Unpinned($@"{appKey}\{mru}"));
                    using var um = Registry.CurrentUser.OpenSubKey(appKey + @"\User MRU");
                    foreach (var id in um?.GetSubKeyNames() ?? Array.Empty<string>())
                        foreach (var mru in new[] { "File MRU", "Place MRU" }) Add($@"{appKey}\User MRU\{id}\{mru}", Unpinned($@"{appKey}\User MRU\{id}\{mru}"));
                }
            }
        }
        catch { }
        return res;
    }

    private static int DeleteValues(List<(string key, string value)> values)
    {
        int n = 0;
        foreach (var g in values.GroupBy(v => v.key))
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(g.Key, writable: true);
                if (k == null) continue;
                foreach (var (_, v) in g) { try { k.DeleteValue(v, false); n++; } catch { } }
            }
            catch { }
        }
        return n;
    }

    // ── Идентификатор файла: жёсткие ссылки (дубликаты, шредер)
    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

    /// <summary>Том + номер файла и число жёстких ссылок; null — не удалось прочитать.</summary>
    public static (string id, uint links)? FileId(string path)
    {
        try
        {
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(h, out var i)) return null;
            return ($"{i.VolumeSerial:X8}:{i.IndexHigh:X8}{i.IndexLow:X8}", i.Links);
        }
        catch { return null; }
    }

    // ── Шредер
    /// <summary>Почему файл нельзя уничтожить; null — можно.</summary>
    public static string? ShredRefusal(string path)
    {
        try
        {
            if (!File.Exists(path)) return "файл не найден";
            if (Safety.IsProtected(path)) return "защищённый путь (система, программы, профиль)";
            var a = File.GetAttributes(path);
            if ((a & FileAttributes.ReparsePoint) != 0) return "это ссылка или облачная заглушка";
            if ((a & FileAttributes.System) != 0) return "системный файл";
            if (FileId(path) is { links: > 1 }) return "у файла есть жёсткие ссылки";
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Перезаписывает случайными данными passes раз, обнуляет длину, переименовывает и удаляет.</summary>
    public static void Shred(string path, int passes)
    {
        if (ShredRefusal(path) is { } why) throw new IOException(why);
        File.SetAttributes(path, FileAttributes.Normal);
        long len = new FileInfo(path).Length;
        var buf = new byte[1 << 20];
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.WriteThrough))
        {
            for (int p = 0; p < Math.Clamp(passes, 1, 3); p++)
            {
                fs.Position = 0;
                for (long left = len; left > 0;)
                {
                    int n = (int)Math.Min(buf.Length, left);
                    RandomNumberGenerator.Fill(buf.AsSpan(0, n));
                    fs.Write(buf, 0, n);
                    left -= n;
                }
                fs.Flush(true);
            }
            fs.SetLength(0);
        }
        var tmp = Path.Combine(Path.GetDirectoryName(path)!, Convert.ToHexString(RandomNumberGenerator.GetBytes(8)));
        File.Move(path, tmp);
        File.Delete(tmp);
    }

    // ── PowerShell с JSON-выводом (-EncodedCommand — без проблем с кавычками)
    private static JsonElement? Ps(string script, int timeoutMs, out string error)
    {
        var enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(
            "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script));
        var (code, output, stderr) = CaptureUtf8("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {enc}", timeoutMs);
        error = "";
        var s = output.Trim();
        int i = s.IndexOf('[');
        if (code == 0 && i >= 0)
        {
            try { return JsonDocument.Parse(s[i..]).RootElement.Clone(); } catch { }
        }
        // ошибки PowerShell приходят в CLIXML: достаём первую строку текста
        var m = System.Text.RegularExpressions.Regex.Match(stderr, "<S S=\"Error\">(.*?)_x000D_");
        error = m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : code == -1 ? "превышено время ожидания" : "нет ответа";
        return null;
    }

    private static (int code, string output, string error) CaptureUtf8(string file, string args, int timeoutMs)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-1, "", ""); }
        return (p.ExitCode, o.Result, e.Result);
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";

    private static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : -1;

    // ── Здоровье дисков
    public static (List<DiskHealth> disks, string error) Disks()
    {
        var json = Ps("$l=@(Get-PhysicalDisk | ForEach-Object { $r=$null; try { $r = $_ | Get-StorageReliabilityCounter } catch {}; " +
                      "[pscustomobject]@{Name=$_.FriendlyName;Media=[string]$_.MediaType;Health=[string]$_.HealthStatus;Size=$_.Size;" +
                      "Temp=$r.Temperature;Wear=$r.Wear;RErr=$r.ReadErrorsTotal;WErr=$r.WriteErrorsTotal;Hours=$r.PowerOnHours} });" +
                      "ConvertTo-Json -InputObject $l -Compress", 45000, out var err);
        var res = new List<DiskHealth>();
        if (json is not { ValueKind: JsonValueKind.Array } arr) return (res, err);
        foreach (var d in arr.EnumerateArray())
        {
            string Opt(long v, string unit) => v >= 0 ? v + unit : "—";
            long re = Num(d, "RErr"), we = Num(d, "WErr");
            res.Add(new DiskHealth(
                Str(d, "Name"),
                Str(d, "Media") switch { "SSD" => "SSD", "HDD" => "HDD", _ => "—" },
                Loc.T(Str(d, "Health") switch { "Healthy" => "исправен", "Warning" => "предупреждение", "Unhealthy" => "неисправен", _ => "неизвестно" }),
                Num(d, "Size") > 0 ? Fmt.Size(Num(d, "Size")) : "—",
                Opt(Num(d, "Temp") > 0 ? Num(d, "Temp") : -1, " °C"),
                Opt(Num(d, "Wear"), " %"),
                re < 0 && we < 0 ? "—" : (Math.Max(0, re) + Math.Max(0, we)).ToString(),
                Opt(Num(d, "Hours"), "")));
        }
        return (res, "");
    }

    // ── Прогноз свободного места по журналу замеров
    private static string FreeLog => Path.Combine(AppData, "freespace.log");

    /// <summary>Записывает свободное место дисков не чаще раза в 12 часов.</summary>
    public static void RecordFreeSpace()
    {
        try
        {
            Directory.CreateDirectory(AppData);
            var last = File.Exists(FreeLog) ? File.ReadLines(FreeLog).LastOrDefault() : null;
            if (last != null && DateTime.TryParse(last.Split('\t')[0], out var t) && DateTime.Now - t < TimeSpan.FromHours(12)) return;
            var sb = new StringBuilder();
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                sb.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm}\t{d.Name.TrimEnd('\\')}\t{d.AvailableFreeSpace}\t{d.TotalSize}");
            File.AppendAllText(FreeLog, sb.ToString());
        }
        catch { }
    }

    /// <summary>Линейный тренд за последние 120 дней: сколько дней до заполнения диска.</summary>
    public static List<FreeForecast> Forecast()
    {
        var samples = new List<(DateTime t, string d, long free)>();
        try
        {
            if (File.Exists(FreeLog))
                foreach (var l in File.ReadLines(FreeLog))
                {
                    var p = l.Split('\t');
                    if (p.Length >= 3 && DateTime.TryParse(p[0], out var t) && long.TryParse(p[2], out var f) && t > DateTime.Now.AddDays(-120))
                        samples.Add((t, p[1], f));
                }
        }
        catch { }
        var res = new List<FreeForecast>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var name = d.Name.TrimEnd('\\');
            var s = samples.Where(x => x.d.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            var slope = Slope(s.Select(x => (x.t, (double)x.free)).ToList());
            string trend = "мало замеров", fc = "нужно несколько дней наблюдений";
            if (slope is { } perDay)
            {
                trend = (perDay < 0 ? "−" : "+") + Fmt.Size((long)Math.Abs(perDay)) + Loc.T(" в день");
                fc = perDay >= -1048576 ? Loc.T("место не убывает") : $"≈ {Fmt.Count((long)(d.AvailableFreeSpace / -perDay))} {Loc.T("дн. до заполнения")}";
            }
            res.Add(new FreeForecast(name, Fmt.Size(d.AvailableFreeSpace), Loc.T(trend), Loc.T(fc)));
        }
        return res;
    }

    /// <summary>Наклон регрессии (единиц в день); null — данных меньше чем на 3 дня.</summary>
    internal static double? Slope(List<(DateTime t, double v)> s)
    {
        if (s.Count < 2 || (s.Max(x => x.t) - s.Min(x => x.t)).TotalDays < 3) return null;
        var t0 = s.Min(x => x.t);
        var xs = s.Select(x => (x.t - t0).TotalDays).ToList();
        double mx = xs.Average(), my = s.Average(x => x.v), num = 0, den = 0;
        for (int i = 0; i < s.Count; i++) { num += (xs[i] - mx) * (s[i].v - my); den += (xs[i] - mx) * (xs[i] - mx); }
        return den == 0 ? null : num / den;
    }

    // ── Батарея
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

    public static bool HasBattery => GetSystemPowerStatus(out var s) && s.BatteryFlag != 255 && (s.BatteryFlag & 128) == 0;

    public static (bool ok, string message) BatteryReport()
    {
        var file = Path.Combine(Path.GetTempPath(), "metla-battery-report.html");
        try { File.Delete(file); } catch { }
        var (code, output) = Shell.Capture("powercfg.exe", $"/batteryreport /output \"{file}\"", 60000, oem: true);
        if (code != 0 || !File.Exists(file)) return (false, output.Trim());
        Shell.Open(file);
        return (true, file);
    }

    // ── Память
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

    public static (long total, long used) Ram()
    {
        var m = new MEMORYSTATUSEX { Length = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref m) ? ((long)m.TotalPhys, (long)(m.TotalPhys - m.AvailPhys)) : (0, 0);
    }

    /// <summary>Процессы, сгруппированные по имени, по рабочему набору.</summary>
    public static List<ProcMem> TopProcesses(int max = 40)
    {
        var all = Process.GetProcesses();
        var res = all.GroupBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcMem(g.Key, g.Count(), g.Sum(p => { try { return p.WorkingSet64; } catch { return 0L; } })))
            .OrderByDescending(p => p.Bytes).Take(max).ToList();
        foreach (var p in all) p.Dispose();
        return res;
    }

    /// <summary>Сбрасывает рабочий набор Метлы. Возвращает, сколько освободилось.</summary>
    public static long TrimSelf()
    {
        using var me = Process.GetCurrentProcess();
        long before = me.WorkingSet64;
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        SetProcessWorkingSetSize(me.Handle, (IntPtr)(-1), (IntPtr)(-1));
        me.Refresh();
        return Math.Max(0, before - me.WorkingSet64);
    }

    // ── Влияние автозапуска на загрузку (оценка)
    private static readonly string[] Heavy =
    {
        "teams", "onedrive", "steam", "discord", "spotify", "skype", "epicgameslauncher", "eadesktop", "origin", "battle.net",
        "creative cloud", "adobe", "icue", "razer", "synapse", "armoury", "dropbox", "googledrive", "yandex", "zoom", "msedge",
        "chrome", "opera", "telegram", "whatsapp", "utorrent", "qbittorrent", "nvidia", "logi", "ubisoft", "gog galaxy", "viber",
    };

    public static List<StartupEntry> StartupImpact()
    {
        var raw = new List<(string name, string where, string cmd, string approvedKey, RegistryKey hive)>();
        foreach (var (hive, view, label) in new[] { (RegistryHive.CurrentUser, RegistryView.Default, "HKCU"),
                     (RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM"), (RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM 32") })
        {
            try
            {
                var bk = RegistryKey.OpenBaseKey(hive, view);
                using var k = bk.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                foreach (var v in k?.GetValueNames() ?? Array.Empty<string>())
                    if (k!.GetValue(v)?.ToString() is { Length: > 0 } cmd)
                        raw.Add((v, label + " Run", cmd, view == RegistryView.Registry32 ? "Run32" : "Run", bk));
            }
            catch { }
        }
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) })
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    if (Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    var target = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Programs.LnkTarget(f) ?? f : f;
                    var hive = dir.StartsWith(User, StringComparison.OrdinalIgnoreCase) ? Registry.CurrentUser : Registry.LocalMachine;
                    raw.Add((Path.GetFileName(f), Loc.T("Папка автозагрузки"), "\"" + target + "\"", "StartupFolder", hive));
                }
            }
            catch { }
        }
        var res = new List<StartupEntry>();
        foreach (var (name, where, cmd, approved, hive) in raw)
        {
            string path;
            try { path = Protection.ResolveCommand(cmd); } catch { path = cmd; }
            long size = 0;
            try { if (File.Exists(path)) size = new FileInfo(path).Length; } catch { }
            bool signed = File.Exists(path) && Native.HasValidSignature(path);
            bool disabled = false;
            try
            {
                using var ak = hive.OpenSubKey(Explorer + @"\StartupApproved\" + approved);
                if (ak?.GetValue(name) is byte[] { Length: > 0 } b) disabled = (b[0] & 1) == 1;
            }
            catch { }
            var low = (name + " " + path).ToLowerInvariant();
            var heavy = Heavy.FirstOrDefault(low.Contains);
            int score = size switch { < 1 << 20 => 5, < 10 << 20 => 15, < 50 << 20 => 30, _ => 45 };
            var why = new List<string> { Loc.T("файл") + " " + (size > 0 ? Fmt.Size(size) : "?") };
            if (heavy != null) { score += 35; why.Add(Loc.T("известна долгим запуском")); }
            if (!signed) { score += 10; why.Add(Loc.T("без подписи")); }
            res.Add(new StartupEntry(name, where, path, size, signed, disabled, Math.Min(100, score), string.Join(", ", why)));
        }
        return res.OrderByDescending(e => e.SortScore).ToList();
    }

    // ── Точки восстановления
    public static (List<RestorePointInfo> list, string error) RestorePoints()
    {
        var json = Ps("$l=@(Get-ComputerRestorePoint | ForEach-Object { [pscustomobject]@{D=$_.Description;S=[int]$_.SequenceNumber;" +
                      "T=$_.ConvertToDateTime($_.CreationTime).ToString('o')} }); ConvertTo-Json -InputObject $l -Compress", 60000, out var err);
        var res = new List<RestorePointInfo>();
        if (json is not { ValueKind: JsonValueKind.Array } arr) return (res, err);
        foreach (var r in arr.EnumerateArray())
            if (DateTime.TryParse(Str(r, "T"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t))
                res.Add(new RestorePointInfo(t, Str(r, "D"), (int)Num(r, "S")));
        return (res.OrderByDescending(r => r.When).ToList(), "");
    }
}
