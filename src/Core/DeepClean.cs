using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using static Metla.Core.Dirs;

namespace Metla.Core;

/// <summary>Пути, которые очистка не трогает никогда: %LOCALAPPDATA%\Metla\exclusions.txt, по одному в строке.</summary>
internal static class Exclusions
{
    private static string FilePath => Path.Combine(AppData, "exclusions.txt");
    private static List<string>? _list;

    private static string N(string p) => Path.GetFullPath(p.Trim().Trim('"')).TrimEnd('\\').ToLowerInvariant();

    public static List<string> List
    {
        get
        {
            if (_list != null) return _list;
            var res = new List<string>();
            try
            {
                foreach (var l in File.ReadAllLines(FilePath))
                    try { if (l.Trim().Length > 0) res.Add(N(l)); } catch { }
            }
            catch { }
            return _list = res;
        }
    }

    /// <summary>Сохраняет список; некорректные строки отбрасываются.</summary>
    public static void Save(IEnumerable<string> lines)
    {
        var res = new List<string>();
        foreach (var l in lines)
            try { if (l.Trim().Length > 0) { var p = N(l); if (p.Length > 3 && !res.Contains(p)) res.Add(p); } } catch { }
        _list = res;
        try { Directory.CreateDirectory(AppData); File.WriteAllLines(FilePath, res); } catch { }
    }

    /// <summary>Путь совпадает с исключением или лежит внутри него.</summary>
    public static bool Covers(string path)
    {
        var l = List;
        if (l.Count == 0) return false;
        var p = path.TrimEnd('\\').ToLowerInvariant();
        return Safety.Under(p, l);
    }

    /// <summary>Внутри папки есть исключение — пустые подпапки в ней не удаляем.</summary>
    public static bool Inside(string root)
    {
        var r = root.TrimEnd('\\').ToLowerInvariant() + "\\";
        return List.Any(e => e.StartsWith(r, StringComparison.Ordinal));
    }
}

/// <summary>Глубокая очистка: действия через штатные утилиты Windows и поиск остатков программ.</summary>
internal static class DeepClean
{
    private static string Done(int code, string output) => code == 0 ? "готово" : $"ошибка (код {code}): {output.Trim().Split('\n').LastOrDefault()?.Trim()}";

    // ── Старая версия Windows: штатный обработчик «Очистки диска» через /sagerun
    private static readonly string[] OldWinDirs = { J(SystemDrive, "Windows.old"), J(SystemDrive, "$Windows.~BT"), J(SystemDrive, "$Windows.~WS") };
    private static readonly string[] OldWinHandlers = { "Previous Installations", "Temporary Setup Files", "Windows Upgrade Log Files" };
    private const string VolumeCaches = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";

    public static (long, int) OldWindowsSize()
    {
        var dirs = OldWinDirs.Where(Directory.Exists).ToList();
        return (dirs.Sum(d => Walk.Size(d)), dirs.Count);
    }

    public static string RemoveOldWindows(Action<string> progress, CancellationToken ct)
    {
        progress("работает «Очистка диска» Windows, это может занять несколько минут…");
        string flag = "";
        try
        {
            // /sagerun запускает все обработчики с этим номером — берём номер, которого нет ни у одного
            using (var root = Registry.LocalMachine.OpenSubKey(VolumeCaches))
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var sub in root?.GetSubKeyNames() ?? Array.Empty<string>())
                    try { using var k = root!.OpenSubKey(sub); foreach (var v in k?.GetValueNames() ?? Array.Empty<string>()) used.Add(v); } catch { }
                int n = 5000;
                while (used.Contains("StateFlags" + n)) n++;
                flag = "StateFlags" + n;
            }
            foreach (var h in OldWinHandlers)
                using (var k = Registry.LocalMachine.OpenSubKey(VolumeCaches + "\\" + h, true)) k?.SetValue(flag, 2, RegistryValueKind.DWord);
            var (code, output) = Shell.Capture("cleanmgr.exe", "/sagerun:" + flag[10..], 3600_000);
            return Done(code, output);
        }
        catch (Exception e) { return "ошибка: " + e.Message; }
        finally
        {
            // наши флаги больше не нужны — возвращаем реестр как было
            if (flag.Length > 0)
                foreach (var h in OldWinHandlers)
                    try { using var k = Registry.LocalMachine.OpenSubKey(VolumeCaches + "\\" + h, true); k?.DeleteValue(flag, false); } catch { }
        }
    }

    // ── Хранилище компонентов (WinSxS)
    public static string ComponentCleanup(Action<string> progress, CancellationToken ct)
    {
        progress("DISM очищает хранилище компонентов, это может занять до 30 минут…");
        var (code, output) = Shell.Capture("dism.exe", "/online /cleanup-image /startcomponentcleanup", 3600_000, oem: true);
        return Done(code, output);
    }

    // ── Гибернация
    private static string HiberFile => J(SystemDrive, "hiberfil.sys");

    public static (long, int) HiberSize()
    {
        try { var f = new FileInfo(HiberFile); return f.Exists ? (f.Length, 1) : (0, 0); } catch { return (0, 0); }
    }

    public static string HibernateOff(Action<string> progress, CancellationToken ct)
    {
        var (code, output) = Shell.Capture("powercfg.exe", "/h off", 30_000, oem: true);
        return Done(code, output);
    }

    // ── Точки восстановления: оставляем самую новую
    private static int ShadowCount()
    {
        if (!Safety.IsAdmin) return 0;
        var (code, output) = Shell.Capture("vssadmin.exe", $"list shadows /for={SystemDrive.TrimEnd('\\')}", 60_000, oem: true);
        return code == 0 ? Regex.Matches(output, "HarddiskVolumeShadowCopy", RegexOptions.IgnoreCase).Count : 0;
    }

    public static (long, int) OldRestorePoints() => (0, Math.Max(0, ShadowCount() - 1));

    public static string DeleteOldRestorePoints(Action<string> progress, CancellationToken ct)
    {
        int n = ShadowCount() - 1, done = 0;
        for (int i = 0; i < n && !ct.IsCancellationRequested; i++)
        {
            progress($"удаление точки {i + 1} из {n}…");
            var (code, _) = Shell.Capture("vssadmin.exe", $"delete shadows /for={SystemDrive.TrimEnd('\\')} /oldest /quiet", 300_000, oem: true);
            if (code != 0) break;
            done++;
        }
        return n <= 0 ? "нечего удалять" : $"удалено точек: {done} из {n}, самая новая оставлена";
    }

    // ── Конфиденциальность
    public static string FlushDns(Action<string> progress, CancellationToken ct)
    {
        var (code, output) = Shell.Capture("ipconfig.exe", "/flushdns", 30_000, oem: true);
        return Done(code, output);
    }

    public static string ClearClipboard(Action<string> progress, CancellationToken ct)
    {
        const string ps = "[Windows.ApplicationModel.DataTransfer.Clipboard,Windows.ApplicationModel.DataTransfer,ContentType=WindowsRuntime] | Out-Null; " +
                          "[Windows.ApplicationModel.DataTransfer.Clipboard]::ClearHistory() | Out-Null";
        var (code, output) = Shell.Capture("powershell.exe", $"-NoProfile -NonInteractive -Command \"{ps}\"", 60_000);
        return Done(code, output);
    }

    // ── pnpm: только штатной командой, чтобы не сломать жёсткие ссылки в node_modules
    private static bool OnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Any(d => { try { return File.Exists(Path.Combine(d.Trim(), name)); } catch { return false; } });

    public static (long, int) PnpmStore()
    {
        var store = J(Local, "pnpm", "store");
        return Directory.Exists(store) && (OnPath("pnpm.cmd") || OnPath("pnpm.exe")) ? (Walk.Size(store), 1) : (0, 0);
    }

    public static string PnpmPrune(Action<string> progress, CancellationToken ct)
    {
        progress("pnpm store prune…");
        var (code, output) = Shell.Capture("cmd.exe", "/c pnpm store prune", 600_000);
        return Done(code, output);
    }

    // ── Библиотеки Steam: shadercache в каждой (папки вне разрешённых корней отсеет Safety)
    public static IEnumerable<string> SteamShaderCaches()
    {
        var roots = new List<string> { J(ProgramFilesX86, "Steam") };
        try { if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string sp) roots.Add(Path.GetFullPath(sp)); } catch { }
        var res = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            res.Add(J(r, "steamapps", "shadercache"));
            try
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(J(r, "steamapps", "libraryfolders.vdf")), "\"path\"\\s+\"([^\"]+)\""))
                    res.Add(J(m.Groups[1].Value.Replace("\\\\", "\\"), "steamapps", "shadercache"));
            }
            catch { }
        }
        return res;
    }

    // ── Остатки удалённых программ
    private static readonly HashSet<string> LeftoverSkip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Packages", "Programs", "Temp", "Comms", "ConnectedDevicesPlatform", "D3DSCache", "CrashDumps", "PeerDistRepub",
        "VirtualStore", "Publishers", "Diagnostics", "IsolatedStorage", "SquirrelTemp", "Application Data", "History", "Temporary Internet Files",
        "Microsoft_Corporation", "PlaceholderTileLogoFolder", "Package Cache", "PackageStaging", "ToastNotificationManagerCompat",
        "pip", "npm", "npm-cache", "Yarn", "NuGet", "go-build", "pnpm", "pnpm-cache", "pnpm-state", "JetBrains", "Unity", "fontconfig",
        "NVIDIA", "NVIDIA Corporation", "AMD", "Intel", "Sun", "Oracle", "Adobe", "Apple", "Apple Computer", "Mozilla", "Google", "Metla",
        "GitHub", "CEF", "Steam", "Squirrel", "ElevatedDiagnostics", "IconCache", "Downloaded Installations", "Low", "LocalLow",
    };

    private static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Нормализованные имена всего установленного и запущенного.</summary>
    private static List<string> KnownNames()
    {
        var known = new HashSet<string>();
        void Add(string? s) { if (!string.IsNullOrWhiteSpace(s)) { var n = Norm(s); if (n.Length >= 3) known.Add(n); } }
        void Leaf(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            try
            {
                p = p.Trim();
                if (p.StartsWith('"')) { var q = p.IndexOf('"', 1); p = q > 0 ? p[1..q] : p.Trim('"'); }
                else { var exe = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); if (exe > 0) p = p[..(exe + 4)]; }
                p = Regex.Replace(p, @",\s*-?\d+$", ""); // DisplayIcon: «app.exe,0»
                // и папка программы, и папка производителя над ней
                var dir = Path.HasExtension(p) ? Path.GetDirectoryName(p) : p;
                Add(Path.GetFileName(dir?.TrimEnd('\\')));
                Add(Path.GetFileName(Path.GetDirectoryName(dir?.TrimEnd('\\') ?? "")));
            }
            catch { }
        }
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                try
                {
                    using var root = hive.OpenSubKey(path);
                    if (root == null) continue;
                    foreach (var sub in root.GetSubKeyNames())
                        try
                        {
                            using var k = root.OpenSubKey(sub);
                            Add(sub);
                            Add(k?.GetValue("DisplayName") as string);
                            Add(k?.GetValue("Publisher") as string);
                            Leaf(k?.GetValue("InstallLocation") as string);
                            Leaf(k?.GetValue("DisplayIcon") as string);
                            Leaf(k?.GetValue("UninstallString") as string);
                        }
                        catch { }
                }
                catch { }
        foreach (var dir in new[] { ProgramFiles, ProgramFilesX86, ProgramData, J(Local, "Programs"), J(Local, "Packages") })
            try { foreach (var d in Directory.EnumerateDirectories(dir, "*", Walk.Shallow)) Add(Path.GetFileName(d)); } catch { }
        // установленные игры Steam (их нет в списке «Установленные программы»)
        foreach (var sc in SteamShaderCaches())
            try { foreach (var d in Directory.EnumerateDirectories(J(Path.GetDirectoryName(sc)!, "common"), "*", Walk.Shallow)) Add(Path.GetFileName(d)); } catch { }
        foreach (var p in Process.GetProcesses())
            using (p) { try { Add(p.ProcessName); } catch { } }
        return known.ToList();
    }

    // Похоже на сохранения игр (в т.ч. GameMaker: file0…file9) — такие папки не предлагаем
    private static readonly Regex SaveLike = new(@"sav|slot|profile|world|backup|wallet|keystore|keychain|\.ssh|gnupg|tdata|Login Data|Cookies|Local Storage|IndexedDB|^file\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Папку оставить: менялась после границы, похожа на сохранения, слишком большая для проверки
    /// или меньше 1 МБ (мелочь не стоит риска: так обычно и выглядят сохранения и настройки).
    /// </summary>
    private static bool Keep(string dir, DateTime border)
    {
        int n = 0;
        long size = 0;
        if (SaveLike.IsMatch(Path.GetFileName(dir))) return true;
        try { if (Walk.Touched(new DirectoryInfo(dir)) > border) return true; } catch { return true; }
        foreach (var f in Walk.Files(dir))
        {
            if (++n > 20000) return true;
            try
            {
                if (Walk.Touched(f) > border || SaveLike.IsMatch(f.Name) || SaveLike.IsMatch(f.DirectoryName![dir.Length..])) return true;
                size += f.Length;
            }
            catch { }
        }
        return size < (1L << 20);
    }

    /// <summary>
    /// Папки в AppData, чьих владельцев нет среди установленных и запущенных программ и которые не менялись 30 дней.
    /// Program Files и ProgramData не проверяются: они под защитой Safety. LocalLow — тоже: там сохранения Unity-игр.
    /// </summary>
    public static IEnumerable<string> FindLeftovers()
    {
        List<string>? known = null;
        var border = DateTime.Now.AddDays(-30);
        foreach (var baseDir in new[] { Roaming, Local })
        {
            string[] dirs;
            try { dirs = Directory.GetDirectories(baseDir, "*", Walk.Shallow); } catch { continue; }
            foreach (var d in dirs)
            {
                var name = Path.GetFileName(d);
                var n = Norm(name);
                if (n.Length < 3 || name.StartsWith('.') || LeftoverSkip.Contains(name)) continue;
                known ??= KnownNames();
                if (known.Any(k => k.Contains(n) || (k.Length >= 4 && n.Contains(k)))) continue;
                if (Safety.IsProtected(d) || !Safety.CleanAllowed(d) || Exclusions.Covers(d)) continue;
                if (Keep(d, border)) continue;
                yield return d;
            }
        }
    }

    /// <summary>Остатки — только в корзину и по одной папке, чтобы сбой одной не отменял остальные.</summary>
    public static Cleaner.Result RecycleLeftovers(CleanItem c, CancellationToken ct)
    {
        long found = 0, removed = 0, lockedBytes = 0;
        int files = 0, locked = 0;
        foreach (var root in c.Roots)
        {
            if (ct.IsCancellationRequested) break;
            if (!Safety.CleanAllowed(root) || Safety.IsProtected(root) || Exclusions.Covers(root)) continue;
            long size = Walk.Size(root);
            found += size;
            files++;
            if (Native.SendToRecycleBin(new[] { root }) && !Directory.Exists(root)) removed += size;
            else { locked++; lockedBytes += size; }
        }
        return new Cleaner.Result(found, files, removed, locked, lockedBytes, 0, removed > 0 ? "перемещено в корзину" : "");
    }
}
