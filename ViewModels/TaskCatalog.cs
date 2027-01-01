using System.Globalization;
using System.IO;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;

namespace Curia.ViewModels;

// Tasks 画面の一覧。tasks.md の行と作業票を案件・workstream ごとに突き合わせ、
// 絞り込みと並べ替えをする。画面の型には依存しない。

/// <summary>一覧の状態グループ。done は cancelled を含む。</summary>
public static class TaskGroups
{
    public static readonly IReadOnlyList<string> Order =
    [
        TaskBriefStatus.Review, TaskBriefStatus.Doing, TaskBriefStatus.Todo, TaskBriefStatus.Blocked, TaskBriefStatus.Done,
    ];

    public static string Of(string status) => status == TaskBriefStatus.Cancelled ? TaskBriefStatus.Done : status;

    public static string LabelKey(string status) => status switch
    {
        TaskBriefStatus.Review => "Str_Tasks_StatusReview",
        TaskBriefStatus.Doing => "Str_Tasks_StatusDoing",
        TaskBriefStatus.Todo => "Str_Tasks_StatusTodo",
        TaskBriefStatus.Blocked => "Str_Tasks_StatusBlocked",
        TaskBriefStatus.Cancelled => "Str_Tasks_StatusCancelled",
        _ => "Str_Tasks_StatusDone",
    };

    public static string AssigneeLabel(string assignee)
    {
        var option = TaskBriefAssignee.Options.FirstOrDefault(o => o.Value == assignee);
        return option.LabelKey != null ? Loc.Get(option.LabelKey) : TaskBriefAssignee.KindOf(assignee);
    }
}

/// <summary>一覧の 1 件。作業票 (Board)、tasks.md の行 (Row)、またはその両方。読み込み時点の内容で、書き換えない。</summary>
public sealed class TaskEntry
{
    public required ProjectInfo Project { get; init; }
    public string Workstream { get; init; } = "";
    public string WorkstreamLabel { get; init; } = "";
    public TodayQueueTask? Row { get; init; }
    public TaskBoardItem? Board { get; init; }
    /// <summary>閉じた・未登録の workstream の行は読むだけ。</summary>
    public bool CanWrite { get; init; } = true;

    public TaskBrief? Brief => Board?.Document.Brief;
    public string BriefId => Brief?.Id ?? "";
    public bool HasBrief => Board != null;

    /// <summary>行との紐付けの値 (local:&lt;id&gt; / asana:&lt;id&gt;)。行も ref もなければ brief:&lt;ID&gt;。</summary>
    public string RowKey => Row != null ? Row.Row.Source + ":" + Row.Row.Id
        : Brief is { Ref.Length: > 0 } ? Brief.Ref : "brief:" + BriefId;
    public int LineIndex => Row?.SourceLineIndex ?? -1;

    public string Title
    {
        get
        {
            if (Row != null) return Row.DisplayMainTitle;
            if (!string.IsNullOrWhiteSpace(Board!.Title)) return Board.Title;
            var purpose = TaskBriefBody.GetSection(Brief!.Body, TaskBriefBody.Purpose) ?? "";
            var first = purpose.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
            return first ?? BriefId;
        }
    }

    public string Status => Board?.Status ?? (Row!.IsCompleted ? TaskBriefStatus.Done : TaskBriefStatus.Todo);
    public string Group => TaskGroups.Of(Status);
    public string StatusLabel => Loc.Get(TaskGroups.LabelKey(Status));
    public string GroupLabel => Loc.Get(TaskGroups.LabelKey(Group));
    public string Assignee => Brief?.Assignee ?? "";
    public string AssigneeLabel => TaskGroups.AssigneeLabel(Assignee);
    public string Body => Brief?.Body ?? "";

    public DateTime? DueDate => Row?.DueDate ?? (DateTime.TryParseExact(Board?.Due, "yyyy-MM-dd",
        CultureInfo.InvariantCulture, DateTimeStyles.None, out var due) ? due : null);
    public string DueText => DueDate is not { } due ? ""
        : due.ToString(due.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string Priority => Board?.Priority is { Length: > 0 } p ? p : Row?.Row.Priority ?? "";

    public string ProjectName => Project.DisplayName;
    public string ProjectLabel => Workstream.Length == 0 ? Project.Name : $"{Project.Name} / {WorkstreamLabel}";

    /// <summary>最新の進捗 1 行。なければ空。</summary>
    public string Progress
    {
        get
        {
            if (Board is not { History.Count: > 0 }) return "";
            var last = Board.History[^1];
            var line = last.Summary.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
            return $"{last.Source}: {line}";
        }
    }

    public bool HasOpenClaim => Board?.Claim is { IsOpen: true };
    public bool IsNoResponse => HasOpenClaim && Board!.ClaimState == "no_response";

    /// <summary>一覧の 2 行目: 案件 · 担当 · 期限。</summary>
    public string SubText => string.Join(" · ", new[]
        {
            ProjectLabel,
            Assignee.Length == 0 ? "" : AssigneeLabel,
            DueText,
            IsNoResponse ? Loc.Get("Str_Tasks_NoResponse") : "",
        }.Where(s => s.Length > 0));
}

/// <summary>Today 欄などから開きたいタスク。</summary>
public sealed record TaskTarget(string Project, string Workstream, string RowKey, int LineIndex)
{
    public static TaskTarget From(TodayQueueTask task) => new(task.ProjectDisplayName, task.WorkstreamId ?? "",
        task.Row.Source + ":" + task.Row.Id, task.SourceLineIndex);
}

/// <summary>絞り込みの条件。Status "" は完了以外すべて。Project / Assignee の null はすべて、Assignee "" は未割当。</summary>
public sealed record TaskFilter(string Status = "", string? Project = null, string? Assignee = null, string Search = "");

public sealed record TaskCatalogResult(IReadOnlyList<TaskEntry> Entries, IReadOnlyList<string> Errors);

public static class TaskCatalog
{
    /// <summary>全案件のタスクを読む。ファイル走査があるので UI スレッドでは呼ばない。</summary>
    public static TaskCatalogResult Load(IEnumerable<ProjectInfo> projects, MemoryService memory,
        TodayQueueService queue, CollaborationPaths paths)
    {
        var entries = new List<TaskEntry>();
        var errors = new List<string>();
        foreach (var project in projects)
        {
            var rows = queue.ParseAllTasksFromProject(project)
                .ToLookup(r => r.WorkstreamId ?? "", StringComparer.OrdinalIgnoreCase);
            var open = project.Workstreams.Where(w => !w.IsClosed).ToList();
            foreach (var ws in open.Select(w => w.Id).Prepend(""))
            {
                var items = new List<TaskBoardItem>();
                try
                {
                    // 作業票がなければ取り込むものもないので、フォルダーがあるときだけ読む
                    if (Directory.Exists(paths.TaskBriefs(project, ws)))
                    {
                        var board = memory.GetTaskBoard(project, ws);
                        items.AddRange(board.Items);
                        errors.AddRange(board.Errors.Select(e => $"{e.Path}: {e.Message}"));
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
                {
                    errors.Add($"{project.DisplayName}{(ws.Length == 0 ? "" : " / " + ws)}: {ex.Message}");
                }
                var label = open.FirstOrDefault(w => w.Id == ws)?.Label;
                entries.AddRange(Merge(project, ws, string.IsNullOrWhiteSpace(label) ? ws : label, rows[ws], items, canWrite: true));
            }
            // tasks.md だけがある workstream (Today には出る)。作業票は読み書きできない
            var known = open.Select(w => w.Id).Prepend("").ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var group in rows.Where(g => !known.Contains(g.Key)))
                entries.AddRange(Merge(project, group.Key, group.Key, group, [], canWrite: false));
        }
        return new(entries, errors);
    }

    /// <summary>作業票の ref と行の ID を突き合わせる。どちらか片方だけのものも残す。</summary>
    public static List<TaskEntry> Merge(ProjectInfo project, string ws, string wsLabel,
        IEnumerable<TodayQueueTask> rows, IEnumerable<TaskBoardItem> items, bool canWrite)
    {
        var unused = rows.ToList();
        var result = new List<TaskEntry>();
        TaskEntry Entry(TodayQueueTask? row, TaskBoardItem? item) => new()
        {
            Project = project, Workstream = ws, WorkstreamLabel = wsLabel, Row = row, Board = item, CanWrite = canWrite,
        };
        foreach (var item in items)
        {
            var reference = item.Document.Brief.Ref;
            var row = reference.Length == 0 ? null : unused.FirstOrDefault(r => r.Row.Source + ":" + r.Row.Id == reference);
            if (row != null) unused.Remove(row);
            result.Add(Entry(row, item));
        }
        result.AddRange(unused.Select(r => Entry(r, null)));
        return result;
    }

    // 状態を除いた条件 (件数バッジはこの範囲で数える)
    private static IEnumerable<TaskEntry> Scope(IEnumerable<TaskEntry> entries, TaskFilter filter)
    {
        var words = filter.Search.Split([' ', '　', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return entries.Where(e =>
            (filter.Project == null || e.ProjectName == filter.Project) &&
            (filter.Assignee == null || e.Assignee == filter.Assignee) &&
            words.All(w => e.Title.Contains(w, StringComparison.OrdinalIgnoreCase)
                || e.Body.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    public static IReadOnlyDictionary<string, int> Counts(IEnumerable<TaskEntry> entries, TaskFilter filter)
    {
        var counts = TaskGroups.Order.ToDictionary(g => g, _ => 0);
        foreach (var entry in Scope(entries, filter))
            if (counts.ContainsKey(entry.Group)) counts[entry.Group]++;
        return counts;
    }

    /// <summary>状態グループの順、その中は期限 (なしは後)、優先度、案件、題名。完了は更新の新しい順。</summary>
    public static List<TaskEntry> Apply(IEnumerable<TaskEntry> entries, TaskFilter filter) =>
        Scope(entries, filter)
            .Where(e => filter.Status.Length == 0 ? e.Group != TaskBriefStatus.Done : e.Group == filter.Status)
            .OrderBy(e => Index(e.Group))
            .ThenByDescending(e => e.Group == TaskBriefStatus.Done ? e.Brief?.Updated ?? DateTimeOffset.MinValue : DateTimeOffset.MinValue)
            .ThenBy(e => e.DueDate ?? DateTime.MaxValue)
            .ThenBy(e => e.Priority switch { "High" => 0, "Medium" => 1, "Low" => 2, _ => 3 })
            .ThenBy(e => e.ProjectLabel, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    private static int Index(string group)
    {
        for (var i = 0; i < TaskGroups.Order.Count; i++)
            if (TaskGroups.Order[i] == group) return i;
        return TaskGroups.Order.Count;
    }

    /// <summary>読み直した一覧から同じタスクを探す。作業票 ID、次に行の ID (同じなら行の位置) で見る。</summary>
    public static TaskEntry? Find(IReadOnlyList<TaskEntry> entries, TaskEntry previous)
    {
        if (previous.HasBrief && entries.FirstOrDefault(e => e.BriefId == previous.BriefId
                && e.Project.HiddenKey == previous.Project.HiddenKey && e.Workstream == previous.Workstream) is { } same)
            return same;
        return Find(entries, new TaskTarget(previous.ProjectName, previous.Workstream, previous.RowKey, previous.LineIndex));
    }

    public static TaskEntry? Find(IReadOnlyList<TaskEntry> entries, TaskTarget target)
    {
        var matches = entries.Where(e => e.ProjectName == target.Project
            && string.Equals(e.Workstream, target.Workstream, StringComparison.OrdinalIgnoreCase)
            && e.RowKey == target.RowKey).ToList();
        return matches.FirstOrDefault(e => e.LineIndex == target.LineIndex) ?? matches.FirstOrDefault();
    }
}
