using System.Text;
using System.Text.RegularExpressions;

namespace Curia.Models;

// 作業票 (task brief): 1 タスク 1 ファイルの詳細。場所は obsidian_notes/task-briefs/<ID>.md。
// ここには画面にも入出力にも依存しない部分 (項目、状態遷移、担当の規則、本文セクション) だけを置く。
// ファイルの読み書きは Services/TaskBriefService.cs。

/// <summary>作業票の状態。</summary>
public static class TaskBriefStatus
{
    public const string Todo = "todo";
    public const string Doing = "doing";
    public const string Blocked = "blocked";
    public const string Review = "review";
    public const string Done = "done";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> All = [Todo, Doing, Blocked, Review, Done, Cancelled];

    public static bool IsValid(string? status) => status != null && All.Contains(status);
    public static bool IsTerminal(string status) => status is Done or Cancelled;
}

/// <summary>担当の検証。human / agent:any / agent:&lt;kind&gt; / 空 の 4 種。</summary>
public static class TaskBriefAssignee
{
    public const string Human = "human";
    public const string AnyAgent = "agent:any";
    private const string AgentPrefix = "agent:";

    // kind は小文字英数と _ (例: claude_code, copilot, codex, antigravity)
    private static readonly Regex Kind = new(@"\A[a-z0-9_]{1,32}\z", RegexOptions.Compiled);

    /// <summary>追加画面の選択肢。LabelKey は Loc のキー (既存の Str_Dashboard_Agent* を流用)。</summary>
    public static readonly IReadOnlyList<(string Value, string LabelKey)> Options =
    [
        ("", "Str_Dashboard_AssigneeNone"),
        (Human, "Str_Dashboard_AssigneeMe"),
        (AnyAgent, "Str_Dashboard_AssigneeAnyAgent"),
        ("agent:claude_code", "Str_Dashboard_AgentClaude"),
        ("agent:copilot", "Str_Dashboard_AgentCopilot"),
        ("agent:codex", "Str_Dashboard_AgentCodex"),
        ("agent:antigravity", "Str_Dashboard_AgentAntigravity"),
    ];

    public static bool IsValidKind(string? kind) => kind != null && Kind.IsMatch(kind);

    public static bool IsValid(string? assignee) =>
        assignee != null && (assignee is "" or Human or AnyAgent || IsSpecificAgent(assignee));

    public static bool IsAgent(string assignee) => assignee.StartsWith(AgentPrefix, StringComparison.Ordinal);

    public static bool IsSpecificAgent(string assignee) =>
        IsAgent(assignee) && IsValidKind(assignee[AgentPrefix.Length..]) && assignee != AnyAgent;

    /// <summary>agent:&lt;kind&gt; の kind。エージェントでなければ空、agent:any は "any"。</summary>
    public static string KindOf(string assignee) => IsAgent(assignee) ? assignee[AgentPrefix.Length..] : "";

    /// <summary>この kind のエージェントが、この担当のタスクに着手してよいか。</summary>
    public static bool CanClaim(string assignee, string agentKind) =>
        IsValid(assignee) && IsAgent(assignee) && IsValidKind(agentKind) && agentKind != "any"
        && (assignee == AnyAgent || KindOf(assignee) == agentKind);

    /// <summary>created_by / updated_by に使える値。human / curia (Curia 本体) / agent:&lt;kind&gt;。</summary>
    public static bool IsValidActor(string? actor) =>
        actor != null && (actor is "human" or "curia" || IsSpecificAgent(actor));
}

/// <summary>状態を変える主体。Label は updated_by にそのまま書く。</summary>
public sealed record TaskBriefActor(string Label, bool HoldsClaim = false)
{
    public static readonly TaskBriefActor Human = new("human");
    public static readonly TaskBriefActor CuriaApp = new("curia");

    public static TaskBriefActor Agent(string kind, bool holdsClaim = false) => new("agent:" + kind, holdsClaim);

    /// <summary>Yuto 本人、または Yuto の操作を実行する Curia 本体。</summary>
    public bool IsHumanAuthority => Label is "human" or "curia";

    public bool IsAgent => Label.StartsWith("agent:", StringComparison.Ordinal);
    public bool IsValid => TaskBriefAssignee.IsValidActor(Label);
}

/// <summary>提案書 B-3 の状態遷移。誰が変えられるかも含めて判定する。</summary>
public static class TaskBriefRules
{
    private enum Who { AgentOrHuman, HumanOnly }

    // todo → doing                      : 着手したエージェント、Yuto
    // doing → review / blocked / todo   : 着手者、Yuto (todo は引き継ぎ)
    // blocked → todo                    : Yuto
    // review → done / todo              : Yuto のみ
    // done / cancelled → todo (再開)     : Yuto のみ
    // 取り消し (→ cancelled) は提案書の表にないため、終わっていない状態から Yuto だけが行えるものとする。
    private static readonly Dictionary<(string From, string To), Who> Table = new()
    {
        [("todo", "doing")] = Who.AgentOrHuman,
        [("doing", "review")] = Who.AgentOrHuman,
        [("doing", "blocked")] = Who.AgentOrHuman,
        [("doing", "todo")] = Who.AgentOrHuman,
        [("blocked", "todo")] = Who.HumanOnly,
        [("review", "done")] = Who.HumanOnly,
        [("review", "todo")] = Who.HumanOnly,
        [("done", "todo")] = Who.HumanOnly,
        [("cancelled", "todo")] = Who.HumanOnly,
        [("todo", "cancelled")] = Who.HumanOnly,
        [("doing", "cancelled")] = Who.HumanOnly,
        [("blocked", "cancelled")] = Who.HumanOnly,
        [("review", "cancelled")] = Who.HumanOnly,
    };

    /// <summary>許される遷移なら null、だめなら理由を返す。</summary>
    public static string? CheckTransition(string from, string to, TaskBriefActor actor)
    {
        if (!TaskBriefStatus.IsValid(from) || !TaskBriefStatus.IsValid(to)) return "Unknown status.";
        if (from == to) return "Status is unchanged.";
        if (!actor.IsValid) return "Invalid actor.";
        if (!Table.TryGetValue((from, to), out var who)) return $"Status cannot change from {from} to {to}.";
        if (actor.IsHumanAuthority) return null;
        if (who == Who.HumanOnly) return $"Only the human owner can change status from {from} to {to}.";
        return actor.IsAgent && actor.HoldsClaim ? null
            : "Only the agent holding the claim, or the human owner, can change this status.";
    }

    public static bool CanTransition(string from, string to, TaskBriefActor actor) =>
        CheckTransition(from, to, actor) == null;
}

/// <summary>作業票の frontmatter 項目と本文 (提案書 B-2)。</summary>
public sealed class TaskBrief
{
    public const int CurrentSchema = 1;
    public const string IdFormat = "T-YYMMDD-xxx";
    public const int MaxBodyBytes = 32 * 1024;

    public int Schema { get; set; } = CurrentSchema;
    public string Id { get; set; } = "";
    /// <summary>行との紐付け。local:&lt;32hex&gt; / asana:&lt;id&gt; / 空。</summary>
    public string Ref { get; set; } = "";
    public string Status { get; set; } = TaskBriefStatus.Todo;
    public string Assignee { get; set; } = "";
    public List<string> DependsOn { get; set; } = [];
    public string Repo { get; set; } = "";
    public string Branch { get; set; } = "";
    public List<string> Files { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    public List<string> Urls { get; set; } = [];
    public List<string> Artifacts { get; set; } = [];
    public string CreatedBy { get; set; } = "";
    public string UpdatedBy { get; set; } = "";
    public DateTimeOffset? Created { get; set; }
    public DateTimeOffset? Updated { get; set; }

    /// <summary>知らない frontmatter 行。読んだ行のまま、保存時にそのまま書き戻す。</summary>
    public List<string> ExtraLines { get; set; } = [];

    /// <summary>本文 (frontmatter の後ろ)。改行は内部では LF。</summary>
    public string Body { get; set; } = "";

    public TaskBrief Clone() => new()
    {
        Schema = Schema, Id = Id, Ref = Ref, Status = Status, Assignee = Assignee,
        DependsOn = [.. DependsOn], Repo = Repo, Branch = Branch, Files = [.. Files], Notes = [.. Notes],
        Urls = [.. Urls], Artifacts = [.. Artifacts], CreatedBy = CreatedBy, UpdatedBy = UpdatedBy,
        Created = Created, Updated = Updated, ExtraLines = [.. ExtraLines], Body = Body,
    };
}

public sealed record AcceptanceItem(string Text, bool Done);

/// <summary>受け入れ条件のチェックボックス。Done は申告で、確定は人が行う。</summary>
public sealed record AcceptanceProgress(IReadOnlyList<AcceptanceItem> Items)
{
    public int Total => Items.Count;
    public int Completed => Items.Count(i => i.Done);
}

/// <summary>本文 (## 見出しで区切るセクション) の操作。未知の見出しや前置きは触らず残す。</summary>
public static class TaskBriefBody
{
    public const string Purpose = "目的";
    public const string Background = "背景";
    public const string Acceptance = "受け入れ条件";
    public const string Constraints = "制約・禁止事項";
    public const string Hints = "進め方のヒント";
    public const string Handoff = "引き継ぎメモ";

    public static readonly IReadOnlyList<string> Sections = [Purpose, Background, Acceptance, Constraints, Hints, Handoff];

    private static readonly Regex Heading = new(@"^##[ \t]+(\S.*?)[ \t]*$", RegexOptions.Compiled);
    private static readonly Regex Checkbox = new(@"^[ \t]*[-*+][ \t]+\[([ xX])\][ \t]+(\S.*?)[ \t]*$", RegexOptions.Compiled);

    /// <summary>Heading が null のものは最初の見出しより前の部分。Text は見出し行を含む原文で、全部つなぐと本文に戻る。</summary>
    public sealed record Segment(string? Heading, string Text);

    public static string Normalize(string? text) => (text ?? "").Replace("\r\n", "\n");

    private static bool IsFence(string line)
    {
        var t = line.TrimStart();
        return t.StartsWith("```", StringComparison.Ordinal) || t.StartsWith("~~~", StringComparison.Ordinal);
    }

    public static List<Segment> Split(string body)
    {
        body = Normalize(body);
        var starts = new List<(int Offset, string? Heading)> { (0, null) };
        var inFence = false;
        var offset = 0;
        foreach (var line in body.Split('\n'))
        {
            if (IsFence(line)) inFence = !inFence;
            else if (!inFence && Heading.Match(line) is { Success: true } m) starts.Add((offset, m.Groups[1].Value));
            offset += line.Length + 1;
        }
        var result = new List<Segment>();
        for (var i = 0; i < starts.Count; i++)
        {
            var end = i + 1 < starts.Count ? starts[i + 1].Offset : body.Length;
            var text = body[starts[i].Offset..end];
            if (i == 0 && text.Length == 0) continue; // 前置きなし
            result.Add(new Segment(starts[i].Heading, text));
        }
        return result;
    }

    private static string ContentOf(Segment segment)
    {
        var nl = segment.Text.IndexOf('\n');
        var content = nl < 0 ? "" : segment.Text[(nl + 1)..];
        return Regex.Replace(content, @"\A(?:[ \t]*\n)+", "").TrimEnd();
    }

    /// <summary>セクションの中身 (前後の空行を除く)。なければ null。</summary>
    public static string? GetSection(string body, string name)
    {
        var segment = Split(body).FirstOrDefault(s => s.Heading == name);
        return segment == null ? null : ContentOf(segment);
    }

    /// <summary>セクションの中身を置き換える。なければ末尾に足す。ほかの部分は変えない。</summary>
    public static string SetSection(string body, string name, string content)
    {
        body = Normalize(body);
        content = Normalize(content).Trim('\n');
        var segments = Split(body);
        var index = segments.FindIndex(s => s.Heading == name);
        var block = "## " + name + "\n" + (content.Length == 0 ? "" : content + "\n");
        if (index < 0)
        {
            if (body.Length == 0) return block;
            return body.TrimEnd('\n') + "\n\n" + block;
        }
        segments[index] = new Segment(name, block + (index == segments.Count - 1 ? "" : "\n"));
        return string.Concat(segments.Select(s => s.Text));
    }

    /// <summary>セクションの末尾に足す (引き継ぎメモの追記など)。</summary>
    public static string AppendToSection(string body, string name, string addition)
    {
        var current = GetSection(body, name) ?? "";
        var add = Normalize(addition).Trim('\n');
        return SetSection(body, name, current.Length == 0 ? add : add.Length == 0 ? current : current + "\n" + add);
    }

    /// <summary>6 つの見出しをそろえた本文を作る。</summary>
    public static string Build(string purpose = "", string background = "", string acceptance = "",
        string constraints = "", string hints = "", string handoff = "")
    {
        var body = "";
        foreach (var (name, content) in new[]
        {
            (Purpose, purpose), (Background, background), (Acceptance, acceptance),
            (Constraints, constraints), (Hints, hints), (Handoff, handoff),
        })
            body = SetSection(body, name, content);
        return body;
    }

    /// <summary>
    /// 自由入力の詳細から本文を作る。詳細に上の見出しがあればそのセクションを活かし、足りないものを足す。
    /// 見出しがなければ全体を「目的」に入れる。見出しを足すと上限を超える場合は、詳細をそのまま本文にする。
    /// </summary>
    public static string FromDetails(string details)
    {
        details = Normalize(details).Trim('\n');
        var segments = Split(details);
        string body;
        if (!segments.Any(s => s.Heading != null && Sections.Contains(s.Heading)))
            body = Build(purpose: details);
        else
        {
            // 最初の見出しより前の文章は、目的がなければ目的にする
            body = segments[0].Heading == null && segments[0].Text.Trim().Length > 0 && segments.All(s => s.Heading != Purpose)
                ? "## " + Purpose + "\n" + details : details;
            foreach (var name in Sections)
                if (Split(body).All(s => s.Heading != name)) body = SetSection(body, name, "");
        }
        return Utf8Length(body) <= TaskBrief.MaxBodyBytes ? body : details;
    }

    /// <summary>指定した見出しのセクションを取り除いた本文。</summary>
    public static string RemoveSection(string body, string name) =>
        string.Concat(Split(body).Where(s => s.Heading != name).Select(s => s.Text)).TrimEnd('\n');

    /// <summary>受け入れ条件セクションのチェックボックスを数える。コードブロックの中は数えない。</summary>
    public static AcceptanceProgress ParseAcceptance(string body)
    {
        var items = new List<AcceptanceItem>();
        var inFence = false;
        foreach (var line in (GetSection(body, Acceptance) ?? "").Split('\n'))
        {
            if (IsFence(line)) { inFence = !inFence; continue; }
            if (inFence) continue;
            if (Checkbox.Match(line) is { Success: true } m)
                items.Add(new AcceptanceItem(m.Groups[2].Value, m.Groups[1].Value != " "));
        }
        return new AcceptanceProgress(items);
    }

    public static int Utf8Length(string body) => Encoding.UTF8.GetByteCount(Normalize(body));
}
