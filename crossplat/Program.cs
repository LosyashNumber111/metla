using Avalonia;
using Metla.Core;

namespace Metla;

public static class Program
{
    public static bool Smoke;
    public static string? SnapDir;
    public static int ExitCode;

    [STAThread]
    public static int Main(string[] args)
    {
        Loc.Init();
        if (args.Contains("--selftest")) return SelfTest.Run();
        Smoke = args.Contains("--smoke");
        int snap = Array.IndexOf(args, "--snap");
        if (snap >= 0 && snap + 1 < args.Length) SnapDir = Path.GetFullPath(args[snap + 1]);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return ExitCode;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new MacOSPlatformOptions { ShowInDock = true })
        .LogToTrace();
}
