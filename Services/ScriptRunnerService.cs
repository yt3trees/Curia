using System.Diagnostics;
using System.Text;
using Curia.Platform;

namespace Curia.Services;

public class ScriptRunnerService
{
    /// <summary>
    /// PowerShell スクリプトを非同期実行し、出力をリアルタイムで onOutput コールバックに渡す。
    /// </summary>
    public async Task RunPowerShellAsync(
        string scriptPath,
        string args,
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "powershell.exe" : OsShell.FindUnixExecutable("pwsh"),
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" {args}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        await RunProcessAsync(psi, onOutput, ct);
    }

    /// <summary>
    /// Python スクリプトを非同期実行し、出力をリアルタイムで onOutput コールバックに渡す。
    /// </summary>
    public async Task RunPythonAsync(
        string scriptPath,
        string args,
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "python" : OsShell.FindUnixExecutable("python3"),
            Arguments = $"\"{scriptPath}\" {args}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

        await RunProcessAsync(psi, onOutput, ct);
    }

    /// <summary>
    /// プロセスを非同期起動し、stdout/stderr をリアルタイムコールバックで渡す。
    /// キャンセル時はプロセスを強制終了する。
    /// </summary>
    private static async Task RunProcessAsync(
        ProcessStartInfo psi,
        Action<string>? onOutput,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

        void Dispatch(string? line)
        {
            if (line == null || onOutput == null) return;
            AppUi.Invoke(() => onOutput(line));
        }

        process.OutputDataReceived += (_, e) => Dispatch(e.Data);
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null) Dispatch($"[ERR] {e.Data}");
        };
        process.Exited += (_, _) => tcs.TrySetResult(process.ExitCode);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await using var _ = ct.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            tcs.TrySetCanceled(ct);
        });

        await tcs.Task;
    }
}
