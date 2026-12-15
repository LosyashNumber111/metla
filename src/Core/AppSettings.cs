using System.Text;
using System.Text.Json;

namespace Metla.Core;

/// <summary>Настройки программы: %LOCALAPPDATA%\Metla\settings.json</summary>
public sealed class AppSettings
{
    public string Theme { get; set; } = "System";
    /// <summary>"ru", "en" или пусто — по языку Windows.</summary>
    public string Language { get; set; } = "";
    /// <summary>Выбор категорий очистки (id → включена).</summary>
    public Dictionary<string, bool> Clean { get; set; } = new();
    /// <summary>Какую копию оставлять в дубликатах: oldest, newest, shortest.</summary>
    public string DupKeep { get; set; } = "oldest";
    public bool RestorePointBeforeClean { get; set; }
    /// <summary>Крестик сворачивает в трей, а не закрывает.</summary>
    public bool CloseToTray { get; set; } = true;
    /// <summary>Всегда запускаться от администратора (через задачу Планировщика, без UAC).</summary>
    public bool AlwaysAdmin { get; set; }
    /// <summary>Запускаться вместе с Windows в трей.</summary>
    public bool Autostart { get; set; }

    private static string FilePath => Path.Combine(Dirs.AppData, "settings.json");
    private static AppSettings? _current;
    private static readonly object Lock = new();

    public static AppSettings Current
    {
        get
        {
            lock (Lock)
            {
                if (_current != null) return _current;
                try { _current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)); } catch { }
                _current ??= new AppSettings();
                _current.Clean ??= new();
                _current.Theme ??= "System";
                _current.DupKeep ??= "oldest";
                return _current;
            }
        }
    }

    public static void Save()
    {
        lock (Lock)
        {
            using var mutex = new Mutex(false, "Local\\Metla.Settings");
            bool owned = false;
            try
            {
                try { owned = mutex.WaitOne(3000); } catch (AbandonedMutexException) { owned = true; }
                Directory.CreateDirectory(Dirs.AppData);
                var tmp = FilePath + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch { }
            finally { if (owned) mutex.ReleaseMutex(); }
        }
    }
}

/// <summary>Сохранение таблиц в CSV (разделитель «;», UTF-8 с BOM — Excel открывает без вопросов).</summary>
internal static class Csv
{
    public static string? Save(System.Windows.Window? owner, string defaultName, IEnumerable<string> header, IEnumerable<IEnumerable<string>> rows)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = defaultName,
            DefaultExt = ".csv",
            Filter = "Таблица CSV (*.csv)|*.csv",
            InitialDirectory = Dirs.Documents,
        };
        if (dlg.ShowDialog(owner) != true) return null;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(";", header.Select(Cell)));
        foreach (var r in rows) sb.AppendLine(string.Join(";", r.Select(Cell)));
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        return dlg.FileName;
    }

    private static string Cell(string? v)
    {
        v ??= "";
        // защита от формул в Excel: значения, начинающиеся с = + - @, экранируем апострофом
        if (v.Length > 0 && "=+-@".Contains(v[0])) v = "'" + v;
        return v.Contains(';') || v.Contains('"') || v.Contains('\n') ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}
