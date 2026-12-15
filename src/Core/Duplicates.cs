using System.Security.Cryptography;

namespace Metla.Core;

public sealed class DupFile : Observable
{
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public int Group { get; init; }
    public string GroupTitle { get; init; } = "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string SizeText => Fmt.Size(Size);
    public string DateText => Fmt.Date(Modified);

    private bool _marked;
    public bool Marked { get => _marked; set => Set(ref _marked, value); }
}

internal static class Duplicates
{
    private static readonly string[] Skip = new[]
    {
        Dirs.Windows, Dirs.ProgramFiles, Dirs.ProgramFilesX86, Dirs.ProgramData, Dirs.Local, Dirs.Roaming,
        Dirs.J(Dirs.User, "AppData"), Dirs.J(Dirs.User, "Saved Games"), Dirs.J(Dirs.User, ".minecraft"), Dirs.J(Dirs.Documents, "My Games"),
    }.Select(p => p.TrimEnd('\\').ToLowerInvariant()).ToArray();

    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
        { "$recycle.bin", "system volume information", "node_modules", ".git", "steamapps" };

    public static List<List<DupFile>> Find(string root, long minSize, IProgress<string>? progress, CancellationToken ct)
    {
        var bySize = new Dictionary<long, List<FileInfo>>();
        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));
        long n = 0;
        var last = DateTime.UtcNow;
        while (stack.Count > 0)
        {
            if (ct.IsCancellationRequested) return new();
            var d = stack.Pop();
            List<FileSystemInfo> items;
            try { items = d.EnumerateFileSystemInfos("*", Walk.Shallow).ToList(); }
            catch { continue; }
            foreach (var it in items)
            {
                if (it is DirectoryInfo di)
                {
                    if (!Safety.Under(di.FullName.ToLowerInvariant(), Skip) && !SkipNames.Contains(di.Name)) stack.Push(di);
                }
                else if (it is FileInfo f && f.Length >= minSize)
                {
                    if (!bySize.TryGetValue(f.Length, out var l)) bySize[f.Length] = l = new List<FileInfo>();
                    l.Add(f);
                    n++;
                }
            }
            if ((DateTime.UtcNow - last).TotalMilliseconds > 150)
            {
                last = DateTime.UtcNow;
                progress?.Report($"Файлов: {Fmt.Count(n)}  {d.FullName}");
            }
        }

        var candidates = bySize.Where(kv => kv.Value.Count > 1).OrderByDescending(kv => kv.Key).ToList();
        var files = candidates.SelectMany(kv => kv.Value).ToList();
        // этап 2: номер файла (жёсткие ссылки) и хэш первых/последних 64 КБ — параллельно
        var info = new System.Collections.Concurrent.ConcurrentDictionary<string, (string? id, string? h)>(StringComparer.OrdinalIgnoreCase);
        long done = 0;
        var po = new ParallelOptions { MaxDegreeOfParallelism = 4 };
        Parallel.ForEach(files, po, (f, state) =>
        {
            if (ct.IsCancellationRequested) { state.Stop(); return; }
            info[f.FullName] = (SystemTools.FileId(f.FullName)?.id, Hash(f.FullName, partial: true));
            var d = Interlocked.Increment(ref done);
            if (d % 100 == 0) progress?.Report($"Сравнение начала файлов: {Fmt.Count(d)} / {Fmt.Count(files.Count)}");
        });
        if (ct.IsCancellationRequested) return new();

        var pending = new List<(long size, List<FileInfo> same)>();
        var groups = new List<List<FileInfo>>();
        foreach (var (size, list) in candidates)
        {
            // жёсткие ссылки на один файл места не занимают — оставляем одно имя
            var unique = list.Where(f => info.ContainsKey(f.FullName))
                             .GroupBy(f => info[f.FullName].id ?? f.FullName, StringComparer.OrdinalIgnoreCase).Select(g => g.First());
            foreach (var same in unique.Where(f => info[f.FullName].h != null).GroupBy(f => info[f.FullName].h!).Where(g => g.Count() > 1))
            {
                if (size <= 2 * 65536) groups.Add(same.ToList()); // начало и конец покрыли весь файл
                else pending.Add((size, same.ToList()));
            }
        }
        // этап 3: полный хэш только у совпавших по началу; по 2 потока — чтобы не «пилить» HDD
        var full = new System.Collections.Concurrent.ConcurrentDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var toHash = pending.SelectMany(p => p.same).ToList();
        done = 0;
        Parallel.ForEach(toHash, new ParallelOptions { MaxDegreeOfParallelism = 2 }, (f, state) =>
        {
            if (ct.IsCancellationRequested) { state.Stop(); return; }
            full[f.FullName] = Hash(f.FullName, partial: false);
            var d = Interlocked.Increment(ref done);
            if (d % 10 == 0) progress?.Report($"Сравнение содержимого: {Fmt.Count(d)} / {Fmt.Count(toHash.Count)}");
        });
        foreach (var (_, same) in pending)
            groups.AddRange(same.Where(f => full.TryGetValue(f.FullName, out var h) && h != null)
                                .GroupBy(f => full[f.FullName]!).Where(g => g.Count() > 1).Select(g => g.ToList()));
        return Build(groups);
    }

    private static List<List<DupFile>> Build(List<List<FileInfo>> groups)
    {
        var res = new List<List<DupFile>>();
        int gi = 0;
        foreach (var g in groups.OrderByDescending(g => g[0].Length * (g.Count - 1)))
        {
            gi++;
            var sorted = g.OrderBy(f => f.LastWriteTime).ToList();
            var title = $"{sorted[0].Name}  —  {sorted.Count} шт. по {Fmt.Size(sorted[0].Length)}, лишнее: {Fmt.Size(sorted[0].Length * (sorted.Count - 1))}";
            res.Add(sorted.Select(f => new DupFile
            {
                Path = f.FullName, Size = f.Length, Modified = f.LastWriteTime, Group = gi, GroupTitle = title,
            }).ToList());
        }
        return res;
    }

    private static string? Hash(string path, bool partial)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                                          partial ? 1 << 16 : 1 << 20, partial ? FileOptions.None : FileOptions.SequentialScan);
            if (!partial) return Convert.ToHexString(SHA256.HashData(fs));
            var buf = new byte[65536];
            using var md5 = MD5.Create();
            int r = fs.Read(buf, 0, buf.Length);
            md5.TransformBlock(buf, 0, r, null, 0);
            if (fs.Length > buf.Length)
            {
                fs.Seek(-Math.Min(buf.Length, fs.Length - r), SeekOrigin.End);
                r = fs.Read(buf, 0, buf.Length);
            }
            else r = 0;
            md5.TransformFinalBlock(buf, 0, r);
            return Convert.ToHexString(md5.Hash!);
        }
        catch { return null; }
    }
}
