using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Curia.Models;

namespace Curia.Services;

public sealed record TaskResult(bool Success, string Message, TaskFileChange? Change = null,
    string? RemoteVersion = null);

public sealed class TaskCommandService(ProjectDiscoveryService discovery, TodayQueueService queue,
    FileEncodingService files, ConfigService config, CollaborationPaths paths, HttpClient? asana = null)
{
    private readonly SemaphoreSlim _gate = new(1);
    private static readonly HttpClient DefaultClient = new();
    public event Action? Changed;
    public void Notify() => Changed?.Invoke();

    public async Task<TodayQueueTask?> FindAsync(string id, string project, string ws, string version, CancellationToken ct)
    {
        var projects = await discovery.GetProjectInfoListAsync(ct: ct);
        var matches = projects.Where(p => project == "" || p.DisplayName == project)
            .SelectMany(queue.ParseTasksFromProject)
            .Where(t => t.CanComplete && t.Row.Id == id && (project == "" || (t.WorkstreamId ?? "") == ws))
            .Take(2).ToArray();
        return matches.Length == 1 && (version == "" && matches[0].Row.Source == "asana" ||
            matches[0].Row.Version == version) ? matches[0] : null;
    }

    public async Task<TaskResult> ApplyAsync(TodayQueueTask task, string operation, string due = "",
        string at = "", TaskResult? undo = null, CancellationToken ct = default, string newTitle = "")
    {
        await _gate.WaitAsync(ct);
        var submitted = false;
        var confirmed = false;
        try
        {
            var row = task.Row;
            if (!task.CanComplete || operation is not ("complete" or "undo" or "change_due" or "rename"))
                return new(false, "Unsupported or ambiguous task.");
            if (at.Length > 0)
            {
                if (!DateTimeOffset.TryParse(at, out var instant) || !Regex.IsMatch(at, @"^\d{4}-\d\d-\d\dT[\d:.]+(Z|[+-]\d\d:\d\d)$"))
                    return new(false, "Invalid timestamp.");
                due = instant.LocalDateTime.ToString("yyyy-MM-dd");
            }
            if (due != "" && !DateOnly.TryParseExact(due, "yyyy-MM-dd", out _)) return new(false, "Invalid date.");
            if (operation == "change_due" && row.DueAt != "" && at == "" && due != "")
                return new(false, "This deadline includes a time. Specify a time or explicitly clear it.");
            var projects = await discovery.GetProjectInfoListAsync(ct: ct);
            var project = projects.SingleOrDefault(p => p.DisplayName == task.ProjectDisplayName);
            if (project == null) return new(false, "Unknown project.");
            var ws = task.WorkstreamId ?? "";
            var file = paths.Tasks(project, ws);
            if (!string.Equals(task.AsanaFilePath, Path.Combine(project.AiContextPath, "obsidian_notes",
                ws == "" ? "" : Path.Combine("workstreams", ws), "tasks.md"), StringComparison.OrdinalIgnoreCase))
                return new(false, "Task scope changed.");
            var prior = undo?.Change?.Lines.SingleOrDefault();
            if (operation == "undo" && (prior == null || prior.Before != task.SourceLine || undo!.Change!.Path != file)) return new(false, "Sync before reopening this task.");
            var before = prior?.After ?? task.SourceLine;
            var titleIndex = before.IndexOf(task.Title, StringComparison.Ordinal);
            if (operation == "rename" && (string.IsNullOrWhiteSpace(newTitle) || newTitle.Any(char.IsControl)
                || TaskRow.Clean(newTitle) != newTitle || TaskRow.Parse(newTitle).Source != "local"
                || newTitle.Contains("<!--") || titleIndex < 0 || titleIndex != before.LastIndexOf(task.Title, StringComparison.Ordinal)))
                return new(false, "Invalid name or ambiguous task metadata. Check the source.");
            var after = operation switch
            {
                "complete" => Regex.Replace(before, @"^([ \t]*-\s+)\[ \]", "$1[x]"),
                "undo" => prior!.Before,
                "rename" => before.Remove(titleIndex, task.Title.Length).Insert(titleIndex, newTitle),
                _ => TaskRow.WithDue(before, due, at)
            };
            if (before == after) return new(false, "No change.");
            (string content, string encoding, int index, Match match) Read()
            {
                var (content, encoding) = files.ReadFile(file);
                var rows = Regex.Matches(content, @"(?m)^[ \t]*-[ \t]+\[[ x]\][^\r\n]*")
                    .Where(m => TaskRow.Parse(m.Value).Id == row.Id).ToArray();
                if (rows.Length != 1 || rows[0].Value != before)
                    throw new IOException("Task changed or ID is ambiguous. Refresh and review the latest row.");
                return (content, encoding, content.AsSpan(0, rows[0].Index).Count('\n'), rows[0]);
            }
            Read();
            string? remoteVersion = null;
            if (row.Source == "asana")
            {
                var token = Environment.GetEnvironmentVariable("ASANA_TOKEN");
                if (string.IsNullOrWhiteSpace(token)) token = config.LoadAsanaGlobalConfig().AsanaToken;
                if (string.IsNullOrWhiteSpace(token)) return new(false, "Asana is not configured.");
                var url = $"https://app.asana.com/api/1.0/tasks/{row.Id}?opt_fields=name,completed,due_on,due_at,modified_at,projects.gid,parent.projects.gid,custom_fields.name,custom_fields.display_value";
                async Task<JsonElement> Request(HttpMethod method, object? data = null)
                {
                    using var request = new HttpRequestMessage(method, url);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    if (data != null) request.Content = new StringContent(JsonSerializer.Serialize(new { data }), Encoding.UTF8, "application/json");
                    using var response = await (asana ?? DefaultClient).SendAsync(request, ct);
                    response.EnsureSuccessStatusCode();
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    return doc.RootElement.GetProperty("data").Clone();
                }
                var live = await Request(HttpMethod.Get);
                var cfg = config.LoadAsanaProjectConfig(project);
                var allowed = (cfg?.AsanaProjectGids ?? []).Concat(config.LoadAsanaGlobalConfig().PersonalProjectGids ?? []).ToHashSet();
                string? fromField = null;
                if (cfg != null && live.TryGetProperty("custom_fields", out var custom) && custom.ValueKind == JsonValueKind.Array)
                    foreach (var field in custom.EnumerateArray())
                        if (field.GetProperty("name").GetString() == cfg.WorkstreamFieldName)
                            fromField = AsanaSyncService.NormalizeWorkstreamId(field.GetProperty("display_value").GetString());
                if (fromField != null && fromField != ws)
                    return new(false, "Asana workstream changed. Sync before applying.");
                if (fromField == null)
                    allowed.RemoveWhere(gid => (AsanaSyncService.NormalizeWorkstreamId(
                        cfg?.WorkstreamProjectMap.GetValueOrDefault(gid)) ?? "") != ws);
                bool Member(JsonElement item) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("projects", out var list)
                    && list.ValueKind == JsonValueKind.Array && list.EnumerateArray().Any(p => allowed.Contains(p.GetProperty("gid").GetString()!));
                if (!Member(live) && !(live.TryGetProperty("parent", out var parent) && Member(parent)))
                    return new(false, "Asana project membership could not be verified.");
                bool SameDate(JsonElement data, string day, string time)
                {
                    var actual = data.GetProperty("due_at").GetString() ?? "";
                    return time == "" ? actual == "" && (data.GetProperty("due_on").GetString() ?? "") == day
                        : DateTimeOffset.TryParse(actual, out var a) && DateTimeOffset.TryParse(time, out var b) && a == b;
                }
                if (live.GetProperty("completed").GetBoolean() != (operation == "undo")
                    || operation == "undo" && (string.IsNullOrEmpty(undo!.RemoteVersion) || live.GetProperty("modified_at").GetString() != undo.RemoteVersion)
                    || operation == "rename" && live.GetProperty("name").GetString() != task.Title
                    || operation == "change_due" && !SameDate(live, row.Due, row.DueAt))
                    return new(false, "Asana changed. Sync and review before applying.");
                Read();
                object fields = operation == "rename" ? new { name = newTitle } : operation != "change_due" ? new { completed = operation == "complete" }
                    : at != "" ? new { due_at = at } : new { due_on = due == "" ? null : due };
                submitted = true;
                var saved = await Request(HttpMethod.Put, fields);
                if (operation == "rename" ? saved.GetProperty("name").GetString() != newTitle :
                    operation == "change_due" ? !SameDate(saved, due, at) :
                    saved.GetProperty("completed").GetBoolean() != (operation == "complete"))
                    return new(false, "Unexpected Asana response. Sync before retrying.");
                remoteVersion = saved.GetProperty("modified_at").GetString();
                confirmed = true;
            }
            TaskFileChange change;
            lock (TaskRow.Gate)
            {
                var (content, encoding, index, match) = Read();
                TaskRow.Replace(file, content, content.Remove(match.Index, before.Length).Insert(match.Index, after), encoding);
                change = new(file, [new(index, before, after)]);
            }
            if (operation == "complete") queue.ClearCheckIn(task.SnoozeKey);
            Notify();
            return new(true, "Task updated.", change, remoteVersion);
        }
        catch (Exception ex)
        {
            if (confirmed)
                return new(true, "Updated in Asana. Local sync pending. Refresh only, do not resubmit.");
            return new(false, submitted ? "Asana outcome uncertain. Sync before retrying." : ex.Message);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 固定 local: ID の行を完了にする (作業票の完了承認用)。Asana の行は対象にしない。
    /// 行がもう無ければ Found = false で成功、あいまいな場合は失敗する。Changed はこの呼び出しで行を書き換えたか。
    /// </summary>
    public Task<(bool Success, bool Found, bool Changed, string Message)> CompleteLocalRowAsync(
        ProjectInfo project, string ws, string localId, CancellationToken ct = default)
        => SetLocalRowCheckAsync(project, ws, localId, completed: true, ct);

    /// <summary>固定 local: ID の行を未完了に戻す (作業票の再開用)。Asana の行は対象にしない。</summary>
    public Task<(bool Success, bool Found, bool Changed, string Message)> ReopenLocalRowAsync(
        ProjectInfo project, string ws, string localId, CancellationToken ct = default)
        => SetLocalRowCheckAsync(project, ws, localId, completed: false, ct);

    private async Task<(bool Success, bool Found, bool Changed, string Message)> SetLocalRowCheckAsync(
        ProjectInfo project, string ws, string localId, bool completed, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var file = paths.Tasks(project, ws);
            if (!File.Exists(file)) return (true, false, false, "The task row was not found.");
            lock (TaskRow.Gate)
            {
                var (content, encoding) = files.ReadFile(file);
                var rows = Regex.Matches(content, @"(?m)^[ \t]*-[ \t]+\[[ x]\][^\r\n]*")
                    .Where(m => TaskRow.Parse(m.Value) is { Source: "local" } row && row.Id == localId).ToArray();
                if (rows.Length == 0) return (true, false, false, "The task row was not found.");
                if (rows.Length > 1) return (false, true, false, "Task ID is ambiguous. Check tasks.md.");
                var before = rows[0].Value;
                var after = completed ? Regex.Replace(before, @"^([ \t]*-\s+)\[ \]", "$1[x]")
                    : Regex.Replace(before, @"^([ \t]*-\s+)\[x\]", "$1[ ]");
                if (before == after) return (true, true, false, "");
                TaskRow.Replace(file, content, content.Remove(rows[0].Index, before.Length).Insert(rows[0].Index, after), encoding);
            }
            Notify();
            return (true, true, true, "");
        }
        catch (IOException ex) { return (false, true, false, ex.Message); }
        finally { _gate.Release(); }
    }

    public sealed record LocalIdResult(bool Success, string Message, string LocalId);

    /// <summary>
    /// 旧ローカル行 (local: ID なし。題名から ID を計算している) に、固定の local: ID を付ける。
    /// 作業票の ref に使うための準備で、行の題名・期限・チェック状態は変えない。すでに固定 ID があれば何も書かず、その ID を返す。
    /// </summary>
    public async Task<LocalIdResult> EnsureLocalIdAsync(TodayQueueTask task, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var row = task.Row;
            if (!task.CanComplete || row.Source != "local") return new(false, "Unsupported or ambiguous task.", "");
            if (Regex.IsMatch(row.Id, "^[a-f0-9]{32}$")) return new(true, "", row.Id);
            var projects = await discovery.GetProjectInfoListAsync(ct: ct);
            var project = projects.SingleOrDefault(p => p.DisplayName == task.ProjectDisplayName);
            if (project == null) return new(false, "Unknown project.", "");
            var ws = task.WorkstreamId ?? "";
            var file = paths.Tasks(project, ws);
            if (!string.Equals(task.AsanaFilePath, Path.Combine(project.AiContextPath, "obsidian_notes",
                ws == "" ? "" : Path.Combine("workstreams", ws), "tasks.md"), StringComparison.OrdinalIgnoreCase))
                return new(false, "Task scope changed.", "");
            var localId = Guid.NewGuid().ToString("N");
            lock (TaskRow.Gate)
            {
                var (content, encoding) = files.ReadFile(file);
                var rows = Regex.Matches(content, @"(?m)^[ \t]*-[ \t]+\[[ x]\][^\r\n]*")
                    .Where(m => TaskRow.Parse(m.Value).Id == row.Id).ToArray();
                if (rows.Length != 1 || rows[0].Value != task.SourceLine)
                    return new(false, "Task changed or ID is ambiguous. Refresh and review the latest row.", "");
                var before = rows[0].Value;
                var after = before.TrimEnd() + $" <!-- local:{localId} -->";
                if (TaskRow.Parse(after).Id != localId) return new(false, "The task row cannot take a local ID.", "");
                TaskRow.Replace(file, content, content.Remove(rows[0].Index, before.Length).Insert(rows[0].Index, after), encoding);
            }
            Notify();
            return new(true, "", localId);
        }
        finally { _gate.Release(); }
    }
}
