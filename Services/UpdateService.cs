using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;

namespace Curia.Services;

/// <summary>
/// Coordinates update checks, downloads, and launching the signed updater.
/// Modeled after DecisionStudio's Updates.cs workflow.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private static readonly string UpdateHome = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Curia");
    private static readonly string ToolsDir = Path.Combine(UpdateHome, "Updates", "Tools");

    private readonly ConfigService _configService;
    private readonly UpdateClient _client;
    private readonly CancellationTokenSource _lifetime = new();
    private DispatcherTimer? _updateTimer;
    private bool _started;
    private bool _preparingExit;
    private bool _startupHandshakeSignaled;
    private string _channel = "";
    private bool _autoDownload = true;
    private bool _applyOnExit;

    private string[] OriginalArgs { get; set; } = [];
    private string? PendingHandshakeEventName { get; set; }

    public UpdateService(ConfigService configService, UpdateClient updateClient)
    {
        _configService = configService;
        _client = updateClient;
        var settings = _configService.LoadSettings();
        _channel = settings.UpdateChannel;
        _autoDownload = settings.UpdateAutoDownload;
        _applyOnExit = settings.UpdateApplyOnExit;
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) => RefreshNoticeText());
    }

    public bool Enabled => _client.Enabled;
    public string CurrentVersion => _client.CurrentVersion;
    public string CurrentChannel => _client.CurrentChannel;
    public string Channel => _channel is "off" or "stable" or "latest" ? _channel : _client.CurrentChannel;
    public bool AutoDownload => _autoDownload;
    public bool ApplyOnExit => _applyOnExit;

    public UpdateManifest? AvailableUpdate { get; private set; }
    public string? DownloadedPackagePath { get; private set; }
    public string StatusText { get; private set; } = "";
    public int? DownloadPercent { get; private set; }
    public bool IsChecking { get; private set; }
    public bool HasUpdateNotice { get; private set; }
    public bool IsUpdateFailed { get; private set; }
    public string NoticeText { get; private set; } = "";
    public bool ShouldApplyOnExit => Enabled && !_preparingExit && DownloadedPackagePath != null
        && AvailableUpdate != null && Channel != "off" && AutoDownload && ApplyOnExit;

    public event Action? StateChanged;

    public void ConfigureStartupArgs(string[] originalArgs, string? handshakeEventName)
    {
        OriginalArgs = originalArgs;
        PendingHandshakeEventName = handshakeEventName;
    }

    /// <summary>
    /// Signals the updater that the restarted application started successfully.
    /// </summary>
    public void SignalStartupHandshake()
    {
        if (_startupHandshakeSignaled) return;
        var eventName = PendingHandshakeEventName;
        if (eventName == null || !eventName.StartsWith(@"Local\Curia.Update.", StringComparison.Ordinal))
            return;

        try
        {
            using var ready = EventWaitHandle.OpenExisting(eventName);
            ready.Set();
            _startupHandshakeSignaled = true;
        }
        catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
        {
        }
    }

    /// <summary>
    /// Starts periodic update checks. Safe to call on the UI thread and idempotent.
    /// </summary>
    public void Start()
    {
        if (_started || !Enabled) return;
        _started = true;

        var settings = _configService.LoadSettings();
        _channel = settings.UpdateChannel;
        _autoDownload = settings.UpdateAutoDownload;
        _applyOnExit = settings.UpdateApplyOnExit;

        try
        {
            // An updater copy is locked while it waits for this window to start.
            if (Directory.Exists(ToolsDir))
            {
                foreach (var file in Directory.EnumerateFiles(ToolsDir, "*.exe"))
                    if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _) &&
                        File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-1))
                        File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        var failure = Path.Combine(ToolsDir, "failure.txt");
        if (File.Exists(failure))
        {
            try
            {
                StatusText = File.ReadAllText(failure);
                File.Delete(failure);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                StatusText = ex.Message;
            }
            IsUpdateFailed = true;
            HasUpdateNotice = true;
            NoticeText = Loc.Get("Str_Update_NoticeFailed");
            StateChanged?.Invoke();
            return; // Do not automatically retry the failed update on this launch.
        }

        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        _updateTimer.Tick += (_, _) => _ = CheckForUpdatesAsync();
        _updateTimer.Start();
        _ = CheckForUpdatesAsync();
    }

    public void SaveUpdateSettings(string channel, bool autoDownload, bool applyOnExit)
    {
        var normalized = channel switch
        {
            "stable" => "stable",
            "latest" => "latest",
            _ => "off",
        };
        var settings = _configService.LoadSettings();
        settings.UpdateChannel = normalized;
        settings.UpdateAutoDownload = autoDownload;
        settings.UpdateApplyOnExit = applyOnExit;
        _configService.SaveSettings(settings);

        if (normalized != Channel)
        {
            AvailableUpdate = null;
            DownloadedPackagePath = null;
            DownloadPercent = null;
            HasUpdateNotice = false;
            IsUpdateFailed = false;
            NoticeText = "";
            StatusText = "";
        }
        _channel = normalized;
        _autoDownload = autoDownload;
        _applyOnExit = applyOnExit;
        StateChanged?.Invoke();
    }

    public async Task CheckForUpdatesAsync(bool manual = false, bool downloadCurrent = false)
    {
        if (!Enabled || IsChecking || _preparingExit) return;
        var channel = Channel;
        if (channel == "off" && !manual) return;

        IsChecking = true;
        IsUpdateFailed = false;
        StatusText = Loc.Get("Str_Update_Checking");
        StateChanged?.Invoke();
        try
        {
            var ct = _lifetime.Token;
            var next = downloadCurrent ? AvailableUpdate :
                await _client.CheckAsync(channel == "off" ? CurrentChannel : channel, ct);
            if (next != AvailableUpdate) DownloadedPackagePath = null;
            AvailableUpdate = next;
            if (next == null)
            {
                StatusText = Loc.Get("Str_Update_NoUpdate");
                return;
            }

            if (DownloadedPackagePath == null && (downloadCurrent || (channel != "off" && AutoDownload)))
            {
                var label = Loc.Format("Str_Update_DownloadingFormat", next.Version);
                StatusText = label;
                StateChanged?.Invoke();
                var downloading = true;
                var progress = new Progress<(long Received, long? Total)>(p =>
                {
                    if (!downloading) return; // A queued report can arrive after the download ended.
                    const double MB = 1024 * 1024;
                    DownloadPercent = p.Total > 0 ? (int)Math.Min(100, p.Received * 100 / p.Total.Value) : null;
                    StatusText = label + (p.Total > 0
                        ? $"\n{DownloadPercent}% ({p.Received / MB:0} / {p.Total.Value / MB:0} MB)"
                        : $"\n{p.Received / MB:0} MB");
                    StateChanged?.Invoke();
                });
                try
                {
                    DownloadedPackagePath = await _client.DownloadAsync(next, ct, progress);
                }
                finally
                {
                    downloading = false;
                    DownloadPercent = null;
                }
            }
            StatusText = Loc.Format(DownloadedPackagePath != null ? "Str_Update_ReadyFormat" : "Str_Update_AvailableFormat", next.Version);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            IsUpdateFailed = true;
            StatusText = Loc.Format("Str_Update_FailedFormat", ex.Message);
        }
        finally
        {
            IsChecking = false;
            if (!_lifetime.IsCancellationRequested)
            {
                HasUpdateNotice = AvailableUpdate != null || IsUpdateFailed;
                NoticeText = BuildNoticeText();
                StateChanged?.Invoke();
            }
        }
    }

    public bool TryLaunchUpdater(bool restart, Func<bool>? hasUnsavedEdits, out string? errorMessage)
    {
        if (_preparingExit || DownloadedPackagePath == null || AvailableUpdate == null)
        {
            errorMessage = null;
            return false;
        }
        _preparingExit = true;
        try
        {
            if (hasUnsavedEdits?.Invoke() == true)
            {
                errorMessage = Loc.Get("Str_Update_SaveEditsFirst");
                return false;
            }
            Directory.CreateDirectory(ToolsDir);
            var source = Path.Combine(AppContext.BaseDirectory, "Curia.Updater.exe");
            if (!File.Exists(source))
                throw new FileNotFoundException("Curia.Updater.exe not found.", source);
            var exe = Path.Combine(ToolsDir, Guid.NewGuid().ToString("N") + ".exe");
            File.Copy(source, exe);
            File.SetLastWriteTimeUtc(exe, DateTime.UtcNow);

            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[]
            {
                "--package", DownloadedPackagePath,
                "--sha256", AvailableUpdate.Sha256,
                "--install-dir", AppContext.BaseDirectory,
                "--parent-pid", Environment.ProcessId.ToString(),
            })
                start.ArgumentList.Add(arg);
            if (restart)
            {
                start.ArgumentList.Add("--restart");
                start.ArgumentList.Add("--");
                foreach (var arg in OriginalArgs)
                    start.ArgumentList.Add(arg);
            }
            using var updater = Process.Start(start) ?? throw new IOException("Could not start updater.");
            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
        finally
        {
            _preparingExit = false;
        }
    }

    private string BuildNoticeText() => IsUpdateFailed
        ? Loc.Get("Str_Update_NoticeFailed")
        : DownloadedPackagePath != null
            ? Loc.Get("Str_Update_NoticeReady")
            : Loc.Get("Str_Update_NoticeAvailable");

    private void RefreshNoticeText()
    {
        if (!HasUpdateNotice) return;
        NoticeText = BuildNoticeText();
        StateChanged?.Invoke();
    }

    public void Dispose()
    {
        WeakReferenceMessenger.Default.Unregister<LanguageChangedMessage>(this);
        _updateTimer?.Stop();
        _updateTimer = null;
        if (!_lifetime.IsCancellationRequested) _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
