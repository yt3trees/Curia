using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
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
    public bool CanComplete => !string.IsNullOrWhiteSpace(AsanaTaskGid)
                            || !string.IsNullOrWhiteSpace(AsanaFilePath);
    // ローカル専用かどうか (API 不要で完了可能)
    public bool IsLocalOnly => string.IsNullOrWhiteSpace(AsanaTaskGid);
    public bool HasAsanaUrl => !string.IsNullOrWhiteSpace(AsanaUrl);

    // Snooze の識別キー: Asana GID があればそれを使い、なければ "ProjectShortName|Title"
    public string SnoozeKey => !string.IsNullOrEmpty(AsanaTaskGid)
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

public enum TaskFileRestoreResult { Restored, FileChanged, Failed }

public class TodayQueueService
{
    private readonly ConfigService _configService;
    private readonly FileEncodingService _fileEncodingService;
    private static readonly HttpClient _http = new();

    // Snooze 状態: key → snooze解除日時
    private Dictionary<string, DateTime> _snooze = [];
    private bool _snoozeLoaded;

    // 続けて完了したときに、同じ tasks.md の読み書きが重ならないようにする
    private readonly object _fileGate = new();

    // PS1 の TabTodayQueue.ps1 から移植したパターン
    private static readonly Regex TopLevelAnyRx =
        new(@"^\s{0,2}-\s+\[[ x]\]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex TopLevelUncheckedRx =
        new(@"^\s{0,2}-\s+\[ \]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex SubtaskUncheckedRx =
        new(@"^\s{4}-\s+\[ \]\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex DueDateRx =
        new(@"\(Due:\s*(\d{4}-\d{2}-\d{2})\)", RegexOptions.Compiled);
    private static readonly Regex AsanaUrlRx =
        new(@"\[\[Asana\]\((https?://[^)]+)\)\]", RegexOptions.Compiled);
    private static readonly Regex AsanaGidRx =
        new(@"/(\d+)$", RegexOptions.Compiled);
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
    {
        var tasks = new List<TodayQueueTask>();

        var rootAsanaPath = Path.Combine(info.AiContextPath, "obsidian_notes", "tasks.md");
        tasks.AddRange(ParseTasksFromAsanaFile(rootAsanaPath, info.DisplayName));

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
                tasks.AddRange(ParseTasksFromAsanaFile(wsAsanaPath, info.DisplayName, wsId, wsLabel));
            }
        }

        return tasks;
    }

    private static List<TodayQueueTask> ParseTasksFromAsanaFile(
        string asanaPath,
        string projectDisplayName,
        string? workstreamId = null,
        string? workstreamLabel = null)
    {
        if (!File.Exists(asanaPath)) return [];

        string[] lines;
        try
        {
            lines = File.ReadAllLines(asanaPath, Encoding.UTF8);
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
            if (DoneHeadingRx.IsMatch(line)) { inProgress = false; currentParent = null; continue; }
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
                };
                // [コラボ]/[他] の親でも currentParent に設定する。
                // これにより配下に [担当] サブタスクがある場合にそれを拾える。
                currentParent = task;

                // [コラボ]/[他] は親タスク自体はリストに追加しない。未チェックの [担当] のみ追加。
                if (!ColaboTagRx.IsMatch(body) && !OtherTagRx.IsMatch(body) && TopLevelUncheckedRx.IsMatch(line))
                    tasks.Add(task);
                continue;
            }

            // --- サブタスク (4スペースインデント, 未チェックのみ) ---
            if (currentParent != null)
            {
                var sub = SubtaskUncheckedRx.Match(line);
                if (sub.Success)
                {
                    var body = sub.Groups[1].Value.Trim();
                    if (string.IsNullOrWhiteSpace(body) || body.StartsWith("<!--")) continue;
                    if (ColaboTagRx.IsMatch(body) || OtherTagRx.IsMatch(body)) continue;

                    var dueDate = ParseDueDate(body) ?? currentParent.DueDate;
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

    public void SnoozeTask(string key)
    {
        EnsureSnoozeLoaded();
        _snooze[key] = DateTime.Today.AddDays(1); // 明日まで snooze
        SaveSnooze();
    }

    public void UnsnoozeAll()
    {
        _snooze.Clear();
        SaveSnooze();
    }

    public bool IsSnoozed(string key)
    {
        EnsureSnoozeLoaded();
        if (!_snooze.TryGetValue(key, out var until)) return false;
        if (until > DateTime.Now) return true;
        _snooze.Remove(key); // 期限切れを削除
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

    /// <summary>
    /// Asana API で指定タスクを完了にする。
    /// PS1: Invoke-TodayQueueCompleteAsanaTask 相当。
    /// </summary>
    public async Task<(bool Success, string Message)> CompleteAsanaTaskAsync(string taskGid)
        => await SetAsanaTaskCompletedAsync(taskGid, true);

    /// <summary>Asana タスクの完了状態を更新する。Agent の Undo 操作でも使用する。</summary>
    public async Task<(bool Success, string Message)> SetAsanaTaskCompletedAsync(string taskGid, bool completed, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(taskGid))
            return (false, "This task has no Asana ID.");

        var token = GetAsanaToken();
        if (string.IsNullOrWhiteSpace(token))
            return (false, "The Asana token isn’t set. Add it in Settings, or set ASANA_TOKEN.");

        try
        {
            var uri = $"https://app.asana.com/api/1.0/tasks/{taskGid}";
            var body = JsonSerializer.Serialize(new { data = new { completed } });
            var req = new HttpRequestMessage(HttpMethod.Put, uri)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var resp = await _http.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
                return (true, completed
                    ? $"Marked as done in Asana ({taskGid})"
                    : $"Reopened in Asana ({taskGid})");

            var err = await resp.Content.ReadAsStringAsync(ct);
            return (false, (int)resp.StatusCode == 401
                ? "Asana didn’t accept the token. Check it in Settings."
                : $"Asana returned an error ({(int)resp.StatusCode}). {ReadAsanaError(err)}".TrimEnd());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TodayQueue] SetAsanaTaskCompletedAsync error: {ex}");
            return (false, ex is OperationCanceledException
                ? "Asana didn’t respond in time."
                : "Asana couldn’t be reached. Check your connection.");
        }
    }

    // {"errors":[{"message":"..."}]} から理由の文だけを取り出す。形が違えば空
    private static string ReadAsanaError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.GetProperty("errors")[0].GetProperty("message").GetString() ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>
    /// Asana API でタスクの期日を更新する。dueAt が空でない場合は due_at、そうでなければ due_on を使用。
    /// </summary>
    public async Task<(bool Success, string Message)> UpdateDueDateAsync(
        string taskGid, string dueOn, string dueAt = "")
    {
        if (string.IsNullOrWhiteSpace(taskGid))
            return (false, "Asana task GID not found.");

        var token = GetAsanaToken();
        if (string.IsNullOrWhiteSpace(token))
            return (false, "Asana token not configured.");

        try
        {
            var uri  = $"https://app.asana.com/api/1.0/tasks/{taskGid}";
            object payload;
            if (!string.IsNullOrWhiteSpace(dueAt))
                payload = new { data = new { due_at = dueAt } };
            else if (!string.IsNullOrWhiteSpace(dueOn))
                payload = new { data = new { due_on = dueOn } };
            else
                payload = new { data = new { due_on = (string?)null } };

            var body = JsonSerializer.Serialize(payload);
            var req  = new HttpRequestMessage(HttpMethod.Put, uri)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var resp = await _http.SendAsync(req);
            if (resp.IsSuccessStatusCode)
                return (true, "Due date updated.");

            var err     = await resp.Content.ReadAsStringAsync();
            var snippet = err.Length > 200 ? err[..200] : err;
            return (false, $"Asana API error: {(int)resp.StatusCode} {snippet}");
        }
        catch (Exception ex)
        {
            return (false, $"Asana API error: {ex.Message}");
        }
    }

    /// <summary>
    /// tasks.md 内の該当タスク行の (Due: ...) を更新・挿入・削除する。
    /// dueOn が空なら既存の Due 記述を除去する。
    /// </summary>
    public void UpdateDueDateInFile(TodayQueueTask task, string dueOn)
    {
        if (string.IsNullOrWhiteSpace(task.AsanaFilePath) || !File.Exists(task.AsanaFilePath)) return;
        if (string.IsNullOrWhiteSpace(task.AsanaTaskGid)) return;

        try
        {
            var (content, encoding) = _fileEncodingService.ReadFile(task.AsanaFilePath);
            var gid = Regex.Escape(task.AsanaTaskGid);
            string updated;

            if (string.IsNullOrWhiteSpace(dueOn))
            {
                // Due 削除: GID を含む行から (Due: ...) を取り除く
                var removePattern = @"(?m)^([ \t]*-\s+\[[ x]\].*" + gid + @".*?)\s*\(Due:\s*\d{4}-\d{2}-\d{2}\)(.*)$";
                updated = Regex.Replace(content, removePattern, "$1$2",
                    RegexOptions.None, TimeSpan.FromSeconds(5));
            }
            else
            {
                // 既存の (Due: ...) を置換
                var replacePattern = @"(?m)^([ \t]*-\s+\[[ x]\].*" + gid + @".*?)\(Due:\s*\d{4}-\d{2}-\d{2}\)(.*)$";
                updated = Regex.Replace(content, replacePattern, $"$1(Due: {dueOn})$2",
                    RegexOptions.None, TimeSpan.FromSeconds(5));

                if (updated == content)
                {
                    // Due がない行 → [[Asana...]] の直前に挿入
                    var insertPattern = @"(?m)^([ \t]*-\s+\[[ x]\].*" + gid + @".*?)(\s*\[\[Asana\].*)$";
                    updated = Regex.Replace(content, insertPattern, $"$1 (Due: {dueOn})$2",
                        RegexOptions.None, TimeSpan.FromSeconds(5));
                }
            }

            if (updated != content)
                _fileEncodingService.WriteFile(task.AsanaFilePath, updated, encoding);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[TodayQueue] UpdateDueDateInFile error: {ex}");
        }
    }

    /// <summary>
    /// tasks.md 内の該当タスク行のチェックボックスを [ ] から [x] に更新する。
    /// 変えた行の記録を返す。該当する行がなければ Change も Error も null。
    /// </summary>
    public (TaskFileChange? Change, string? Error) MarkTaskCompletedInFile(TodayQueueTask task)
    {
        if (string.IsNullOrWhiteSpace(task.AsanaTaskGid)) return (null, null);

        // GID を含む未完了の行を全部変える
        var rx = new Regex(@"^[ \t]*-\s+\[ \].*" + Regex.Escape(task.AsanaTaskGid));
        return CheckLines(task, (lines, _) =>
            [.. Enumerable.Range(0, lines.Count).Where(i => rx.IsMatch(lines[i].Text))]);
    }

    /// <summary>
    /// ローカルタスク (GID なし) のチェックボックスを [ ] → [x] に更新する。
    /// 読んだときの行の位置と中身で特定する。題名が同じ別の行は変えない。
    /// </summary>
    public (TaskFileChange? Change, string? Error) MarkLocalTaskCompletedInFile(TodayQueueTask task)
    {
        var (change, error) = CheckLines(task, (lines, encoding) =>
        {
            bool IsSource(int i) => AsParsed(lines[i].Text, encoding) == task.SourceLine;

            if (task.SourceLineIndex >= 0 && task.SourceLineIndex < lines.Count && IsSource(task.SourceLineIndex))
                return [task.SourceLineIndex];

            // 上に行が足されるなどして位置がずれたときは、同じ中身の行が 1 つだけなら続ける
            var same = Enumerable.Range(0, lines.Count).Where(IsSource).ToList();
            return same.Count == 1 ? same : [];
        });
        return change == null && error == null
            ? (null, "Its line in tasks.md has changed. Refresh and try again.")
            : (change, error);
    }

    /// <summary>
    /// 完了で変えた行だけを元に戻す。1 行でも中身が変わっていたら何も書き換えない。
    /// </summary>
    public TaskFileRestoreResult RestoreLinesInFile(TaskFileChange change)
    {
        lock (_fileGate)
        {
            try
            {
                if (!File.Exists(change.Path)) return TaskFileRestoreResult.FileChanged;
                var (content, encoding) = _fileEncodingService.ReadFile(change.Path);
                var lines = SplitLines(content);
                if (change.Lines.Any(c => c.LineIndex >= lines.Count || lines[c.LineIndex].Text != c.After))
                    return TaskFileRestoreResult.FileChanged;

                _fileEncodingService.WriteFile(change.Path,
                    ReplaceLines(content, lines, change.Lines.Select(c => (c.LineIndex, c.Before))), encoding);
                return TaskFileRestoreResult.Restored;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[TodayQueue] RestoreLinesInFile error: {ex}");
                return TaskFileRestoreResult.Failed;
            }
        }
    }

    private static readonly Regex UncheckedBoxRx =
        new(@"^([ \t]*-\s+)\[ \]", RegexOptions.Compiled);

    private (TaskFileChange? Change, string? Error) CheckLines(
        TodayQueueTask task,
        Func<List<(int Start, string Text)>, string, List<int>> findLines)
    {
        lock (_fileGate)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(task.AsanaFilePath) || !File.Exists(task.AsanaFilePath))
                    return (null, "tasks.md wasn’t found.");

                var (content, encoding) = _fileEncodingService.ReadFile(task.AsanaFilePath);
                var lines = SplitLines(content);
                var changes = findLines(lines, encoding)
                    .Select(i => new TaskLineChange(i, lines[i].Text, UncheckedBoxRx.Replace(lines[i].Text, "$1[x]")))
                    .Where(c => c.Before != c.After)
                    .ToList();
                if (changes.Count == 0) return (null, null);

                _fileEncodingService.WriteFile(task.AsanaFilePath,
                    ReplaceLines(content, lines, changes.Select(c => (c.LineIndex, c.After))), encoding);
                return (new TaskFileChange(task.AsanaFilePath, changes), null);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[TodayQueue] CheckLines error: {ex}");
                return (null, ex is IOException
                    ? "tasks.md couldn’t be written. Another app may be using it."
                    : $"tasks.md couldn’t be written ({ex.GetType().Name}).");
            }
        }
    }

    // 行の数え方は File.ReadAllLines と同じ (\r\n、\n、\r)。改行そのものは content に残す
    private static List<(int Start, string Text)> SplitLines(string content)
    {
        var lines = new List<(int, string)>();
        int start = 0;
        while (start < content.Length)
        {
            int end = content.AsSpan(start).IndexOfAny('\r', '\n');
            end = end < 0 ? content.Length : start + end;
            lines.Add((start, content[start..end]));
            start = end + (end + 1 < content.Length && content[end] == '\r' && content[end + 1] == '\n' ? 2 : 1);
        }
        return lines;
    }

    private static string ReplaceLines(
        string content, List<(int Start, string Text)> lines, IEnumerable<(int Index, string Text)> replacements)
    {
        var sb = new StringBuilder(content);
        foreach (var (index, text) in replacements.OrderByDescending(r => r.Index))
            sb.Remove(lines[index].Start, lines[index].Text.Length).Insert(lines[index].Start, text);
        return sb.ToString();
    }

    // 一覧は tasks.md を常に UTF-8 として読んでいる。Shift_JIS のファイルでも比べられるよう、同じ読み方に直す
    private static string AsParsed(string line, string encoding)
        => encoding == "SJIS"
            ? Encoding.UTF8.GetString(Encoding.GetEncoding("shift_jis").GetBytes(line))
            : line;

    // PS1: Get-TodayQueueAsanaToken 相当
    private string GetAsanaToken()
    {
        var envToken = Environment.GetEnvironmentVariable("ASANA_TOKEN");
        if (!string.IsNullOrWhiteSpace(envToken)) return envToken;

        return _configService.LoadAsanaGlobalConfig().AsanaToken?.Trim() ?? "";
    }

    private static DateTime? ParseDueDate(string body)
    {
        var m = DueDateRx.Match(body);
        if (!m.Success) return null;
        if (DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", null,
            System.Globalization.DateTimeStyles.None, out var d))
            return d;
        return null;
    }

    private static (string? Url, string? Gid) ParseAsanaLink(string body)
    {
        var m = AsanaUrlRx.Match(body);
        if (!m.Success) return (null, null);
        var url = m.Groups[1].Value;
        var urlBase = url.Split('?')[0].TrimEnd('/');
        var gidMatch = AsanaGidRx.Match(urlBase);
        var gid = gidMatch.Success ? gidMatch.Groups[1].Value : null;
        return (url, gid);
    }

    private static string StripExtras(string body)
    {
        var s = AsanaUrlRx.Replace(body, "").Trim();
        s = DueDateRx.Replace(s, "").Trim();
        s = RoleTagRx.Replace(s, "");
        return s.Trim();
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
