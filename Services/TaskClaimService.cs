using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Curia.Models;

namespace Curia.Services;

// 着手 (claim) と進捗イベント。接続フォルダー (collaboration/<接続ID>/) の中の
//   claims/<taskId>.<n>.json          着手。MCP プロセスが新規作成専用で作り、以後書き換えない
//   claims/<taskId>.<n>.released.json 着手を閉じた印。Curia 本体だけが書く
//   task-events/<request_id>.json     進捗イベント。MCP プロセスが新規作成するだけ (追記のみ)
// を扱う。期限は claim ファイルを書き換えず、イベントから計算する。
// 画面や DI に依存しないので、MCP プロセスと Curia 本体の両方から使う。

/// <summary>MCP の呼び出し元にそのまま返してよい理由を持つ失敗。</summary>
public sealed class TaskToolException(string message) : IOException(message);

public sealed record TaskClaim(int Schema, string Task, int Claim, string Source,
    DateTimeOffset ClaimedAt, DateTimeOffset ExpiresAt, string RequestId);

public sealed record TaskClaimRelease(string Reason, DateTimeOffset ReleasedAt);

/// <summary>
/// 進捗イベント。Checks / Artifacts は 1 行 1 件の文字列で持つ (record の等価比較を保つため)。
/// </summary>
public sealed record TaskEvent(int Schema, string RequestId, string Task, int Claim, string Source, string Kind,
    string Summary, string Checks, string Artifacts, string Remaining, DateTimeOffset CreatedAt)
{
    public static IReadOnlyList<string> Lines(string? value) =>
        string.IsNullOrEmpty(value) ? [] : value.Split('\n', StringSplitOptions.RemoveEmptyEntries);
}

public static class TaskEventKind
{
    public const string Progress = "progress";
    public const string Blocked = "blocked";
    public const string Handoff = "handoff";
    public const string Submit = "submit";

    public static bool IsValid(string? kind) => kind is Progress or Blocked or Handoff or Submit;

    /// <summary>このイベントを取り込んだ後の作業票の状態。</summary>
    public static string StatusAfter(string kind) => kind switch
    {
        Blocked => TaskBriefStatus.Blocked,
        Handoff => TaskBriefStatus.Todo,
        Submit => TaskBriefStatus.Review,
        _ => TaskBriefStatus.Doing,
    };
}

/// <summary>
/// 1 回の着手の現在の状態。Info が null は読めない claim ファイルで、解放されるまで「着手中」として扱う。
/// End は着手を終わらせたイベント (blocked / handoff / submit)。Accepted は期限内で有効だったイベントの request_id。
/// </summary>
public sealed record TaskClaimState(string Task, int Number, TaskClaim? Info, DateTimeOffset ExpiresAt,
    TaskClaimRelease? Release, TaskEvent? End, IReadOnlySet<string> Accepted)
{
    public string Source => Info?.Source ?? "";
    public bool IsOpen => Release == null && End == null;
    public bool IsExpired(DateTimeOffset now) => now > ExpiresAt;

    /// <summary>active / no_response (期限切れ。自動では解放しない) / blocked / handoff / submit / released。</summary>
    public string StateAt(DateTimeOffset now) =>
        End?.Kind ?? (Release != null ? "released" : IsExpired(now) ? "no_response" : "active");
}

public sealed class TaskClaimService
{
    public static readonly TimeSpan Lease = TimeSpan.FromHours(2);
    public const int MaxTextLength = 2000;
    public const int MaxItems = 20;
    public const int MaxItemLength = 500;
    private const int MaxFileBytes = 256 * 1024;

    private static readonly Regex ClaimName =
        new(@"\A(T-\d{6}-[a-z0-9]{3})\.([1-9]\d{0,5})\.json\z", RegexOptions.Compiled);

    private readonly Func<DateTimeOffset> _now;

    public TaskClaimService() : this(null) { }

    // テスト用: 時計を差し替える
    internal TaskClaimService(Func<DateTimeOffset>? now) => _now = now ?? (() => DateTimeOffset.Now);

    public DateTimeOffset Now => _now();

    /// <summary>担当の kind。引き継ぎの送信元名 (copilot_cli など) も受け付ける。</summary>
    public static string NormalizeAgent(string? source)
    {
        var kind = source switch
        {
            "copilot_cli" or "copilot_chat" => "copilot",
            "codex_cli" => "codex",
            _ => source
        };
        if (!TaskBriefAssignee.IsValidKind(kind) || kind == "any")
            throw new TaskToolException("Unknown source. Use your agent kind, such as claude_code, copilot, codex or antigravity.");
        return kind!;
    }

    // ───────────── イベントの検証 ─────────────

    /// <summary>問題があれば理由を返す。</summary>
    public static string? ValidateEvent(TaskEvent e)
    {
        if (e.Schema != 1) return "Unsupported schema.";
        if (!MemoryService.ValidId(e.RequestId)) return "Invalid request_id.";
        if (!TaskBriefService.IsValidId(e.Task)) return "Invalid task_id.";
        if (e.Claim < 1) return "Invalid claim number.";
        if (!TaskBriefAssignee.IsValidKind(e.Source) || e.Source == "any") return "Invalid source.";
        if (!TaskEventKind.IsValid(e.Kind)) return "kind must be progress, blocked, handoff or submit.";
        if (string.IsNullOrWhiteSpace(e.Summary)) return "summary is required.";
        if (e.Checks == null || e.Artifacts == null || e.Remaining == null) return "Missing fields.";
        foreach (var (name, text) in new[] { ("summary", e.Summary), ("remaining", e.Remaining) })
        {
            if (text.Length > MaxTextLength) return $"{name} is too long (max {MaxTextLength} characters).";
            if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\t'))) return $"{name} has control characters.";
        }
        foreach (var (name, joined) in new[] { ("checks", e.Checks), ("artifacts", e.Artifacts) })
        {
            var items = TaskEvent.Lines(joined);
            if (items.Count > MaxItems) return $"{name} has too many entries (max {MaxItems}).";
            foreach (var item in items)
            {
                if (item.Length > MaxItemLength) return $"A {name} entry is too long (max {MaxItemLength} characters).";
                if (item.Any(char.IsControl)) return $"{name} entries must be single lines.";
            }
        }
        if (new[] { e.Summary, e.Remaining, e.Checks, e.Artifacts }.Any(SensitiveText.ContainsSecret))
            return "The text looks like it contains a secret. Remove it and retry.";
        return null;
    }

    // ───────────── 読み取り ─────────────

    private static string Directory_(string folder, string name) => CollaborationPaths.Child(folder, name);

    private static T? ReadFile<T>(string folder, string relative) where T : class
    {
        try
        {
            var path = CollaborationPaths.Child(folder, relative);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0 or > MaxFileBytes) return null;
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), MemoryService.Json);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"[TaskClaimService] Skipping {relative}: {ex.Message}");
            return null;
        }
    }

    public TaskEvent? FindEvent(string folder, string requestId)
    {
        if (!MemoryService.ValidId(requestId)) return null;
        var e = ReadFile<TaskEvent>(folder, "task-events/" + requestId + ".json");
        return e != null && e.RequestId == requestId && ValidateEvent(e) == null ? e : null;
    }

    /// <summary>有効な形式のイベントを古い順に返す。taskId を指定するとその作業票だけ。</summary>
    public IReadOnlyList<TaskEvent> Events(string folder, string? taskId = null)
    {
        var dir = Directory_(folder, "task-events");
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.json")
            .Select(f => FindEvent(folder, Path.GetFileNameWithoutExtension(f)))
            .OfType<TaskEvent>()
            .Where(e => taskId == null || e.Task == taskId)
            .OrderBy(e => e.CreatedAt).ThenBy(e => e.RequestId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>着手の一覧 (作業票 ID、番号の順)。events を渡すと読み直さない。</summary>
    public IReadOnlyList<TaskClaimState> Claims(string folder, string? taskId = null, IReadOnlyList<TaskEvent>? events = null)
    {
        var dir = Directory_(folder, "claims");
        if (!Directory.Exists(dir)) return [];
        // claim を先に列挙してからイベントを読む (後から増えた claim のイベントを取りこぼさない)
        var found = Directory.EnumerateFiles(dir, "*.json")
            .Select(f => ClaimName.Match(Path.GetFileName(f)))
            .Where(m => m.Success && (taskId == null || m.Groups[1].Value == taskId))
            .Select(m => (Task: m.Groups[1].Value, Number: int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)))
            .OrderBy(x => x.Task, StringComparer.Ordinal).ThenBy(x => x.Number)
            .ToList();
        events ??= Events(folder, taskId);
        return found.Select(x => Evaluate(folder, x.Task, x.Number, events)).ToList();
    }

    /// <summary>最新の番号の着手。なければ null。</summary>
    public TaskClaimState? Current(string folder, string taskId) => Claims(folder, taskId).LastOrDefault();

    private static TaskClaimState Evaluate(string folder, string task, int number, IReadOnlyList<TaskEvent> events)
    {
        var name = $"claims/{task}.{number.ToString(CultureInfo.InvariantCulture)}";
        var claim = ReadFile<TaskClaim>(folder, name + ".json");
        if (claim != null && (claim.Task != task || claim.Claim != number)) claim = null;
        var release = ReadFile<TaskClaimRelease>(folder, name + ".released.json");
        var expires = claim?.ExpiresAt
            ?? new DateTimeOffset(File.GetLastWriteTimeUtc(CollaborationPaths.Child(folder, name + ".json")), TimeSpan.Zero) + Lease;
        var accepted = new HashSet<string>(StringComparer.Ordinal);
        TaskEvent? end = null;
        if (claim != null)
            foreach (var e in events.Where(e => e.Task == task && e.Claim == number && e.Source == claim.Source)
                         .OrderBy(e => e.CreatedAt).ThenBy(e => e.RequestId, StringComparer.Ordinal))
            {
                // 解放後と期限切れ後の記録は数えない
                if (release != null && e.CreatedAt > release.ReleasedAt || e.CreatedAt > expires) break;
                accepted.Add(e.RequestId);
                if (e.Kind != TaskEventKind.Progress) { end = e; break; }
                if (e.CreatedAt + Lease > expires) expires = e.CreatedAt + Lease;
            }
        return new(task, number, claim, expires, release, end, accepted);
    }

    // ───────────── 書き込み (新規ファイルのみ) ─────────────

    /// <summary>
    /// 着手する。番号は「新規作成に成功したもの」が正で、競合したら読み直して判定し直す。
    /// 同じ request_id の再送は最初の結果を返す。refusal は着手できない理由 (できるなら null)。
    /// </summary>
    public TaskClaim Claim(string folder, string taskId, string source, string requestId,
        Func<TaskClaimState?, string?> refusal)
    {
        if (!TaskBriefService.IsValidId(taskId)) throw new TaskToolException("Invalid task_id.");
        if (!MemoryService.ValidId(requestId)) throw new TaskToolException("Invalid request_id.");
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var same = Claims(folder, events: []).FirstOrDefault(c => c.Info?.RequestId == requestId)?.Info;
            if (same != null)
                return same.Task == taskId && same.Source == source ? same
                    : throw new TaskToolException("request_id was already used for another claim.");
            var current = Current(folder, taskId);
            if (refusal(current) is { } reason) throw new TaskToolException(reason);
            if (current is { IsOpen: true })
                throw new TaskToolException($"Already claimed (claim {current.Number}, {current.StateAt(Now)}).");
            var number = (current?.Number ?? 0) + 1;
            var path = CollaborationPaths.Child(folder, $"claims/{taskId}.{number.ToString(CultureInfo.InvariantCulture)}.json");
            var now = Now;
            var claim = new TaskClaim(1, taskId, number, source, now, now + Lease, requestId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                JsonSerializer.Serialize(stream, claim, MemoryService.Json);
                return claim;
            }
            catch (IOException) when (File.Exists(path)) { /* ほかのプロセスが先に作った。判定し直す */ }
        }
        throw new TaskToolException("Could not claim the task. Retry.");
    }

    /// <summary>同じ内容の記録か (作成時刻は比べない)。</summary>
    public static bool SameContent(TaskEvent a, TaskEvent b) => a with { CreatedAt = default } == b with { CreatedAt = default };

    /// <summary>イベントを新規ファイルとして足す。同じ request_id があれば書かず、内容が違えば失敗する。</summary>
    public void Append(string folder, TaskEvent e)
    {
        if (ValidateEvent(e) is { } invalid) throw new TaskToolException(invalid);
        var path = CollaborationPaths.Child(folder, "task-events/" + e.RequestId + ".json");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                MemoryService.Save(temp, JsonSerializer.Serialize(e, MemoryService.Json));
                File.Move(temp, path, false);
            }
            catch (IOException) when (File.Exists(path)) { /* 同じ request_id が先に届いた。下で内容を照合する */ }
            finally { try { File.Delete(temp); } catch (IOException) { } }
        }
        if (FindEvent(folder, e.RequestId) is not { } stored || !SameContent(stored, e))
            throw new TaskToolException("request_id was already used with different content.");
    }

    /// <summary>着手を閉じる。Curia 本体だけが呼ぶ。すでに閉じていれば何もしない。</summary>
    public bool Release(string folder, string taskId, int number, string reason)
    {
        if (!TaskBriefService.IsValidId(taskId)) throw new IOException("Invalid task ID.");
        var path = CollaborationPaths.Child(folder,
            $"claims/{taskId}.{number.ToString(CultureInfo.InvariantCulture)}.released.json");
        if (File.Exists(path)) return false;
        MemoryService.Store(path, new TaskClaimRelease(reason, Now));
        return true;
    }
}
