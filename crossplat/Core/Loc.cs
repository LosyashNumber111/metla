using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;

namespace Metla.Core;

/// <summary>Перевод интерфейса. Исходные строки — русские; английские берутся из словаря.</summary>
public static partial class Loc
{
    public static bool En { get; private set; }

    public static void Init()
    {
        var lang = Environment.GetEnvironmentVariable("METLA_LANG") ?? Settings.Current.Language;
        if (string.IsNullOrEmpty(lang))
        {
            // InvariantGlobalization: язык берём из переменных окружения (LANG=ru_RU.UTF-8, AppleLanguages через LANG у .app нет — тогда defaults)
            var env = Environment.GetEnvironmentVariable("LC_ALL") ?? Environment.GetEnvironmentVariable("LC_MESSAGES") ?? Environment.GetEnvironmentVariable("LANG") ?? "";
            if (env.Length == 0 && Plat.Mac) env = Plat.Run("/usr/bin/defaults", "read", "-g", "AppleLanguages").output;
            if (env.Length == 0 && Plat.Current == Os.Other) env = System.Globalization.CultureInfo.CurrentUICulture.Name;
            var first = System.Text.RegularExpressions.Regex.Match(env, "[a-z]{2}(?=[-_.\"]|$)");
            lang = env.Length == 0 || (first.Success && first.Value == "ru") ? "ru" : "en";
        }
        En = lang == "en";
    }

    public static string T(string? s)
    {
        if (!En || string.IsNullOrEmpty(s)) return s ?? "";
        if (Dict.TryGetValue(s, out var v)) return v;
        var t = s.TrimEnd(' ', ':');
        if (t.Length != s.Length && Dict.TryGetValue(t, out v)) return v + s[t.Length..];
        int colon = s.IndexOf(": ", StringComparison.Ordinal);
        if (colon > 0 && Dict.TryGetValue(s[..(colon + 2)], out v)) return v + s[(colon + 2)..]; // «подпись: Developer ID …»
        return s;
    }

    /// <summary>Переводит статические тексты окна (заголовки вкладок, кнопки, подписи).</summary>
    public static void Apply(ILogical root)
    {
        if (!En) return;
        switch (root)
        {
            case Window w: w.Title = T(w.Title); break;
            case TextBlock tb when tb.Text is { } x: tb.Text = T(x); break;
            case HeaderedContentControl hc when hc.Header is string h: hc.Header = T(h); break;
            case HeaderedItemsControl hi when hi.Header is string h2: hi.Header = T(h2); break;
            case MenuItem mi when mi.Header is string h3: mi.Header = T(h3); break;
            case ContentControl cc when cc.Content is string c: cc.Content = T(c); break;
        }
        if (root is Control ctl && ToolTip.GetTip(ctl) is string tip) ToolTip.SetTip(ctl, T(tip));
        foreach (var child in root.LogicalChildren.ToList()) Apply(child);
    }
}
