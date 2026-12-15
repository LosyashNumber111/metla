using System.Globalization;
using System.Security.Cryptography;

namespace Metla.Core;

/// <summary>Строка списка файлов: анализ диска, дубликаты, большие и старые файлы.</summary>
public sealed class FileRow : Observable
{
    public string Path { get; init; } = "";
    public long Size { get; set; }
    public DateTime Modified { get; init; }
    public bool IsDir { get; init; }
    public string Info { get; init; } = "";
    public double Percent { get; set; }
    public DirNode? Node { get; init; }
    public string Name => System.IO.Path.GetFileName(Path) is { Length: > 0 } n ? n : Path;
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string SizeText => Fmt.Size(Size);
    public string DateText => Fmt.Date(Modified);
    public string Icon => IsDir ? "▸" : "";
    public string PercentText => Percent < 0.1 ? "" : (Percent >= 10 ? Percent.ToString("0", CultureInfo.InvariantCulture)
        : Percent.ToString("0.0", CultureInfo.InvariantCulture).Replace(".", Loc.En ? "." : ",")) + "%";

    private bool _marked;
    public bool Marked { get => _marked; set => Set(ref _marked, value); }
}

public sealed class DirNode
{
    public string Path = "";
    public long Size;
    public DirNode? Parent;
    public List<DirNode> Dirs = new();
    public List<(string path, long size, DateTime mtime)> Files = new();
}

public static class DiskAnalyzer
{
    private const int FilesPerDir = 40;

    /// <summary>Строит дерево размеров папок (файлы — только самые крупные в каждой папке).</summary>
    public static DirNode Build(string root, IProgress<string>? progress, CancellationToken ct)
    {
        var last = DateTime.UtcNow;
        DirNode Visit(DirectoryInfo d, DirNode? parent)
        {
            var node = new DirNode { Path = d.FullName, Parent = parent };
            if (ct.IsCancellationRequested) return node;
            if ((DateTime.UtcNow - last).TotalMilliseconds > 200) { last = DateTime.UtcNow; progress?.Report(d.FullName); }
            List<FileSystemInfo> items;
            try { items = d.EnumerateFileSystemInfos("*", Walk.Shallow).ToList(); } catch { return node; }
            var files = new List<(string, long, DateTime)>();
            foreach (var it in items)
            {
                try
                {
                    if (it is DirectoryInfo di)
                    {
                        if (Walk.Virtual.Contains(di.FullName) || Walk.IsLink(di) || Safety.Protected(di.FullName)) continue;
                        var child = Visit(di, node);
                        node.Dirs.Add(child);
                        node.Size += child.Size;
                    }
                    else if (it is FileInfo f && !Walk.IsLink(f))
                    {
                        node.Size += f.Length;
                        files.Add((f.FullName, f.Length, f.LastWriteTime));
                    }
                }
                catch { }
            }
            node.Files = files.OrderByDescending(x => x.Item2).Take(FilesPerDir).ToList();
            node.Dirs.Sort((a, b) => b.Size.CompareTo(a.Size));
            return node;
        }
        return Visit(new DirectoryInfo(root), null);
    }

    public static List<FileRow> Rows(DirNode n)
    {
        var total = Math.Max(1, n.Size);
        return n.Dirs.Select(d => new FileRow { Path = d.Path, Size = d.Size, IsDir = true, Node = d, Percent = 100.0 * d.Size / total })
            .Concat(n.Files.Select(f => new FileRow { Path = f.path, Size = f.size, Modified = f.mtime, Percent = 100.0 * f.size / total }))
            .OrderByDescending(r => r.Size).Take(500).ToList();
    }

    /// <summary>Убирает удалённый путь из дерева и уменьшает размеры родителей.</summary>
    public static void Remove(DirNode parent, FileRow row)
    {
        if (row.Node != null) parent.Dirs.Remove(row.Node); else parent.Files.RemoveAll(f => f.path == row.Path);
        for (var p = parent; p != null; p = p.Parent) p.Size -= row.Size;
    }
}

/// <summary>Общие правила обхода домашней папки для дубликатов и больших файлов.</summary>
public static class HomeWalk
{
    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", ".git", ".cache", ".Trash", "Trash", ".npm", ".cargo", ".gradle", ".m2", ".nuget", ".rustup", "Library", ".local", ".var", "snap", ".steam", ".wine", "go" };

    // пакеты macOS: удаление файла изнутри ломает библиотеку целиком
    private static readonly string[] SkipExt = { ".photoslibrary", ".musiclibrary", ".tvlibrary", ".app", ".photolibrary", ".fcpbundle", ".imovielibrary", ".logicx", ".band",
        ".sparsebundle", ".sparseimage", ".pages", ".numbers", ".key", ".rtfd", ".lrdata", ".aplibrary", ".bundle", ".framework", ".xcodeproj", ".xcworkspace" };

    public static bool Skip(DirectoryInfo d) =>
        // скрытые папки — состояние программ (расширения, профили, ключи), а не документы
        SkipNames.Contains(d.Name) || d.Name.StartsWith('.') || SkipExt.Any(e => d.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) || Safety.Excluded(d.FullName) || Safety.Protected(d.FullName);
}

public static class BigOld
{
    public const long Big = 100L * 1024 * 1024;
    public const long OldMin = 1L * 1024 * 1024; // мелкие старые файлы не показываем — их миллионы, а места они не занимают

    public static List<FileRow> Find(string root, IProgress<string>? progress, CancellationToken ct)
    {
        var res = new List<FileRow>();
        var year = DateTime.Now.AddYears(-1);
        long n = 0;
        var last = DateTime.UtcNow;
        foreach (var f in Walk.Files(root, ct, HomeWalk.Skip))
        {
            try
            {
                if (++n % 500 == 0 && (DateTime.UtcNow - last).TotalMilliseconds > 200) { last = DateTime.UtcNow; progress?.Report(f.DirectoryName ?? ""); }
                var touched = new[] { f.LastWriteTime, f.LastAccessTime, f.CreationTime }.Max();
                bool big = f.Length >= Big, old = touched < year && f.Length >= OldMin;
                if (!big && !old) continue;
                var why = big && old ? Loc.T("большой и давно не открывался") : big ? Loc.T("больше 100 МБ") : Loc.T("не открывался больше года");
                res.Add(new FileRow { Path = f.FullName, Size = f.Length, Modified = touched, Info = why });
            }
            catch { }
        }
        return res.OrderByDescending(r => r.Size).Take(2000).ToList();
    }
}

public static class Duplicates
{
    /// <summary>Группы одинаковых файлов: размер → хеш первых 64 КБ → полный SHA-256.</summary>
    public static List<List<FileRow>> Find(string root, long minSize, IProgress<string>? progress, CancellationToken ct)
    {
        var bySize = new Dictionary<long, List<FileInfo>>();
        var last = DateTime.UtcNow;
        long n = 0;
        foreach (var f in Walk.Files(root, ct, HomeWalk.Skip))
        {
            try
            {
                if (f.Length < minSize) continue;
                if (!bySize.TryGetValue(f.Length, out var l)) bySize[f.Length] = l = new();
                l.Add(f);
                if (++n % 200 == 0 && (DateTime.UtcNow - last).TotalMilliseconds > 200) { last = DateTime.UtcNow; progress?.Report(Loc.T("Файлов: ") + Fmt.Count(n)); }
            }
            catch { }
        }
        var groups = new List<List<FileInfo>>();
        var cands = bySize.Where(kv => kv.Value.Count > 1).OrderByDescending(kv => kv.Key).ToList();
        int done = 0;
        foreach (var (_, list) in cands)
        {
            if (ct.IsCancellationRequested) break;
            progress?.Report(Loc.T("Сравнение содержимого: ") + $"{++done} / {cands.Count}");
            foreach (var part in list.GroupBy(f => Hash(f.FullName, 64 * 1024)).Where(g => g.Key != null && g.Count() > 1))
                foreach (var full in part.GroupBy(f => Hash(f.FullName, long.MaxValue)).Where(g => g.Key != null && g.Count() > 1))
                    groups.Add(full.ToList());
        }
        return groups.Select(g => g.Select(f => new FileRow { Path = f.FullName, Size = f.Length, Modified = f.LastWriteTime }).ToList()).ToList();
    }

    public static string? Hash(string path, long limit)
    {
        try
        {
            using var s = File.OpenRead(path);
            using var sha = SHA256.Create();
            if (limit == long.MaxValue) return Convert.ToHexString(sha.ComputeHash(s));
            var buf = new byte[limit];
            int read = 0, r;
            while (read < buf.Length && (r = s.Read(buf, read, buf.Length - read)) > 0) read += r;
            return Convert.ToHexString(sha.ComputeHash(buf, 0, read));
        }
        catch { return null; }
    }

    /// <summary>Отмечает в каждой группе все копии, кроме одной (newest — оставить самую новую).</summary>
    public static void Mark(IEnumerable<List<FileRow>> groups, string keep)
    {
        foreach (var g in groups)
        {
            var keepRow = keep == "oldest" ? g.OrderBy(r => r.Modified).First() : g.OrderByDescending(r => r.Modified).First();
            foreach (var r in g) r.Marked = r != keepRow;
        }
    }
}
