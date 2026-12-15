using static Metla.Core.Dirs;

namespace Metla.Core;

/// <summary>Одна категория мусора: только то, что программы пересоздают сами.</summary>
public sealed class CleanItem : Observable
{
    public string Id { get; init; } = "";
    private string _group = "", _name = "", _note = "";
    public string Group { get => Loc.T(_group); init => _group = value; }
    public string Name { get => Loc.T(_name); init => _name = value; }
    public string Note { get => Loc.T(_note); init => _note = value; }
    public string[] Paths { get; init; } = Array.Empty<string>();
    public bool NeedsAdmin { get; init; }
    public bool DefaultOn { get; internal set; }
    public double MinAgeHours { get; init; } = 1;

    private bool _on;
    public bool On { get => _on; set { if (Set(ref _on, value)) OnChanged?.Invoke(); } }

    private long _found;
    public long Found { get => _found; set { if (Set(ref _found, value)) { Raise(nameof(SizeText)); Raise(nameof(HasSomething)); } } }

    private int _files;
    public int Files { get => _files; set { if (Set(ref _files, value)) { Raise(nameof(FilesText)); Raise(nameof(HasSomething)); Raise(nameof(SizeText)); } } }
    public string FilesText => Files > 0 ? Fmt.Count(Files) : "";

    private string _status = "";
    public string Status { get => _status; set => Set(ref _status, value); }

    private bool _scanned;
    public bool Scanned { get => _scanned; set { if (Set(ref _scanned, value)) Raise(nameof(SizeText)); } }

    // действие без известного размера (DISM, DNS…) показываем прочерком, а не «пусто»
    public string SizeText => !Scanned ? "…" : Found > 0 ? Fmt.Size(Found) : HasSomething ? "—" : Loc.T("пусто");
    public bool HasSomething => Found > 0 || IsAction && (Measure == null || Files > 0);

    private string _why = "", _warn = "";
    /// <summary>Почему это безопасно — подсказка у строки.</summary>
    public string Why { get => Loc.T(_why.Length > 0 ? _why : DefaultWhy(_group)); init => _why = value; }
    /// <summary>Предупреждение, которое показывается в подтверждении очистки.</summary>
    public string Warn { get => Loc.T(_warn); init => _warn = value; }
    /// <summary>Действие вместо удаления файлов: оценка (байты, штуки) и запуск (прогресс → итог).</summary>
    internal Func<(long bytes, int count)>? Measure { get; init; }
    internal Func<Action<string>, CancellationToken, string>? Run { get; init; }
    public bool IsAction => Run != null;
    public string Tip => string.Join("\n\n", new[] { Why, Warn, IsAction ? "" : RootsTip }.Where(s => s.Length > 0));

    private static string DefaultWhy(string group) => group switch
    {
        "Браузеры" => "Удаляется только кэш: пароли, история, cookies, вкладки и данные сайтов не затрагиваются.",
        "Игры и видеокарта" => "Кэш шейдеров, веб-кэш и журналы создаются заново; сохранения и миры не затрагиваются.",
        "Программы" => "Кэш и журналы программ: переписка, настройки и документы не затрагиваются.",
        "Для разработчиков" => "Пакеты скачаются заново при следующей сборке; проекты не затрагиваются.",
        _ => "Windows и программы создают эти файлы заново; занятые файлы пропускаются.",
    };
    public string AdminHint => NeedsAdmin && !Safety.IsAdmin ? Loc.T("нужны права администратора") : "";

    internal Action? OnChanged;

    /// <summary>Реальные папки категории после разворачивания шаблонов и устранения пересечений.</summary>
    private List<string> _roots = new();
    public List<string> Roots { get => _roots; internal set { _roots = value; Raise(nameof(RootsTip)); Raise(nameof(Tip)); } }
    public string RootsTip => Roots.Count == 0 ? Loc.T("папок не найдено") : string.Join("\n", Roots.Take(12)) + (Roots.Count > 12 ? $"\n…и ещё {Roots.Count - 12}" : "");
}

internal static class Cleaner
{
    // Только кэши профиля: cookies, история, пароли, сессии, IndexedDB и Local Storage сюда не входят
    private static readonly string[] ProfileCaches =
        { "Cache", "Code Cache", "GPUCache", "Service Worker\\CacheStorage", "Service Worker\\ScriptCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache" };

    /// <summary>Chromium-браузер: root — папка User Data (профили — её подпапки; у Opera кэш лежит и прямо в root).</summary>
    private static CleanItem Browser(string id, string name, string root) => new()
    {
        Id = id, Group = "Браузеры", Name = name, Note = "Cache, Code Cache, GPUCache, кэш шейдеров, отчёты о сбоях", On = true,
        Paths = ProfileCaches.SelectMany(d => new[] { J(root, "*", d), J(root, d) })
            .Concat(new[] { J(root, "GrShaderCache"), J(root, "ShaderCache"), J(root, "GraphiteDawnCache"), J(root, "Crashpad", "reports") }).ToArray(),
    };

    private static string[] WebCaches(params string[] roots) =>
        roots.SelectMany(r => new[] { J(r, "Cache"), J(r, "Code Cache"), J(r, "GPUCache"), J(r, "Service Worker", "CacheStorage") }).ToArray();

    // Electron-приложения кладут кэш Chromium в одни и те же подпапки — находим их автоматически
    private static readonly string[] ElectronCacheDirs = { "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnWebGPUCache", "Crashpad\\reports" };

    private static string[] ElectronPatterns()
    {
        var list = new List<string>();
        foreach (var baseDir in new[] { Roaming, Local })
            foreach (var d in ElectronCacheDirs)
                list.Add(J(baseDir, "*", d));
        return list.ToArray();
    }

    public static List<CleanItem> Categories()
    {
        var list = AllCategories();
        foreach (var c in list) c.DefaultOn = c.On;
        return list;
    }

    private static List<CleanItem> AllCategories() => new()
    {
        new() { Id = "utemp", Group = "Windows", Name = "Временные файлы", Note = "%TEMP%, файлы старше 24 ч",
                Paths = new[] { J(Local, "Temp") }, On = true, MinAgeHours = 24 },
        new() { Id = "wtemp", Group = "Windows", Name = "Временные файлы Windows", Note = "папка Windows\\Temp",
                Paths = new[] { J(Windows, "Temp") }, On = true, NeedsAdmin = true, MinAgeHours = 24 },
        new() { Id = "wupd", Group = "Windows", Name = "Загруженные обновления", Note = "SoftwareDistribution\\Download",
                Why = "Уже установленные пакеты обновлений. Файлы, занятые службой обновления, пропускаются; нужное Windows скачает снова.",
                Paths = new[] { J(Windows, "SoftwareDistribution", "Download") }, On = true, NeedsAdmin = true, MinAgeHours = 24 },
        new() { Id = "dlopt", Group = "Windows", Name = "Кэш оптимизации доставки", Note = "DeliveryOptimization\\Cache",
                Why = "Копии обновлений для раздачи другим компьютерам. Сама Windows от них не зависит.",
                Paths = new[] { J(Windows, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
                                J(Windows, "SoftwareDistribution", "DeliveryOptimization") },
                On = true, NeedsAdmin = true },
        new() { Id = "wer", Group = "Windows", Name = "Отчёты об ошибках", Note = "WER: ReportArchive, ReportQueue",
                Paths = new[] { J(ProgramData, "Microsoft", "Windows", "WER", "ReportArchive"), J(ProgramData, "Microsoft", "Windows", "WER", "ReportQueue"),
                                J(ProgramData, "Microsoft", "Windows", "WER", "Temp"), J(Local, "Microsoft", "Windows", "WER") }, On = true },
        new() { Id = "dumps", Group = "Windows", Name = "Дампы памяти", Note = "CrashDumps, Minidump",
                Paths = new[] { J(Local, "CrashDumps"), J(Windows, "Minidump") }, On = true },
        new() { Id = "thumbs", Group = "Windows", Name = "Кэш эскизов", Note = "thumbcache_*.db, iconcache_*.db",
                Why = "Проводник заново создаст эскизы и значки. Занятые им файлы удалятся после перезагрузки или перезапуска Проводника.",
                Paths = new[] { J(Local, "Microsoft", "Windows", "Explorer", "thumbcache_*.db"), J(Local, "Microsoft", "Windows", "Explorer", "iconcache_*.db") }, On = true },
        new() { Id = "fontcache", Group = "Windows", Name = "Кэш шрифтов", Note = "служба FontCache — занятые файлы удалятся при перезагрузке",
                Why = "Служба кэша шрифтов пересоздаёт его при запуске. Сами шрифты не затрагиваются.",
                Paths = new[] { J(Windows, "ServiceProfiles", "LocalService", "AppData", "Local", "FontCache", "*.dat") }, On = false, NeedsAdmin = true, MinAgeHours = 24 },
        new() { Id = "inet", Group = "Windows", Name = "INetCache", Note = "INetCache",
                Paths = new[] { J(Local, "Microsoft", "Windows", "INetCache") }, On = true },
        new() { Id = "memdump", Group = "Windows", Name = "Полный дамп памяти", Note = "MEMORY.DMP, LiveKernelReports — после синих экранов",
                Why = "Нужны только для разбора причин синего экрана.",
                Paths = new[] { J(Windows, "MEMORY.DMP"), J(Windows, "LiveKernelReports", "*.dmp"), J(Windows, "LiveKernelReports", "*", "*.dmp") },
                On = true, NeedsAdmin = true },
        new() { Id = "wlogs", Group = "Windows", Name = "Журналы Windows", Note = "Logs\\CBS, Logs\\DISM, Panther — старше 7 дней",
                Paths = new[] { J(Windows, "Logs", "CBS"), J(Windows, "Logs", "DISM"), J(Windows, "Logs", "MoSetup"), J(Windows, "Panther") },
                On = true, NeedsAdmin = true, MinAgeHours = 24 * 7 },
        new() { Id = "store", Group = "Windows", Name = "Временные файлы приложений Магазина", Note = "Packages\\*\\AC\\Temp, AC\\INetCache, TempState",
                Paths = new[] { J(Local, "Packages", "*", "AC", "Temp"), J(Local, "Packages", "*", "AC", "INetCache"), J(Local, "Packages", "*", "TempState") },
                On = true, MinAgeHours = 24 },
        new() { Id = "drivers", Group = "Windows", Name = "Распакованные установщики драйверов", Note = "C:\\AMD, C:\\NVIDIA — остаются после установки драйверов",
                Paths = new[] { J(SystemDrive, "AMD", "*"), J(SystemDrive, "NVIDIA", "*") }, On = true, MinAgeHours = 24 },
        new() { Id = "nvdl", Group = "Windows", Name = "Загрузки драйверов NVIDIA", Note = "ProgramData\\NVIDIA Corporation\\Downloader",
                Paths = new[] { J(ProgramData, "NVIDIA Corporation", "Downloader") }, On = true, NeedsAdmin = true, MinAgeHours = 24 },
        new() { Id = "patchcache", Group = "Windows", Name = "Кэш исправлений установщика", Note = "Windows\\Installer\\$PatchCache$ — понадобится только для отката патчей",
                Why = "Только $PatchCache$ — резервные копии файлов для отката патчей MSI. Сами установленные пакеты (*.msi, *.msp) не трогаются.",
                Paths = new[] { J(Windows, "Installer", "$PatchCache$") }, On = false, NeedsAdmin = true, MinAgeHours = 24 * 30 },
        new() { Id = "prefetch", Group = "Windows", Name = "Prefetch", Note = "Windows\\Prefetch — первый запуск программ станет чуть медленнее",
                Why = "Windows заново соберёт данные предзагрузки за несколько дней. Обычно чистить не нужно: места почти не занимает.",
                Paths = new[] { J(Windows, "Prefetch") }, On = false, NeedsAdmin = true, MinAgeHours = 24 * 7 },
        new() { Id = "recycle", Group = "Windows", Name = "Корзина", Note = "очищается безвозвратно",
                Why = "Файлы из корзины удаляются навсегда — проверьте её перед очисткой.",
                Paths = Array.Empty<string>(), On = false, MinAgeHours = 0 },

        // ── Обслуживание Windows: штатные утилиты, только по явному выбору
        new() { Id = "dism", Group = "Обслуживание Windows", Name = "Хранилище компонентов (WinSxS)", Note = "DISM /StartComponentCleanup — долго",
                Why = "Штатная команда Windows убирает заменённые версии системных компонентов. Удалить установленные обновления после неё будет нельзя.",
                Run = DeepClean.ComponentCleanup, NeedsAdmin = true, On = false },
        new() { Id = "oldwin", Group = "Обслуживание Windows", Name = "Предыдущая версия Windows", Note = "Windows.old, $Windows.~BT, $Windows.~WS",
                Why = "Удаляется штатной «Очисткой диска» Windows.",
                Warn = "Вернуться к предыдущей версии Windows станет невозможно.",
                Measure = DeepClean.OldWindowsSize, Run = DeepClean.RemoveOldWindows, NeedsAdmin = true, On = false },
        new() { Id = "hiber", Group = "Обслуживание Windows", Name = "Файл гибернации", Note = "powercfg -h off — освобождает hiberfil.sys",
                Why = "Отключает гибернацию штатной командой; включить обратно: powercfg -h on.",
                Warn = "Перестанут работать гибернация и быстрый запуск Windows.",
                Measure = DeepClean.HiberSize, Run = DeepClean.HibernateOff, NeedsAdmin = true, On = false },
        new() { Id = "vss", Group = "Обслуживание Windows", Name = "Старые точки восстановления", Note = "все, кроме самой новой",
                Why = "Самая новая точка восстановления остаётся.",
                Warn = "Откатить систему к более ранним точкам будет нельзя.",
                Measure = DeepClean.OldRestorePoints, Run = DeepClean.DeleteOldRestorePoints, NeedsAdmin = true, On = false },

        Browser("chrome", "Google Chrome", J(Local, "Google", "Chrome", "User Data")),
        Browser("edge", "Microsoft Edge", J(Local, "Microsoft", "Edge", "User Data")),
        Browser("yandex", "Яндекс Браузер", J(Local, "Yandex", "YandexBrowser", "User Data")),
        Browser("brave", "Brave", J(Local, "BraveSoftware", "Brave-Browser", "User Data")),
        Browser("vivaldi", "Vivaldi", J(Local, "Vivaldi", "User Data")),
        Browser("opera", "Opera и Opera GX", J(Local, "Opera Software", "*")),
        new() { Id = "firefox", Group = "Браузеры", Name = "Firefox", Note = "cache2, startupCache, эскизы, отчёты о сбоях", On = true,
                Paths = new[] { J(Local, "Mozilla", "Firefox", "Profiles", "*", "cache2"), J(Local, "Mozilla", "Firefox", "Profiles", "*", "startupCache"),
                                J(Local, "Mozilla", "Firefox", "Profiles", "*", "thumbnails"), J(Roaming, "Mozilla", "Firefox", "Crash Reports", "submitted"),
                                J(Roaming, "Mozilla", "Firefox", "Crash Reports", "pending") } },

        new() { Id = "nvidia", Group = "Игры и видеокарта", Name = "Шейдеры NVIDIA", Note = "DXCache, GLCache, NV_Cache", On = true,
                Paths = new[] { J(Local, "NVIDIA", "DXCache"), J(Local, "NVIDIA", "GLCache"), J(Local, "NVIDIA Corporation", "NV_Cache"),
                                J(User, "AppData", "LocalLow", "NVIDIA", "PerDriverVersion", "DXCache"), J(ProgramData, "NVIDIA Corporation", "NV_Cache") } },
        new() { Id = "amd", Group = "Игры и видеокарта", Name = "Шейдеры AMD", Note = "DxCache, GLCache", On = true,
                Paths = new[] { J(Local, "AMD", "DxCache"), J(Local, "AMD", "GLCache"), J(Local, "AMD", "DxcCache"), J(Local, "AMD", "VkCache") } },
        new() { Id = "d3d", Group = "Игры и видеокарта", Name = "Шейдеры DirectX", Note = "D3DSCache", On = true,
                Paths = new[] { J(Local, "D3DSCache") } },
        new() { Id = "steam", Group = "Игры и видеокарта", Name = "Steam", Note = "htmlcache, httpcache, depotcache, shadercache, logs, dumps", On = true,
                Paths = new[] { J(Local, "Steam", "htmlcache"), J(ProgramFilesX86, "Steam", "logs"), J(ProgramFilesX86, "Steam", "dumps"),
                                J(ProgramFilesX86, "Steam", "appcache", "httpcache"), J(ProgramFilesX86, "Steam", "depotcache") } },
        new() { Id = "epic", Group = "Игры и видеокарта", Name = "Epic Games и Fortnite", Note = "webcache, Logs", On = true,
                Paths = new[] { J(Local, "EpicGamesLauncher", "Saved", "webcache*"), J(Local, "EpicGamesLauncher", "Saved", "Logs"), J(Local, "FortniteGame", "Saved", "Logs") } },
        new() { Id = "battlenet", Group = "Игры и видеокарта", Name = "Battle.net", Note = "Cache, BrowserCaches", On = true,
                Paths = new[] { J(Local, "Battle.net", "Cache"), J(Local, "Battle.net", "BrowserCaches"), J(ProgramData, "Blizzard Entertainment", "Battle.net", "Cache") } },
        new() { Id = "riot", Group = "Игры и видеокарта", Name = "Riot Client и VALORANT", Note = "Logs, HttpCache, Crashes", On = true,
                Paths = new[] { J(Local, "Riot Games", "*", "Logs"), J(Local, "Riot Games", "*", "HttpCache"), J(Local, "Riot Games", "*", "Crashes"),
                                J(Local, "VALORANT", "Saved", "Logs"), J(Local, "VALORANT", "Saved", "Crashes") } },
        new() { Id = "ea", Group = "Игры и видеокарта", Name = "EA app", Note = "BrowserCache, Logs", On = true,
                Paths = new[] { J(Local, "Electronic Arts", "EA Desktop", "CEF", "BrowserCache"), J(Local, "Electronic Arts", "EA Desktop", "Logs") } },
        new() { Id = "ubisoft", Group = "Игры и видеокарта", Name = "Ubisoft Connect", Note = "cache, logs", On = true,
                Paths = new[] { J(Local, "Ubisoft Game Launcher", "cache"), J(Local, "Ubisoft Game Launcher", "logs") } },
        new() { Id = "roblox", Group = "Игры и видеокарта", Name = "Roblox", Note = "logs", On = true,
                Paths = new[] { J(Local, "Roblox", "logs") } },
        new() { Id = "prism", Group = "Игры и видеокарта", Name = "Minecraft (лаунчеры)", Note = "cache, logs, crash-reports (миры не затрагиваются)", On = true,
                Paths = new[] { J(Roaming, "PrismLauncher", "cache"), J(Roaming, "PrismLauncher", "logs"),
                                J(Roaming, "PrismLauncher", "instances", "*", "minecraft", "logs"), J(Roaming, "PrismLauncher", "instances", "*", ".minecraft", "logs"),
                                J(Roaming, "PrismLauncher", "instances", "*", "minecraft", "crash-reports"), J(Roaming, "PrismLauncher", "instances", "*", ".minecraft", "crash-reports"),
                                J(Roaming, ".minecraft", "logs"), J(Roaming, ".minecraft", "crash-reports"), J(Roaming, ".minecraft", "webcache2") } },

        new() { Id = "discord", Group = "Программы", Name = "Discord", Note = "Cache, Code Cache, GPUCache", On = true,
                Paths = WebCaches(J(Roaming, "discord")) },
        new() { Id = "telegram", Group = "Программы", Name = "Telegram (медиа)", Note = "tdata\\user_data: cache, media_cache; закройте Telegram, переписка не удаляется",
                Why = "Удаляются только скачанные картинки и видео — Telegram загрузит их снова. Переписка и вход не затрагиваются.",
                On = false, Paths = new[] { J(Roaming, "Telegram Desktop", "tdata", "user_data", "cache"), J(Roaming, "Telegram Desktop", "tdata", "user_data", "media_cache") } },
        new() { Id = "teams", Group = "Программы", Name = "Microsoft Teams", Note = "Cache классического и нового Teams", On = true,
                Paths = WebCaches(J(Roaming, "Microsoft", "Teams"),
                                  J(Local, "Packages", "MSTeams_8wekyb3d8bbwe", "LocalCache", "Microsoft", "MSTeams", "EBWebView", "*")) },
        new() { Id = "slack", Group = "Программы", Name = "Slack", Note = "Cache, Code Cache, GPUCache, logs", On = true,
                Paths = WebCaches(J(Roaming, "Slack")).Append(J(Roaming, "Slack", "logs")).ToArray() },
        new() { Id = "webview", Group = "Программы", Name = "WhatsApp и другие (WebView2)", Note = "кэш встроенного браузера приложений", On = true,
                Paths = WebCaches(J(Local, "Packages", "*", "LocalCache", "EBWebView", "*"), J(Local, "*", "EBWebView", "*")) },
        new() { Id = "zoom", Group = "Программы", Name = "Zoom", Note = "logs, reports", On = true,
                Paths = new[] { J(Roaming, "Zoom", "logs"), J(Roaming, "Zoom", "reports") } },
        new() { Id = "vscode", Group = "Программы", Name = "VS Code", Note = "Cache, CachedData, CachedExtensionVSIXs", On = true,
                Paths = new[] { J(Roaming, "Code", "Cache"), J(Roaming, "Code", "CachedData"), J(Roaming, "Code", "Code Cache"), J(Roaming, "Code", "CachedExtensionVSIXs") } },
        new() { Id = "adobe", Group = "Программы", Name = "Adobe (кэш медиа)", Note = "Media Cache, Media Cache Files", On = true,
                Paths = new[] { J(Roaming, "Adobe", "Common", "Media Cache"), J(Roaming, "Adobe", "Common", "Media Cache Files") } },
        new() { Id = "obs", Group = "Программы", Name = "OBS Studio", Note = "logs, crashes", On = true,
                Paths = new[] { J(Roaming, "obs-studio", "logs"), J(Roaming, "obs-studio", "crashes") } },
        new() { Id = "java", Group = "Программы", Name = "Java", Note = "Deployment\\cache", On = true,
                Paths = new[] { J(User, "AppData", "LocalLow", "Sun", "Java", "Deployment", "cache") } },
        new() { Id = "electron", Group = "Программы", Name = "Другие приложения на Electron", Note = "кэш Chromium в папках приложений (найдено автоматически)",
                Paths = Array.Empty<string>(), On = true },

        // ── Для разработчиков: всё выключено по умолчанию
        new() { Id = "pip", Group = "Для разработчиков", Name = "pip", Note = "%LOCALAPPDATA%\\pip\\cache", On = false,
                Paths = new[] { J(Local, "pip", "cache") } },
        new() { Id = "npm", Group = "Для разработчиков", Name = "npm и yarn", Note = "npm-cache, Yarn\\Cache", On = false,
                Paths = new[] { J(Local, "npm-cache"), J(Roaming, "npm-cache"), J(Local, "Yarn", "Cache"), J(Local, "Yarn", "Berry", "cache") } },
        new() { Id = "pnpm", Group = "Для разработчиков", Name = "pnpm", Note = "pnpm store prune — только неиспользуемые пакеты",
                Why = "Очищается штатной командой pnpm: пакеты, на которые ссылаются проекты, остаются.",
                Measure = DeepClean.PnpmStore, Run = DeepClean.PnpmPrune, On = false },
        new() { Id = "nuget", Group = "Для разработчиков", Name = "NuGet (HTTP-кэш)", Note = "NuGet\\v3-cache, plugins-cache", On = false,
                Paths = new[] { J(Local, "NuGet", "v3-cache"), J(Local, "NuGet", "plugins-cache") } },
        new() { Id = "nugetpkgs", Group = "Для разработчиков", Name = "NuGet (все пакеты)", Note = "~\\.nuget\\packages — восстановятся при сборке",
                Why = "Все проекты скачают свои пакеты заново при следующей сборке. Без интернета собрать их будет нельзя.",
                Paths = new[] { J(User, ".nuget", "packages") }, On = false },
        new() { Id = "gradle", Group = "Для разработчиков", Name = "Gradle", Note = "~\\.gradle\\caches, журналы демона (дистрибутивы wrapper остаются)", On = false,
                Paths = new[] { J(User, ".gradle", "caches"), J(User, ".gradle", "daemon", "*", "*.log") } },
        new() { Id = "maven", Group = "Для разработчиков", Name = "Maven", Note = "~\\.m2\\repository — всё скачается заново",
                Why = "Все зависимости Maven скачаются заново; локально установленные (mvn install) артефакты придётся пересобрать.",
                Paths = new[] { J(User, ".m2", "repository") }, On = false },
        new() { Id = "cargo", Group = "Для разработчиков", Name = "Cargo", Note = "~\\.cargo\\registry\\cache", On = false,
                Paths = new[] { J(User, ".cargo", "registry", "cache") } },
        new() { Id = "go", Group = "Для разработчиков", Name = "Go (кэш сборки)", Note = "%LOCALAPPDATA%\\go-build — то же, что go clean -cache", On = false,
                Paths = new[] { J(Local, "go-build") } },
        new() { Id = "dotnet", Group = "Для разработчиков", Name = ".NET SDK", Note = "~\\.dotnet\\TelemetryStorageService", On = false,
                Paths = new[] { J(User, ".dotnet", "TelemetryStorageService") } },
        new() { Id = "jetbrains", Group = "Для разработчиков", Name = "JetBrains (кэш индексов)", Note = "IDE заново проиндексирует проекты", On = false,
                Paths = new[] { J(Local, "JetBrains", "*", "caches"), J(Local, "JetBrains", "*", "index"), J(Local, "JetBrains", "*", "log") } },
        new() { Id = "unity", Group = "Для разработчиков", Name = "Unity", Note = "Unity\\cache — пакеты скачаются снова", On = false,
                Paths = new[] { J(Local, "Unity", "cache") } },

        // ── Конфиденциальность: только по явному выбору
        new() { Id = "recent", Group = "Конфиденциальность", Name = "Недавние файлы и списки переходов", Note = "Recent, AutomaticDestinations, CustomDestinations",
                Why = "Удаляются только ярлыки «Недавние» — сами файлы остаются.",
                Warn = "Закреплённые пункты в списках переходов на панели задач тоже сбросятся.",
                Paths = new[] { J(Roaming, "Microsoft", "Windows", "Recent", "*.lnk"), J(Roaming, "Microsoft", "Windows", "Recent", "AutomaticDestinations"),
                                J(Roaming, "Microsoft", "Windows", "Recent", "CustomDestinations") }, On = false, MinAgeHours = 0 },
        new() { Id = "clipboard", Group = "Конфиденциальность", Name = "Журнал буфера обмена", Note = "Win+V; закреплённые элементы остаются",
                Why = "Очищается штатным вызовом Windows.", Run = DeepClean.ClearClipboard, On = false },
        new() { Id = "dns", Group = "Конфиденциальность", Name = "Кэш DNS", Note = "ipconfig /flushdns",
                Why = "Адреса сайтов будут заново запрошены у DNS-сервера.", Run = DeepClean.FlushDns, On = false },

        // ── Остатки программ: всегда последние, чтобы не забрать папки других категорий
        new() { Id = "leftovers", Group = "Остатки программ", Name = "Папки удалённых программ", Note = "проверьте список (двойной щелчок); удаляются в корзину",
                Why = "Папки в AppData, чьих программ нет среди установленных и запущенных и которые не менялись 30 дней. Перемещаются в корзину — их можно вернуть.",
                Warn = "Проверьте список остатков программ: ненужное добавьте в исключения.",
                Paths = Array.Empty<string>(), On = false, MinAgeHours = 0 },
    };

    // ── Пресеты
    private static readonly HashSet<string> QuickSet = new()
        { "utemp", "wer", "dumps", "thumbs", "inet", "store", "chrome", "edge", "yandex", "brave", "vivaldi", "opera", "firefox", "discord", "electron" };
    /// <summary>Только в «Максимальном»: долго, заметно влияет на работу или почти не даёт места.</summary>
    private static readonly HashSet<string> MaxOnly = new()
        { "dism", "prefetch", "patchcache", "fontcache", "pnpm", "gradle", "cargo", "go", "jetbrains", "unity" };
    /// <summary>Ни в один набор и ни в очистку по расписанию: только ручной выбор.</summary>
    private static readonly HashSet<string> NeverAuto = new()
        { "recycle", "telegram", "oldwin", "hiber", "vss", "leftovers", "recent", "clipboard", "maven", "nugetpkgs" };
    /// <summary>Необратимое: выбор не сохраняется между запусками.</summary>
    private static readonly HashSet<string> NoPersist = new() { "oldwin", "hiber", "vss", "leftovers" };

    /// <summary>quick — самое безопасное; normal — по умолчанию; deep — плюс игры и кэши разработчика; max — всё, кроме ручного; none — ничего.</summary>
    public static void ApplyPreset(IEnumerable<CleanItem> items, string preset)
    {
        foreach (var c in items)
            c.On = preset switch
            {
                "quick" => QuickSet.Contains(c.Id),
                "normal" => c.DefaultOn,
                "deep" => !NeverAuto.Contains(c.Id) && !MaxOnly.Contains(c.Id),
                "max" => !NeverAuto.Contains(c.Id),
                _ => false,
            };
    }

    public static void LoadSelection(IEnumerable<CleanItem> items)
    {
        foreach (var c in items)
            if (!NoPersist.Contains(c.Id) && AppSettings.Current.Clean.TryGetValue(c.Id, out var on)) c.On = on;
    }

    public static void SaveSelection(IEnumerable<CleanItem> items)
    {
        AppSettings.Current.Clean = items.ToDictionary(c => c.Id, c => c.On);
        AppSettings.Save();
    }

    /// <summary>Тихая очистка по расписанию: выбранные категории без ручных и без действий, только то, на что хватает прав.</summary>
    public static long AutoClean()
    {
        var items = Categories();
        LoadSelection(items);
        bool admin = Safety.IsAdmin;
        var targets = items.Where(c => c.On && !NeverAuto.Contains(c.Id) && !c.IsAction && (admin || !c.NeedsAdmin)).ToList();
        Plan(items);
        long total = 0;
        var parts = new List<(string, long)>();
        foreach (var c in targets)
        {
            var r = Process(c, true, CancellationToken.None);
            total += r.Removed;
            parts.Add((c.Name, r.Removed));
        }
        LogCleanup(total, parts, auto: true);
        return total;
    }

    /// <summary>Самые крупные файлы категории — для просмотра перед удалением.</summary>
    public static List<FileInfo> Preview(CleanItem c, int max = 500)
    {
        var minAge = TimeSpan.FromHours(c.MinAgeHours);
        var now = DateTime.Now;
        var top = new PriorityQueue<FileInfo, long>();
        foreach (var root in c.Roots)
            foreach (var f in Walk.Files(root))
            {
                try
                {
                    if (now - Walk.Touched(f) < minAge || Exclusions.Covers(f.FullName)) continue;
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

    /// <summary>Находит папки Chromium-кэша у Electron-приложений по файлу «Local State».</summary>
    private static IEnumerable<string> DiscoverElectron()
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Google", "Microsoft", "Yandex", "BraveSoftware", "Opera Software", "Mozilla" };
        foreach (var baseDir in new[] { Roaming, Local })
        {
            string[] apps;
            try { apps = Directory.GetDirectories(baseDir); } catch { continue; }
            foreach (var app in apps)
            {
                if (skip.Contains(Path.GetFileName(app))) continue;
                if (!File.Exists(Path.Combine(app, "Local State"))) continue;
                foreach (var d in ElectronCacheDirs)
                {
                    var p = Path.Combine(app, d);
                    if (Directory.Exists(p) && Safety.CleanAllowed(p)) yield return p;
                }
            }
        }
    }

    /// <summary>
    /// Разворачивает шаблоны всех категорий и убирает пересечения: каждая папка достаётся первой категории,
    /// в которую попадает, поэтому одни и те же файлы не считаются и не удаляются дважды.
    /// </summary>
    public static void Plan(IEnumerable<CleanItem> items)
    {
        var taken = new List<string>();
        bool Overlaps(string p)
        {
            foreach (var t in taken)
                if (p.Equals(t, StringComparison.OrdinalIgnoreCase) || p.StartsWith(t + "\\", StringComparison.OrdinalIgnoreCase)
                    || t.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        foreach (var c in items)
        {
            var roots = new List<string>();
            IEnumerable<string> candidates = c.Id switch
            {
                "electron" => DiscoverElectron(),
                "leftovers" => DeepClean.FindLeftovers(),
                "steam" => c.Paths.Concat(DeepClean.SteamShaderCaches()).SelectMany(Expand),
                _ => c.Paths.SelectMany(Expand),
            };
            foreach (var p in candidates)
            {
                var full = Path.GetFullPath(p).TrimEnd('\\');
                if (Overlaps(full) || Exclusions.Covers(full)) continue;
                taken.Add(full);
                roots.Add(full);
            }
            c.Roots = roots;
        }
    }

    /// <summary>Разворачивает шаблоны вида ...\User Data\*\Cache в реальные существующие папки.</summary>
    public static IEnumerable<string> Expand(string pattern)
    {
        if (!pattern.Contains('*') && !pattern.Contains('?'))
        {
            if ((Directory.Exists(pattern) || File.Exists(pattern)) && Safety.CleanAllowed(pattern)) yield return pattern;
            yield break;
        }
        var parts = pattern.Split('\\');
        IEnumerable<string> cur = new[] { parts[0] + "\\" };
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
                        next.AddRange(last ? Directory.EnumerateFileSystemEntries(c, part, Walk.Shallow)
                                           : Directory.EnumerateDirectories(c, part, Walk.Shallow));
                    }
                    catch { }
                }
                else next.Add(Path.Combine(c, part));
            }
            cur = next;
        }
        foreach (var p in cur)
            if ((Directory.Exists(p) || File.Exists(p)) && Safety.CleanAllowed(p)) yield return p;
    }

    /// <summary>Считает (и при delete=true удаляет) содержимое категории.</summary>
    public sealed record Result(long Found, int Files, long Removed, int Locked, long LockedBytes, int Scheduled, string Note = "");

    /// <summary>
    /// Считает (delete=false) или удаляет (delete=true) файлы категории по её плану Roots.
    /// Занятые файлы пропускаются; при scheduleLocked и правах администратора — удаляются при перезагрузке.
    /// </summary>
    public static Result Process(CleanItem c, bool delete, CancellationToken ct, bool scheduleLocked = false, Action<string>? progress = null)
    {
        if (c.Run != null)
        {
            var (bytes, count) = c.Measure?.Invoke() ?? (0, 0);
            if (!delete || c.Measure != null && bytes == 0 && count == 0) return new Result(bytes, count, 0, 0, 0, 0);
            if (c.NeedsAdmin && !Safety.IsAdmin) return new Result(bytes, count, 0, 0, 0, 0, "нужны права администратора");
            long free0 = FreeSpace();
            var note = c.Run(progress ?? (_ => { }), ct);
            return new Result(bytes, count, Math.Max(0, FreeSpace() - free0), 0, 0, 0, note);
        }
        if (c.Id == "leftovers" && delete) return DeepClean.RecycleLeftovers(c, ct);
        if (c.Id == "recycle")
        {
            var (size, items) = Native.RecycleBinInfo();
            if (delete && items > 0)
            {
                Native.EmptyRecycleBin();
                return new Result(size, (int)items, size - Native.RecycleBinInfo().size, 0, 0, 0);
            }
            return new Result(size, (int)items, 0, 0, 0, 0);
        }
        var minAge = TimeSpan.FromHours(c.MinAgeHours);
        var now = DateTime.Now;
        long found = 0, removed = 0, lockedBytes = 0;
        int files = 0, locked = 0, scheduled = 0;
        bool canSchedule = scheduleLocked && Safety.IsAdmin;
        foreach (var root in c.Roots)
        {
            if (!Safety.CleanAllowed(root)) continue; // повторная проверка прямо перед удалением
            foreach (var f in Walk.Files(root, ct))
            {
                if (ct.IsCancellationRequested) break;
                DateTime mt;
                long len;
                try { mt = Walk.Touched(f); len = f.Length; } catch { continue; }
                if (now - mt < minAge || Exclusions.Covers(f.FullName)) continue;
                found += len;
                files++;
                if (!delete) continue;
                try
                {
                    if ((f.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                        f.Attributes = FileAttributes.Normal;
                    f.Delete();
                    removed += len;
                }
                catch
                {
                    locked++;
                    lockedBytes += len;
                    if (canSchedule && Native.DeleteOnReboot(f.FullName)) scheduled++;
                }
            }
            if (delete && !Exclusions.Inside(root)) Walk.PruneEmpty(root, minAge);
        }
        var hint = c.Id == "thumbs" && locked > scheduled ? "часть файлов занята Проводником — перезапустите его или удалите при перезагрузке" : "";
        return new Result(found, files, removed, locked, lockedBytes, scheduled, hint);
    }

    private static long FreeSpace()
    {
        try { return new DriveInfo(SystemDrive).AvailableFreeSpace; } catch { return 0; }
    }

    /// <summary>Журнал очисток: %LOCALAPPDATA%\Metla\history.log</summary>
    private static string HistoryFile => Path.Combine(AppData, "history.log");

    public static void LogCleanup(long total, IEnumerable<(string name, long bytes)> parts, bool auto = false)
    {
        try
        {
            Directory.CreateDirectory(AppData);
            var details = (auto ? "[по расписанию] " : "") + string.Join("; ", parts.Where(p => p.bytes > 0).Select(p => $"{p.name}: {Fmt.Size(p.bytes)}"));
            File.AppendAllText(HistoryFile, $"{DateTime.Now:yyyy-MM-dd HH:mm}\t{total}\t{details}{Environment.NewLine}");
        }
        catch { }
    }

    public static (DateTime when, long bytes)? LastCleanup()
    {
        try
        {
            var last = File.ReadLines(HistoryFile).LastOrDefault(l => l.Trim().Length > 0);
            if (last == null) return null;
            var parts = last.Split('\t');
            if (parts.Length >= 2 && DateTime.TryParse(parts[0], out var d) && long.TryParse(parts[1], out var b)) return (d, b);
        }
        catch { }
        return null;
    }

    public sealed record HistoryEntry(DateTime When, long Bytes, string Details)
    {
        public string WhenText => When.ToString("dd.MM.yyyy HH:mm");
        public string SizeText => Fmt.Size(Bytes);
    }

    public static List<HistoryEntry> History()
    {
        var res = new List<HistoryEntry>();
        try
        {
            foreach (var line in File.ReadLines(HistoryFile))
            {
                var p = line.Split('\t');
                if (p.Length >= 2 && DateTime.TryParse(p[0], out var d) && long.TryParse(p[1], out var b))
                    res.Add(new HistoryEntry(d, b, p.Length > 2 ? p[2] : ""));
            }
        }
        catch { }
        res.Reverse();
        return res;
    }
}
