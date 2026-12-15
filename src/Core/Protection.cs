using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Metla.Core;

public enum Risk { Ok = 0, Info = 1, Suspicious = 2, Danger = 3 }

/// <summary>Найденная проблема или запись автозагрузки.</summary>
public sealed class Threat : Observable
{
    public Risk Risk { get; set; }
    private string _kind = "";
    public string Kind { get => Loc.T(_kind); init => _kind = value; } // «Автозагрузка», «Файл», «hosts»…
    public string Title { get; init; } = "";
    public string Path { get; init; } = "";
    private string _detail = "";
    public string Detail { get => Loc.T(_detail); set => _detail = value; }
    public string Publisher { get; set; } = "";
    public string Command { get; init; } = "";
    public AutorunRef? Autorun { get; init; }
    public int Pid { get; init; }                  // для запущенных процессов
    public string Group { get; init; } = "";        // вкладка: autorun, process, hosts, file, system

    public string RiskText => Loc.T(Risk switch
    {
        Risk.Danger => "опасно",
        Risk.Suspicious => "подозрительно",
        Risk.Info => "на заметку",
        _ => "в порядке",
    });
    public string Level => Risk.ToString().ToLowerInvariant();
    public bool CanQuarantine => File.Exists(Path) && !Safety.IsProtected(Path) && Group is not ("hosts" or "system");
    public bool CanDisable => Autorun != null && Autorun.Kind is "reg" or "file";
    public bool CanEnable => Autorun?.Kind == "disabled";
    public bool CanKill => Pid > 4;
    public bool HasFile => File.Exists(Path);

    private bool _done;
    public bool Done { get => _done; set => Set(ref _done, value); }
}

/// <summary>Где живёт запись автозагрузки — чтобы её можно было отключить.</summary>
public sealed record AutorunRef(string Kind, string Location, string ValueName, RegistryHive Hive = RegistryHive.CurrentUser,
                                RegistryView View = RegistryView.Default);

public sealed class DefenderStatus
{
    public bool Ok { get; set; }
    public bool RealTime { get; set; }
    public DateTime? Signatures { get; set; }
    public DateTime? LastQuick { get; set; }
    public DateTime? LastFull { get; set; }
    public string Error { get; set; } = "";
}

/// <summary>Проверка содержимого через AMSI — тот же движок, что у Защитника Windows.</summary>
internal sealed class AmsiScanner : IDisposable
{
    private IntPtr _ctx;
    public bool Available { get; }
    private const int MaxBytes = 64 << 20;

    public AmsiScanner()
    {
        try { Available = Native.AmsiInitialize("Metla", out _ctx) == 0 && _ctx != IntPtr.Zero; }
        catch { Available = false; }
    }

    public const long MaxFileBytes = MaxBytes;
    // общий для всех проверок: повторное сканирование не перечитывает те же файлы; запись живёт 12 часов (базы обновляются)
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long size, long time, bool bad, long at)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private const long CacheTtlMs = 12L * 3600 * 1000;

    /// <summary>null — не удалось проверить; иначе true, если движок считает содержимое вредоносным.</summary>
    public bool? IsMalicious(string path)
    {
        if (!Available) return null;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0 || fi.Length > MaxBytes) return null;
            long size = fi.Length, time = fi.LastWriteTimeUtc.Ticks;
            // автозагрузка, службы и процессы часто указывают на одни и те же файлы
            if (_cache.TryGetValue(path, out var c) && c.size == size && c.time == time && Environment.TickCount64 - c.at < CacheTtlMs) return c.bad;
            var res = ScanWhole(path);
            if (res is bool b) _cache[path] = (size, time, b, Environment.TickCount64);
            return res;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private bool? ScanWhole(string path)
    {
        byte[]? data = null;
        try
        {
            int read = 0;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                // буфер из пула: большие массивы иначе засоряют кучу больших объектов
                int len = (int)Math.Min(fs.Length, MaxBytes);
                data = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Max(1, len));
                while (read < len)
                {
                    int r = fs.Read(data, read, len - read);
                    if (r <= 0) break;
                    read += r;
                }
            }
            return ScanBuffer(data, read, path);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        finally { if (data != null) System.Buffers.ArrayPool<byte>.Shared.Return(data); }
    }

    /// <summary>Проверяет содержимое из памяти (например, файл внутри архива).</summary>
    public bool? ScanBuffer(byte[] data, int length, string name)
    {
        if (!Available || length <= 0) return null;
        if (Native.AmsiOpenSession(_ctx, out var session) != 0) return null;
        try
        {
            if (Native.AmsiScanBuffer(_ctx, data, (uint)length, name, session, out int result) != 0) return null;
            return result >= 32768; // AMSI_RESULT_DETECTED
        }
        finally { Native.AmsiCloseSession(_ctx, session); }
    }

    /// <summary>Проверяет файлы внутри zip-архива. Возвращает имя первого заражённого файла или null.</summary>
    public string? ScanZip(string path, CancellationToken ct)
    {
        if (!Available) return null;
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(path);
            int checkedCount = 0;
            long budget = 128L << 20; // не больше 128 МБ распакованных данных на архив
            foreach (var e in zip.Entries)
            {
                if (ct.IsCancellationRequested || checkedCount >= 300) break;
                if (e.Length <= 0 || e.Length > 32 << 20 || !Protection.IsRiskyName(e.Name)) continue;
                budget -= e.Length;
                if (budget < 0) break;
                checkedCount++;
                var buf = new byte[e.Length];
                using (var s = e.Open())
                {
                    int read = 0, r;
                    while (read < buf.Length && (r = s.Read(buf, read, buf.Length - read)) > 0) read += r;
                    if (ScanBuffer(buf, read, path + "\\" + e.FullName) == true) return e.FullName;
                }
            }
        }
        catch { /* архив повреждён или зашифрован */ }
        return null;
    }

    public void Dispose()
    {
        if (_ctx != IntPtr.Zero) { Native.AmsiUninitialize(_ctx); _ctx = IntPtr.Zero; }
    }
}

internal static class Protection
{
    private static readonly HashSet<string> RiskyExt = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".scr", ".com", ".pif", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".msi", ".jar", ".lnk" };
    private static readonly HashSet<string> DocExt = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".jpg", ".jpeg", ".png", ".txt", ".mp3", ".mp4", ".zip", ".rar" };

    private static readonly string[] OddPlaces = new[]
    {
        Dirs.Temp, Dirs.J(Dirs.Local, "Temp"), Dirs.J(Dirs.SystemDrive, "Users", "Public"), Dirs.J(Dirs.Windows, "Temp"),
        // папки внутри Windows, куда может писать обычный пользователь
        Dirs.J(Dirs.Windows, "Tasks"), Dirs.J(Dirs.Windows, "tracing"), Dirs.J(Dirs.Windows, "System32", "Tasks"),
        Dirs.J(Dirs.Windows, "SysWOW64", "Tasks"), Dirs.J(Dirs.Windows, "System32", "spool", "drivers", "color"),
        Dirs.J(Dirs.Windows, "Registration", "CRMLog"),
    }.Select(p => p.TrimEnd('\\').ToLowerInvariant()).Distinct().ToArray();

    // ── Сведения о файле
    public static string Signer(string path)
    {
        var s = Native.VerifySignature(path).Signer;
        if (s.Length > 0) return s;
        try
        {
#pragma warning disable SYSLIB0057
            var cert = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            var subj = cert.Subject;
            var m = Regex.Match(subj, "CN=\"?([^,\"]+)");
            return m.Success ? m.Groups[1].Value.Trim() : subj;
        }
        catch { return ""; }
    }

    private static bool InOddPlace(string path)
    {
        var p = path.ToLowerInvariant();
        if (Safety.Under(Path.GetDirectoryName(p) ?? "", OddPlaces)) return true;
        return InAppDataRoot(p);
    }

    /// <summary>Файл прямо в корне Roaming / Local / LocalLow / ProgramData — так любят прятаться вредоносы.</summary>
    private static bool InAppDataRoot(string path)
    {
        var dir = (Path.GetDirectoryName(path) ?? "").TrimEnd('\\');
        return AppDataRoots.Contains(dir);
    }

    private static readonly HashSet<string> AppDataRoots = new(StringComparer.OrdinalIgnoreCase)
        { Dirs.Roaming.TrimEnd('\\'), Dirs.Local.TrimEnd('\\'), Dirs.ProgramData.TrimEnd('\\'), Dirs.J(Dirs.User, "AppData", "LocalLow") };

    private static readonly string[] UserDataRoots =
        { Dirs.Roaming.TrimEnd('\\'), Dirs.Local.TrimEnd('\\'), Dirs.ProgramData.TrimEnd('\\'), Dirs.J(Dirs.User, "AppData", "LocalLow").TrimEnd('\\') };

    private static bool InTempLike(string path) =>
        Safety.Under((Path.GetDirectoryName(path) ?? "").ToLowerInvariant(), OddPlaces);

    private static bool InWindows(string path) =>
        path.StartsWith(Dirs.Windows + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Папка Windows, кроме Windows\Temp (туда может писать кто угодно).</summary>
    private static bool InWindowsSystem(string path) => InWindows(path) && !InTempLike(path);

    private static bool InDownloads(string path) =>
        path.StartsWith(Dirs.Downloads + "\\", StringComparison.OrdinalIgnoreCase);

    // ── Доверенные места: Program Files, магазин, игровые библиотеки, папки установленных программ
    private static string[] _trusted = Array.Empty<string>();
    private static long _trustedAt;
    private static readonly object TrustedLock = new();

    private static string[] TrustedRoots()
    {
        lock (TrustedLock)
        {
            if (Environment.TickCount64 - _trustedAt < 600_000 && _trusted.Length > 0) return _trusted;
            var list = new List<string> { Dirs.ProgramFiles, Dirs.ProgramFilesX86, Dirs.J(Dirs.Local, "Microsoft", "WindowsApps") };
            try { list.AddRange(GameLibraries()); } catch { }
            try { list.AddRange(InstallLocations()); } catch { }
            var broad = new[] { Dirs.User, Dirs.Local, Dirs.Roaming, Dirs.ProgramData, Dirs.Desktop, Dirs.Downloads, Dirs.Documents, Dirs.Windows,
                                Dirs.J(Dirs.User, "AppData"), Dirs.J(Dirs.Local, "Programs"), Dirs.J(Dirs.SystemDrive, "Users") }
                .Select(x => x.TrimEnd('\\').ToLowerInvariant()).ToHashSet();
            _trusted = list.Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => { try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(x.Trim().Trim('"'))).TrimEnd('\\').ToLowerInvariant(); } catch { return ""; } })
                .Where(x => x.Length > 3 && !broad.Contains(x) && !Safety.Under(x, OddPlaces))
                .Distinct().ToArray();
            _trustedAt = Environment.TickCount64;
            return _trusted;
        }
    }

    private static bool InTrustedPlace(string path) => Safety.Under((Path.GetDirectoryName(path) ?? "").ToLowerInvariant(), TrustedRoots());

    /// <summary>Файл установленной программы: Program Files, магазин, игровая библиотека или папка из списка установленных.</summary>
    internal static bool IsInstalledProgram(string path) => path.Length > 3 && !InTempLike(path) && InTrustedPlace(path);

    /// <summary>InstallLocation из списка установленных программ.</summary>
    private static IEnumerable<string> InstallLocations()
    {
        var res = new List<string>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32),
                                             (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            try
            {
                using var b = RegistryKey.OpenBaseKey(hive, view);
                using var root = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (root == null) continue;
                foreach (var sub in root.GetSubKeyNames())
                {
                    try
                    {
                        using var k = root.OpenSubKey(sub);
                        if (k?.GetValue("InstallLocation")?.ToString() is { Length: > 3 } loc) res.Add(loc);
                        // многие программы (Spotify) не пишут InstallLocation — берём папку exe из значка
                        else if (k?.GetValue("DisplayIcon")?.ToString() is { Length: > 3 } icon)
                        {
                            var exe = Environment.ExpandEnvironmentVariables(icon.Split(',')[0].Trim().Trim('"'));
                            if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(exe) && File.Exists(exe)
                                && Path.GetDirectoryName(exe) is { Length: > 3 } dir) res.Add(dir);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
        return res;
    }

    /// <summary>Библиотеки Steam, Epic Games и GOG.</summary>
    private static IEnumerable<string> GameLibraries()
    {
        var res = new List<string>();
        var steam = new List<string>();
        try { if (Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath")?.ToString() is { Length: > 3 } sp) steam.Add(sp.Replace('/', '\\')); } catch { }
        try { if (Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")?.GetValue("InstallPath")?.ToString() is { Length: > 3 } ip) steam.Add(ip); } catch { }
        foreach (var s in steam.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            res.Add(s);
            try
            {
                var vdf = File.ReadAllText(Dirs.J(s, "steamapps", "libraryfolders.vdf"));
                foreach (Match m in Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\""))
                    res.Add(Dirs.J(m.Groups[1].Value.Replace("\\\\", "\\"), "steamapps"));
            }
            catch { }
        }
        try
        {
            var manifests = Dirs.J(Dirs.ProgramData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (Directory.Exists(manifests))
                foreach (var f in Directory.EnumerateFiles(manifests, "*.item"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(f));
                        if (doc.RootElement.TryGetProperty("InstallLocation", out var il) && il.GetString() is { Length: > 3 } loc) res.Add(loc);
                    }
                    catch { }
                }
        }
        catch { }
        try
        {
            using var gog = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
            foreach (var id in gog?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var k = gog!.OpenSubKey(id);
                if (k?.GetValue("path")?.ToString() is { Length: > 3 } p) res.Add(p);
            }
        }
        catch { }
        return res;
    }

    // ── Известные издатели: их подпись — сильный довод «за»
    private static readonly string[] KnownPublishers =
    {
        "Microsoft", "Google", "Mozilla", "Valve", "NVIDIA", "Intel", "Advanced Micro Devices", "AMD", "Realtek", "Adobe", "Oracle", "Apple",
        "Yandex", "Яндекс", "Kaspersky", "Logitech", "Razer", "Epic Games", "Discord", "Telegram", "Zoom", "Dropbox", "JetBrains", "Opera",
        "Brave", "Electronic Arts", "Ubisoft", "Blizzard", "Riot Games", "ASUSTeK", "Lenovo", "HP Inc", "Hewlett", "Dell", "Corsair", "Spotify",
        "Python Software Foundation", "GitHub", "Docker", "VMware", "Mail.Ru", "VK ", "Samsung", "Sony", "Avast", "AVG", "ESET", "Doctor Web",
        "Malwarebytes", "Notepad++", "Igor Pavlov", "win.rar", "VideoLAN", "OBS Project", "Wargaming", "Lesta", "CD PROJEKT", "Rockstar",
        "Take-Two", "Bethesda", "Mojang", "Cisco", "WireGuard", "OpenVPN", "Node.js", "Git", "Qualcomm", "MediaTek", "Broadcom", "Synaptics",
        "Elan", "Dolby", "Waves", "MSI", "Micro-Star", "GIGABYTE", "ASRock", "Acer", "Huawei", "Xiaomi", "Western Digital", "Seagate", "1C",
    };

    private static bool IsKnownPublisher(string signer) =>
        signer.Length > 0 && KnownPublishers.Any(k => signer.Contains(k, StringComparison.OrdinalIgnoreCase));

    // ── Факты о файле (кэш по пути, размеру и времени изменения)
    private sealed class FileFacts
    {
        public SignatureInfo Sig = SignatureInfo.None;
        public long Size;
        public DateTime Created, Modified;
        public bool Hidden, IsPe, IsDotNet, HasVersion = true;
        public string Packer = "", Company = "";
        public double Entropy;
        public int Zone;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long size, long time, FileFacts facts)> FactsCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ScriptExt = new(StringComparer.OrdinalIgnoreCase)
        { ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta" };

    private static FileFacts? Facts(string path)
    {
        FileInfo fi;
        try { fi = new FileInfo(path); if (!fi.Exists) return null; } catch { return null; }
        long time = fi.LastWriteTimeUtc.Ticks;
        if (FactsCache.TryGetValue(path, out var c) && c.size == fi.Length && c.time == time) return c.facts;
        var f = new FileFacts { Size = fi.Length, Modified = fi.LastWriteTime };
        try { f.Created = fi.CreationTime; f.Hidden = (fi.Attributes & FileAttributes.Hidden) != 0; } catch { }
        if (RiskyExt.Contains(fi.Extension) || fi.Extension.Length == 0) f.Sig = Native.VerifySignature(path);
        ReadPe(path, f);
        if (f.IsPe && !f.Sig.IsValid)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                f.HasVersion = !string.IsNullOrWhiteSpace(v.FileVersion) || !string.IsNullOrWhiteSpace(v.ProductName) || !string.IsNullOrWhiteSpace(v.CompanyName);
                f.Company = v.CompanyName?.Trim() ?? "";
            }
            catch { }
        }
        f.Zone = ZoneOf(path);
        FactsCache[path] = (fi.Length, time, f);
        return f;
    }

    /// <summary>Mark-of-the-Web: 3 — скачан из интернета, 4 — из опасной зоны.</summary>
    private static int ZoneOf(string path)
    {
        try
        {
            using var r = new StreamReader(path + ":Zone.Identifier");
            var m = Regex.Match(r.ReadToEnd(), @"ZoneId\s*=\s*(\d)");
            return m.Success ? m.Groups[1].Value[0] - '0' : 0;
        }
        catch { return 0; }
    }

    private static readonly string[] PackerSections =
    {
        "UPX0", "UPX1", "UPX2", ".aspack", ".adata", ".themida", ".winlice", ".vmp0", ".vmp1", ".vmp2", ".MPRESS1", ".MPRESS2", ".petite",
        "PEC2", ".nsp0", ".nsp1", ".enigma1", ".enigma2", "PELOCKnt", ".perplex", ".yP", ".ccg", "ExeS", ".packed", "kkrunchy", ".boom",
    };

    /// <summary>Дёшево читает заголовки PE: секции упаковщиков и энтропию кода.</summary>
    private static void ReadPe(string path, FileFacts f)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[4096];
            int n = fs.Read(head, 0, head.Length);
            if (n < 512 || head[0] != 'M' || head[1] != 'Z') return;
            int pe = BitConverter.ToInt32(head, 0x3C);
            if (pe <= 0 || pe + 24 > n || head[pe] != 'P' || head[pe + 1] != 'E' || head[pe + 2] != 0 || head[pe + 3] != 0) return;
            f.IsPe = true;
            int sections = BitConverter.ToUInt16(head, pe + 6);
            int optSize = BitConverter.ToUInt16(head, pe + 20);
            int opt = pe + 24;
            if (opt + 2 > n) return;
            bool pe64 = BitConverter.ToUInt16(head, opt) == 0x20B;
            int dirs = opt + (pe64 ? 112 : 96);
            if (dirs + 15 * 8 <= n && BitConverter.ToUInt32(head, dirs + 14 * 8) != 0) f.IsDotNet = true; // CLR-заголовок
            int sec = opt + optSize;
            (long ptr, long size) code = (0, 0);
            for (int i = 0; i < Math.Min(sections, 96) && sec + 40 * (i + 1) <= n; i++)
            {
                int o = sec + 40 * i;
                var name = System.Text.Encoding.ASCII.GetString(head, o, 8).TrimEnd('\0', ' ');
                if (f.Packer.Length == 0 && PackerSections.Any(p => name.Equals(p, StringComparison.OrdinalIgnoreCase)))
                    f.Packer = name.TrimStart('.').TrimEnd('0', '1', '2').ToUpperInvariant();
                uint rawSize = BitConverter.ToUInt32(head, o + 16), rawPtr = BitConverter.ToUInt32(head, o + 20), ch = BitConverter.ToUInt32(head, o + 36);
                if (code.size == 0 && (ch & 0x20000020) != 0 && rawSize > 0) code = (rawPtr, rawSize); // первая секция с кодом
            }
            if (code.size < 4096 || f.IsDotNet || code.ptr + code.size > fs.Length) return;
            var buf = new byte[(int)Math.Min(code.size, 1 << 20)];
            fs.Position = code.ptr;
            int read = 0, r;
            while (read < buf.Length && (r = fs.Read(buf, read, buf.Length - read)) > 0) read += r;
            f.Entropy = Entropy(buf, read);
        }
        catch { }
    }

    private static double Entropy(byte[] data, int len)
    {
        if (len <= 0) return 0;
        Span<int> counts = stackalloc int[256];
        for (int i = 0; i < len; i++) counts[data[i]]++;
        double e = 0;
        foreach (var c in counts)
        {
            if (c == 0) continue;
            double p = (double)c / len;
            e -= p * Math.Log2(p);
        }
        return e;
    }

    /// <summary>Достаёт исполняемый файл из командной строки автозапуска.</summary>
    public static string ResolveCommand(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        // \??\C:\… и \\?\C:\… — тот же путь в форме ядра (командные строки conhost, ImagePath служб)
        if (cmd.StartsWith(@"\??\") || cmd.StartsWith(@"\\?\")) cmd = cmd[4..];
        var file = ResolveSimple(cmd);
        // обёртки cmd /c start, conhost --headless, explorer, pcalua, forfiles, powershell -File — судим то, что они запускают
        for (int i = 0; i < 3; i++)
        {
            if (Unwrap(cmd) is not { } inner) break;
            var f = inner.isFile ? inner.text : ResolveSimple(inner.text);
            if (!File.Exists(f)) break;
            file = f;
            if (inner.isFile) break;
            cmd = inner.text;
        }
        return file;
    }

    /// <summary>Первое слово командной строки (в кавычках или до пробела) и остаток.</summary>
    private static (string exe, string args) FirstToken(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            return end > 0 ? (cmd[1..end], cmd[(end + 1)..].Trim()) : (cmd.Trim('"'), "");
        }
        int sp = cmd.IndexOfAny(new[] { ' ', '\t' });
        return sp < 0 ? (cmd, "") : (cmd[..sp], cmd[(sp + 1)..].Trim());
    }

    /// <summary>Внутренняя команда программы-обёртки; isFile — сразу путь к скрипту.</summary>
    private static (string text, bool isFile)? Unwrap(string cmd)
    {
        var (exe, args) = FirstToken(cmd);
        if (args.Length == 0) return null;
        var name = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
        Match m;
        switch (name)
        {
            case "cmd":
                m = Regex.Match(args, @"^/[ck]\s+(start\s+(/\w+\s+)*(""[^""]*""\s+)?)?(.+)$", RegexOptions.IgnoreCase);
                return m.Success ? (m.Groups[4].Value.Trim(), false) : null;
            case "conhost":
                m = Regex.Match(args, @"^(--headless\s+)+(.+)$", RegexOptions.IgnoreCase);
                return m.Success ? (m.Groups[2].Value.Trim(), false) : null;
            case "explorer":
                return args.StartsWith('/') ? null : (args, false);
            case "pcalua":
                m = Regex.Match(args, @"(?:^|\s)-a\s+(.+)$", RegexOptions.IgnoreCase);
                return m.Success ? (m.Groups[1].Value.Trim(), false) : null;
            case "forfiles":
                m = Regex.Match(args, @"(?:^|\s)/c\s+""([^""]+)""", RegexOptions.IgnoreCase);
                return m.Success ? (m.Groups[1].Value.Trim(), false) : null;
            case "powershell" or "pwsh":
                m = Regex.Match(" " + args, @"\s-f(ile)?\s+(""[^""]+""|\S+)", RegexOptions.IgnoreCase);
                return m.Success ? (Environment.ExpandEnvironmentVariables(m.Groups[2].Value.Trim('"')), true) : null;
        }
        return null;
    }

    private static string ResolveSimple(string cmd)
    {
        var (exe, args) = Programs.SplitCommand(cmd);
        var name = Path.GetFileName(exe).ToLowerInvariant();
        // rundll32 x.dll,Entry → x.dll; wscript/cscript/mshta script → script
        if (name is "rundll32.exe" or "rundll32" or "wscript.exe" or "cscript.exe" or "mshta.exe" or "regsvr32.exe")
        {
            var a = args.Trim();
            var target = a.StartsWith('"') ? a.Split('"', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "" : a.Split(' ', ',')[0];
            if (target.StartsWith('/')) target = a.Split(' ').LastOrDefault(x => !x.StartsWith('/'))?.Trim('"') ?? target;
            if (target.Length > 3) return Environment.ExpandEnvironmentVariables(target.Split(',')[0]);
        }
        if (!Path.IsPathRooted(exe))
        {
            var file = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : exe + ".exe";
            foreach (var dir in new[] { Path.Combine(Dirs.Windows, "System32"), Path.Combine(Dirs.Windows, "System32", "WindowsPowerShell", "v1.0"), Dirs.Windows })
            {
                var candidate = Path.Combine(dir, file);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return exe;
    }

    /// <summary>Признаки вредоносной командной строки (скрытый PowerShell, скрипты из сети, javascript: в rundll32/mshta).</summary>
    private static string? SuspiciousCommand(string command)
    {
        var low = command.ToLowerInvariant();
        // скрытое окно само по себе — обычное дело у задач производителей, его оценивает HiddenPs
        if (Regex.IsMatch(low, @"(powershell|pwsh).*(\s-(e|ec|en|enc|enco\w*|encodedcommand)\s+[a-z0-9+/=]{20,}|frombase64|downloadstring|downloadfile|\biex\b|invoke-expression|invoke-webrequest.*\|\s*iex)"))
            return "скрыто запускает команду PowerShell";
        if (Regex.IsMatch(low, @"\b(javascript|vbscript):"))
            return "запускает встроенный скрипт (javascript:/vbscript:)";
        if (Regex.IsMatch(low, @"(mshta|wscript|cscript|rundll32|regsvr32)(\.exe)?\b.*(https?://|\.vbs|\.js\b|\.jse|\.hta|scrobj)"))
            return "запускает скрипт через системную утилиту";
        if (Regex.IsMatch(low, @"(cmd(\.exe)?\s+/c|powershell).*https?://"))
            return "командная строка скачивает что-то из интернета";
        return null;
    }

    /// <summary>PowerShell со скрытым окном: слабый признак, сильный — если скрипт лежит не в папке программ или Windows.</summary>
    private static (int pts, string why)? HiddenPs(string command)
    {
        var low = command.ToLowerInvariant();
        if (!Regex.IsMatch(low, @"(powershell|pwsh)(\.exe)?""?\s.*-w(indowstyle)?\s+h(idden)?\b") || SuspiciousCommand(command) != null) return null;
        var m = Regex.Match(" " + command, @"\s-f(ile)?\s+(""[^""]+""|\S+)", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var script = Environment.ExpandEnvironmentVariables(m.Groups[2].Value.Trim('"'));
            if (Path.IsPathRooted(script) && !InWindowsSystem(script) && !InTrustedPlace(script))
                return (4, "PowerShell скрыто запускает скрипт не из папки программ");
        }
        return (2, "PowerShell запускается скрыто");
    }

    /// <summary>Системные утилиты, которыми вредоносы скачивают и запускают код (LOLBins).</summary>
    private static string? LolBin(string command)
    {
        var low = command.ToLowerInvariant();
        if (Regex.IsMatch(low, @"certutil(\.exe)?\b.*(-urlcache|/urlcache|-verifyctl|https?://)"))
            return "certutil скачивает файл из интернета";
        if (Regex.IsMatch(low, @"bitsadmin(\.exe)?\b.*(/transfer|/addfile|/download|/setnotifycmdline)"))
            return "bitsadmin скачивает файл в фоне";
        if (Regex.IsMatch(low, @"regsvr32(\.exe)?\b.*(/i:\s*""?https?|scrobj)"))
            return "regsvr32 загружает скрипт из сети";
        if (Regex.IsMatch(low, @"mshta(\.exe)?\b.*(https?://|javascript:|vbscript:)"))
            return "mshta выполняет скрипт из сети";
        if (Regex.IsMatch(low, @"msiexec(\.exe)?\b.*/q.*https?://"))
            return "msiexec тихо ставит пакет из интернета";
        if (Regex.IsMatch(low, @"wmic(\.exe)?\b.*process\s+call\s+create"))
            return "wmic запускает скрытый процесс";
        return null;
    }

    /// <summary>Запутанная (обфусцированная) командная строка интерпретатора.</summary>
    private static string? Obfuscated(string command)
    {
        if (command.Length < 80) return null;
        var low = command.ToLowerInvariant();
        if (!Regex.IsMatch(low, @"\b(powershell|pwsh|cmd|wscript|cscript|mshta)(\.exe)?\b")) return null;
        if (command.Count(c => c == '^') >= 10 || Regex.IsMatch(low, @"%[a-z_]+:~-?\d+,\d+%.*%[a-z_]+:~-?\d+,\d+%"))
            return "командная строка запутана (обфускация)";
        if (Regex.IsMatch(command, @"[A-Za-z0-9+/]{300,}={0,2}"))
            return "в командной строке длинный закодированный блок";
        return null;
    }

    private static readonly Regex MinerName = new(
        @"^(xmrig.*|xmr-stak.*|nheqminer|ethminer|cpuminer.*|minerd|phoenixminer|t-rex|lolminer|gminer|miner|nbminer|teamredminer|srbminer.*|cgminer|bfgminer|nanominer|ccminer.*|nicehash.*|excavator|bminer|claymore.*|wildrig.*|rigel|onezerominer)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MinerArgs = new(
        @"stratum\d?\+(tcp|ssl|tls)://|--donate-level|--cpu-max-threads-hint|--randomx|(^|\s)(-a|--algo)[\s=]+(rx/0|randomx|cryptonight|cn/|kawpow|ethash|etchash|autolykos|equihash|ghostrider)|(-o|--url)[\s=]+\S*(pool|nicehash|nanopool|2miners|f2pool|hashvault|moneroocean|minexmr|supportxmr|herominers)|\b4[0-9AB][1-9A-HJ-NP-Za-km-z]{93}\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Признаки майнера криптовалюты в имени и командной строке.</summary>
    private static (bool name, bool args) Miner(string file, string command) =>
        (file.Length > 0 && MinerName.IsMatch(Path.GetFileNameWithoutExtension(file)), command.Length > 0 && MinerArgs.IsMatch(command));

    /// <summary>Подозрительное содержимое небольшого скрипта: скачать и выполнить, закодированные блоки.</summary>
    private static string? ScriptContent(string path, long size)
    {
        if (size > 512 << 10) return null;
        string text;
        try { text = File.ReadAllText(path); } catch { return null; }
        var low = text.ToLowerInvariant();
        if (LolBin(low) is { } lol) return lol;
        if ((low.Contains("frombase64string") || low.Contains("downloadstring") || low.Contains("downloaddata")) &&
            Regex.IsMatch(low, @"\biex\b|invoke-expression|\[reflection\.assembly\]::load|\.invoke\("))
            return "скрипт скачивает или раскодирует и сразу выполняет код";
        if (Regex.IsMatch(low, @"powershell(\.exe)?\b[^\r\n]*\s-(e|en|enc|encodedcommand)\s+[a-z0-9+/=]{40,}"))
            return "скрипт запускает закодированную команду PowerShell";
        if (low.Contains("wscript.shell") && (low.Contains("msxml2.xmlhttp") || low.Contains("winhttp.winhttprequest") || low.Contains("adodb.stream")) && low.Contains("http"))
            return "скрипт скачивает файл из интернета и запускает его";
        if (Regex.IsMatch(text, @"[A-Za-z0-9+/]{2000,}={0,2}") && Regex.IsMatch(low, @"frombase64|atob\(|base64|decode"))
            return "в скрипте спрятан большой закодированный блок";
        return null;
    }

    /// <summary>Баллы репутации: «против» (поведение и признаки файла) и «за» (подпись, место установки, возраст).</summary>
    private sealed class Rep
    {
        public int Behavior, FilePts, Trust, Signals, Strong;
        public bool Danger;
        public readonly List<string> Why = new();
        public string Good = "", Publisher = "";
        public bool Unscanned;
        public long Size;

        /// <summary>Поведение: доверие к файлу это не отменяет (подписанный powershell с -enc всё равно опасен).</summary>
        public void B(int pts, string why) { Behavior += pts; Note(pts, why); }
        /// <summary>Признак файла: может перевешиваться подписью и местом установки.</summary>
        public void F(int pts, string why) { FilePts += pts; Note(pts, why); }
        public void T(int pts, string why) { Trust += pts; if (Good.Length == 0) Good = why; }
        public void Bad(string why) { Danger = true; Why.Insert(0, Loc.T(why)); }

        private void Note(int pts, string why)
        {
            Signals++;
            if (pts >= 4) Strong++;
            Why.Add(Loc.T(why));
        }

        public int Score => Behavior + Math.Max(0, FilePts - Trust);

        // Подозрительно — один сильный признак или два независимых; «на заметку» — только заметные случаи
        public Risk Risk => Danger || Score >= 7 ? Risk.Danger
                          : Score >= 4 && (Strong > 0 || Signals >= 2) ? Risk.Suspicious
                          : Score >= 2 ? Risk.Info
                          : Risk.Ok;

        public string Detail(string fallback)
        {
            if (Risk > Risk.Ok && Why.Count > 0)
            {
                var list = new List<string>(Why);
                if (Unscanned && !Danger)
                    list.Add(Loc.T(Size > AmsiScanner.MaxFileBytes ? "больше 64 МБ — антивирус его не проверял" : "антивирусу не удалось прочитать файл"));
                return string.Join("; ", list);
            }
            return Good.Length > 0 ? Loc.T(Good) : Loc.T(fallback);
        }
    }

    private static string L(string fmt, params object[] args) => string.Format(Loc.T(fmt), args);

    /// <summary>Оценивает файл и командную строку. context: autorun, service, process, file.</summary>
    private static Rep Assess(string file, string command, AmsiScanner? amsi, string context, bool alwaysAmsi, bool forceAmsi = false)
    {
        var rep = new Rep();
        if (command.Length > 0)
        {
            if (SuspiciousCommand(command) is { } c1) rep.B(4, c1);
            if (LolBin(command) is { } c2) rep.B(4, c2);
            if (Obfuscated(command) is { } c3) rep.B(4, c3);
            if (HiddenPs(command) is { } hp) rep.B(hp.pts, hp.why);
        }
        var facts = Facts(file);
        if (facts == null) return rep;
        rep.Size = facts.Size;
        var name = Path.GetFileName(file);
        var ext = Path.GetExtension(file);
        var sig = facts.Sig;
        rep.Publisher = sig.Signer;

        // ── имя
        if (name.Contains('\u202E')) rep.Bad("в имени скрытый символ, переворачивающий текст (RLO)");
        var inner = Path.GetExtension(Path.GetFileNameWithoutExtension(name));
        // библиотеки вида Foo.Pdf.dll (обработчики форматов) запускать двойным щелчком нельзя — это не маскировка
        if (DocExt.Contains(inner) && RiskyExt.Contains(ext) && !ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            rep.B(sig.IsValid ? 2 : 4, L("двойное расширение: {0}{1}", inner, ext));
        if (Regex.IsMatch(name, @"\s{5,}\.\w+$")) rep.B(4, "расширение спрятано за пробелами");

        // ── подделка под системный файл
        bool winSys = InWindowsSystem(file);
        if (IsMasquerade(file))
        {
            if (!sig.IsValid) rep.Bad(L("имя системного файла {0}, но лежит не в папке Windows", name));
            else if (!sig.Signer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                rep.B(4, L("имя системного файла {0}, но лежит не в папке Windows", name));
            else rep.B(2, L("копия системного файла под именем {0} вне папки Windows", name)); // переименованные утилиты Microsoft
        }
        else if (!winSys && !sig.IsValid && facts.IsPe && LooksLikeSystem(name))
            rep.B(4, L("имя похоже на системный файл {0} — так маскируются вредоносы", name));

        // ── подпись
        switch (sig.State)
        {
            case SignatureState.Valid:
                rep.T(3, sig.Signer.Length > 0 ? L("подписан: {0}", sig.Signer) : "подписан");
                if (IsKnownPublisher(sig.Signer)) rep.T(2, "");
                break;
            case SignatureState.CatalogValid:
                rep.T(4, sig.Signer.Length > 0 ? L("подписан через каталог Windows: {0}", sig.Signer) : "подписан через каталог Windows");
                break;
            case SignatureState.Invalid:
                rep.B(4, "цифровая подпись повреждена — файл изменён после подписания");
                break;
            case SignatureState.Expired:
                rep.F(1, "срок действия подписи истёк");
                break;
            case SignatureState.Untrusted:
                rep.F(1, "подпись не подтверждена доверенным центром");
                break;
        }

        // ── место
        bool temp = InTempLike(file), appRoot = InAppDataRoot(file), downloads = InDownloads(file);
        bool trustedPlace = !temp && (winSys || InTrustedPlace(file));
        if (winSys) rep.T(3, "компонент Windows");
        else if (trustedPlace) rep.T(2, "установленная программа");
        bool exeLike = facts.IsPe || ScriptExt.Contains(ext);
        bool unsigned = !sig.IsValid;
        // папки пользователя, куда может писать любая программа: обычное место RAT и майнеров (%AppData%\Remcos\…)
        bool userData = !trustedPlace && !temp && UserDataRoots.Any(r => file.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase));
        if (exeLike && unsigned)
        {
            int place = facts.IsPe ? 2 : 1; // скрипты во временных папках — обычное дело для установщиков
            if (temp) rep.F(place, "без цифровой подписи и лежит во временной или общей папке");
            else if (appRoot) rep.F(place, "без цифровой подписи и лежит прямо в корне AppData/ProgramData — так прячутся вредоносы");
            bool fresh = (DateTime.Now - facts.Created).TotalDays < 3 || (DateTime.Now - facts.Modified).TotalDays < 3;
            // откуда файл взялся — один признак, а не два: сам по себе он ничего плохого не значит
            bool web = facts.Zone >= 3;
            if (facts.IsPe && ((fresh && (temp || appRoot || downloads || userData)) || web))
                rep.F(1, fresh && web ? "недавно скачан из интернета" : web ? "скачан из интернета" : "появился недавно");
            if (facts.Hidden && !winSys) rep.F(1, "файл скрыт");
            if (context is "autorun" or "service" && (temp || appRoot)) rep.F(1, "запускается автоматически из ненадёжной папки");
            else if (context is "autorun" or "service" && userData && facts.IsPe)
                rep.F(2, "без цифровой подписи и запускается автоматически из папки пользователя");
            if (userData && facts.IsPe && Regex.IsMatch(file, @"\\(Microsoft|Windows|Intel|NVIDIA|Google)\\", RegexOptions.IgnoreCase))
                rep.F(2, "неподписанная программа прячется в папке известного производителя");
        }
        if (facts.IsPe && unsigned)
        {
            if (facts.Packer.Length > 0) rep.F(1, L("упакован {0} — так прячут код от антивирусов", facts.Packer));
            else if (facts.Entropy > 7.3) rep.F(1, "код сжат или зашифрован");
            if (!facts.HasVersion && ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)) rep.F(1, "нет сведений о версии и производителе");
            // слабый признак: так выглядят и самораспаковщики IExpress, и неподписанные библиотеки Microsoft
            // для того, что запускается само, вне папок программ — уже серьёзнее
            if (!winSys && facts.Company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) && ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
                rep.F(!trustedPlace && context is "autorun" or "service" or "process" ? 3 : 1, "в свойствах указан Microsoft, но подписи Microsoft нет");
            if ((DateTime.Now - facts.Created).TotalDays > 30 && (DateTime.Now - facts.Modified).TotalDays > 30) rep.T(1, "давно лежит на диске и не менялся");
        }
        if (ext.Equals(".pif", StringComparison.OrdinalIgnoreCase) || (ext.Equals(".scr", StringComparison.OrdinalIgnoreCase) && !winSys))
            rep.F(4, L("файл {0} вне папки Windows — частый способ маскировки", ext));
        if (ScriptExt.Contains(ext) && ScriptContent(file, facts.Size) is { } sc) rep.B(4, sc);

        // ── майнер
        var (minerName, minerArgs) = Miner(file, command);
        if (minerName || minerArgs)
        {
            bool legit = sig.IsValid && trustedPlace;
            if (minerArgs) rep.B(legit ? 2 : 5, "подключается к пулу для майнинга криптовалюты");
            else rep.B(legit ? 2 : 4, "похоже на майнер криптовалюты");
        }

        // ── антивирусный движок: подписанные файлы в доверенных местах не перечитываем; в обходе папок — и файлы,
        //    подписанные известным издателем (Защитник и так их знает); принудительно — только явно выбранный файл
        bool knownSigned = sig.State == SignatureState.Valid && IsKnownPublisher(sig.Signer);
        if (amsi != null && (alwaysAmsi ? !knownSigned || forceAmsi : !sig.IsValid || !trustedPlace))
        {
            var verdict = amsi.IsMalicious(file);
            if (verdict == true) rep.Bad("обнаружено антивирусным движком (AMSI)");
            else if (verdict == null && amsi.Available) rep.Unscanned = true;
        }
        return rep;
    }

    /// <summary>Оценивает файл: подпись, место, содержимое.</summary>
    private static (Risk risk, string detail, string publisher) Judge(string file, string command, AmsiScanner amsi, string context = "autorun")
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            var cmd = command.Length > 0 ? new[] { SuspiciousCommand(command), LolBin(command), Obfuscated(command) }.FirstOrDefault(x => x != null) : null;
            return cmd != null
                ? (Risk.Suspicious, Loc.T(cmd), "")
                : (Risk.Info, "файл не найден — запись осталась после удаления программы", "");
        }
        var rep = Assess(file, command, amsi, context, alwaysAmsi: false);
        return (rep.Risk, rep.Detail("без цифровой подписи, но признаков угрозы нет"), rep.Publisher);
    }

    // ── Автозагрузка
    public static List<Threat> Autoruns(AmsiScanner amsi, IProgress<string>? progress, CancellationToken ct)
    {
        var res = new List<Threat>();
        var runKeys = new[]
        {
            @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
            @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run",
        };
        var hives = new (RegistryHive hive, RegistryView view, string label)[]
        {
            (RegistryHive.CurrentUser, RegistryView.Default, "HKCU"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM (32-бит)"),
        };
        foreach (var (hive, view, label) in hives)
        {
            foreach (var rk in runKeys)
            {
                try
                {
                    using var b = RegistryKey.OpenBaseKey(hive, view);
                    using var k = b.OpenSubKey(rk);
                    if (k == null) continue;
                    foreach (var name in k.GetValueNames())
                    {
                        if (ct.IsCancellationRequested) return res;
                        var cmd = k.GetValue(name)?.ToString() ?? "";
                        if (cmd.Length == 0) continue;
                        progress?.Report("Автозагрузка: " + name);
                        var file = ResolveCommand(cmd);
                        var (risk, detail, pub) = Judge(file, cmd, amsi);
                        res.Add(new Threat
                        {
                            Group = "autorun", Kind = "Автозагрузка", Title = name.Length > 0 ? name : Path.GetFileName(file), Path = file, Command = cmd,
                            Risk = risk, Detail = detail, Publisher = pub,
                            Autorun = new AutorunRef("reg", $"{label}\\{rk}", name, hive, view),
                        });
                    }
                }
                catch { }
            }
        }
        // папки «Автозагрузка»
        foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                                    Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (ct.IsCancellationRequested) return res;
                if (Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                // ярлык судим вместе с аргументами: powershell -w hidden -enc … или wscript %AppData%\x.vbs
                var (lt, la) = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Programs.Lnk(f) : (null, null);
                bool hasArgs = lt != null && la is { Length: > 0 };
                var cmdLine = lt == null ? f : hasArgs ? $"\"{lt}\" {la}" : lt;
                var target = hasArgs ? ResolveCommand(cmdLine) : lt ?? f;
                var (risk, detail, pub) = Judge(target, cmdLine, amsi);
                if (!f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && RiskyExt.Contains(Path.GetExtension(f)) && risk < Risk.Suspicious
                    && Path.GetExtension(f).ToLowerInvariant() is ".vbs" or ".js" or ".bat" or ".cmd" or ".ps1" or ".hta")
                {
                    risk = Risk.Suspicious;
                    detail = "скрипт в папке автозагрузки";
                }
                res.Add(new Threat
                {
                    Group = "autorun", Kind = "Автозагрузка", Title = Path.GetFileNameWithoutExtension(f), Path = target, Command = cmdLine,
                    Risk = risk, Detail = detail, Publisher = pub, Autorun = new AutorunRef("file", f, ""),
                });
            }
        }
        // Winlogon: Shell и Userinit должны быть стандартными
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon");
            var shell = k?.GetValue("Shell")?.ToString() ?? "explorer.exe";
            var userinit = k?.GetValue("Userinit")?.ToString() ?? "";
            if (!shell.Trim().Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
                res.Add(new Threat { Group = "autorun", Kind = "Автозагрузка", Title = "Оболочка Windows (Winlogon\\Shell)", Path = shell, Command = shell,
                                     Risk = Risk.Danger, Detail = "вместо explorer.exe указано другое — частый признак заражения" });
            var ui = userinit.Trim().TrimEnd(',');
            if (ui.Length > 0 && !ui.EndsWith("userinit.exe", StringComparison.OrdinalIgnoreCase))
                res.Add(new Threat { Group = "autorun", Kind = "Автозагрузка", Title = "Winlogon\\Userinit", Path = userinit, Command = userinit,
                                     Risk = Risk.Danger, Detail = "к userinit.exe что-то дописано" });
        }
        catch { }
        // планировщик задач (без задач самой Microsoft)
        try
        {
            progress?.Report("Планировщик задач…");
            var (_, csv) = Shell.Capture("schtasks.exe", "/query /fo CSV /v /nh", 60000, oem: true);
            var seenTasks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in csv.Split('\n'))
            {
                if (ct.IsCancellationRequested) return res;
                var cols = ParseCsv(line.TrimEnd('\r'));
                if (cols.Count < 9) continue;
                var task = cols[1];
                var cmd = cols[8];
                if (!task.StartsWith('\\')) continue;
                if (!seenTasks.Add(task) || cmd.Length < 3 || cmd.Equals("COM handler", StringComparison.OrdinalIgnoreCase)) continue;
                // в \Microsoft\ любят прятаться майнеры (…\WindowsUpdate\Sync) — смотрим и туда, но показываем только чужое
                bool ms = task.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);
                var file = ResolveCommand(cmd);
                var (risk, detail, pub) = Judge(file, cmd, amsi);
                if (ms && risk < Risk.Suspicious && (InWindowsSystem(file) || InTrustedPlace(file) || !File.Exists(file))) continue;
                res.Add(new Threat
                {
                    Group = "autorun", Kind = "Задача", Title = task.TrimStart('\\'), Path = file, Command = cmd, Risk = risk, Detail = detail, Publisher = pub,
                    Autorun = new AutorunRef("task", task, ""),
                });
            }
        }
        catch { }
        res.AddRange(ListDisabled());
        return res.OrderByDescending(t => t.Risk).ThenBy(t => t.Title).ToList();
    }

    private static List<string> ParseCsv(string line)
    {
        var res = new List<string>();
        var cur = new System.Text.StringBuilder();
        bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (q)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') q = false;
                else cur.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == ',') { res.Add(cur.ToString()); cur.Clear(); }
            else cur.Append(c);
        }
        res.Add(cur.ToString());
        return res;
    }

    // ── Файлы в местах, куда обычно попадает зараза
    public static List<Threat> ScanFiles(AmsiScanner amsi, IProgress<(int done, int total, string path)>? progress, CancellationToken ct)
    {
        var targets = new List<(string dir, int depth)>
        {
            (Dirs.Downloads, 2), (Dirs.Desktop, 1), (Dirs.Temp, 2), (Dirs.J(Dirs.Windows, "Temp"), 1),
            // %AppData%\<папка>\x.exe и LocalLow — излюбленные места RAT и майнеров
            (Dirs.Roaming, 1), (Dirs.Local, 1), (Dirs.ProgramData, 1), (Dirs.J(Dirs.User, "AppData", "LocalLow"), 1),
            (Dirs.J(Dirs.SystemDrive, "Users", "Public"), 2), (Environment.GetFolderPath(Environment.SpecialFolder.Startup), 0),
        };
        var files = new List<FileInfo>();
        var trusted = TrustedRoots();
        foreach (var (dir, depth) in targets.Distinct())
            Collect(new DirectoryInfo(dir), depth, files, trusted);
        // быстрая проверка: подписанные файлы в доверенных местах движку не отдаём
        return ScanList(files, amsi, progress, ct, alwaysAmsi: false, forceSet: null);
    }

    /// <summary>Параллельная проверка списка файлов (4 потока).</summary>
    public static List<Threat> ScanList(List<FileInfo> files, AmsiScanner amsi, IProgress<(int done, int total, string path)>? progress, CancellationToken ct)
        => ScanList(files, amsi, progress, ct, alwaysAmsi: true, forceSet: null);

    /// <summary>alwaysAmsi — проверять движком и файлы в доверенных местах; forceSet — файлы, выбранные явно (движком всегда).</summary>
    internal static List<Threat> ScanList(List<FileInfo> files, AmsiScanner amsi, IProgress<(int done, int total, string path)>? progress, CancellationToken ct,
                                          bool alwaysAmsi, ISet<string>? forceSet)
    {
        var unique = files.DistinctBy(f => f.FullName.ToLowerInvariant()).ToList();
        var res = new System.Collections.Concurrent.ConcurrentBag<Threat>();
        int done = 0;
        long lastReport = 0;
        try
        {
            Parallel.ForEach(unique, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, f =>
            {
                int n = Interlocked.Increment(ref done);
                long now = Environment.TickCount64;
                if (now - Interlocked.Read(ref lastReport) > 100)
                {
                    Interlocked.Exchange(ref lastReport, now);
                    progress?.Report((n, unique.Count, f.FullName));
                }
                var t = JudgeFile(f, amsi, ct, alwaysAmsi, forceSet?.Contains(f.FullName) == true);
                if (t != null) res.Add(t);
            });
        }
        catch (OperationCanceledException) { }
        progress?.Report((Math.Min(done, unique.Count), unique.Count, ""));
        return res.OrderByDescending(t => t.Risk).ToList();
    }

    /// <summary>Проверка произвольной папки целиком (с подпапками).</summary>
    public static List<Threat> ScanFolder(string root, AmsiScanner amsi, IProgress<(int done, int total, string path)>? progress, CancellationToken ct)
        => ScanPaths(new[] { root }, amsi, progress, ct);

    /// <summary>Проверка выбранных файлов и папок. Явно указанный файл проверяется всегда, в папках — исполняемые и архивы.</summary>
    public static List<Threat> ScanPaths(IEnumerable<string> paths, AmsiScanner amsi, IProgress<(int done, int total, string path)>? progress, CancellationToken ct)
    {
        var files = new List<FileInfo>();
        var force = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (File.Exists(path)) { var fi = new FileInfo(path); files.Add(fi); force.Add(fi.FullName); continue; }
            if (!Directory.Exists(path)) continue;
            foreach (var f in Walk.Files(path, ct))
            {
                if (IsRiskyName(f.Name) || f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)) files.Add(f);
                if (files.Count >= 200_000) break;
            }
        }
        return ScanList(files, amsi, progress, ct, alwaysAmsi: true, forceSet: force);
    }

    public static bool IsRiskyName(string name) =>
        RiskyExt.Contains(Path.GetExtension(name)) && !name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    private static Threat? JudgeFile(FileInfo f, AmsiScanner amsi, CancellationToken ct, bool alwaysAmsi, bool force)
    {
        var name = f.Name;
        Threat T(Risk r, string detail, string pub = "") =>
            new() { Group = "file", Kind = "Файл", Title = name, Path = f.FullName, Command = f.FullName, Risk = r, Detail = detail, Publisher = pub };

        if (f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var bad = amsi.ScanZip(f.FullName, ct);
            return bad != null ? T(Risk.Danger, L("в архиве обнаружена угроза: {0}", bad)) : null;
        }
        // обычный файл без признаков угрозы — не показываем вовсе, даже если движок его не прочитал
        var rep = Assess(f.FullName, "", amsi, "file", alwaysAmsi, force);
        var risk = rep.Risk;
        return risk == Risk.Ok ? null : T(risk, rep.Detail(""), rep.Publisher);
    }

    private static void Collect(DirectoryInfo d, int depth, List<FileInfo> acc, string[] trusted)
    {
        if (!d.Exists || acc.Count > 20000) return;
        // папки установленных программ (InstallLocation) пропускаем — там тысячи своих файлов
        if (trusted.Length > 0 && Safety.Under(d.FullName.TrimEnd('\\').ToLowerInvariant(), trusted)) return;
        try
        {
            foreach (var it in d.EnumerateFileSystemInfos("*", Walk.Shallow))
            {
                if (it is FileInfo f && (IsRiskyName(f.Name) || f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))) acc.Add(f);
                else if (it is DirectoryInfo sub && depth > 0) Collect(sub, depth - 1, acc, trusted);
            }
        }
        catch { }
    }

    // ── Подделки под системные файлы
    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost.exe", "csrss.exe", "lsass.exe", "winlogon.exe", "smss.exe", "services.exe", "wininit.exe", "explorer.exe",
        "dllhost.exe", "rundll32.exe", "taskhostw.exe", "conhost.exe", "spoolsv.exe", "lsm.exe", "ctfmon.exe", "sihost.exe",
        "fontdrvhost.exe", "dwm.exe", "searchindexer.exe", "runtimebroker.exe", "regsvr32.exe", "wmiprvse.exe", "audiodg.exe",
        "taskmgr.exe", "msiexec.exe", "userinit.exe", "mshta.exe", "wscript.exe", "cscript.exe", "powershell.exe",
    };

    /// <summary>Файл назван как системный процесс Windows, но лежит не в папке Windows.</summary>
    public static bool IsMasquerade(string path)
    {
        var name = Path.GetFileName(path);
        if (!SystemNames.Contains(name) || InWindows(path)) return false;
        // легальные копии: WinSxS-подобные папки обновлений, Защитник, установщики
        var low = path.ToLowerInvariant();
        return !low.Contains(@"\windows defender\") && !low.Contains(@"\$windows.~") && !low.Contains(@"\windows.old\");
    }

    // нормализованные имена системных файлов (без .exe): для поиска похожих
    private static readonly HashSet<string> SystemStems = SystemNames.Select(n => NormalizeName(n)).ToHashSet();

    /// <summary>Нижний регистр, 0→o, 1/i→l, без цифр и «.exe»: svch0st, scvhost32, winIogon сводятся к виду системного имени.</summary>
    private static string NormalizeName(string name)
    {
        var s = name.ToLowerInvariant();
        if (s.EndsWith(".exe")) s = s[..^4];
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var ch in s)
            sb.Append(ch switch { '0' => 'o', '1' => 'l', 'i' => 'l', _ => ch });
        return Regex.Replace(sb.ToString(), @"\d+$", "");
    }

    /// <summary>Имя похоже на системное (опечатка, замена букв), но не совпадает с ним.</summary>
    private static bool LooksLikeSystem(string name)
    {
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || SystemNames.Contains(name)) return false;
        var n = NormalizeName(name);
        if (n.Length < 4) return false;
        if (SystemStems.Contains(n)) return true;
        // короткие имена (dwm, lsm, smss) слишком легко совпасть случайно — с ними сравниваем только точно
        return SystemStems.Any(s => s.Length >= 5 && Math.Abs(s.Length - n.Length) <= 1 && Distance1(s, n));
    }

    /// <summary>Строки различаются ровно на одну правку: замену, вставку, удаление или перестановку соседних букв.</summary>
    private static bool Distance1(string a, string b)
    {
        if (a == b) return false;
        if (a.Length == b.Length)
        {
            var diff = Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]).ToList();
            return diff.Count == 1 || (diff.Count == 2 && diff[1] == diff[0] + 1 && a[diff[0]] == b[diff[1]] && a[diff[1]] == b[diff[0]]);
        }
        if (a.Length > b.Length) (a, b) = (b, a);
        int i1 = 0;
        while (i1 < a.Length && a[i1] == b[i1]) i1++;
        return a.AsSpan(i1).SequenceEqual(b.AsSpan(i1 + 1));
    }

    // ── Запущенные процессы
    // Документы и браузеры, из которых не должны запускаться командные интерпретаторы
    private static readonly HashSet<string> DocHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "winword.exe", "excel.exe", "powerpnt.exe", "outlook.exe", "msaccess.exe", "mspub.exe", "onenote.exe", "visio.exe", "eqnedt32.exe",
        "wordpad.exe", "acrord32.exe", "acrobat.exe", "foxitreader.exe", "foxitpdfreader.exe", "foxitphantompdf.exe", "sumatrapdf.exe",
        "wps.exe", "et.exe", "wpp.exe", "hwp.exe",
        "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "browser.exe", "brave.exe", "iexplore.exe", "vivaldi.exe",
    };

    private static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell.exe", "pwsh.exe", "cmd.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "certutil.exe",
        "bitsadmin.exe", "msbuild.exe", "installutil.exe", "wmic.exe", "schtasks.exe", "msiexec.exe",
    };

    /// <summary>
    /// Процессы с проверкой командной строки и родителя. PID/PPID берутся одним снимком Toolhelp, командная строка —
    /// через NtQueryInformationProcess: это работает без администратора, без WMI и без запуска PowerShell (десятки миллисекунд).
    /// </summary>
    public static List<Threat> Processes(AmsiScanner amsi, IProgress<string>? progress, CancellationToken ct)
    {
        var snap = Native.ProcessSnapshot();
        var names = new Dictionary<int, string>();
        foreach (var (pid, _, name) in snap) names[pid] = name;
        var starts = new Dictionary<int, long>();
        var list = new List<(int pid, int ppid, string name, string path, string cmd)>();
        Dictionary<string, string>? devMap = null;
        foreach (var (pid, ppid, name) in snap)
        {
            if (ct.IsCancellationRequested) break;
            if (pid <= 4) continue;
            var (path, cmd, start) = Native.ProcessDetails(pid);
            starts[pid] = start;
            // службы SYSTEM и защищённые процессы без администратора не открываются — путь берём у ядра без дескриптора,
            // чтобы проверить хотя бы файл и имя (командной строки при этом нет)
            if (string.IsNullOrEmpty(path)) path = Native.ProcessImageName(pid, devMap ??= Native.DeviceMap());
            if (string.IsNullOrEmpty(path)) continue;
            list.Add((pid, ppid, name, path, cmd ?? ""));
        }

        // у кого есть соединения с интернетом — для оценки нагрузки на процессор
        var online = new HashSet<int>();
        try { foreach (var c in NetMonitor.Connections()) if (c.Active && NetMonitor.IsPublic(c.Remote)) online.Add(c.Pid); } catch { }
        long nowFt = DateTime.Now.ToFileTime();

        // по каждому exe оставляем самый тревожный экземпляр (у браузера десятки процессов)
        var best = new Dictionary<string, Threat>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pid, ppid, exeName, path, cmd) in list)
        {
            if (ct.IsCancellationRequested) break;
            var title = Path.GetFileNameWithoutExtension(exeName.Length > 0 ? exeName : path);
            progress?.Report("Процессы: " + title);
            // родитель живой, если запущен раньше потомка (PID переиспользуются)
            string parent = "";
            if (names.TryGetValue(ppid, out var pn) && starts.TryGetValue(ppid, out var ps) && starts.TryGetValue(pid, out var cs) && (ps == 0 || cs == 0 || ps <= cs))
                parent = pn;
            var file = Path.GetFileName(path);
            var rep = new Rep();
            // из браузера законно открываются скачанные .msi и .bat и «Открыть с помощью» — для браузеров список уже
            bool browserParent = Browsers.Contains(parent);
            if (parent.Length > 0 && DocHosts.Contains(parent) && (browserParent ? BrowserBadChildren : Interpreters).Contains(file)
                && !Regex.IsMatch(cmd, @"chrome-extension://|moz-extension://|--parent-window|shell32\.dll,\s*OpenAs_RunDLL", RegexOptions.IgnoreCase)) // нативные хосты расширений
                rep.B(4, L("запущен программой {0} — так срабатывают вредоносные документы и эксплойты", parent));
            if (file.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase) && parent.Length > 0
                && !parent.Equals("services.exe", StringComparison.OrdinalIgnoreCase) && !parent.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
                rep.B(4, L("svchost запущен программой {0}, а не службами Windows", parent));

            Risk risk;
            string detail, pub;
            bool winSys = InWindowsSystem(path) && !IsMasquerade(path);
            if (winSys)
            {
                // компоненты Windows: подпись и место не проверяем, только поведение
                if (SuspiciousCommand(cmd) is { } c1) rep.B(4, c1);
                if (LolBin(cmd) is { } c2) rep.B(4, c2);
                if (Obfuscated(cmd) is { } c3) rep.B(4, c3);
                if (HiddenPs(cmd) is { } hp) rep.B(hp.pts, hp.why);
                pub = "Microsoft Windows";
                // rundll32/regsvr32/wscript/mshta: судим загруженную библиотеку или скрипт
                var hosted = cmd.Length > 0 && ScriptHosts.Contains(file) ? ResolveCommand(cmd) : path;
                if (!hosted.Equals(path, StringComparison.OrdinalIgnoreCase) && File.Exists(hosted) && !InWindowsSystem(hosted))
                {
                    var h = Assess(hosted, "", amsi, "process", alwaysAmsi: false);
                    rep.Behavior += h.Behavior; rep.FilePts += h.FilePts; rep.Trust += h.Trust; rep.Danger |= h.Danger;
                    rep.Signals += h.Signals; rep.Strong += h.Strong; rep.Why.AddRange(h.Why);
                    if (rep.Good.Length == 0) rep.Good = h.Good;
                    if (h.Publisher.Length > 0) pub = h.Publisher;
                }
                risk = rep.Risk;
                detail = rep.Detail("компонент Windows");
            }
            else
            {
                var a = Assess(path, cmd, amsi, "process", alwaysAmsi: false);
                foreach (var w in rep.Why) { a.Why.Insert(0, w); a.Signals++; a.Strong++; }
                a.Behavior += rep.Behavior;
                CpuLoad(a, pid, path, nowFt, online.Contains(pid));
                risk = a.Risk;
                detail = a.Detail("без цифровой подписи, но признаков угрозы нет");
                pub = a.Publisher;
            }
            var t = new Threat
            {
                Group = "process", Kind = "Процесс", Title = $"{title}  (PID {pid})", Path = path, Command = cmd.Length > 0 ? cmd : path,
                Risk = risk, Detail = detail, Publisher = pub, Pid = pid,
            };
            if (!best.TryGetValue(path, out var prev) || t.Risk > prev.Risk) best[path] = t;
        }
        return best.Values.OrderByDescending(t => t.Risk).ThenBy(t => t.Title).ToList();
    }

    // системные программы, которые запускают чужую библиотеку или скрипт
    private static readonly HashSet<string> ScriptHosts = new(StringComparer.OrdinalIgnoreCase)
        { "rundll32.exe", "regsvr32.exe", "wscript.exe", "cscript.exe", "mshta.exe", "cmd.exe", "conhost.exe", "powershell.exe", "pwsh.exe", "pcalua.exe", "forfiles.exe" };

    // из браузера законно запускаются msiexec (скачанный .msi) и cmd (скачанный .bat), но не эти
    private static readonly HashSet<string> BrowserBadChildren = new(StringComparer.OrdinalIgnoreCase)
        { "powershell.exe", "pwsh.exe", "mshta.exe", "wscript.exe", "cscript.exe", "regsvr32.exe", "certutil.exe", "bitsadmin.exe", "msbuild.exe", "installutil.exe" };

    // программы, которым нагружать процессор положено (игры, сборка, рендер)
    private static readonly HashSet<string> CpuHeavyOk = new(StringComparer.OrdinalIgnoreCase)
    {
        "blender.exe", "ffmpeg.exe", "handbrake.exe", "handbrakecli.exe", "obs64.exe", "devenv.exe", "msbuild.exe", "dotnet.exe", "java.exe",
        "javaw.exe", "node.exe", "python.exe", "pythonw.exe", "cl.exe", "link.exe", "rustc.exe", "cargo.exe", "go.exe", "gcc.exe", "clang.exe",
        "7z.exe", "7zg.exe", "winrar.exe", "vmmem", "vmmem.exe", "qemu-system-x86_64.exe", "vboxheadless.exe", "ollama.exe", "lm studio.exe",
    };

    /// <summary>Постоянная нагрузка на процессор у неподписанной или чужой программы — главный признак скрытого майнера.</summary>
    private static void CpuLoad(Rep a, int pid, string path, long nowFt, bool online)
    {
        if (Native.ProcessCpuTimes(pid) is not { } t || t.start <= 0) return;
        double life = nowFt - t.start;
        if (life < 10L * 60 * 10_000_000) return; // меньше 10 минут — ещё рано судить
        double cpu = (t.kernel + t.user) / life / Math.Max(1, Environment.ProcessorCount);
        if (cpu <= 0.4 || CpuHeavyOk.Contains(Path.GetFileName(path))) return;
        var sig = Native.VerifySignature(path);
        if (sig.IsValid && IsKnownPublisher(sig.Signer)) return;
        if (sig.IsValid && InTrustedPlace(path)) return; // игры и подписанные программы из Program Files
        if (!sig.IsValid && (InTrustedPlace(path) || NetMonitor.InGameDir(path)) && !InTempLike(path)) { a.F(1, L("постоянно нагружает процессор ({0:0}%)", cpu * 100)); return; }
        a.B(3, L("постоянно нагружает процессор ({0:0}%) — так работают скрытые майнеры", cpu * 100));
        if (online) a.B(2, "при этом держит соединение с интернетом");
    }

    /// <summary>Завершает процесс, если PID всё ещё указывает на тот же exe (PID могут переиспользоваться), и все его копии.</summary>
    public static int KillProcess(int pid, string expectedPath)
    {
        int killed = 0;
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id <= 4) continue;
                var path = Native.ProcessPath(p.Id);
                if (!string.Equals(path, expectedPath, StringComparison.OrdinalIgnoreCase)) continue;
                try { p.Kill(entireProcessTree: false); p.WaitForExit(5000); killed++; } catch when (p.Id != pid) { }
            }
        }
        if (killed == 0) throw new InvalidOperationException("Процесс уже завершён или PID занят другой программой.");
        return killed;
    }

    // ── Службы со сторонними файлами
    public static List<Threat> Services(AmsiScanner amsi, IProgress<string>? progress, CancellationToken ct)
    {
        var res = new List<Threat>();
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (root == null) return res;
        foreach (var name in root.GetSubKeyNames())
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                using var k = root.OpenSubKey(name);
                if (k == null) continue;
                int type = k.GetValue("Type") is int t ? t : 0;
                int start = k.GetValue("Start") is int s ? s : 4;
                if ((type & 0x30) == 0 || start > 2) continue; // только службы Win32 с автозапуском
                var image = k.GetValue("ImagePath")?.ToString();
                if (string.IsNullOrWhiteSpace(image)) continue;
                image = Environment.ExpandEnvironmentVariables(image.Trim());
                if (image.StartsWith(@"\??\")) image = image[4..];
                if (image.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) image = Path.Combine(Dirs.Windows, image);
                var file = ResolveCommand(image);
                // служба внутри svchost: настоящий код — в ServiceDll, её и проверяем
                if (Path.GetFileName(file).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
                {
                    using var pk = k.OpenSubKey("Parameters");
                    var dll = (pk?.GetValue("ServiceDll") ?? k.GetValue("ServiceDll"))?.ToString();
                    if (!string.IsNullOrWhiteSpace(dll))
                    {
                        dll = Environment.ExpandEnvironmentVariables(dll.Trim().Trim('"'));
                        if (!InWindowsSystem(dll)) file = dll;
                    }
                }
                // системные службы пропускаем; Windows\Temp — нет: служба оттуда — признак PsExec и шифровальщиков
                if (InWindowsSystem(file) && !IsMasquerade(file)) continue;
                progress?.Report("Службы: " + name);
                var (risk, detail, pub) = Judge(file, image, amsi, "service");
                var display = k.GetValue("DisplayName")?.ToString();
                if (string.IsNullOrEmpty(display) || display.StartsWith('@')) display = name;
                res.Add(new Threat
                {
                    Group = "autorun", Kind = "Служба", Title = display, Path = file, Command = image, Risk = risk,
                    Detail = detail, Publisher = pub, Autorun = new AutorunRef("service", name, ""),
                });
            }
            catch { }
        }
        return res;
    }

    // ── Перехваты и настройки, которые любят менять вредоносы
    private static readonly HashSet<string> CriticalExe = new(StringComparer.OrdinalIgnoreCase)
    {
        "taskmgr.exe", "regedit.exe", "msconfig.exe", "cmd.exe", "mmc.exe", "msmpeng.exe", "mrt.exe", "procexp.exe", "procexp64.exe",
        "autoruns.exe", "rstrui.exe", "sethc.exe", "utilman.exe", "osk.exe", "magnify.exe", "narrator.exe", "displayswitch.exe",
        "explorer.exe", "chrome.exe", "msedge.exe", "firefox.exe", "browser.exe", "opera.exe", "powershell.exe", "securityhealthsystray.exe",
        "windowsdefender.exe", "smartscreen.exe", "perfmon.exe", "resmon.exe",
    };

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "chrome.exe", "msedge.exe", "firefox.exe", "browser.exe", "opera.exe", "brave.exe", "iexplore.exe", "vivaldi.exe" };

    public static List<Threat> SystemChecks(IProgress<string>? progress)
    {
        var res = new List<Threat>();
        Threat S(Risk r, string kind, string title, string detail, string path = "", string cmd = "") =>
            new() { Group = "system", Kind = kind, Title = title, Detail = detail, Path = path, Command = cmd, Risk = r };

        progress?.Report("Перехваты запуска программ…");
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var ifeo = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options");
                if (ifeo == null) continue;
                foreach (var exe in ifeo.GetSubKeyNames())
                {
                    using var k = ifeo.OpenSubKey(exe);
                    var dbg = k?.GetValue("Debugger")?.ToString();
                    if (string.IsNullOrWhiteSpace(dbg)) continue;
                    if (dbg.Contains("vsjitdebugger", StringComparison.OrdinalIgnoreCase)) continue;
                    var target = ResolveCommand(dbg);
                    bool accessibility = exe.ToLowerInvariant() is "sethc.exe" or "utilman.exe" or "osk.exe" or "magnify.exe" or "narrator.exe" or "displayswitch.exe";
                    if (!accessibility && File.Exists(target) && Native.HasValidSignature(target) && !InOddPlace(target))
                    {
                        // например, Process Explorer вместо диспетчера задач — это нормальная настройка
                        res.Add(S(Risk.Info, "Перехват", exe, $"{exe} заменён программой {Path.GetFileName(target)} ({Signer(target)})", target, dbg));
                        continue;
                    }
                    var critical = accessibility || CriticalExe.Contains(exe);
                    res.Add(S(critical ? Risk.Danger : Risk.Suspicious, "Перехват", exe,
                        accessibility ? $"вместо {exe} на экране входа запускается {Path.GetFileName(target)} — классический бэкдор"
                        : critical ? $"вместо {exe} запускается другая программа — так блокируют антивирусы и диспетчер задач"
                                   : $"при запуске {exe} вместо него стартует другая программа", target, dbg));
                }
            }
            catch { }
        }
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows");
            var dlls = k?.GetValue("AppInit_DLLs")?.ToString();
            if (!string.IsNullOrWhiteSpace(dlls) && k?.GetValue("LoadAppInit_DLLs") is int load && load == 1)
                res.Add(S(Risk.Suspicious, "Перехват", "AppInit_DLLs", "библиотеки внедряются во все программы", dlls.Split(',', ' ')[0], dlls));
        }
        catch { }

        progress?.Report("Настройки Защитника…");
        try
        {
            using var pol = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows Defender");
            if (pol?.GetValue("DisableAntiSpyware") is int d1 && d1 == 1)
                res.Add(S(Risk.Danger, "Защитник", "DisableAntiSpyware", "Защитник отключён через групповую политику"));
            using var rt = pol?.OpenSubKey("Real-Time Protection");
            if (rt?.GetValue("DisableRealtimeMonitoring") is int d2 && d2 == 1)
                res.Add(S(Risk.Danger, "Защитник", "DisableRealtimeMonitoring", "защита в реальном времени отключена политикой"));
        }
        catch { }
        try
        {
            var risky = new[] { Dirs.Temp, Dirs.Local, Dirs.Roaming, Dirs.Downloads, Dirs.Desktop, Dirs.J(Dirs.SystemDrive, "Users"), Dirs.ProgramData }
                .Select(x => x.TrimEnd('\\').ToLowerInvariant()).ToArray();
            using var ex = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Exclusions");
            foreach (var kind in new[] { "Paths", "Processes", "Extensions" })
            {
                using var k = ex?.OpenSubKey(kind);
                if (k == null) continue;
                foreach (var v in k.GetValueNames())
                {
                    var low = v.TrimEnd('\\').ToLowerInvariant();
                    bool bad = low.Length <= 3 || risky.Any(r => low == r || r.StartsWith(low + "\\"))
                               || (kind == "Extensions" && low.TrimStart('.') is "exe" or "dll" or "ps1" or "bat" or "cmd" or "vbs" or "js" or "scr")
                               || Safety.Under(low, new[] { Dirs.Temp.ToLowerInvariant() });
                    res.Add(S(bad ? Risk.Suspicious : Risk.Info, "Защитник", v,
                        bad ? "широкое исключение Защитника — вредоносы добавляют такие, чтобы их не нашли" : "исключение Защитника", v, kind));
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            res.Add(S(Risk.Info, "Защитник", "Исключения", "список исключений виден только с правами администратора"));
        }
        catch { }

        progress?.Report("Прокси и ярлыки браузеров…");
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            var pac = k?.GetValue("AutoConfigURL")?.ToString();
            if (!string.IsNullOrWhiteSpace(pac))
                res.Add(S(Risk.Suspicious, "Прокси", "Скрипт автонастройки", $"трафик настраивается скриптом {pac} — проверьте, вы ли это включали", "", pac));
            if (k?.GetValue("ProxyEnable") is int pe && pe == 1)
            {
                var srv = k.GetValue("ProxyServer")?.ToString() ?? "";
                res.Add(S(Risk.Info, "Прокси", "Прокси-сервер", $"включён прокси {srv}", "", srv));
            }
        }
        catch { }
        foreach (var lnk in BrowserShortcutCandidates())
        {
            var (target, args) = Programs.Lnk(lnk);
            if (target == null) continue;
            var exe = Path.GetFileName(target);
            bool isBrowser = Browsers.Contains(exe);
            if (isBrowser && args != null && Regex.IsMatch(args, @"(https?://|www\.|\.(com|ru|net|org|info|xyz|top)\b)", RegexOptions.IgnoreCase))
                res.Add(new Threat { Group = "system", Kind = "Ярлык", Title = Path.GetFileName(lnk), Path = lnk, Command = $"{target} {args}",
                                     Risk = Risk.Danger, Detail = $"к ярлыку браузера дописан адрес: {args.Trim()}" });
            else if (!isBrowser && Regex.IsMatch(Path.GetFileNameWithoutExtension(lnk), "chrome|edge|firefox|яндекс|yandex|opera|браузер", RegexOptions.IgnoreCase)
                     && InOddPlace(target))
                res.Add(new Threat { Group = "system", Kind = "Ярлык", Title = Path.GetFileName(lnk), Path = lnk, Command = target,
                                     Risk = Risk.Suspicious, Detail = $"ярлык с названием браузера ведёт на {target}" });
        }
        return res;
    }

    private static IEnumerable<string> BrowserShortcutCandidates()
    {
        var dirs = new[]
        {
            Dirs.Desktop, Dirs.J(Dirs.SystemDrive, "Users", "Public", "Desktop"),
            Dirs.J(Dirs.Roaming, "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar"),
            Dirs.J(Dirs.Roaming, "Microsoft", "Windows", "Start Menu", "Programs"),
            Dirs.J(Dirs.ProgramData, "Microsoft", "Windows", "Start Menu", "Programs"),
        };
        foreach (var d in dirs)
        {
            if (!Directory.Exists(d)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(d, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3 }).ToList(); }
            catch { continue; }
            foreach (var f in files) yield return f;
        }
    }

    public static string? Sha256(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)).ToLowerInvariant();
        }
        catch { return null; }
    }

    // ── hosts
    private static readonly string[] Watched =
    {
        "google.com", "google.ru", "gmail.com", "microsoft.com", "windowsupdate.com", "windows.com", "live.com", "office.com",
        "microsoftonline.com", "yandex.ru", "ya.ru", "vk.com", "mail.ru", "steampowered.com", "steamcommunity.com",
        "discord.com", "discordapp.com", "telegram.org", "t.me", "kaspersky.com", "kaspersky.ru", "drweb.com", "drweb.ru",
        "eset.com", "avast.com", "malwarebytes.com", "virustotal.com", "github.com", "sberbank.ru", "tinkoff.ru", "tbank.ru",
        "gosuslugi.ru", "paypal.com", "apple.com", "icloud.com", "facebook.com", "instagram.com", "youtube.com",
    };

    public static List<Threat> CheckHosts()
    {
        var res = new List<Threat>();
        var path = Dirs.J(Dirs.Windows, "System32", "drivers", "etc", "hosts");
        string[] lines;
        try { lines = File.ReadAllLines(path); } catch { return res; }
        foreach (var raw in lines)
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var ip = parts[0];
            foreach (var host in parts.Skip(1))
            {
                var h = host.ToLowerInvariant();
                if (h is "localhost" or "localhost.localdomain" or "broadcasthost") continue;
                bool watched = Watched.Any(d => h == d || h.EndsWith("." + d, StringComparison.Ordinal));
                bool blocking = ip is "0.0.0.0" or "127.0.0.1" or "::1" or "::";
                var risk = watched && !blocking ? Risk.Danger : watched ? Risk.Suspicious : blocking ? Risk.Ok : Risk.Info;
                var detail = watched && !blocking ? $"адрес {h} подменён на {ip} — так воруют пароли"
                           : watched ? $"доступ к {h} заблокирован (антивирусы, обновления или банки могут не работать)"
                           : blocking ? $"{h} заблокирован (так обычно режут рекламу)"
                           : $"{h} → {ip}";
                res.Add(new Threat { Group = "hosts", Kind = "hosts", Title = h, Path = path, Command = line, Risk = risk, Detail = detail });
            }
        }
        return res;
    }

    // ── Отключение автозапуска (с резервной копией)
    public static void DisableAutorun(AutorunRef a, string command)
    {
        Directory.CreateDirectory(Dirs.AppData);
        var backup = Path.Combine(Dirs.AppData, "autoruns-backup.txt");
        File.AppendAllText(backup, $"{DateTime.Now:yyyy-MM-dd HH:mm}\t{a.Kind}\t{a.Location}\t{a.ValueName}\t{command}{Environment.NewLine}");
        if (a.Kind == "reg")
        {
            var sub = a.Location[(a.Location.IndexOf('\\') + 1)..];
            using var b = RegistryKey.OpenBaseKey(a.Hive, a.View);
            using var k = b.OpenSubKey(sub, writable: true) ?? throw new UnauthorizedAccessException("Нет доступа к разделу реестра. Запустите Метлу от администратора.");
            // сохраняем запись целиком (с типом значения), чтобы её можно было включить обратно
            var raw = k.GetValue(a.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw != null)
            {
                using var store = Registry.CurrentUser.CreateSubKey(DisabledStore + "\\" + Guid.NewGuid().ToString("N"));
                store.SetValue("Hive", (int)a.Hive);
                store.SetValue("View", (int)a.View);
                store.SetValue("Key", sub);
                store.SetValue("Name", a.ValueName);
                store.SetValue("Kind", (int)k.GetValueKind(a.ValueName));
                store.SetValue("Value", raw.ToString() ?? "");
                store.SetValue("When", DateTime.Now.ToString("o"));
            }
            k.DeleteValue(a.ValueName, throwOnMissingValue: false);
        }
        else if (a.Kind == "file")
        {
            Quarantine.Put(a.Location, "отключённый автозапуск", allowStartup: true);
        }
        else throw new NotSupportedException("Задачи планировщика отключайте в «Планировщике заданий».");
    }

    private const string DisabledStore = @"Software\Metla\DisabledAutoruns";

    /// <summary>Записи автозагрузки, которые Метла отключила (их можно вернуть).</summary>
    public static List<Threat> ListDisabled()
    {
        var res = new List<Threat>();
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(DisabledStore);
            if (root == null) return res;
            foreach (var id in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(id);
                if (k == null) continue;
                var name = k.GetValue("Name")?.ToString() ?? "";
                var value = k.GetValue("Value")?.ToString() ?? "";
                DateTime.TryParse(k.GetValue("When")?.ToString(), out var when);
                res.Add(new Threat
                {
                    Group = "autorun", Kind = "Отключено", Title = name, Path = ResolveCommand(value), Command = value, Risk = Risk.Info,
                    Detail = "отключено Метлой " + Fmt.Date(when) + " — можно включить обратно",
                    Autorun = new AutorunRef("disabled", id, name),
                });
            }
        }
        catch { }
        return res;
    }

    /// <summary>Возвращает отключённую запись автозагрузки на место.</summary>
    public static void EnableAutorun(AutorunRef a)
    {
        using var k = Registry.CurrentUser.OpenSubKey(DisabledStore + "\\" + a.Location) ?? throw new InvalidOperationException("Запись не найдена");
        var hive = (RegistryHive)(int)k.GetValue("Hive", (int)RegistryHive.CurrentUser)!;
        var view = (RegistryView)(int)k.GetValue("View", (int)RegistryView.Default)!;
        var sub = k.GetValue("Key")?.ToString() ?? throw new InvalidOperationException("Повреждённая запись");
        var name = k.GetValue("Name")?.ToString() ?? "";
        var kind = (RegistryValueKind)(int)k.GetValue("Kind", (int)RegistryValueKind.String)!;
        var value = k.GetValue("Value")?.ToString() ?? "";
        using (var b = RegistryKey.OpenBaseKey(hive, view))
        using (var target = b.CreateSubKey(sub, writable: true) ?? throw new UnauthorizedAccessException("Нет доступа к разделу реестра. Запустите Метлу от администратора."))
            target.SetValue(name, value, kind == RegistryValueKind.ExpandString ? RegistryValueKind.ExpandString : RegistryValueKind.String);
        Registry.CurrentUser.DeleteSubKeyTree(DisabledStore + "\\" + a.Location, throwOnMissingSubKey: false);
    }

    // ── Защитник Windows
    public static DefenderStatus Defender()
    {
        var st = new DefenderStatus();
        try
        {
            var (code, json) = Shell.Capture("powershell.exe",
                "-NoProfile -Command \"Get-MpComputerStatus | Select-Object AntivirusEnabled,RealTimeProtectionEnabled," +
                "AntivirusSignatureLastUpdated,QuickScanEndTime,FullScanEndTime | ConvertTo-Json -Compress\"", 30000);
            if (code != 0 || !json.TrimStart().StartsWith('{')) { st.Error = "Защитник не ответил"; return st; }
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            st.Ok = r.TryGetProperty("AntivirusEnabled", out var ae) && ae.ValueKind == JsonValueKind.True;
            st.RealTime = r.TryGetProperty("RealTimeProtectionEnabled", out var rt) && rt.ValueKind == JsonValueKind.True;
            st.Signatures = PsDate(r, "AntivirusSignatureLastUpdated");
            st.LastQuick = PsDate(r, "QuickScanEndTime");
            st.LastFull = PsDate(r, "FullScanEndTime");
        }
        catch (Exception ex) { st.Error = ex.Message; }
        return st;
    }

    private static DateTime? PsDate(JsonElement r, string name)
    {
        if (!r.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString() ?? "";
            var m = Regex.Match(s, @"/Date\((\d+)\)/");
            if (m.Success) return DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(m.Groups[1].Value)).LocalDateTime;
            if (DateTime.TryParse(s, out var d)) return d;
        }
        return null;
    }

    public static string DefenderPath => Dirs.J(Dirs.ProgramFiles, "Windows Defender", "MpCmdRun.exe");

    /// <summary>Запускает проверку Защитником: 1 — быстрая, 2 — полная. Возвращает (код, вывод).</summary>
    public static async Task<(int code, string output)> RunDefenderScan(int type, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(DefenderPath, $"-Scan -ScanType {type}")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить Защитник");
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        // оба потока читаем одновременно, иначе переполненный stderr подвешивает процесс
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        var output = await o + await e;
        ct.ThrowIfCancellationRequested();
        return (p.ExitCode, output);
    }
}

/// <summary>Карантин: файл переносится в папку программы и переименовывается, его можно вернуть.</summary>
public sealed class QuarantineEntry
{
    public string Id { get; set; } = "";
    public string Original { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime When { get; set; }
    public long Size { get; set; }
    public string Name => Path.GetFileName(Original);
    public string WhenText => Fmt.Date(When);
    public string SizeText => Fmt.Size(Size);
}

internal static class Quarantine
{
    private static string Dir => Path.Combine(Dirs.AppData, "Quarantine");
    private static string Index => Path.Combine(Dir, "index.json");
    private static readonly object Lock = new();

    public static List<QuarantineEntry> List()
    {
        lock (Lock)
        {
            try { return JsonSerializer.Deserialize<List<QuarantineEntry>>(File.ReadAllText(Index)) ?? new(); }
            catch { return new(); }
        }
    }

    private static void Save(List<QuarantineEntry> list) =>
        File.WriteAllText(Index, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));

    public static void Put(string path, string reason, bool allowStartup = false)
    {
        bool inStartup = allowStartup && new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
        }.Any(d => d.Length > 0 && string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), d.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        if (!inStartup && Safety.IsProtected(path)) throw new InvalidOperationException("Этот файл защищён и не может быть перемещён.");
        lock (Lock)
        {
            Directory.CreateDirectory(Dir);
            var list = List();
            var id = Guid.NewGuid().ToString("N");
            var size = new FileInfo(path).Length;
            File.Move(path, Path.Combine(Dir, id + ".quarantine"));
            list.Add(new QuarantineEntry { Id = id, Original = path, Reason = reason, When = DateTime.Now, Size = size });
            Save(list);
        }
    }

    public static void Restore(QuarantineEntry e)
    {
        lock (Lock)
        {
            var list = List();
            var src = Path.Combine(Dir, e.Id + ".quarantine");
            Directory.CreateDirectory(Path.GetDirectoryName(e.Original)!);
            var dest = e.Original;
            if (File.Exists(dest)) dest = Path.Combine(Path.GetDirectoryName(dest)!, Path.GetFileNameWithoutExtension(dest) + " (восстановлен)" + Path.GetExtension(dest));
            File.Move(src, dest);
            list.RemoveAll(x => x.Id == e.Id);
            Save(list);
        }
    }

    public static void Delete(QuarantineEntry e)
    {
        lock (Lock)
        {
            var list = List();
            var src = Path.Combine(Dir, e.Id + ".quarantine");
            if (File.Exists(src)) File.Delete(src);
            list.RemoveAll(x => x.Id == e.Id);
            Save(list);
        }
    }
}
