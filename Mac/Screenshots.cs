using Avalonia.Headless;
using Avalonia.Threading;
using Curia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Curia.Mac;

/// <summary>画面を表示せずに各ページを PNG に書き出す。Mac がない環境での見た目と実行時エラーの確認に使う。</summary>
internal static class Screenshots
{
    public static int Run(string outDir, string[] pageNames)
    {
        // 本物の設定やプロジェクトに触れないよう、デモ用の設定を必須にする
        var expected = Environment.GetEnvironmentVariable("CURIA_CONFIG_DIR");
        if (string.IsNullOrEmpty(expected) || new ConfigService().ConfigDir != expected)
        {
            Console.WriteLine("Set CURIA_CONFIG_DIR to an existing demo config folder.");
            return 1;
        }

        Directory.CreateDirectory(outDir);
        var pages = pageNames.Length > 0
            ? pageNames.Select(n => Enum.Parse<AppPage>(n, ignoreCase: true)).ToArray()
            : Enum.GetValues<AppPage>();
        var failed = 0;

        Program.BuildHeadlessApp().SetupWithoutStarting();
        var app = (App)Avalonia.Application.Current!;
        app.Initialize(startSchedulers: false);
        var window = app.Services.GetRequiredService<MainWindow>();
        window.Width = 1360;
        window.Height = 900;
        window.Show();

        foreach (var page in pages)
        {
            try
            {
                window.NavigateTo(page);
                // 非同期の読み込みが終わるのを待つ
                var until = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < until)
                {
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Thread.Sleep(20);
                }
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(outDir, $"{page}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                Console.WriteLine($"OK   {page}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"FAIL {page}: {ex}");
            }
        }
        return failed;
    }
}
