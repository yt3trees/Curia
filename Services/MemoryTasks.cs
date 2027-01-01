using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Curia.Helpers;
using Curia.Models;

namespace Curia.Services;

// 作業票の Curia 本体側。正本 (task-briefs/*.md と tasks.md) を書くのはこちらだけで、
// MCP プロセスが足した claim / イベントを取り込み、エージェント向けの写しを書き出す。

/// <summary>承認・差し戻し・解放などの結果。Conflict は画面で見た内容から変わっていたための失敗。</summary>
public sealed record TaskActionResult(bool Success, string Message, bool Conflict = false);

/// <summary>Tasks 画面の 1 件。Status は tasks.md の行が完了なら done。ClaimState は着手がなければ null。</summary>
public sealed record TaskBoardItem(TaskBriefDocument Document, string Title, string Due, string Priority, string Status,
    TaskClaimState? Claim, string? ClaimState, IReadOnlyList<TaskEvent> History);

public sealed record TaskBoard(IReadOnlyList<TaskBoardItem> Items, IReadOnlyList<TaskBriefLoadError> Errors);

internal sealed record TaskDependency(string Id, string Status);
internal sealed record TaskSnapshotClaim(int Claim, string Source, DateTimeOffset ExpiresAt, string State);
internal sealed record TaskSnapshotItem(string Id, string Title, string Status, string Assignee, string Ref,
    string Due, string Priority, IReadOnlyList<TaskDependency> DependsOn, int AcceptanceTotal, int AcceptanceChecked,
    string Body, string Handoff, string Repo, string Branch, IReadOnlyList<string> Files, IReadOnlyList<string> Notes,
    IReadOnlyList<string> Urls, IReadOnlyList<string> Artifacts, TaskSnapshotClaim? Claim, IReadOnlyList<TaskEvent> History);
internal sealed record TaskSnapshot(int Schema, string Project, string Workstream, IReadOnlyList<TaskSnapshotItem> Tasks);

public sealed partial class MemoryService
{
    internal const string TaskSnapshotName = "bridge/task-briefs.json";
    internal const string TaskLedgerName = "task-ledger.json";
    private const int SnapshotTaskLimit = 100;
    private const int SnapshotHistoryLimit = 10;

    internal sealed record TaskLedgerEntry(string Result, string Message, DateTimeOffset At);
    internal sealed class TaskLedger
    {
        /// <summary>取り込み済みの記録。キーは claim/&lt;taskId&gt;.&lt;n&gt; と event/&lt;request_id&gt;。</summary>
        public Dictionary<string, TaskLedgerEntry> Processed { get; set; } = [];
    }

    private sealed record TaskRowInfo(string Title, string Due, string Priority, bool Completed);

    private static string ClaimKey(string task, int number) =>
        $"claim/{task}.{number.ToString(CultureInfo.InvariantCulture)}";

    // ───────────── 行と状態 ─────────────

    private static Dictionary<string, TaskRowInfo> RowsByRef(IEnumerable<ParsedAsanaTask> tasks)
    {
        var rows = new Dictionary<string, TaskRowInfo>(StringComparer.Ordinal);
        foreach (var task in tasks)
        {
            var row = TaskRow.Parse(task.RawLine);
            if (row.Id.Length > 0)
                rows.TryAdd(row.Source + ":" + row.Id,
                    new(task.Title, row.Due, row.Priority, task.Status == AsanaTaskStatus.Completed));
        }
        return rows;
    }

    private Dictionary<string, TaskRowInfo> ReadRows(ProjectInfo project, string ws)
    {
        var file = paths.Tasks(project, ws);
        var parsed = parser.Parse(File.Exists(file) ? EncodingDetector.ReadFile(file).content : "");
        return RowsByRef(parsed.InProgress.Concat(parsed.NotStarted).Concat(parsed.Collaborating).Concat(parsed.Completed));
    }

    // 完了の正は tasks.md の行。行が完了なら、作業票が古い状態でも done として扱う
    private static string EffectiveStatus(TaskBrief brief, Dictionary<string, TaskRowInfo> rows) =>
        brief.Status != TaskBriefStatus.Cancelled && rows.GetValueOrDefault(brief.Ref) is { Completed: true }
            ? TaskBriefStatus.Done : brief.Status;

    /// <summary>依存先の状態。別の workstream の作業票も探し、見つからなければ missing。</summary>
    private Func<string, string> DependencyStatus(ProjectInfo project, string ws, Dictionary<string, TaskRowInfo> rows,
        TaskBriefListResult own)
    {
        Dictionary<string, string>? others = null;
        return id =>
        {
            if (own.Briefs.FirstOrDefault(d => d.Brief.Id == id) is { } local) return EffectiveStatus(local.Brief, rows);
            if (others == null)
            {
                others = [];
                foreach (var other in project.Workstreams.Where(w => !w.IsClosed).Select(w => w.Id).Prepend("").Where(x => x != ws))
                {
                    try
                    {
                        var otherRows = ReadRows(project, other);
                        foreach (var d in _briefs.List(paths.TaskBriefs(project, other)).Briefs)
                            others.TryAdd(d.Brief.Id, EffectiveStatus(d.Brief, otherRows));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        System.Diagnostics.Debug.WriteLine(ex.Message);
                    }
                }
            }
            return others.GetValueOrDefault(id, "missing");
        };
    }

    private TaskBriefDocument? LoadBrief(string briefsDir, string id)
    {
        var path = TaskBriefService.PathFor(briefsDir, id);
        return File.Exists(path) ? _briefs.Load(path) : null;
    }

    // ───────────── 取り込みと写し ─────────────

    /// <summary>
    /// 未取り込みの claim / イベントを作業票へ反映し、写しを作り直し、終わった着手を閉じる。何度呼んでもよい。
    /// 戻り値は取り込めなかった記録の説明。
    /// </summary>
    public IReadOnlyList<string> SyncTasks(ProjectInfo project, string ws)
    {
        lock (_gate)
        {
            var folder = Folder(project, ws);
            var options = Load<MemoryOptions?>(CollaborationPaths.Child(folder, "options.json"), null);
            var errors = new List<string>();
            RefreshTaskBriefs(project, ws, folder, options, ReadRows(project, ws), errors);
            return errors;
        }
    }

    // _gate の中で呼ぶ。戻り値は担当がエージェントの作業票 (ref ごと、一覧に付ける情報)
    private Dictionary<string, TaskBrief> RefreshTaskBriefs(ProjectInfo project, string ws, string folder,
        MemoryOptions? options, Dictionary<string, TaskRowInfo> rows, List<string> errors)
    {
        var listed = new Dictionary<string, TaskBrief>(StringComparer.Ordinal);
        try
        {
            var briefsDir = paths.TaskBriefs(project, ws);
            IngestTaskRecords(project, ws, folder, briefsDir, rows, errors);
            if (options is { Enabled: true, Tasks: true })
            {
                var items = BuildTaskSnapshot(project, ws, folder, briefsDir, options, rows, listed);
                WriteTaskSnapshot(folder, project, ws, items);
            }
            else ClearTaskSnapshot(folder, project, ws);
            // 写しより後に閉じる。MCP は「閉じてあれば写しの状態が新しい」と判断する
            CloseTaskClaims(folder, briefsDir, rows);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or JsonException)
        {
            errors.Add("Task briefs: " + ex.Message);
        }
        return listed;
    }

    private static void WriteTaskSnapshot(string folder, ProjectInfo project, string ws, IReadOnlyList<TaskSnapshotItem> items) =>
        Generate(folder, TaskSnapshotName, JsonSerializer.Serialize(new TaskSnapshot(1, project.Name, ws, items), Json));

    // 権限を外したら、写してあった本文も残さない
    private static void ClearTaskSnapshot(string folder, ProjectInfo project, string ws)
    {
        if (!File.Exists(CollaborationPaths.Child(folder, TaskSnapshotName))) return;
        WriteTaskSnapshot(folder, project, ws, []);
        var history = CollaborationPaths.Child(folder, "history/" + TaskRow.Hash(TaskSnapshotName) + ".md");
        if (File.Exists(history)) File.Delete(history);
    }

    private IReadOnlyList<TaskSnapshotItem> BuildTaskSnapshot(ProjectInfo project, string ws, string folder,
        string briefsDir, MemoryOptions options, Dictionary<string, TaskRowInfo> rows, Dictionary<string, TaskBrief> listed)
    {
        var all = _briefs.List(briefsDir);
        var dependency = DependencyStatus(project, ws, rows, all);
        var events = _claims.Events(folder);
        var claims = _claims.Claims(folder, events: events);
        var items = new List<TaskSnapshotItem>();
        foreach (var doc in all.Briefs)
        {
            var brief = doc.Brief;
            // 担当がエージェントのものだけ。紐付く行が消えた作業票は配らない
            if (!TaskBriefAssignee.IsAgent(brief.Assignee)) continue;
            var row = brief.Ref.Length == 0 ? null : rows.GetValueOrDefault(brief.Ref);
            if (brief.Ref.Length > 0 && row == null) continue;
            var status = EffectiveStatus(brief, rows);
            if (brief.Ref.Length > 0)
            {
                var shown = brief.Clone();
                shown.Status = status;
                listed.TryAdd(brief.Ref, shown);
            }
            if (TaskBriefStatus.IsTerminal(status) || items.Count >= SnapshotTaskLimit) continue;
            var claim = claims.LastOrDefault(c => c.Task == brief.Id);
            var acceptance = TaskBriefBody.ParseAcceptance(brief.Body);
            items.Add(new(brief.Id,
                options.ShareTitles && row != null && Safe(row.Title, 200) ? row.Title : "",
                status, brief.Assignee, brief.Ref, row?.Due ?? "", row?.Priority ?? "",
                brief.DependsOn.Select(id => new TaskDependency(id, dependency(id))).ToList(),
                acceptance.Total, acceptance.Completed,
                TaskBriefBody.RemoveSection(brief.Body, TaskBriefBody.Handoff),
                TaskBriefBody.GetSection(brief.Body, TaskBriefBody.Handoff) ?? "",
                brief.Repo, brief.Branch, brief.Files, brief.Notes, brief.Urls, brief.Artifacts,
                claim == null ? null : new(claim.Number, claim.Source, claim.ExpiresAt, claim.StateAt(_claims.Now)),
                events.Where(e => e.Task == brief.Id).TakeLast(SnapshotHistoryLimit).ToList()));
        }
        return items;
    }

    private void IngestTaskRecords(ProjectInfo project, string ws, string folder, string briefsDir,
        Dictionary<string, TaskRowInfo> rows, List<string> errors)
    {
        var events = _claims.Events(folder);
        var claims = _claims.Claims(folder, events: events);
        if (claims.Count == 0 && events.Count == 0) return;
        var ledgerPath = CollaborationPaths.Child(folder, TaskLedgerName);
        var ledger = Load(ledgerPath, new TaskLedger());

        // 作業票ごとに、着手番号順。同じ番号では claim、続いてイベントを古い順に
        var pending = claims.Where(c => !ledger.Processed.ContainsKey(ClaimKey(c.Task, c.Number)))
            .Select(c => (c.Task, Number: c.Number, Order: 0, At: DateTimeOffset.MinValue, Event: (TaskEvent?)null))
            .Concat(events.Where(e => !ledger.Processed.ContainsKey("event/" + e.RequestId))
                .Select(e => (e.Task, Number: e.Claim, Order: 1, At: e.CreatedAt, Event: (TaskEvent?)e)))
            .OrderBy(x => x.Task, StringComparer.Ordinal).ThenBy(x => x.Number).ThenBy(x => x.Order).ThenBy(x => x.At)
            .ToList();
        var waiting = new HashSet<string>(StringComparer.Ordinal);
        TaskBriefListResult? all = null;
        foreach (var item in pending)
        {
            if (waiting.Contains(item.Task)) continue;
            var key = item.Event == null ? ClaimKey(item.Task, item.Number) : "event/" + item.Event.RequestId;
            try
            {
                var state = claims.FirstOrDefault(c => c.Task == item.Task && c.Number == item.Number);
                TaskLedgerEntry? result;
                if (item.Event == null)
                {
                    all = _briefs.List(briefsDir);
                    result = ApplyTaskClaim(briefsDir, state!, rows, DependencyStatus(project, ws, rows, all));
                }
                else result = ApplyTaskEvent(briefsDir, item.Event, state, claims, ledger);
                // 書きかけの claim などは次の回に回す。後ろの記録は追い越さない
                if (result == null) { waiting.Add(item.Task); errors.Add($"{key}: waiting"); continue; }
                ledger.Processed[key] = result;
                Store(ledgerPath, ledger);
                if (result.Result == "rejected") errors.Add($"{key} rejected: {result.Message}");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                // 手編集との競合や壊れた作業票。記録は残るので、直れば次の回で取り込む
                waiting.Add(item.Task);
                errors.Add($"{key}: {ex.Message}");
            }
        }
    }

    private TaskLedgerEntry Applied() => new("applied", "", _claims.Now);
    private TaskLedgerEntry Rejected(string reason) => new("rejected", reason, _claims.Now);

    private TaskLedgerEntry? ApplyTaskClaim(string briefsDir, TaskClaimState state,
        Dictionary<string, TaskRowInfo> rows, Func<string, string> dependency)
    {
        if (state.Info == null) return state.Release == null ? null : Rejected("Unreadable claim.");
        // 記録で終わって閉じた着手は、取り込み記録を失っても有効だったものとして扱う
        if (state.Release != null)
            return state.End != null ? Applied() : Rejected("The claim was released before it was recorded.");
        var doc = LoadBrief(briefsDir, state.Task);
        if (doc == null) return Rejected("The task brief does not exist.");
        var brief = doc.Brief;
        if (!TaskBriefAssignee.CanClaim(brief.Assignee, state.Source)) return Rejected("Assigned to another owner.");
        var status = EffectiveStatus(brief, rows);
        if (status == TaskBriefStatus.Doing) return Applied(); // 記録前に止まった場合の再取り込み
        if (status != TaskBriefStatus.Todo) return Rejected($"The task is {status}.");
        if (brief.DependsOn.Any(id => dependency(id) != TaskBriefStatus.Done)) return Rejected("A dependency is not done.");
        if (TaskBriefBody.ParseAcceptance(brief.Body).Total == 0) return Rejected("No acceptance criteria.");
        var next = brief.Clone();
        next.Status = TaskBriefStatus.Doing;
        _briefs.Save(doc.With(next), TaskBriefActor.Agent(state.Source, holdsClaim: true));
        return Applied();
    }

    private TaskLedgerEntry ApplyTaskEvent(string briefsDir, TaskEvent e, TaskClaimState? state,
        IReadOnlyList<TaskClaimState> claims, TaskLedger ledger)
    {
        if (state?.Info == null || state.Source != e.Source) return Rejected("Unknown claim.");
        if (ledger.Processed.GetValueOrDefault(ClaimKey(e.Task, e.Claim))?.Result == "rejected")
            return Rejected("The claim was not accepted.");
        // 記録した時点で有効だったか。取り込みが遅れても、期限内に書かれたものは受け付ける
        if (!state.Accepted.Contains(e.RequestId) ||
            claims.Any(c => c.Task == e.Task && c.Number > e.Claim && c.Info?.ClaimedAt < e.CreatedAt))
            return Rejected("The claim had ended, expired or been replaced.");
        var doc = LoadBrief(briefsDir, e.Task);
        if (doc == null) return Rejected("The task brief does not exist.");
        if (HasHandoffNote(doc.Brief.Body, e)) return Applied(); // 反映済み
        if (!TaskBriefAssignee.CanClaim(doc.Brief.Assignee, e.Source)) return Rejected("Assigned to another owner.");
        if (doc.Brief.Status != TaskBriefStatus.Doing) return Rejected($"The task is {doc.Brief.Status}.");

        var next = doc.Brief.Clone();
        next.Status = TaskEventKind.StatusAfter(e.Kind);
        next.Artifacts = next.Artifacts.Union(TaskEvent.Lines(e.Artifacts).Select(a => a.Trim()).Where(a => a.Length > 0))
            .TakeLast(TaskBriefService.MaxListItems).ToList();
        // 途中経過は履歴に残るだけ。区切りの記録は次の担当が読めるように引き継ぎメモへ
        if (e.Kind != TaskEventKind.Progress)
        {
            var head = $"- {Stamp(e.CreatedAt)} {e.Source} #{e.Claim} {e.Kind} <!-- event:{e.RequestId} -->";
            var note = head + ": " + Flatten(e.Summary);
            if (e.Checks.Length > 0) note += "\n  - 確認: " + string.Join("; ", TaskEvent.Lines(e.Checks));
            if (e.Artifacts.Length > 0) note += "\n  - 成果物: " + string.Join("; ", TaskEvent.Lines(e.Artifacts));
            if (e.Remaining.Length > 0) note += "\n  - 残り: " + Flatten(e.Remaining);
            // 本文の上限に近いときは見出し行だけ、それも無理ならメモは足さず履歴に任せる
            foreach (var candidate in new[] { note, head })
            {
                var body = TaskBriefBody.AppendToSection(next.Body, TaskBriefBody.Handoff, candidate);
                if (TaskBriefBody.Utf8Length(body) > TaskBriefService.MaxBodyBytes) continue;
                next.Body = body;
                break;
            }
        }
        _briefs.Save(doc.With(next), TaskBriefActor.Agent(e.Source, holdsClaim: true));
        return Applied();
    }

    // 引き継ぎメモに、このイベントの見出し行があるか。本文の [x] や、要約に書かれた印は数えないように
    // 行頭からの形全体で照合する。[request_id] は以前の版が書いた形
    private static bool HasHandoffNote(string body, TaskEvent e)
    {
        var id = Regex.Escape(e.RequestId);
        return Regex.IsMatch(TaskBriefBody.GetSection(body, TaskBriefBody.Handoff) ?? "",
            $@"^- \d{{4}}-\d\d-\d\d \d\d:\d\d {e.Source} #{e.Claim} {e.Kind} (?:<!-- event:{id} -->|\[{id}\])(?=:|\r?$)",
            RegexOptions.Multiline);
    }

    private static string Stamp(DateTimeOffset at) =>
        at.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Flatten(string text) =>
        string.Join(" ", text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();

    // 取り込みが済んで終わった着手を閉じる。期限切れだけでは閉じない
    private void CloseTaskClaims(string folder, string briefsDir, Dictionary<string, TaskRowInfo> rows)
    {
        var claims = _claims.Claims(folder);
        if (claims.Count == 0) return;
        var ledger = Load(CollaborationPaths.Child(folder, TaskLedgerName), new TaskLedger());
        foreach (var claim in claims.Where(c => c.Release == null))
        {
            var recorded = ledger.Processed.GetValueOrDefault(ClaimKey(claim.Task, claim.Number));
            if (recorded?.Result == "rejected") _claims.Release(folder, claim.Task, claim.Number, "rejected");
            else if (claim.End is { } end)
            {
                if (ledger.Processed.ContainsKey("event/" + end.RequestId))
                    _claims.Release(folder, claim.Task, claim.Number, end.Kind);
            }
            else if (recorded != null)
            {
                // Curia や手編集で状態が変えられたら、その着手はもう使えない
                try
                {
                    var doc = LoadBrief(briefsDir, claim.Task);
                    if (doc == null || EffectiveStatus(doc.Brief, rows) != TaskBriefStatus.Doing)
                        _claims.Release(folder, claim.Task, claim.Number, "status_changed");
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException)
                {
                    System.Diagnostics.Debug.WriteLine(ex.Message); // 壊れた作業票は直るまで触らない
                }
            }
        }
    }

    // ───────────── Curia 本体 (Yuto の操作) ─────────────

    /// <summary>この案件 / workstream の作業票一覧。先に未取り込みの記録を反映する。</summary>
    public TaskBoard GetTaskBoard(ProjectInfo project, string ws)
    {
        lock (_gate)
        {
            SyncTasks(project, ws);
            var folder = Folder(project, ws);
            var rows = ReadRows(project, ws);
            var all = _briefs.List(paths.TaskBriefs(project, ws));
            var events = _claims.Events(folder);
            var claims = _claims.Claims(folder, events: events);
            var items = all.Briefs.Select(doc =>
            {
                var row = rows.GetValueOrDefault(doc.Brief.Ref);
                var claim = claims.LastOrDefault(c => c.Task == doc.Brief.Id);
                return new TaskBoardItem(doc, row?.Title ?? "", row?.Due ?? "", row?.Priority ?? "",
                    EffectiveStatus(doc.Brief, rows), claim, claim?.StateAt(_claims.Now),
                    events.Where(e => e.Task == doc.Brief.Id).ToList());
            }).ToList();
            return new(items, all.Errors);
        }
    }

    /// <summary>
    /// 確認待ちを完了にする。ローカルタスクは tasks.md の行も完了にする。Asana のタスクは Asana も行も変えない。
    /// expectedHash (画面で見た TaskBriefDocument.SourceHash) を渡すと、その後に内容が変わっていれば承認しない。
    /// </summary>
    public async Task<TaskActionResult> ApproveTaskAsync(ProjectInfo project, string ws, string taskId,
        string? expectedHash = null, CancellationToken ct = default)
    {
        var checkedRef = ""; // この承認でチェックを付けた行
        var saved = false;
        try
        {
            SyncTasks(project, ws);
            var briefsDir = paths.TaskBriefs(project, ws);
            var doc = LoadBrief(briefsDir, taskId);
            if (doc == null) return new(false, "The task brief does not exist.");
            if (expectedHash != null && doc.SourceHash != expectedHash)
                return new(false, "The task changed. Reload and review it again.", true);
            if (doc.Brief.Status != TaskBriefStatus.Review) return new(false, "The task is not waiting for review.");
            var message = "Approved.";
            if (doc.Brief.Ref.StartsWith("local:", StringComparison.Ordinal))
            {
                var row = await commands.CompleteLocalRowAsync(project, ws, doc.Brief.Ref["local:".Length..], ct);
                if (!row.Success) return new(false, row.Message);
                if (!row.Found) message = "Approved. " + row.Message;
                if (row.Changed) checkedRef = doc.Brief.Ref;
            }
            else if (doc.Brief.Ref.StartsWith("asana:", StringComparison.Ordinal))
                message = "Approved. Complete the task in Asana yourself.";
            lock (_gate)
            {
                var next = doc.Brief.Clone();
                next.Status = TaskBriefStatus.Done;
                _briefs.Save(doc.With(next), TaskBriefActor.Human);
                saved = true;
                SyncTasks(project, ws);
            }
            Wake();
            return new(true, message);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            var note = saved || checkedRef.Length == 0 ? ""
                : await RestoreLocalRowAsync(project, ws, taskId, checkedRef, TaskBriefStatus.Done, check: false);
            return new(false, ex.Message + note, ex is TaskBriefConflictException);
        }
    }

    // 作業票を保存できなかったときに、直前に変えた行のチェックを戻す。戻り値は失敗の説明に足す注意書き。
    // 作業票がほかの操作で目的の状態 (target) になっていれば、行はそのままが正しい
    private async Task<string> RestoreLocalRowAsync(ProjectInfo project, string ws, string taskId, string reference,
        string target, bool check)
    {
        const string failed = " The task row could not be restored. Check tasks.md.";
        try
        {
            if (LoadBrief(paths.TaskBriefs(project, ws), taskId)?.Brief.Status == target) return "";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex.Message); // 読めない作業票なら行を戻す
        }
        try
        {
            var localId = reference["local:".Length..];
            var row = check ? await commands.CompleteLocalRowAsync(project, ws, localId)
                : await commands.ReopenLocalRowAsync(project, ws, localId);
            return row is { Success: true, Found: true } ? "" : failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex.Message);
            return failed;
        }
    }

    /// <summary>差し戻し (review → todo)、またはブロックの解除 (blocked → todo)。理由は引き継ぎメモに残り、次の担当が読む。</summary>
    public TaskActionResult ReturnTask(ProjectInfo project, string ws, string taskId, string reason,
        string? expectedHash = null)
    {
        reason = Flatten(reason ?? "");
        if (reason.Length == 0) return new(false, "Enter a reason.");
        if (reason.Length > TaskClaimService.MaxTextLength) return new(false, "The reason is too long.");
        return ChangeTask(project, ws, taskId, expectedHash, doc =>
        {
            if (doc.Brief.Status is not (TaskBriefStatus.Review or TaskBriefStatus.Blocked))
                return new(false, "Only a task in review or blocked can be returned.");
            SaveAsTodo(doc, "差し戻し", reason);
            return new(true, "Returned.");
        });
    }

    /// <summary>着手の強制解放。応答のないエージェントの着手を閉じ、進行中なら未着手に戻す。</summary>
    public TaskActionResult ReleaseTaskClaim(ProjectInfo project, string ws, string taskId, string? expectedHash = null)
    {
        if (!TaskBriefService.IsValidId(taskId)) return new(false, "Invalid task ID.");
        return ChangeTask(project, ws, taskId, expectedHash, doc =>
        {
            var claim = _claims.Current(Folder(project, ws), taskId);
            var open = claim is { IsOpen: true };
            if (!open && doc.Brief.Status != TaskBriefStatus.Doing) return new(false, "Nothing to release.");
            // 先に閉じて、以後の記録を受け付けないようにする
            if (open) _claims.Release(Folder(project, ws), taskId, claim!.Number, "forced");
            if (doc.Brief.Status == TaskBriefStatus.Doing)
                SaveAsTodo(doc, "強制解放", open ? $"{claim!.Source} #{claim.Number}" : "");
            return new(true, "Released.");
        });
    }

    private void SaveAsTodo(TaskBriefDocument doc, string label, string detail)
    {
        var next = doc.Brief.Clone();
        next.Status = TaskBriefStatus.Todo;
        next.Body = TaskBriefBody.AppendToSection(next.Body, TaskBriefBody.Handoff,
            $"- {Stamp(_claims.Now)} human {label}" + (detail.Length == 0 ? "" : ": " + detail));
        _briefs.Save(doc.With(next), TaskBriefActor.Human);
    }

    private TaskActionResult ChangeTask(ProjectInfo project, string ws, string taskId, string? expectedHash,
        Func<TaskBriefDocument, TaskActionResult> change)
    {
        try
        {
            TaskActionResult result;
            lock (_gate)
            {
                SyncTasks(project, ws);
                var doc = LoadBrief(paths.TaskBriefs(project, ws), taskId);
                if (doc == null) return new(false, "The task brief does not exist.");
                if (expectedHash != null && doc.SourceHash != expectedHash)
                    return new(false, "The task changed. Reload and review it again.", true);
                result = change(doc);
                if (result.Success) SyncTasks(project, ws);
            }
            if (result.Success) Wake();
            return result;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            return new(false, ex.Message, ex is TaskBriefConflictException);
        }
    }

    // ───────────── Tasks 画面の編集 ─────────────

    /// <summary>本文を保存する。画面で見た内容から変わっていれば上書きしない。</summary>
    public TaskActionResult SaveTaskBody(ProjectInfo project, string ws, string taskId, string body, string expectedHash)
        => ChangeTask(project, ws, taskId, expectedHash, doc =>
        {
            var next = doc.Brief.Clone();
            next.Body = TaskBriefBody.Normalize(body);
            _briefs.Save(doc.With(next), TaskBriefActor.Human);
            return new(true, "Saved.");
        });

    /// <summary>担当を変える。着手中のエージェントが続けられない担当にする場合は、その着手を閉じて未着手に戻す。</summary>
    public TaskActionResult SetTaskAssignee(ProjectInfo project, string ws, string taskId, string assignee, string expectedHash)
    {
        if (!TaskBriefAssignee.IsValid(assignee)) return new(false, "Invalid assignee.");
        return ChangeTask(project, ws, taskId, expectedHash, doc =>
        {
            var next = doc.Brief.Clone();
            next.Assignee = assignee;
            var folder = Folder(project, ws);
            if (next.Status == TaskBriefStatus.Doing && _claims.Current(folder, taskId) is { IsOpen: true } claim
                && !TaskBriefAssignee.CanClaim(assignee, claim.Source))
            {
                _claims.Release(folder, taskId, claim.Number, "forced");
                next.Status = TaskBriefStatus.Todo;
                next.Body = TaskBriefBody.AppendToSection(next.Body, TaskBriefBody.Handoff,
                    $"- {Stamp(_claims.Now)} human 担当変更: {claim.Source} #{claim.Number}");
            }
            _briefs.Save(doc.With(next), TaskBriefActor.Human);
            return new(true, "Saved.");
        });
    }

    /// <summary>
    /// 状態を遷移規則の範囲で変える。done は承認 (ApproveTaskAsync)。確認待ち・ブロックから未着手へは
    /// 理由が要るので ReturnTask を使う。完了からの再開は、ローカルの行のチェックも外す。
    /// </summary>
    public async Task<TaskActionResult> SetTaskStatusAsync(ProjectInfo project, string ws, string taskId, string status,
        string expectedHash, CancellationToken ct = default)
    {
        if (status == TaskBriefStatus.Done) return await ApproveTaskAsync(project, ws, taskId, expectedHash, ct);
        var reopenedRef = ""; // この操作でチェックを外した行
        var saved = false;
        try
        {
            SyncTasks(project, ws);
            var doc = LoadBrief(paths.TaskBriefs(project, ws), taskId);
            if (doc == null) return new(false, "The task brief does not exist.");
            if (doc.SourceHash != expectedHash) return new(false, "The task changed. Reload and review it again.", true);
            var rows = ReadRows(project, ws);
            var row = rows.GetValueOrDefault(doc.Brief.Ref);
            var from = EffectiveStatus(doc.Brief, rows);
            if (TaskBriefRules.CheckTransition(from, status, TaskBriefActor.Human) is { } denied) return new(false, denied);
            if (status == TaskBriefStatus.Todo && from is TaskBriefStatus.Review or TaskBriefStatus.Blocked)
                return new(false, "Enter a reason to return the task.");
            if (status == TaskBriefStatus.Todo && from == TaskBriefStatus.Doing) return ReleaseTaskClaim(project, ws, taskId, expectedHash);
            var reopen = status == TaskBriefStatus.Todo && row is { Completed: true };
            if (reopen)
            {
                if (!doc.Brief.Ref.StartsWith("local:", StringComparison.Ordinal))
                    return new(false, "Reopen the task in Asana, then sync.");
                var reopened = await commands.ReopenLocalRowAsync(project, ws, doc.Brief.Ref["local:".Length..], ct);
                if (!reopened.Success) return new(false, reopened.Message);
                if (reopened.Changed) reopenedRef = doc.Brief.Ref;
            }
            var result = ChangeTask(project, ws, taskId, expectedHash, current =>
            {
                // 行のチェックを外すだけで未着手になる場合は、作業票は書かない
                if (current.Brief.Status != status)
                {
                    var next = current.Brief.Clone();
                    next.Status = status;
                    _briefs.Save(current.With(next), TaskBriefActor.Human);
                }
                saved = true;
                return new(true, "Saved.");
            });
            if (result.Success || saved || reopenedRef.Length == 0) return result;
            var note = await RestoreLocalRowAsync(project, ws, taskId, reopenedRef, status, check: true);
            return result with { Message = result.Message + note };
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            return new(false, ex.Message, ex is TaskBriefConflictException);
        }
    }

    /// <summary>確認待ちの作業票の数 (Dashboard 用)。作業票のある案件 / workstream だけを読む。</summary>
    public int CountReviewTasks(IEnumerable<ProjectInfo> projects)
    {
        var count = 0;
        foreach (var project in projects)
        foreach (var ws in project.Workstreams.Where(w => !w.IsClosed).Select(w => w.Id).Prepend(""))
        {
            try
            {
                if (!Directory.Exists(paths.TaskBriefs(project, ws))) continue;
                count += GetTaskBoard(project, ws).Items.Count(i => i.Status == TaskBriefStatus.Review);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
        }
        return count;
    }
}
