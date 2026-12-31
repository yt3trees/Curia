using System.Diagnostics;

namespace Curia.Platform;

/// <summary>フォルダー、ターミナル、リンク、自動起動など、OS ごとに違う操作。</summary>
public static class OsShell
{
    public static void OpenFolder(string path)
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        else
            Run("open", path);
    }

    /// <summary>ファイルを選択した状態で、入っているフォルダーを開く。</summary>
    public static void RevealFile(string path)
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else
            Run("open", "-R", path);
    }

    public static void OpenUrl(string url)
    {
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        else
            Run("open", url);
    }

    public static bool OpenTerminal(string path)
        => OperatingSystem.IsWindows()
            ? TryStart("wt.exe", $"-d \"{path}\"")
              || TryStart("pwsh.exe", $"-NoExit -Command \"Set-Location '{path}'\"")
              || TryStart("powershell.exe", $"-NoExit -Command \"Set-Location '{path}'\"")
            : TryRun("open", "-a", "Terminal", path);

    /// <summary>ターミナルを開き、その場所でコマンド (AI の CLI など) を実行する。</summary>
    public static void OpenTerminalWithCommand(string path, string command)
    {
        if (OperatingSystem.IsWindows())
        {
            if (TryStart("wt.exe", $"-d \"{path}\" -- pwsh.exe -NoExit -Command \"{command}\"")) return;
            if (TryStart("pwsh.exe", $"-NoExit -Command \"Set-Location '{path}'; {command}\"")) return;
            TryStart("powershell.exe", $"-NoExit -Command \"Set-Location '{path}'; {command}\"");
        }
        else
        {
            var script = $"cd {QuoteForShell(path)} && {command}";
            TryRun("osascript",
                "-e", $"tell application \"Terminal\" to do script {QuoteForAppleScript(script)}",
                "-e", "tell application \"Terminal\" to activate");
        }
    }

    public static bool OpenVSCode(string path)
        => OperatingSystem.IsWindows()
            ? TryStart("code", $"\"{path}\"")
            : TryRun("open", "-a", "Visual Studio Code", path);

    /// <summary>
    /// フォルダーのリンクを作る (Windows はジャンクション、ほかはシンボリックリンク)。
    /// </summary>
    public static (bool Success, string Reason) CreateDirectoryLink(string linkPath, string targetPath)
    {
        var link = Path.GetFullPath(linkPath);
        var target = Path.GetFullPath(targetPath);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                Directory.CreateSymbolicLink(link, target);
                return (true, "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (false, ex.Message);
            }
        }

        // Unicode パス (日本語等) やアポストロフィ等を含む場合もインジェクションなく正確に扱うため、
        // スクリプト本文は固定とし、パスは環境変数経由で PowerShell に渡す。
        // cmd.exe の mklink /j は OEM コードページ経由で Unicode を失うため使わない
        const string psCommand = "$ErrorActionPreference = 'Stop'; New-Item -ItemType Junction -Path $env:CURIA_JUNCTION_LINK -Target $env:CURIA_JUNCTION_TARGET -Force | Out-Null";
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NonInteractive -NoProfile -EncodedCommand {Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(psCommand))}",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.Environment["CURIA_JUNCTION_LINK"] = link;
        psi.Environment["CURIA_JUNCTION_TARGET"] = target;

        using var process = Process.Start(psi);
        if (process == null) return (false, "failed to start PowerShell process");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        var detail = (stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult()).Trim();
        var created = Directory.Exists(link) && (new DirectoryInfo(link).Attributes & FileAttributes.ReparsePoint) != 0;
        return process.ExitCode == 0 && created ? (true, "") : (false, detail);
    }

    // ---------- パスとリンク ----------

    /// <summary>設定や共有データの %VAR% を展開する。Mac では Windows 形式の区切りも直す。</summary>
    public static string ExpandPath(string path)
        => OperatingSystem.IsWindows() ? Environment.ExpandEnvironmentVariables(path) : ExpandUnixPath(path);

    internal static string ExpandUnixPath(string path)
    {
        foreach (var (name, folder) in new[]
        {
            ("%USERPROFILE%", Environment.SpecialFolder.UserProfile),
            ("%APPDATA%", Environment.SpecialFolder.ApplicationData),
            ("%LOCALAPPDATA%", Environment.SpecialFolder.LocalApplicationData),
        })
            path = path.Replace(name, Environment.GetFolderPath(folder), StringComparison.OrdinalIgnoreCase);
        return Environment.ExpandEnvironmentVariables(path).Replace('\\', '/');
    }

    /// <summary>Windows で書かれた相対パスを、この OS の区切りにする。</summary>
    public static string FromSharedPath(string path)
        => OperatingSystem.IsWindows() ? path : path.Replace('\\', '/');

    /// <summary>PC 間で共有するデータは Windows の区切りで書く。</summary>
    public static string ToSharedPath(string path)
        => OperatingSystem.IsWindows() ? path : path.Replace('/', '\\');

    /// <summary>ファイル名に使えない文字。同期先の Windows で困らないよう、どの OS でも同じにする。</summary>
    public static char[] InvalidFileNameChars { get; } =
        "<>:\"/\\|?*".Concat(Enumerable.Range(0, 32).Select(i => (char)i)).ToArray();

    /// <summary>フォルダーのリンクか。Mac ではリンク先が無くても true。</summary>
    public static bool IsDirectoryLink(string path)
        => OperatingSystem.IsWindows()
            ? Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
            : new FileInfo(path).LinkTarget != null;

    /// <summary>リンクだけを消す。リンク先の中身には触れない。リンクでなければ何もしない。</summary>
    public static void DeleteDirectoryLink(string path)
    {
        if (!IsDirectoryLink(path)) return;
        // Mac のリンク切れは Directory.Delete で消せないので、unlink する
        if (OperatingSystem.IsWindows()) Directory.Delete(path);
        else File.Delete(path);
    }

    /// <summary>途中のリンクもすべてたどった実際のパス (Mac の ~/Dropbox や /tmp 対策)。</summary>
    public static string PhysicalPath(string path) => PhysicalPath(path, 0);

    private static string PhysicalPath(string path, int depth)
    {
        if (depth > 40) throw new IOException($"Too many links: {path}");
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        foreach (var segment in full[current.Length..].Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (new FileInfo(current).LinkTarget is not { } target) continue;
            current = PhysicalPath(Path.Combine(Path.GetDirectoryName(current)!, target), depth + 1);
        }
        return Path.TrimEndingDirectorySeparator(current);
    }

    // ---------- 外部コマンド (Mac / Linux) ----------

    /// <summary>Finder から起動すると PATH が短いので、よく使う場所を足したもの。</summary>
    public static string UnixSearchPath
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Concat(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin",
                    Path.Combine(home, ".local", "bin"), Path.Combine(home, ".claude", "local"),
                    Path.Combine(home, ".npm-global", "bin")]);
            return string.Join(Path.PathSeparator, dirs.Distinct());
        }
    }

    /// <summary>実行権のあるファイルを探す。無ければ名前をそのまま返す。</summary>
    public static string FindUnixExecutable(string name, string? searchPath = null)
    {
        const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        foreach (var dir in (searchPath ?? UnixSearchPath).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate) && (File.GetUnixFileMode(candidate) & Execute) != 0) return candidate;
        }
        return name;
    }

    // ---------- ログイン時の自動起動 ----------

    private static string StartupEntryPath => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Curia.lnk")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "LaunchAgents", "com.curia.app.plist");

    public static bool IsStartupEnabled => File.Exists(StartupEntryPath);

    public static void SetStartupEnabled(bool enabled)
    {
        try
        {
            if (!enabled)
            {
                File.Delete(StartupEntryPath);
                return;
            }
            var exePath = Environment.ProcessPath;
            if (exePath == null) return;
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StartupEntryPath)!);
                File.WriteAllText(StartupEntryPath, $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                    <plist version="1.0">
                    <dict>
                      <key>Label</key><string>com.curia.app</string>
                      <key>ProgramArguments</key>
                      <array><string>{System.Security.SecurityElement.Escape(exePath)}</string></array>
                      <key>RunAtLoad</key><true/>
                    </dict>
                    </plist>
                    """);
                return;
            }
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            var shell = (dynamic)Activator.CreateInstance(shellType)!;
            var shortcut = shell.CreateShortcut(StartupEntryPath);
            shortcut.TargetPath = exePath;
            shortcut.WorkingDirectory = Path.GetDirectoryName(exePath) ?? "";
            shortcut.Save();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[OsShell] SetStartupEnabled failed: {ex}");
        }
    }

    // ---------- 内部 ----------

    private static bool TryStart(string exe, string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    private static void Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var _ = Process.Start(psi);
    }

    private static bool TryRun(string exe, params string[] args)
    {
        try { Run(exe, args); return true; }
        catch (Exception ex)
        {
            Debug.WriteLine($"[OsShell] {exe} failed: {ex.Message}");
            return false;
        }
    }

    internal static string QuoteForShell(string value) => "'" + value.Replace("'", "'\\''") + "'";
    internal static string QuoteForAppleScript(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
