using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Curia.Models;

namespace Curia.Services;

public partial class TodayQueueTask : ObservableObject
{
    private static readonly Regex DisplayLeadingTagRx =
        new(@"^\[[^\]]+\]\s*", RegexOptions.Compiled);

    public string ProjectDisplayName { get; set; } = "";
    public string? WorkstreamId { get; set; }
    public string? WorkstreamLabel { get; set; }
    public string Title { get; set; } = "";
    public string? ParentTitle { get; set; }
    public DateTime? DueDate { get; set; }
    public string DueLabel { get; set; } = "";
    public string? AsanaUrl { get; set; }
    public string? AsanaTaskGid { get; set; }
    public bool IsSubtask { get; set; }
    /// <summary>行のチェックが付いている。Today の読み取りは未完了だけなので false。</summary>
    public bool IsCompleted { get; set; }
    public int SortBucket { get; set; }
    public int SortRank { get; set; }

    // [Mini][Domain] タグを除いた短いプロジェクト名 (Dashboard 表示用)
    public string ProjectShortName => ProjectDisplayName
        .Replace(" [Domain][Mini]", "")
        .Replace(" [Domain]", "")
        .Replace(" [Mini]", "");

    // Dashboard 表示用: 先頭タグ [XXX] を隠し、サブタスクは親タイトルを補助表示
    public string DisplayMainTitle
    {
        get
        {
            var title = NormalizeDisplayText(Title);
            return string.IsNullOrWhiteSpace(title) ? Title?.Trim() ?? "" : title;
        }
    }

    public string DisplayParentLabel
    {
        get
        {
            if (!IsSubtask || string.IsNullOrWhiteSpace(ParentTitle))
                return "";

            var parent = NormalizeDisplayText(ParentTitle);
            return string.IsNullOrWhiteSpace(parent) ? "" : $"  < {parent}";
        }
    }

    public string DisplayTitle => $"{DisplayMainTitle}{DisplayParentLabel}";

    public string DisplayText => $"[{ProjectShortName}] {DisplayTitle}";
    public bool HasWorkstream => !string.IsNullOrWhiteSpace(WorkstreamLabel);
    public string ProjectFilterLabel => HasWorkstream
        ? $"{ProjectShortName} / {WorkstreamLabel}"
        : ProjectShortName;
    public string? AsanaFilePath { get; set; }

    // tasks.md の中の位置 (0 始まり) と、読んだときの行の中身。題名が同じ行を取り違えないために使う
    public int SourceLineIndex { get; set; } = -1;
    public string SourceLine { get; set; } = "";

    /// <summary>同じ行を指すタスクかどうかの識別キー。読み直しでオブジェクトが作り直されても変わらない。</summary>
    public string CompletionKey => IsLocalOnly
        ? $"{AsanaFilePath}|{SourceLineIndex}|{SourceLine}"
        : $"{AsanaFilePath}|{AsanaTaskGid}";

    // 完了を送っている間は行を押せなくする
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool isBusy;

    public bool IsIdle => !IsBusy;

    // ローカルタスク (GID なし) もファイルパスがあれば完了可能
    private string? _parsedLine;
    private TaskRow? _row;
    public TaskRow Row
    {
        get
        {
            if (_row == null || _parsedLine != SourceLine)
            {
                _parsedLine = SourceLine;
                _row = TaskRow.Parse(SourceLine);
            }
            return _row;
        }
    }
    public bool CanComplete => Row.Writable && !string.IsNullOrWhiteSpace(AsanaFilePath);
    public bool IsLocalOnly => Row.Source == "local";
    public bool HasAsanaUrl => !string.IsNullOrWhiteSpace(AsanaUrl);

    // Stable local IDs distinguish rows with identical titles across workstreams.
    public string SnoozeKey => Row.Source == "local" ? $"{AsanaFilePath}|{Row.Id}" : !string.IsNullOrEmpty(AsanaTaskGid)
        ? AsanaTaskGid
        : $"{ProjectShortName}|{Title}";

    // "overdue" | "today" | "soon" | "normal"
    public string DueBucket => SortBucket switch
    {
        0 => "overdue",
        1 => "today",
        2 => "soon",
        _ => "normal"
    };

    // Dashboard の見出し。並びは SortBucket のまま
    public string DueGroup => SortBucket switch
    {
        0 => "Overdue",
        1 => "Today",
        2 => "Next 2 days",
        _ => "Later"
    };

    // 見出しと重ならない、行の右に出す短い期限
    public string DueShortLabel => SortBucket switch
    {
        0 => $"{SortRank}d late",
        1 => "",
        5 => "No due",
        _ => $"{SortRank}d"
    };

    // 2 行目: プロジェクト名 · ワークストリーム · 親タスク
    public string DisplaySubText => string.Join(" · ", new[]
        {
            ProjectShortName,
            WorkstreamLabel?.Trim() ?? "",
            IsSubtask ? NormalizeDisplayText(ParentTitle) : "",
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public string RowToolTip => DueDate is { } due
        ? $"{DisplayMainTitle}\n{DisplaySubText}\nDue {due:yyyy/MM/dd}"
        : $"{DisplayMainTitle}\n{DisplaySubText}\nNo due date";

    private static string NormalizeDisplayText(string? s)
        => string.IsNullOrWhiteSpace(s)
            ? ""
            : DisplayLeadingTagRx.Replace(s, "").Trim();
}

/// <summary>tasks.md の変えた 1 行。</summary>
public sealed record TaskLineChange(int LineIndex, string Before, string After);

/// <summary>完了にしたときに変えた行の記録。Undo はこの行だけを戻す。</summary>
public sealed record TaskFileChange(string Path, IReadOnlyList<TaskLineChange> Lines);

public class TodayQueueService
{
    private readonly ConfigService _configService;
    private readonly FileEncodingService _fileEncodingService;

    // Snooze 状態: key → snooze解除日時
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _snooze = new();
    private bool _snoozeLoaded;

    // PS1 の TabTodayQueue.ps1 から移植したパターン
    private static readonly Regex TopLevelAnyRx =
        new(@"^\s{0,2}-\s+\[[ x]\]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex TopLevelUncheckedRx =
        new(@"^\s{0,2}-\s+\[ \]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex SubtaskUncheckedRx =
        new(@"^\s{4}-\s+\[ \]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex SubtaskAnyRx =
        new(@"^\s{4}-\s+\[[ x]\]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex DueDateRx =
        new(@"\(Due:\s*(\d{4}-\d{2}-\d{2})\)", RegexOptions.Compiled);
    private static readonly Regex RoleTagRx =
        new(@"^\[(?:Owner|Collab|Other)\]\s*", RegexOptions.Compiled);
    private static readonly Regex ColaboTagRx =
        new(@"^\[Collab\]", RegexOptions.Compiled);
    private static readonly Regex OtherTagRx =
        new(@"^\[Other\]", RegexOptions.Compiled);
    private static readonly Regex InProgressHeadingRx =
        new(@"^\s*#{2,3}\s*In\s+Progress\b", RegexOptions.Compiled);
    private static readonly Regex DoneHeadingRx =
        new(@"^\s*#{2,3}\s*Completed\b", RegexOptions.Compiled);

    public TodayQueueService(ConfigService configService, FileEncodingService fileEncodingService)
    {
        _configService = configService;
        _fileEncodingService = fileEncodingService;
    }

    /// <summary>
    /// 指定プロジェクトの tasks.md から未完了タスクを抽出する。
    /// PS1: Get-TodayQueueTasksFromProject 相当。
    /// </summary>
    public List<TodayQueueTask> ParseTasksFromProject(ProjectInfo info)
        => ParseProject(info, includeCompleted: false);

    /// <summary>Tasks 画面用。完了済みの行 (Completed セクションを含む) も読む。</summary>
    public List<TodayQueueTask> ParseAllTasksFromProject(ProjectInfo info)
        => ParseProject(info, includeCompleted: true);

    private List<TodayQueueTask> ParseProject(ProjectInfo info, bool includeCompleted)
    {
        var tasks = new List<TodayQueueTask>();

        var rootAsanaPath = Path.Combine(info.AiContextPath, "obsidian_notes", "tasks.md");
        tasks.AddRange(ParseTasksFromAsanaFile(rootAsanaPath, info.DisplayName, includeCompleted: includeCompleted));

        var workstreamsAsanaRoot = Path.Combine(info.AiContextPath, "obsidian_notes", "workstreams");
        if (Directory.Exists(workstreamsAsanaRoot))
        {
            // context 側で管理されている状態を優先して参照するが、
            // 実ディレクトリにだけ存在する workstream も拾う。
            var closedIds = info.Workstreams
                .Where(w => w.IsClosed)
                .Select(w => w.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var labelById = info.Workstreams
                .GroupBy(w => w.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => string.IsNullOrWhiteSpace(g.First().Label) ? g.Key : g.First().Label,
                    StringComparer.OrdinalIgnoreCase);

            foreach (var wsDir in Directory.EnumerateDirectories(workstreamsAsanaRoot))
            {
                var wsId = Path.GetFileName(wsDir);
                if (string.IsNullOrWhiteSpace(wsId)) continue;
                if (closedIds.Contains(wsId)) continue;

                var wsLabel = labelById.TryGetValue(wsId, out var mappedLabel) ? mappedLabel : wsId;
                var wsAsanaPath = Path.Combine(wsDir, "tasks.md");
                tasks.AddRange(ParseTasksFromAsanaFile(wsAsanaPath, info.DisplayName, wsId, wsLabel, includeCompleted));
            }
        }

        return tasks;
    }

    private List<TodayQueueTask> ParseTasksFromAsanaFile(
        string asanaPath,
        string projectDisplayName,
        string? workstreamId = null,
        string? workstreamLabel = null,
        bool includeCompleted = false)
    {
        if (!File.Exists(asanaPath)) return [];

        string[] lines;
        try
        {
            lines = Regex.Split(_fileEncodingService.ReadFile(asanaPath).content, @"\r\n|\n|\r");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TodayQueue] Failed to read '{asanaPath}': {ex.Message}");
            return [];
        }

        var normalizedWorkstreamLabel = string.IsNullOrWhiteSpace(workstreamLabel)
            ? workstreamId
            : workstreamLabel.Trim();

        var tasks = new List<TodayQueueTask>();
        bool inProgress = false;
        TodayQueueTask? currentParent = null;

        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var line = lines[lineIndex];
            if (InProgressHeadingRx.IsMatch(line)) { inProgress = true; currentParent = null; continue; }
            if (DoneHeadingRx.IsMatch(line)) { inProgress = includeCompleted; currentParent = null; continue; }
            if (!inProgress) continue;

            // --- トップレベルタスク (チェック済み/未チェック両方でパース) ---
            var topAny = TopLevelAnyRx.Match(line);
            if (topAny.Success)
            {
                var body = topAny.Groups[1].Value.Trim();
                if (string.IsNullOrWhiteSpace(body) || body.StartsWith("<!-- Memo area"))
                {
                    currentParent = null;
                    continue;
                }

                var dueDate = ParseDueDate(body);
                var (asanaUrl, asanaGid) = ParseAsanaLink(body);
                var title = StripExtras(body);

                var task = new TodayQueueTask
                {
                    ProjectDisplayName = projectDisplayName,
                    WorkstreamId = workstreamId,
                    WorkstreamLabel = normalizedWorkstreamLabel,
                    Title = string.IsNullOrWhiteSpace(title) ? "(untitled task)" : title,
                    DueDate = dueDate,
                    AsanaUrl = asanaUrl,
                    AsanaTaskGid = asanaGid,
                    AsanaFilePath = asanaPath,
                    SourceLineIndex = lineIndex,
                    SourceLine = line,
                    IsSubtask = false,
                    IsCompleted = !TopLevelUncheckedRx.IsMatch(line),
                };
                // [コラボ]/[他] の親でも currentParent に設定する。
                // これにより配下に [担当] サブタスクがある場合にそれを拾える。
                currentParent = task;

                // [コラボ]/[他] は親タスク自体はリストに追加しない。未チェックの [担当] のみ追加。
                if (!ColaboTagRx.IsMatch(body) && !OtherTagRx.IsMatch(body)
                    && (includeCompleted || TopLevelUncheckedRx.IsMatch(line)))
                    tasks.Add(task);
                continue;
            }

            // --- サブタスク (4スペースインデント, includeCompleted でなければ未チェックのみ) ---
            if (currentParent != null)
            {
                var sub = (includeCompleted ? SubtaskAnyRx : SubtaskUncheckedRx).Match(line);
                if (sub.Success)
                {
                    var body = sub.Groups[1].Value.Trim();
                    if (string.IsNullOrWhiteSpace(body) || body.StartsWith("<!--")) continue;
                    if (ColaboTagRx.IsMatch(body) || OtherTagRx.IsMatch(body)) continue;

                    var dueDate = ParseDueDate(body);
                    var (asanaUrl, asanaGid) = ParseAsanaLink(body);
                    var title = StripExtras(body);

                    tasks.Add(new TodayQueueTask
                    {
                        ProjectDisplayName = currentParent.ProjectDisplayName,
                        WorkstreamId = currentParent.WorkstreamId,
                        WorkstreamLabel = currentParent.WorkstreamLabel,
                        Title = string.IsNullOrWhiteSpace(title) ? "(untitled subtask)" : title,
                        ParentTitle = currentParent.Title,
                        DueDate = dueDate,
                        AsanaUrl = asanaUrl,
                        AsanaTaskGid = asanaGid,
                        AsanaFilePath = asanaPath,
                        SourceLineIndex = lineIndex,
                        SourceLine = line,
                        IsSubtask = true,
                        IsCompleted = !SubtaskUncheckedRx.IsMatch(line),
                    });
                }
            }
        }

        return tasks;
    }

    // ---- Snooze 管理 ----

    private string SnoozeFilePath =>
        Path.Combine(_configService.ConfigDir, "today_queue_snooze.json");

    public void EnsureSnoozeLoaded()
    {
        if (_snoozeLoaded) return;
        _snoozeLoaded = true;
        try
        {
            if (!File.Exists(SnoozeFilePath)) return;
            var raw = File.ReadAllText(SnoozeFilePath, Encoding.UTF8);
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(raw);
            if (dict == null) return;
            var now = DateTime.Now;
            foreach (var kv in dict)
            {
                if (DateTime.TryParse(kv.Value, out var dt) && dt > now)
                    _snooze[kv.Key] = dt;
            }
        }
        catch { }
    }

    private void SaveSnooze()
    {
        try
        {
            var now = DateTime.Now;
            var obj = _snooze
                .Where(kv => kv.Value > now)
                .ToDictionary(kv => kv.Key, kv => kv.Value.ToString("o"));
            var json = JsonSerializer.Serialize(obj);
            Directory.CreateDirectory(Path.GetDirectoryName(SnoozeFilePath)!);
            File.WriteAllText(SnoozeFilePath, json, Encoding.UTF8);
        }
        catch { }
    }

    private string ReasonPath(string key) => Path.Combine(_configService.ConfigDir, "check-ins", TaskRow.Hash(key) + ".json");
    public string Reason(string key)
    {
        var path = ReasonPath(key);
        return CheckAgain(key) != null && File.Exists(path) ? MemoryService.Load(path, "") : "";
    }

    public void SnoozeTask(string key, DateTime? checkAgain = null, string reason = "")
    {
        EnsureSnoozeLoaded();
        if (reason.Length > 0 || File.Exists(ReasonPath(key))) MemoryService.Store(ReasonPath(key), reason);
        _snooze[key] = checkAgain?.Date ?? DateTime.Today.AddDays(1);
        SaveSnooze();
    }

    public void ClearCheckIn(string key)
    {
        if (_snooze.TryRemove(key, out _)) SaveSnooze();
    }

    public void UnsnoozeAll()
    {
        _snooze.Clear();
        SaveSnooze();
    }

    public DateTime? CheckAgain(string key)
    {
        EnsureSnoozeLoaded();
        return _snooze.TryGetValue(key, out var until) && until > DateTime.Now ? until : null;
    }

    public bool IsSnoozed(string key)
    {
        EnsureSnoozeLoaded();
        if (!_snooze.TryGetValue(key, out var until)) return false;
        if (until > DateTime.Now) return true;
        _snooze.TryRemove(key, out _); // 期限切れを削除
        return false;
    }

    public int GetSnoozeCount(IEnumerable<TodayQueueTask> tasks)
        => tasks.Count(t => IsSnoozed(t.SnoozeKey));

    // ---- タスク取得 ----

    /// <summary>
    /// 全プロジェクトのタスクを収集し、優先度順にソートして上位 limit 件を返す。
    /// </summary>
    public List<TodayQueueTask> GetAllTasksSorted(IEnumerable<ProjectInfo> projects, int limit)
    {
        var all = new List<TodayQueueTask>();
        foreach (var p in projects)
            all.AddRange(ParseTasksFromProject(p));

        var today = DateTime.Today;
        foreach (var t in all)
        {
            var (bucket, rank, label) = GetPriority(t.DueDate, today);
            t.SortBucket = bucket;
            t.SortRank = rank;
            t.DueLabel = label;
        }

        return [.. all
            .OrderBy(t => t.SortBucket)
            .ThenBy(t => t.SortRank)
            .ThenBy(t => t.ProjectDisplayName)
            .ThenBy(t => t.Title)
            .Take(limit)];
    }

    private static DateTime? ParseDueDate(string body)
    {
        if (DateTimeOffset.TryParse(TaskRow.Parse(body).DueAt, out var timed)) return timed.LocalDateTime;
        var m = DueDateRx.Match(body);
        if (!m.Success) return null;
        if (DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", null,
            System.Globalization.DateTimeStyles.None, out var d))
            return d;
        return null;
    }

    private static (string? Url, string? Gid) ParseAsanaLink(string body)
    {
        var row = TaskRow.Parse(body);
        if (row.Source != "asana") return (null, null);
        return ($"https://app.asana.com/0/0/{row.Id}", row.Id);
    }

    private static string StripExtras(string body)
    {
        return RoleTagRx.Replace(TaskRow.Clean(body), "").Trim();
    }

    // PS1: Get-TodayQueuePriority 相当
    private static (int Bucket, int Rank, string Label) GetPriority(DateTime? dueDate, DateTime today)
    {
        if (dueDate == null) return (5, 9999, "No due");
        int days = (int)(dueDate.Value.Date - today).TotalDays;
        if (days < 0) return (0, Math.Abs(days), $"Overdue {Math.Abs(days)}d");
        if (days == 0) return (1, 0, "Today");
        if (days <= 2) return (2, days, $"In {days}d");
        if (days <= 7) return (3, days, $"In {days}d");
        return (4, days, $"In {days}d");
    }
}
