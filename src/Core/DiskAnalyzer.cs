namespace Metla.Core;

public sealed class DirNode
{
    public string Name = "";
    public string Path = "";
    public long Size;
    public long Own;
    public long Files;
    public DirNode? Parent;
    public List<DirNode> Children = new();
    public bool Protected;
    public bool InJunk;
    public bool InDownloads;
}

public sealed record Finding(string Title, string Hint, List<(long size, string path)> Items, long Total);

public sealed class AnalysisResult
{
    public DirNode Root = new();
    public List<(long size, string path)> Biggest = new();
    public List<(string ext, long size, long count)> Types = new();
    public List<Finding> Findings = new();
    public List<(long size, string path)> OldFiles = new();
    public List<string> EmptyDirs = new();
    public Dictionary<string, DirNode> JunkNodes = new(StringComparer.OrdinalIgnoreCase);
    public long FileCount;
    public TimeSpan Elapsed;
    public bool Stopped;
}

/// <summary>Держит N самых крупных элементов.</summary>
internal sealed class TopN
{
    private readonly int _n;
    private readonly PriorityQueue<string, long> _q = new();
    public long Total;
    public TopN(int n) => _n = n;

    public void Add(long size, string item)
    {
        Total += size;
        if (_q.Count < _n) _q.Enqueue(item, size);
        else if (_q.TryPeek(out _, out var min) && size > min) _q.EnqueueDequeue(item, size);
    }

    public List<(long, string)> Sorted()
    {
        var copy = new PriorityQueue<string, long>(_q.UnorderedItems);
        var res = new List<(long, string)>();
        while (copy.TryDequeue(out var it, out var pr)) res.Add((pr, it));
        res.Reverse();
        return res;
    }
}

internal static class DiskAnalyzer
{
    private static readonly Dictionary<string, (string title, string hint)> JunkDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["node_modules"] = ("Папки node_modules", "восстанавливаются командой npm install"),
        ["__pycache__"] = ("Кэш Python (__pycache__)", "Python создаст его заново"),
        [".pytest_cache"] = ("Кэш pytest", "создаётся при запуске тестов"),
        [".mypy_cache"] = ("Кэш mypy", "создаётся при проверке типов"),
        [".next"] = ("Сборки Next.js", "пересобираются командой next build"),
        ["windows.old"] = ("Старая копия Windows", "удаляйте через «Очистку диска» Windows, раздел системных файлов"),
        ["$windows.~bt"] = ("Остатки обновления Windows", "удаляйте через «Очистку диска» Windows"),
    };

    private static readonly HashSet<string> TempExt = new(StringComparer.OrdinalIgnoreCase)
        { ".tmp", ".temp", ".dmp", ".chk", ".~tmp", ".crdownload" };
    private static readonly HashSet<string> InstallerExt = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".msi", ".iso", ".zip", ".rar", ".7z", ".img", ".apk" };
    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".ts" };

    private static readonly string[] ProtTrees = new[] { Dirs.Windows, Dirs.ProgramFiles, Dirs.ProgramFilesX86, Dirs.ProgramData }
        .Select(p => p.TrimEnd('\\').ToLowerInvariant()).ToArray();
    private static readonly string[] JunkSkip = new[] { Dirs.J(Dirs.Roaming, "npm"), Dirs.J(Dirs.Local, "Programs"),
        Dirs.ProgramFiles, Dirs.ProgramFilesX86, Dirs.ProgramData }.Select(p => p.TrimEnd('\\').ToLowerInvariant()).ToArray();

    public static AnalysisResult Run(string root, IProgress<(long files, string path)>? progress, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = new AnalysisResult();
        var rootNode = new DirNode { Name = root, Path = root };
        res.Root = rootNode;
        var nodes = new List<DirNode> { rootNode };
        var stack = new Stack<DirNode>();
        stack.Push(rootNode);
        var big = new TopN(300);
        var types = new Dictionary<string, (long size, long count)>(StringComparer.OrdinalIgnoreCase);
        var temp = new TopN(400);
        var logs = new TopN(300);
        var inst = new TopN(300);
        var video = new TopN(200);
        var old = new TopN(300);
        var yearAgo = DateTime.Now.AddDays(-365);
        var junk = new List<(string key, DirNode node)>();
        var monthAgo = DateTime.Now.AddDays(-30);
        long count = 0;
        var lastReport = DateTime.UtcNow;

        while (stack.Count > 0)
        {
            if (ct.IsCancellationRequested) { res.Stopped = true; break; }
            var node = stack.Pop();
            List<FileSystemInfo> items;
            try { items = new DirectoryInfo(node.Path).EnumerateFileSystemInfos("*", Walk.ShallowAll).ToList(); }
            catch { continue; }
            foreach (var it in items)
            {
                if (it is DirectoryInfo di)
                {
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        node.Files++; // ссылка на папку: не заходим внутрь, но папка не «пустая»
                        continue;
                    }
                    var child = new DirNode
                    {
                        Name = di.Name, Path = di.FullName, Parent = node,
                        Protected = node.Protected || ProtTrees.Contains(di.FullName.TrimEnd('\\').ToLowerInvariant()),
                        InJunk = node.InJunk, InDownloads = node.InDownloads,
                    };
                    var low = di.Name.ToLowerInvariant();
                    if (low is "downloads" or "загрузки") child.InDownloads = true;
                    if (JunkDirs.ContainsKey(low) && !child.InJunk && !child.Protected &&
                        !Safety.Under(di.FullName.ToLowerInvariant(), JunkSkip) &&
                        (low != "node_modules" || File.Exists(System.IO.Path.Combine(node.Path, "package.json"))))
                    {
                        child.InJunk = true;
                        junk.Add((low, child));
                    }
                    node.Children.Add(child);
                    nodes.Add(child);
                    stack.Push(child);
                    continue;
                }
                if (it is not FileInfo f) continue;
                long size;
                try { size = f.Length; } catch { continue; }
                node.Own += size;
                node.Files++;
                count++;
                var ext = f.Extension;
                types[ext] = types.TryGetValue(ext, out var t) ? (t.size + size, t.count + 1) : (size, 1);
                big.Add(size, f.FullName);
                if (!node.Protected && !node.InJunk)
                {
                    if (TempExt.Contains(ext)) temp.Add(size, f.FullName);
                    else if (ext.Equals(".log", StringComparison.OrdinalIgnoreCase) && size > 10L << 20) logs.Add(size, f.FullName);
                    else if (node.InDownloads && InstallerExt.Contains(ext) && SafeTime(f) < monthAgo) inst.Add(size, f.FullName);
                    else if (VideoExt.Contains(ext) && size > 500L << 20) video.Add(size, f.FullName);
                    if (size > 50L << 20 && SafeTime(f) < yearAgo) old.Add(size, f.FullName);
                }
                if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 120)
                {
                    lastReport = DateTime.UtcNow;
                    progress?.Report((count, node.Path));
                }
            }
        }

        foreach (var n in nodes) n.Size = n.Own;
        for (int i = nodes.Count - 1; i > 0; i--)
        {
            var n = nodes[i];
            n.Parent!.Size += n.Size;
            n.Parent.Files += n.Files;
        }
        foreach (var n in nodes) n.Children.Sort((a, b) => b.Size.CompareTo(a.Size));

        res.Biggest = big.Sorted();
        res.OldFiles = old.Sorted();
        // пустые папки: в поддереве нет ни одного файла; показываем только самую верхнюю такую папку
        var appData = Path.Combine(Dirs.User, "AppData").ToLowerInvariant();
        foreach (var n in nodes)
        {
            if (res.EmptyDirs.Count >= 3000) break;
            if (n.Parent == null || n.Files != 0 || n.Protected || n.Parent.Files == 0) continue;
            var low = n.Path.ToLowerInvariant();
            if (low.StartsWith(appData + "\\") || Safety.IsProtected(n.Path)) continue;
            res.EmptyDirs.Add(n.Path);
        }
        res.Types = types.Select(kv => (kv.Key, kv.Value.size, kv.Value.count)).OrderByDescending(x => x.size).Take(150).ToList();
        foreach (var g in junk.GroupBy(x => JunkDirs[x.key].title))
        {
            var items = g.Select(x => (x.node.Size, x.node.Path)).OrderByDescending(x => x.Size).ToList();
            res.Findings.Add(new Finding(g.Key, JunkDirs[g.First().key].hint, items, items.Sum(x => x.Size)));
            foreach (var x in g) res.JunkNodes[x.node.Path] = x.node;
        }
        void AddFinding(string title, string hint, TopN top)
        {
            if (top.Total > 0) res.Findings.Add(new Finding(title, hint, top.Sorted(), top.Total));
        }
        AddFinding("Временные файлы", ".tmp, .dmp, недокачанные .crdownload", temp);
        AddFinding("Большие логи", "файлы .log больше 10 МБ", logs);
        AddFinding("Старые установщики в «Загрузках»", "архивы и установщики старше месяца", inst);
        AddFinding("Большие видео", "больше 500 МБ — посмотрите, нужны ли", video);
        res.Findings = res.Findings.Where(f => f.Total >= 1L << 20).OrderByDescending(f => f.Total).ToList();
        res.FileCount = count;
        res.Elapsed = sw.Elapsed;
        return res;
    }

    private static DateTime SafeTime(FileInfo f)
    {
        try { return f.LastWriteTime; } catch { return DateTime.MaxValue; }
    }

    // ── Категории типов файлов для диаграммы
    private static readonly (string cat, string[] ext)[] Cats =
    {
        ("Видео", new[] { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".ts", ".m4v", ".mpg", ".mpeg", ".3gp" }),
        ("Изображения", new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".raw", ".cr2", ".nef", ".psd", ".svg", ".ico" }),
        ("Музыка", new[] { ".mp3", ".flac", ".wav", ".ogg", ".m4a", ".aac", ".wma", ".opus" }),
        ("Документы", new[] { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".odt", ".rtf", ".djvu", ".epub", ".fb2", ".csv" }),
        ("Архивы и образы", new[] { ".zip", ".rar", ".7z", ".tar", ".gz", ".iso", ".img", ".vhd", ".vhdx", ".cab", ".wim", ".esd" }),
        ("Программы", new[] { ".exe", ".dll", ".msi", ".sys", ".pak", ".apk", ".jar", ".so", ".node" }),
    };

    public static string Category(string ext)
    {
        foreach (var (cat, exts) in Cats)
            if (exts.Contains(ext, StringComparer.OrdinalIgnoreCase)) return cat;
        return "Прочее";
    }

    /// <summary>Размер по категориям (по убыванию); всё, что не попало в топ типов, — «Прочее».</summary>
    public static List<(string cat, long size)> Categories(AnalysisResult r)
    {
        var d = r.Types.GroupBy(t => Category(t.ext)).ToDictionary(g => g.Key, g => g.Sum(t => t.size));
        long rest = r.Root.Size - d.Values.Sum();
        if (rest > 0) d["Прочее"] = d.GetValueOrDefault("Прочее") + rest;
        return d.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, kv.Value)).ToList();
    }

    // ── Squarified treemap (Bruls, Huizing, van Wijk): sizes — по убыванию, результат — прямоугольник на каждый индекс
    public static List<(int index, System.Windows.Rect rect)> Squarify(IReadOnlyList<double> sizes, System.Windows.Rect bounds)
    {
        var res = new List<(int, System.Windows.Rect)>();
        double total = sizes.Where(s => s > 0).Sum();
        if (total <= 0 || bounds.Width <= 1 || bounds.Height <= 1) return res;
        double scale = bounds.Width * bounds.Height / total;
        var areas = sizes.Select(s => Math.Max(0, s) * scale).ToList();
        int i = 0;
        var rect = bounds;
        while (i < areas.Count && areas[i] > 0)
        {
            double side = Math.Min(rect.Width, rect.Height);
            if (side <= 0) break;
            int j = i;
            double sum = 0, worst = double.MaxValue;
            while (j < areas.Count && areas[j] > 0)
            {
                double s2 = sum + areas[j];
                // худшее соотношение сторон в полосе: первый элемент самый большой, последний — самый маленький
                double w = Math.Max(side * side * areas[i] / (s2 * s2), s2 * s2 / (side * side * areas[j]));
                if (w > worst) break;
                worst = w; sum = s2; j++;
            }
            double thick = sum / side, off = 0;
            bool vertical = rect.Width >= rect.Height; // полоса вдоль короткой стороны
            for (int k = i; k < j; k++)
            {
                double len = areas[k] / thick;
                res.Add((k, vertical ? new System.Windows.Rect(rect.X, rect.Y + off, thick, len) : new System.Windows.Rect(rect.X + off, rect.Y, len, thick)));
                off += len;
            }
            rect = vertical ? new System.Windows.Rect(rect.X + thick, rect.Y, Math.Max(0, rect.Width - thick), rect.Height)
                            : new System.Windows.Rect(rect.X, rect.Y + thick, rect.Width, Math.Max(0, rect.Height - thick));
            i = j;
        }
        return res;
    }
}
