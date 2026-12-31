using System.Diagnostics;

namespace Curia.Mac.Services;

/// <summary>Finder から起動した場合の PATH 補正など。</summary>
internal static class MacEnvironment
{
    private const string Marker = "__CURIA_ENV__";
    private static readonly TimeSpan ShellTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Finder や Dock から起動したアプリの PATH は最小限で、git や AI の CLI が見つからない。
    /// ログインシェルの PATH と、よく使われる置き場所を足す。失敗しても起動は続ける。
    /// </summary>
    public static void Apply()
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            var current = Environment.GetEnvironmentVariable("PATH") ?? "";
            // ターミナルから起動したときは PATH がそろっている。対話シェルを起こすと端末の制御を奪うこともある
            var shellPath = Console.IsInputRedirected ? ReadShellPath() : null;

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var extras = new[]
            {
                "/opt/homebrew/bin", "/opt/homebrew/sbin", "/usr/local/bin",
                Path.Combine(home, ".local", "bin"),
                Path.Combine(home, ".claude", "local"),
                Path.Combine(home, ".npm-global", "bin"),
                Path.Combine(home, ".volta", "bin"),
                Path.Combine(home, ".bun", "bin"),
                "/usr/local/share/dotnet",
            }.Where(Directory.Exists);

            var entries = Split(shellPath).Concat(Split(current)).Concat(extras).Distinct(StringComparer.Ordinal);
            Environment.SetEnvironmentVariable("PATH", string.Join(':', entries));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MacEnvironment] PATH setup failed: {ex.Message}");
        }
    }

    private static string[] Split(string? path)
        => path?.Split(':', StringSplitOptions.RemoveEmptyEntries) ?? [];

    private static string? ReadShellPath()
    {
        var shell = Environment.GetEnvironmentVariable("SHELL");
        if (string.IsNullOrEmpty(shell) || !File.Exists(shell)) shell = "/bin/zsh";

        // .zshrc で PATH を足すツールがあるので、ログインかつ対話で起こす。
        // $PATH の展開はシェルごとに違う (fish は配列) ので、env の出力を読む
        var psi = new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-i", "-l", "-c", $"echo {Marker}; /usr/bin/env; echo {Marker}" })
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi);
        if (process == null) return null;
        process.StandardInput.Close();
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();

        // シェルの設定が起こした常駐プロセスが出力を握り続けることがあるので、終端ではなく目印まで読む
        var reader = process.StandardOutput;
        var read = Task.Run(() =>
        {
            string? path = null;
            var inside = false;
            while (reader.ReadLine() is { } line)
            {
                if (line.EndsWith(Marker, StringComparison.Ordinal))
                {
                    if (inside) break;
                    inside = true;
                }
                else if (inside && line.StartsWith("PATH=", StringComparison.Ordinal))
                {
                    path = line["PATH=".Length..];
                }
            }
            return path;
        });

        var result = read.Wait(ShellTimeout) ? read.Result : null;
        if (!process.WaitForExit(500))
            process.Kill(entireProcessTree: true);
        return result;
    }
}
