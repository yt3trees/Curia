using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Helpers;
using Curia.Models;

namespace Curia.Services;

/// <summary>作業票ファイルの形式が壊れている (frontmatter が読めない)。</summary>
public sealed class TaskBriefFormatException(string message) : IOException(message);

/// <summary>検証に失敗した、または許されない状態遷移。</summary>
public sealed class TaskBriefValidationException(IReadOnlyList<string> errors)
    : InvalidOperationException(string.Join(" ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>読み込み後にファイルが変わっていた (手編集との競合)、または新規作成先が既にある。上書きしない。</summary>
public sealed class TaskBriefConflictException(string message) : IOException(message);

/// <summary>読み込んだ作業票と、照合に使う原文の情報。保存時に同じ値をファイルと突き合わせる。</summary>
public sealed class TaskBriefDocument
{
    public required string Path { get; init; }
    public required TaskBrief Brief { get; init; }
    /// <summary>読み込み時の原文 (改行変換前) のハッシュ。</summary>
    public required string SourceHash { get; init; }
    public required string Encoding { get; init; }
    public required string NewLine { get; init; }
    /// <summary>読み込み時の状態。保存時に遷移規則を判定する基準。</summary>
    public required string LoadedStatus { get; init; }

    /// <summary>照合情報はそのままで、内容だけを差し替える (Save に渡す)。</summary>
    public TaskBriefDocument With(TaskBrief brief) => new()
    {
        Path = Path, Brief = brief, SourceHash = SourceHash, Encoding = Encoding, NewLine = NewLine, LoadedStatus = LoadedStatus,
    };
}

public sealed record TaskBriefLoadError(string Path, string Message);

public sealed record TaskBriefListResult(IReadOnlyList<TaskBriefDocument> Briefs, IReadOnlyList<TaskBriefLoadError> Errors);

/// <summary>
/// 作業票 (task-briefs/&lt;ID&gt;.md) の読み書き。frontmatter は 1 行の値と 1 行の配列だけの限定形式で、
/// 知らないキーは保持する。保存は読み込み時の原文と突き合わせて、違えば上書きしない。
/// </summary>
public sealed class TaskBriefService
{
    public const string DirectoryName = "task-briefs";
    public const int MaxBodyBytes = TaskBrief.MaxBodyBytes;
    public const int MaxValueLength = 1024;
    public const int MaxListItems = 100;

    // 作業票の書き込みはこのプロセス内で直列にする。別プロセス (Obsidian など) とは原文照合で守る。
    private static readonly object Gate = new();
    private static readonly Regex IdRx = new(@"\AT-(\d{6})-[a-z0-9]{3}\z", RegexOptions.Compiled);
    private static readonly Regex RefRx = new(@"\A(?:local:[a-f0-9]{32}|asana:[0-9]+)\z", RegexOptions.Compiled);
    private static readonly Regex KeyLine = new(@"\A([A-Za-z_][A-Za-z0-9_-]*):(?:[ \t]+(.*))?\z", RegexOptions.Compiled);
    private static readonly Regex Stamp = new(@"\A\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?(Z|[+-]\d\d:\d\d)\z", RegexOptions.Compiled);
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    private static readonly string[] ScalarKeys =
        ["schema", "id", "ref", "status", "assignee", "repo", "branch", "created_by", "updated_by", "created", "updated"];
    private static readonly string[] ListKeys = ["depends_on", "files", "notes", "urls", "artifacts"];

    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string> _suffix;

    public TaskBriefService() : this(null, null) { }

    // テスト用: 時計と ID 末尾 3 文字の供給元を差し替える
    internal TaskBriefService(Func<DateTimeOffset>? now, Func<string>? suffix)
    {
        _now = now ?? (() => DateTimeOffset.Now);
        _suffix = suffix ?? RandomSuffix;
    }

    private static string RandomSuffix() =>
        string.Create(3, 0, static (span, _) =>
        {
            for (var i = 0; i < span.Length; i++) span[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        });

    // ───────────── ID ─────────────

    public static bool IsValidId(string? id) => id != null && IdRx.Match(id) is { Success: true } m
        && DateTime.TryParseExact(m.Groups[1].Value, "yyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    public static bool IsValidRef(string? reference) => reference != null && RefRx.IsMatch(reference);

    /// <summary>T-YYMMDD-xxx を作る。exists が true を返す ID は使わず、作り直す。</summary>
    public string GenerateId(Func<string, bool> exists)
    {
        var day = _now().ToString("yyMMdd", CultureInfo.InvariantCulture);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var id = $"T-{day}-{_suffix()}";
            if (IsValidId(id) && !exists(id)) return id;
        }
        throw new IOException("Could not generate a unique task brief ID.");
    }

    public static string PathFor(string briefsDir, string id)
    {
        if (!IsValidId(id)) throw new ArgumentException("Invalid task brief ID.", nameof(id));
        return System.IO.Path.Combine(briefsDir, id + ".md");
    }

    // ───────────── 検証 ─────────────

    /// <summary>問題点の一覧。空なら有効。</summary>
    public static List<string> Validate(TaskBrief b)
    {
        var errors = new List<string>();
        if (b.Schema != TaskBrief.CurrentSchema) errors.Add($"Unsupported schema {b.Schema}.");
        if (!IsValidId(b.Id)) errors.Add($"Invalid id (expected {TaskBrief.IdFormat}).");
        if (b.Ref.Length > 0 && !IsValidRef(b.Ref)) errors.Add("Invalid ref (expected local:<32 hex> or asana:<id>).");
        if (!TaskBriefStatus.IsValid(b.Status)) errors.Add("Invalid status.");
        if (!TaskBriefAssignee.IsValid(b.Assignee))
            errors.Add("Invalid assignee (expected human, agent:any, agent:<kind> or empty).");
        foreach (var dep in b.DependsOn)
            if (!IsValidId(dep)) errors.Add($"Invalid depends_on entry '{Clip(dep)}'.");
        if (b.DependsOn.Contains(b.Id)) errors.Add("A task cannot depend on itself.");
        if (b.CreatedBy.Length > 0 && !TaskBriefAssignee.IsValidActor(b.CreatedBy)) errors.Add("Invalid created_by.");
        if (b.UpdatedBy.Length > 0 && !TaskBriefAssignee.IsValidActor(b.UpdatedBy)) errors.Add("Invalid updated_by.");
        foreach (var (name, value) in new[] { ("assignee", b.Assignee), ("repo", b.Repo), ("branch", b.Branch) })
            CheckText(errors, name, value);
        foreach (var (name, list) in new[] { ("depends_on", b.DependsOn), ("files", b.Files), ("notes", b.Notes), ("urls", b.Urls), ("artifacts", b.Artifacts) })
        {
            if (list.Count > MaxListItems) errors.Add($"{name} has too many entries (max {MaxListItems}).");
            foreach (var item in list)
            {
                if (item.Length == 0) errors.Add($"{name} has an empty entry.");
                CheckText(errors, name, item);
            }
        }
        foreach (var line in b.ExtraLines)
            if (line.Any(char.IsControl)) errors.Add("An unknown frontmatter line contains control characters.");
        if (TaskBriefBody.Utf8Length(b.Body) > MaxBodyBytes) errors.Add($"Body is too large (max {MaxBodyBytes / 1024} KB).");
        return errors;
    }

    private static void CheckText(List<string> errors, string name, string value)
    {
        if (value.Any(char.IsControl)) errors.Add($"{name} must be a single line without control characters.");
        if (value.Length > MaxValueLength) errors.Add($"{name} is too long (max {MaxValueLength} characters).");
    }

    private static string Clip(string s) => s.Length <= 40 ? s : s[..40] + "...";

    // ───────────── frontmatter の読み書き ─────────────

    private static string Unquote(string raw)
    {
        raw = raw.Trim();
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
            return raw[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        if (raw.Length >= 2 && raw[0] == '\'' && raw[^1] == '\'') return raw[1..^1];
        return raw;
    }

    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string WriteScalar(string value) =>
        value.Length > 0 && (value != value.Trim() || value[0] is '"' or '\'' or '[') ? Quote(value) : value;

    private static string WriteItem(string value) =>
        value.Length == 0 || value != value.Trim() || value[0] == '\'' || value.IndexOfAny([',', '"', '[', ']']) >= 0
            ? Quote(value) : value;

    private static List<string> ParseList(string key, string raw)
    {
        raw = raw.Trim();
        var list = new List<string>();
        if (raw.Length == 0) return list;
        if (raw.Length < 2 || raw[0] != '[' || raw[^1] != ']')
            throw new TaskBriefFormatException($"'{key}' must be a single-line list like [a, b].");
        var s = raw[1..^1];
        var i = 0;
        while (true)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            if (i >= s.Length) break; // 空、または末尾のカンマ
            string item;
            if (s[i] == '"')
            {
                var sb = new StringBuilder();
                i++;
                var closed = false;
                while (i < s.Length)
                {
                    if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] is '"' or '\\') { sb.Append(s[i + 1]); i += 2; continue; }
                    if (s[i] == '"') { closed = true; i++; break; }
                    sb.Append(s[i++]);
                }
                if (!closed) throw new TaskBriefFormatException($"'{key}' has an unterminated quote.");
                item = sb.ToString();
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                if (i < s.Length && s[i] != ',') throw new TaskBriefFormatException($"'{key}' has text after a quoted entry.");
            }
            else
            {
                var end = s.IndexOf(',', i);
                if (end < 0) end = s.Length;
                item = Unquote(s[i..end]);
                if (item.Length == 0) throw new TaskBriefFormatException($"'{key}' has an empty entry.");
                if (item.IndexOfAny(['"', '[', ']']) >= 0) throw new TaskBriefFormatException($"'{key}' has an entry that needs quotes.");
                i = end;
            }
            list.Add(item);
            if (i >= s.Length) break;
            i++; // カンマ
        }
        return list;
    }

    internal static TaskBrief Parse(string content, out string newLine)
    {
        newLine = content.Contains("\r\n") ? "\r\n" : "\n";
        var lines = content.Replace("\r\n", "\n").Split('\n');
        if (lines[0].TrimEnd() != "---") throw new TaskBriefFormatException("Frontmatter is missing (the file must start with ---).");
        var close = -1;
        for (var i = 1; i < lines.Length; i++)
            if (lines[i].TrimEnd() == "---") { close = i; break; }
        if (close < 0) throw new TaskBriefFormatException("Frontmatter is not closed (missing ---).");

        var b = new TaskBrief { Schema = 0, Status = "" };
        var seen = new HashSet<string>();
        for (var i = 1; i < close; i++)
        {
            var line = lines[i].TrimEnd();
            if (line.Trim().Length == 0) continue;
            var m = KeyLine.Match(line);
            if (!m.Success) throw new TaskBriefFormatException($"Frontmatter line {i + 1} is not 'key: value'.");
            var key = m.Groups[1].Value;
            var raw = m.Groups[2].Success ? m.Groups[2].Value : "";
            var known = Array.IndexOf(ScalarKeys, key) >= 0 || Array.IndexOf(ListKeys, key) >= 0;
            if (!known) { b.ExtraLines.Add(line); continue; }
            if (!seen.Add(key)) throw new TaskBriefFormatException($"Frontmatter key '{key}' appears twice.");
            switch (key)
            {
                case "schema":
                    b.Schema = int.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var schema)
                        ? schema : throw new TaskBriefFormatException("schema must be a number.");
                    break;
                case "id": b.Id = Unquote(raw); break;
                case "ref": b.Ref = Unquote(raw); break;
                case "status": b.Status = Unquote(raw); break;
                case "assignee": b.Assignee = Unquote(raw); break;
                case "repo": b.Repo = Unquote(raw); break;
                case "branch": b.Branch = Unquote(raw); break;
                case "created_by": b.CreatedBy = Unquote(raw); break;
                case "updated_by": b.UpdatedBy = Unquote(raw); break;
                case "created": b.Created = ParseStamp(key, Unquote(raw)); break;
                case "updated": b.Updated = ParseStamp(key, Unquote(raw)); break;
                case "depends_on": b.DependsOn = ParseList(key, raw); break;
                case "files": b.Files = ParseList(key, raw); break;
                case "notes": b.Notes = ParseList(key, raw); break;
                case "urls": b.Urls = ParseList(key, raw); break;
                case "artifacts": b.Artifacts = ParseList(key, raw); break;
            }
        }
        foreach (var required in new[] { "schema", "id", "status" })
            if (!seen.Contains(required)) throw new TaskBriefFormatException($"Required frontmatter key '{required}' is missing.");

        // 閉じの --- の次の空行 1 行は区切りで、本文には含めない
        var rest = lines.Skip(close + 1).ToList();
        if (rest.Count > 0 && rest[0].Trim().Length == 0) rest.RemoveAt(0);
        b.Body = string.Join("\n", rest);
        return b;
    }

    private static DateTimeOffset? ParseStamp(string key, string value)
    {
        if (value.Length == 0) return null;
        if (!Stamp.IsMatch(value) || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            throw new TaskBriefFormatException($"'{key}' must be an ISO 8601 timestamp with an offset.");
        return at;
    }

    internal static string Serialize(TaskBrief b, string newLine = "\n")
    {
        static string Stamped(DateTimeOffset? at) => at?.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture) ?? "";
        static string List(IEnumerable<string> items) => "[" + string.Join(", ", items.Select(WriteItem)) + "]";
        static string Field(string key, string value) => value.Length == 0 ? key + ":" : key + ": " + value;

        var sb = new StringBuilder("---\n");
        sb.Append(Field("schema", b.Schema.ToString(CultureInfo.InvariantCulture))).Append('\n');
        sb.Append(Field("id", WriteScalar(b.Id))).Append('\n');
        sb.Append(Field("ref", WriteScalar(b.Ref))).Append('\n');
        sb.Append(Field("status", WriteScalar(b.Status))).Append('\n');
        sb.Append(Field("assignee", WriteScalar(b.Assignee))).Append('\n');
        sb.Append(Field("depends_on", List(b.DependsOn))).Append('\n');
        sb.Append(Field("repo", WriteScalar(b.Repo))).Append('\n');
        sb.Append(Field("branch", WriteScalar(b.Branch))).Append('\n');
        sb.Append(Field("files", List(b.Files))).Append('\n');
        sb.Append(Field("notes", List(b.Notes))).Append('\n');
        sb.Append(Field("urls", List(b.Urls))).Append('\n');
        sb.Append(Field("artifacts", List(b.Artifacts))).Append('\n');
        sb.Append(Field("created_by", WriteScalar(b.CreatedBy))).Append('\n');
        sb.Append(Field("updated_by", WriteScalar(b.UpdatedBy))).Append('\n');
        sb.Append(Field("created", Stamped(b.Created))).Append('\n');
        sb.Append(Field("updated", Stamped(b.Updated))).Append('\n');
        foreach (var extra in b.ExtraLines) sb.Append(extra).Append('\n');
        sb.Append("---\n\n").Append(TaskBriefBody.Normalize(b.Body));
        var text = sb.ToString();
        return newLine == "\n" ? text : text.Replace("\n", newLine);
    }

    // ───────────── 読み込み・一覧 ─────────────

    public TaskBriefDocument Load(string path)
    {
        var (content, encoding) = EncodingDetector.ReadFile(path);
        return FromContent(path, content, encoding);
    }

    private static TaskBriefDocument FromContent(string path, string content, string encoding)
    {
        var brief = Parse(content, out var newLine);
        var errors = Validate(brief);
        var expected = System.IO.Path.GetFileNameWithoutExtension(path);
        if (brief.Id != expected) errors.Insert(0, "The id does not match the file name.");
        if (errors.Count > 0) throw new TaskBriefValidationException(errors);
        return new TaskBriefDocument
        {
            Path = path, Brief = brief, SourceHash = TaskRow.Hash(content), Encoding = encoding,
            NewLine = newLine, LoadedStatus = brief.Status,
        };
    }

    /// <summary>task-briefs フォルダーの *.md を読む。壊れたファイルは Errors に分け、ほかは返す。</summary>
    public TaskBriefListResult List(string briefsDir)
    {
        var briefs = new List<TaskBriefDocument>();
        var errors = new List<TaskBriefLoadError>();
        if (!Directory.Exists(briefsDir)) return new(briefs, errors);
        foreach (var file in Directory.EnumerateFiles(briefsDir, "*.md").Order(StringComparer.Ordinal))
        {
            try
            {
                if (!IsValidId(System.IO.Path.GetFileNameWithoutExtension(file)))
                    throw new TaskBriefFormatException("The file name is not a task brief ID.");
                briefs.Add(Load(file));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add(new(file, ex.Message));
            }
        }
        return new(briefs, errors);
    }

    /// <summary>ref (local:&lt;32hex&gt; / asana:&lt;id&gt;) が一致する作業票。作成の古い順。</summary>
    public IReadOnlyList<TaskBriefDocument> FindByRef(string briefsDir, string reference) =>
        FindByRef(List(briefsDir), reference);

    public static IReadOnlyList<TaskBriefDocument> FindByRef(TaskBriefListResult list, string reference) =>
        reference.Length == 0 ? [] : list.Briefs.Where(d => d.Brief.Ref == reference)
            .OrderBy(d => d.Brief.Created ?? DateTimeOffset.MinValue).ThenBy(d => d.Brief.Id, StringComparer.Ordinal).ToList();

    // ───────────── 新規作成 ─────────────

    /// <summary>
    /// 作業票を新規に作る。既存のファイルは上書きしない。Id が空なら採番する。
    /// 同じ ref の作業票が既にあれば作らない。
    /// </summary>
    public TaskBriefDocument Create(string briefsDir, TaskBrief template, TaskBriefActor actor)
    {
        if (!actor.IsValid) throw new TaskBriefValidationException(["Invalid actor."]);
        lock (Gate)
        {
            var brief = template.Clone();
            var generated = brief.Id.Length == 0;
            var now = _now();
            brief.Schema = TaskBrief.CurrentSchema;
            brief.Created = brief.Updated = now;
            brief.CreatedBy = brief.UpdatedBy = actor.Label;
            if (brief.Status.Length == 0) brief.Status = TaskBriefStatus.Todo;
            var preErrors = generated ? Validate(WithPlaceholderId(brief)) : Validate(brief);
            if (brief.Status != TaskBriefStatus.Todo) preErrors.Add("A new task brief must start as todo.");
            if (preErrors.Count > 0) throw new TaskBriefValidationException(preErrors);
            if (brief.Ref.Length > 0 && FindByRef(briefsDir, brief.Ref).Count > 0)
                throw new TaskBriefConflictException("A task brief already exists for this task.");

            for (var attempt = 0; attempt < 20; attempt++)
            {
                if (generated) brief.Id = GenerateId(id => File.Exists(PathFor(briefsDir, id)));
                var path = PathFor(briefsDir, brief.Id);
                var text = Serialize(brief);
                Directory.CreateDirectory(briefsDir);
                var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    EncodingDetector.WriteFile(tmp, text, "UTF8");
                    File.Move(tmp, path, overwrite: false); // 既にあれば失敗する (新規作成専用)
                }
                catch (IOException) when (File.Exists(path))
                {
                    if (!generated) throw new TaskBriefConflictException("A task brief with this ID already exists.");
                    continue; // 採番が衝突した。作り直す
                }
                finally { try { File.Delete(tmp); } catch { /* 移動済みなら無い */ } }
                return FromContent(path, text, "UTF8");
            }
            throw new IOException("Could not create a unique task brief.");
        }
    }

    private static TaskBrief WithPlaceholderId(TaskBrief brief)
    {
        var copy = brief.Clone();
        copy.Id = "T-000101-aaa";
        return copy;
    }

    // ───────────── 照合付き保存 ─────────────

    /// <summary>
    /// 変更を保存する。読み込み後にファイルが変わっていれば TaskBriefConflictException で、上書きしない。
    /// 状態を変えた場合は B-3 の遷移規則を actor で判定する。updated / updated_by は自動で更新する。
    /// 戻り値は保存後の内容を読み直したもの (渡した document は古くなる)。
    /// </summary>
    public TaskBriefDocument Save(TaskBriefDocument doc, TaskBriefActor actor)
    {
        if (!actor.IsValid) throw new TaskBriefValidationException(["Invalid actor."]);
        lock (Gate)
        {
            var (current, encoding) = ReadCurrent(doc.Path);
            if (TaskRow.Hash(current) != doc.SourceHash || encoding != doc.Encoding)
                throw new TaskBriefConflictException("The task brief changed after it was loaded. Reload and retry.");

            var next = doc.Brief.Clone();
            var errors = new List<string>();
            if (next.Id != System.IO.Path.GetFileNameWithoutExtension(doc.Path)) errors.Add("The id cannot be changed.");
            if (next.Status != doc.LoadedStatus && TaskBriefRules.CheckTransition(doc.LoadedStatus, next.Status, actor) is { } denied)
                errors.Add(denied);
            next.Updated = _now();
            next.UpdatedBy = actor.Label;
            errors.AddRange(Validate(next));
            if (errors.Count > 0) throw new TaskBriefValidationException(errors);

            var text = Serialize(next, doc.NewLine);
            var tmp = doc.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                EncodingDetector.WriteFile(tmp, text, doc.Encoding);
                // この文字コードで書けない文字があれば、書き戻した内容が変わる
                if (EncodingDetector.ReadFile(tmp).content != text)
                    throw new IOException("The file encoding cannot preserve this text.");
                // 置き換える直前にもう一度照合する
                if (ReadCurrent(doc.Path) != (current, encoding))
                    throw new TaskBriefConflictException("The task brief changed while saving. Reload and retry.");
                File.Move(tmp, doc.Path, overwrite: true);
            }
            finally { try { File.Delete(tmp); } catch { /* 移動済みなら無い */ } }
            return FromContent(doc.Path, text, doc.Encoding);
        }
    }

    private static (string content, string encoding) ReadCurrent(string path)
    {
        try { return EncodingDetector.ReadFile(path); }
        catch (FileNotFoundException) { throw new TaskBriefConflictException("The task brief no longer exists."); }
        catch (DirectoryNotFoundException) { throw new TaskBriefConflictException("The task brief no longer exists."); }
    }

    /// <summary>作った直後の作業票を取り消す (紐付け先の書き込みに失敗した場合の巻き戻し用)。変わっていれば消さない。</summary>
    public bool TryDiscard(TaskBriefDocument doc)
    {
        lock (Gate)
        {
            try
            {
                var (content, encoding) = EncodingDetector.ReadFile(doc.Path);
                if (TaskRow.Hash(content) != doc.SourceHash || encoding != doc.Encoding) return false;
                File.Delete(doc.Path);
                return true;
            }
            catch (IOException) { return false; }
        }
    }
}
