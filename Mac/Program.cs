using Avalonia;
using Avalonia.Headless;
using Curia.Services;

namespace Curia.Mac;

internal static class Program
{
    private static FileStream? _instanceLock;

    [STAThread]
    public static int Main(string[] args)
    {
        // AI ツールから MCP サーバーとして起動された場合は画面を出さない
        if (args is ["--curia-mcp"])
        {
            MemoryService.Serve(new ConfigService());
            return 0;
        }
        if (args is ["--curia-mcp", var connection])
        {
            MemoryService.Serve(new ConfigService(), connection);
            return 0;
        }

        // 開発用: Curia.Mac --screenshot <出力フォルダー> [ページ名...]
        if (args is ["--screenshot", var outDir, .. var pages])
            return Screenshots.Run(outDir, pages);

        if (!TryLockInstance()) return 0;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>多重起動を防ぐ。先に起動しているものがあれば false。</summary>
    private static bool TryLockInstance()
    {
        var dir = new ConfigService().ConfigDir;
        try
        {
            Directory.CreateDirectory(dir);
            _instanceLock = new FileStream(Path.Combine(dir, "curia-mac.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException) { return false; }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();

    public static AppBuilder BuildHeadlessApp()
        => AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
