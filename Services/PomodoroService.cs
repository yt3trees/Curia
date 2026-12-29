using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Curia.Models;

namespace Curia.Services;

public enum PomodoroState { Idle, Running, Paused, Break }

public class PomodoroSession
{
    public DateTime StartAt { get; set; }
    public int DurationMinutes { get; set; }
    public string ProjectKey { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string? TaskTitle { get; set; }
    public string? Note { get; set; }
    public bool Completed { get; set; }
    public bool IsBreak { get; set; }
}

public record PomodoroDailySummary(
    DateTime Date,
    int CompletedSessions,
    int InterruptedSessions,
    int TotalFocusMinutes,
    double CompletionRate);

public class PomodoroService : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private const int ArchiveDaysThreshold = 30;

    private readonly ConfigService _configService;
    private readonly ProjectDiscoveryService _discoveryService;

    private readonly object _stateLock = new();
    private System.Threading.Timer? _tickTimer;
    private PomodoroSession? _currentSession;
    private PomodoroState _state = PomodoroState.Idle;
    private DateTime _sessionEndAt;
    private TimeSpan _pausedRemaining = TimeSpan.Zero;

    public PomodoroState State
    {
        get { lock (_stateLock) return _state; }
    }

    public PomodoroSession? CurrentSession
    {
        get { lock (_stateLock) return _currentSession; }
    }

    public TimeSpan Remaining
    {
        get
        {
            lock (_stateLock)
            {
                return _state switch
                {
                    PomodoroState.Running or PomodoroState.Break =>
                        _sessionEndAt - DateTime.Now > TimeSpan.Zero ? _sessionEndAt - DateTime.Now : TimeSpan.Zero,
                    PomodoroState.Paused => _pausedRemaining,
                    _ => TimeSpan.Zero
                };
            }
        }
    }

    public event Action<TimeSpan>? Tick;
    public event Action<PomodoroSession>? SessionCompleted;

    public PomodoroService(ConfigService configService, ProjectDiscoveryService discoveryService)
    {
        _configService = configService;
        _discoveryService = discoveryService;
    }

    // ── タイマー操作 ────────────────────────────────────────────────────────

    public void Start(PomodoroSession session)
    {
        System.Threading.Timer? oldTimer;
        lock (_stateLock)
        {
            var now = DateTime.Now;
            _currentSession = session;
            _currentSession.StartAt = now;
            _sessionEndAt = now.AddMinutes(session.DurationMinutes);
            _pausedRemaining = TimeSpan.Zero;
            _state = session.IsBreak ? PomodoroState.Break : PomodoroState.Running;

            oldTimer = _tickTimer;
            _tickTimer = new System.Threading.Timer(_ => OnTick(), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        }
        oldTimer?.Dispose();
    }

    public void Pause()
    {
        System.Threading.Timer? timer;
        lock (_stateLock)
        {
            if (_state != PomodoroState.Running) return;
            _pausedRemaining = _sessionEndAt - DateTime.Now;
            if (_pausedRemaining < TimeSpan.Zero) _pausedRemaining = TimeSpan.Zero;
            _state = PomodoroState.Paused;
            timer = _tickTimer;
            _tickTimer = null;
        }
        timer?.Dispose();
    }

    public void Resume()
    {
        System.Threading.Timer? oldTimer;
        lock (_stateLock)
        {
            if (_state != PomodoroState.Paused || _currentSession == null) return;
            _sessionEndAt = DateTime.Now + _pausedRemaining;
            _state = PomodoroState.Running;
            oldTimer = _tickTimer;
            _tickTimer = new System.Threading.Timer(_ => OnTick(), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        }
        oldTimer?.Dispose();
    }

    public void Interrupt()
    {
        PomodoroSession? session;
        System.Threading.Timer? timer;
        lock (_stateLock)
        {
            if (_currentSession == null) return;
            session = _currentSession;
            session.Completed = false;
            _currentSession = null;
            _pausedRemaining = TimeSpan.Zero;
            _state = PomodoroState.Idle;
            timer = _tickTimer;
            _tickTimer = null;
        }
        timer?.Dispose();
        _ = SaveSessionAsync(session);
    }

    public void FinishEarly()
    {
        PomodoroSession? session;
        System.Threading.Timer? timer;
        lock (_stateLock)
        {
            if (_currentSession == null || _state is not (PomodoroState.Running or PomodoroState.Paused)) return;

            timer = _tickTimer;
            _tickTimer = null;

            session = _currentSession;
            _currentSession = null;

            var planned = TimeSpan.FromMinutes(Math.Max(0, session.DurationMinutes));
            var remaining = _state == PomodoroState.Paused
                ? _pausedRemaining
                : _sessionEndAt - DateTime.Now;
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            if (remaining > planned) remaining = planned;

            var elapsed = (int)Math.Ceiling((planned - remaining).TotalMinutes);
            session.DurationMinutes = Math.Max(1, elapsed);
            session.Completed = true;
            _pausedRemaining = TimeSpan.Zero;
            _state = PomodoroState.Idle;
        }
        timer?.Dispose();

        DispatchSessionCompleted(session);
    }

    public void ResetState()
    {
        System.Threading.Timer? timer;
        lock (_stateLock)
        {
            timer = _tickTimer;
            _tickTimer = null;
            _currentSession = null;
            _pausedRemaining = TimeSpan.Zero;
            _state = PomodoroState.Idle;
        }
        timer?.Dispose();
    }

    private void OnTick()
    {
        try
        {
            TimeSpan remaining;
            PomodoroSession? completedSession = null;
            System.Threading.Timer? timerToDispose = null;

            lock (_stateLock)
            {
                if (_currentSession == null || _state is not (PomodoroState.Running or PomodoroState.Break))
                    return;

                remaining = _sessionEndAt - DateTime.Now;
                if (remaining <= TimeSpan.Zero)
                {
                    remaining = TimeSpan.Zero;
                    completedSession = _currentSession;
                    completedSession.Completed = true;
                    _currentSession = null;
                    _pausedRemaining = TimeSpan.Zero;
                    _state = PomodoroState.Idle;
                    timerToDispose = _tickTimer;
                    _tickTimer = null;
                }
            }

            timerToDispose?.Dispose();
            DispatchTick(remaining);
            if (completedSession != null)
                DispatchSessionCompleted(completedSession);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PomodoroService] OnTick failed: {ex.Message}");
        }
    }

    private void DispatchTick(TimeSpan remaining)
    {
        try
        {
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => Tick?.Invoke(remaining));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PomodoroService] DispatchTick failed: {ex.Message}");
        }
    }

    private void DispatchSessionCompleted(PomodoroSession session)
    {
        try
        {
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
                SessionCompleted?.Invoke(session));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PomodoroService] DispatchSessionCompleted failed: {ex.Message}");
        }
    }

    // ── ログ書き込み ────────────────────────────────────────────────────────

    public async Task SaveSessionAsync(PomodoroSession session, CancellationToken ct = default)
    {
        if (session.IsBreak) return;

        var project = await GetProjectByKeyAsync(session.ProjectKey);
        if (project == null)
        {
            Debug.WriteLine($"[PomodoroService] Project not found: {session.ProjectKey}");
            return;
        }

        var dir = Path.Combine(project.AiContextContentPath, "focus_history", "pomodoro");
        Directory.CreateDirectory(dir);

        var logPath = Path.Combine(dir, $"{session.StartAt:yyyy-MM-dd}.md");
        var line = BuildLogLine(session);

        await AppendToLogAsync(logPath, session.StartAt, line, ct);
    }

    private static string BuildLogLine(PomodoroSession session)
    {
        var state = session.Completed ? "completed" : "interrupted";
        var note = string.IsNullOrWhiteSpace(session.Note) ? "" : $" — {session.Note.Trim()}";
        var task = string.IsNullOrWhiteSpace(session.TaskTitle) ? "" : $" / {session.TaskTitle}";
        return $"- {session.StartAt:HH:mm} [{session.ProjectName}{task}] {session.DurationMinutes}min {state}{note}";
    }

    private async Task AppendToLogAsync(string logPath, DateTime date, string line, CancellationToken ct)
    {
        string existing = "";
        if (File.Exists(logPath))
            existing = await File.ReadAllTextAsync(logPath, ct);

        string header = $"# Pomodoro Log {date:yyyy-MM-dd}";
        string sessionsHeader = "## Sessions";

        if (!existing.Contains(sessionsHeader))
        {
            existing = $"{header}\n\n{sessionsHeader}\n";
        }

        // ## Sessions の後に追記
        var insertIdx = existing.IndexOf(sessionsHeader, StringComparison.Ordinal) + sessionsHeader.Length;
        var after = existing[insertIdx..].TrimStart('\n');

        // Summary セクションが存在する場合はその前に挿入
        var summaryIdx = after.IndexOf("## Summary", StringComparison.Ordinal);
        if (summaryIdx >= 0)
        {
            var beforeSummary = after[..summaryIdx].TrimEnd();
            var fromSummary = after[summaryIdx..];
            existing = $"{existing[..insertIdx]}\n{beforeSummary}\n{line}\n\n{fromSummary}";
        }
        else
        {
            existing = existing.TrimEnd() + "\n" + line + "\n";
        }

        // Summary を更新
        existing = RebuildSummary(existing, date);

        await File.WriteAllTextAsync(logPath, existing, Utf8NoBom, ct);
    }

    private static string RebuildSummary(string content, DateTime date)
    {
        // Sessions 行をパース
        var lines = content.Split('\n');
        var sessionLines = lines
            .Where(l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains("min "))
            .ToList();

        int completed = sessionLines.Count(l => l.Contains("completed"));
        int interrupted = sessionLines.Count(l => l.Contains("interrupted"));
        int totalFocus = 0;

        foreach (var l in sessionLines.Where(l => l.Contains("completed") || l.Contains("interrupted")))
        {
            var m = System.Text.RegularExpressions.Regex.Match(l, @"(\d+)min");
            if (m.Success) totalFocus += int.Parse(m.Groups[1].Value);
        }

        int total = completed + interrupted;
        double rate = total > 0 ? completed * 100.0 / total : 0;
        var summary =
            $"\n## Summary\n" +
            $"- Total sessions: {completed} completed, {interrupted} interrupted\n" +
            $"- Focus time: {totalFocus} min\n" +
            $"- Completion rate: {rate:F1}%\n";

        // 既存の Summary を置換
        var summaryStart = content.IndexOf("\n## Summary", StringComparison.Ordinal);
        return summaryStart >= 0
            ? content[..summaryStart] + summary
            : content.TrimEnd() + summary;
    }

    // ── サマリー取得 ────────────────────────────────────────────────────────

    public async Task<PomodoroDailySummary?> GetDaySummaryAsync(DateTime date, CancellationToken ct = default)
    {
        var projects = await Task.Run(() => _discoveryService.GetProjectInfoList(), ct);
        int completed = 0, interrupted = 0, totalFocus = 0;

        foreach (var proj in projects)
        {
            var logPath = Path.Combine(proj.AiContextContentPath, "focus_history", "pomodoro", $"{date:yyyy-MM-dd}.md");
            if (!File.Exists(logPath)) continue;

            try
            {
                var text = await File.ReadAllTextAsync(logPath, ct);
                var sessionLines = text.Split('\n')
                    .Where(l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains("min "));

                foreach (var line in sessionLines)
                {
                    if (line.Contains("completed")) completed++;
                    else if (line.Contains("interrupted")) interrupted++;

                    var m = System.Text.RegularExpressions.Regex.Match(line, @"(\d+)min");
                    if (m.Success) totalFocus += int.Parse(m.Groups[1].Value);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[PomodoroService] GetDaySummaryAsync failed: {ex.Message}");
            }
        }

        if (completed == 0 && interrupted == 0) return null;
        int total = completed + interrupted;
        return new PomodoroDailySummary(date, completed, interrupted, totalFocus,
            total > 0 ? completed * 100.0 / total : 0);
    }

    // プロジェクト単位のサマリー (Dashboard インジケーター用)
    public async Task<PomodoroDailySummary?> GetProjectDaySummaryAsync(
        ProjectInfo project, DateTime date, CancellationToken ct = default)
    {
        var logPath = Path.Combine(project.AiContextContentPath, "focus_history", "pomodoro", $"{date:yyyy-MM-dd}.md");
        if (!File.Exists(logPath)) return null;

        try
        {
            var text = await File.ReadAllTextAsync(logPath, ct);
            int completed = 0, interrupted = 0, totalFocus = 0;

            foreach (var line in text.Split('\n')
                         .Where(l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains("min ")))
            {
                if (line.Contains("completed")) completed++;
                else if (line.Contains("interrupted")) interrupted++;
                var m = System.Text.RegularExpressions.Regex.Match(line, @"(\d+)min");
                if (m.Success) totalFocus += int.Parse(m.Groups[1].Value);
            }

            if (completed == 0 && interrupted == 0) return null;
            int total = completed + interrupted;
            return new PomodoroDailySummary(date, completed, interrupted, totalFocus,
                total > 0 ? completed * 100.0 / total : 0);
        }
        catch
        {
            return null;
        }
    }

    // ── 月次アーカイブ ──────────────────────────────────────────────────────

    public async Task ArchiveOldLogsAsync(CancellationToken ct = default)
    {
        try
        {
            var projects = await Task.Run(() => _discoveryService.GetProjectInfoList(), ct);
            foreach (var proj in projects)
                await ArchiveProjectLogsAsync(proj, ct);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PomodoroService] ArchiveOldLogsAsync failed: {ex.Message}");
        }
    }

    private static async Task ArchiveProjectLogsAsync(ProjectInfo proj, CancellationToken ct)
    {
        var dir = Path.Combine(proj.AiContextContentPath, "focus_history", "pomodoro");
        if (!Directory.Exists(dir)) return;

        var cutoff = DateTime.Today.AddDays(-ArchiveDaysThreshold);
        var entries = Directory.EnumerateFiles(dir, "????-??-??.md")
            .Select(f =>
            {
                var name = Path.GetFileNameWithoutExtension(f);
                var ok = DateTime.TryParseExact(name, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var d);
                return (Path: f, Date: d, Valid: ok);
            })
            .Where(x => x.Valid && x.Date < cutoff)
            .ToList();

        if (entries.Count == 0) return;

        // 月ごとにグループ化してアーカイブファイルに原子的に書き込んでから元ファイルを削除する
        foreach (var group in entries.GroupBy(x => x.Date.ToString("yyyy-MM", CultureInfo.InvariantCulture)))
        {
            ct.ThrowIfCancellationRequested();
            var yearMonth = group.Key;
            var archivePath = Path.Combine(dir, $"{yearMonth}.md");
            var tmpPath = Path.Combine(dir, $"{yearMonth}.md.tmp-{Guid.NewGuid():N}");
            var orderedEntries = group.OrderBy(x => x.Date).ToList();

            var existingArchive = File.Exists(archivePath)
                ? await File.ReadAllTextAsync(archivePath, ct)
                : "";
            var existingNormalized = NormalizeNewlines(existingArchive);
            var existingLines = existingNormalized.Length > 0
                ? new HashSet<string>(existingNormalized.Split('\n'), StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);

            var sb = new StringBuilder();
            if (existingArchive.Length > 0)
                sb.AppendLine(existingArchive);

            var appendedAny = false;
            foreach (var entry in orderedEntries)
            {
                var content = await File.ReadAllTextAsync(entry.Path, ct);
                var dateStr = entry.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (IsAlreadyArchived(existingNormalized, existingLines, dateStr, content))
                {
                    Debug.WriteLine($"[PomodoroService] Skipping already-archived log {entry.Path}");
                    continue;
                }

                sb.AppendLine(content);
                sb.AppendLine("---");
                appendedAny = true;
            }

            if (appendedAny)
            {
                try
                {
                    await File.WriteAllTextAsync(tmpPath, sb.ToString(), Utf8NoBom, ct);
                    File.Move(tmpPath, archivePath, overwrite: true);
                }
                catch
                {
                    try { File.Delete(tmpPath); } catch { /* ignore */ }
                    throw;
                }
            }

            // アーカイブ書込成功後にのみ元の日次ログを削除する (失敗時は再アーカイブ対象外へリネーム)
            foreach (var entry in orderedEntries)
                TryDeleteOrMarkArchived(entry.Path);

            Debug.WriteLine($"[PomodoroService] Archived to {archivePath}");
        }
    }

    private static bool IsAlreadyArchived(
        string existingNormalized,
        HashSet<string> existingLines,
        string dateStr,
        string content)
    {
        if (existingLines.Count == 0) return false;

        var header = $"# Pomodoro Log {dateStr}";
        if (existingLines.Contains(header))
            return true;

        var trimmed = NormalizeNewlines(content).Trim();
        return trimmed.Length > 0 && existingNormalized.Contains(trimmed, StringComparison.Ordinal);
    }

    private static string NormalizeNewlines(string text)
        => text.Replace("\r\n", "\n", StringComparison.Ordinal)
               .Replace('\r', '\n');

    private static void TryDeleteOrMarkArchived(string file)
    {
        try
        {
            File.Delete(file);
            return;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PomodoroService] Failed to delete archived log {file}: {ex.Message}");
        }

        try
        {
            var archivedPath = $"{file}.archived";
            if (File.Exists(archivedPath))
                archivedPath = $"{file}.archived-{Guid.NewGuid():N}";
            File.Move(file, archivedPath, overwrite: false);
            Debug.WriteLine($"[PomodoroService] Renamed undeleted archived log to {archivedPath}");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[PomodoroService] Failed to rename archived log {file}: {ex.Message}");
        }
    }

    // ── ヘルパー ────────────────────────────────────────────────────────────

    private async Task<ProjectInfo?> GetProjectByKeyAsync(string projectKey)
    {
        if (string.IsNullOrWhiteSpace(projectKey)) return null;
        var all = await Task.Run(() => _discoveryService.GetProjectInfoList());
        return all.FirstOrDefault(p => p.HiddenKey == projectKey || p.Name == projectKey);
    }

    public void Dispose()
    {
        System.Threading.Timer? timer;
        lock (_stateLock)
        {
            timer = _tickTimer;
            _tickTimer = null;
        }
        timer?.Dispose();
    }
}
