using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Curia.Models;
using Curia.Platform;
using Curia.Services;
using Curia.Services.Agent;
using Curia.ViewModels;

// 一時フォルダーだけを使う。本物の設定や実プロジェクトには触れない。
var temp = Directory.CreateTempSubdirectory("curia-coretests-").FullName;
var windows = OperatingSystem.IsWindows();
var failures = 0;

void Test(string name, Action body)
{
    try { body(); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failures++; Console.WriteLine("FAIL " + name + ": " + ex); }
}
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([temp, .. parts])).FullName;
string Link(string link, string target)
{
    var (ok, reason) = OsShell.CreateDirectoryLink(link, target);
    Check(ok, "link: " + reason);
    return link;
}

var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

Test("Directory link is created for names with spaces and quotes", () =>
{
    var target = Dir("link", "先 it's $HOME");
    File.WriteAllText(Path.Combine(target, "a.txt"), "a");
    var link = Link(Path.Combine(temp, "link", "リンク 'x'"), target);
    Check(OsShell.IsDirectoryLink(link), "not a link");
    Check(File.ReadAllText(Path.Combine(link, "a.txt")) == "a", "content");
});

Test("Deleting a link keeps the target content", () =>
{
    var target = Dir("delete", "target");
    File.WriteAllText(Path.Combine(target, "keep.txt"), "keep");
    var link = Link(Path.Combine(temp, "delete", "link"), target);
    OsShell.DeleteDirectoryLink(link);
    Check(!OsShell.IsDirectoryLink(link) && !Directory.Exists(link), "link remains");
    Check(File.Exists(Path.Combine(target, "keep.txt")), "target content lost");
});

Test("DeleteDirectoryLink ignores a real folder", () =>
{
    var real = Dir("real");
    File.WriteAllText(Path.Combine(real, "keep.txt"), "keep");
    OsShell.DeleteDirectoryLink(real);
    Check(File.Exists(Path.Combine(real, "keep.txt")), "real folder removed");
});

Test("Broken link is detected and can be removed", () =>
{
    var target = Dir("broken", "target");
    var link = Link(Path.Combine(temp, "broken", "link"), target);
    Directory.Delete(target);
    Check(OsShell.IsDirectoryLink(link), "broken link not detected");
    OsShell.DeleteDirectoryLink(link);
    Check(!OsShell.IsDirectoryLink(link), "broken link remains");
});

Test("Project discovery reports OK / Broken / Missing links", () =>
{
    var local = Dir("status", "local");
    var target = Dir("status", "cloud");
    var project = Dir("status", "local", "P");
    Dir("status", "local", "P", "_ai-context");
    Link(Path.Combine(project, "shared"), target);
    var gone = Dir("status", "gone");
    Link(Path.Combine(project, "_ai-context", "context"), gone);
    Directory.Delete(gone);
    var config = new ConfigService(Dir("status", "config"));
    config.SaveSettings(new AppSettings { LocalProjectsRoot = local, CloudSyncRoot = target, ObsidianVaultRoot = target });
    var info = new ProjectDiscoveryService(config).GetProjectInfoListAsync(force: true).GetAwaiter().GetResult().Single();
    Check(info.JunctionShared == "OK", "shared: " + info.JunctionShared);
    Check(info.JunctionContext == "Broken", "context: " + info.JunctionContext);
    Check(info.JunctionObsidian == "Missing", "obsidian: " + info.JunctionObsidian);
});

Test("Path guard follows links behind a linked root", () =>
{
    var real = Dir("guard", "real");
    Dir("guard", "real", "data");
    var alias = Link(Path.Combine(temp, "guard", "alias"), real);
    var local = Dir("guard", "local");
    Link(Path.Combine(local, "shared"), Path.Combine(alias, "data"));
    var guard = new AgentPathGuard(new ConfigService(Dir("guard", "config")));
    var requested = Path.Combine(local, "shared", "f.md");
    Check(guard.TryResolveWithinRoots(requested, [local, alias], out var resolved, out var error), error);
    Check(resolved.EndsWith("f.md"), resolved);
    Check(!guard.TryResolveWithinRoots(requested, [local], out _, out _), "outside root accepted");
});

Test("Unix path expansion", () =>
{
    var expanded = OsShell.ExpandUnixPath("%userprofile%\\.claude\\skills");
    Check(expanded == home.Replace('\\', '/') + "/.claude/skills", expanded);
});

Test("ExpandPath expands USERPROFILE on this OS", () =>
{
    var expanded = OsShell.ExpandPath("%USERPROFILE%\\x");
    Check(Path.GetFullPath(expanded) == Path.Combine(home, "x"), expanded);
});

Test("Shared relative paths use Windows separators", () =>
{
    var native = Path.Combine("_work", "a", "b");
    Check(OsShell.ToSharedPath(native) == "_work\\a\\b", OsShell.ToSharedPath(native));
    Check(OsShell.FromSharedPath("_work\\a\\b") == native, OsShell.FromSharedPath("_work\\a\\b"));
});

Test("Shared pin written by Windows resolves here", () =>
{
    var project = Dir("pin");
    var folder = Dir("pin", "shared", "_work", "f");
    var full = SharedPinService.ResolveFullPath(project, new SharedPinEntry { RelativePath = "_work\\f" });
    Check(Path.GetFullPath(full) == folder, full);
});

Test("Windows-invalid file name characters are rejected on every OS", () =>
    Check("<>:\"/\\|?*".All(OsShell.InvalidFileNameChars.Contains), "missing characters"));

Test("Mac absolute paths are detected", () =>
{
    Check(MemoryService.UnixHomePath.IsMatch("see /Users/a/b"), "/Users");
    Check(MemoryService.UnixHomePath.IsMatch("~/notes"), "~");
    Check(!MemoryService.UnixHomePath.IsMatch("docs/home/readme.md"), "relative path");
});

Test("Shell quoting", () =>
{
    Check(OsShell.QuoteForShell("a'b c") == "'a'\\''b c'", OsShell.QuoteForShell("a'b c"));
    Check(OsShell.QuoteForAppleScript("a\"b\\c") == "\"a\\\"b\\\\c\"", "AppleScript");
});

// GitReposViewModel と同じ引数文字列が、この OS でも意図どおりに分かれるか
Test("Quoted argument string is split like GitReposViewModel expects", () =>
{
    var repo = Dir("git repo 日本語 it's");
    string Git(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("git", $"-C \"{repo}\" {arguments}")
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Check(process.ExitCode == 0, error);
        return output.Trim();
    }
    Git("init -q");
    Git("-c user.name=t -c user.email=t@example.invalid commit -q --allow-empty -m \"first commit\"");
    var log = Git("log -n 1 \"--format=%s|%ad\" \"--date=format:%Y-%m-%d %H:%M\"");
    Check(log.StartsWith("first commit|") && log.Length == "first commit|2000-01-01 00:00".Length, log);
});

if (!windows)
{
    Test("Single quoting survives /bin/sh", () =>
    {
        var value = "a'b \"c\" $HOME `x` \\";
        var psi = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("printf %s " + OsShell.QuoteForShell(value));
        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Check(output == value, output);
    });

    Test("Executable lookup needs the execute bit", () =>
    {
        var bin = Dir("bin");
        var tool = Path.Combine(bin, "tool");
        File.WriteAllText(tool, "#!/bin/sh\n");
        Check(OsShell.FindUnixExecutable("tool", bin) == "tool", "non-executable found");
        File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Check(OsShell.FindUnixExecutable("tool", bin) == tool, "executable not found");
    });
}

Test("Calendar events keep their end time", () =>
{
    string Event(string uid, string body) => $"BEGIN:VEVENT\r\nUID:{uid}\r\nSUMMARY:{uid}\r\n{body}\r\nEND:VEVENT\r\n";
    var ics = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//t//t//EN\r\n"
        + Event("end", "DTSTART:20270105T103000\r\nDTEND:20270105T120000")
        + Event("duration", "DTSTART:20270105T130000\r\nDURATION:PT2H")
        + Event("weekly", "DTSTART:20261229T090000\r\nDTEND:20261229T093000\r\nRRULE:FREQ=WEEKLY")
        + Event("allday", "DTSTART;VALUE=DATE:20270106\r\nDTEND;VALUE=DATE:20270108")
        + Event("allday-noend", "DTSTART;VALUE=DATE:20270106")
        + Event("tokyo", "DTSTART;TZID=Asia/Tokyo:20270107T103000\r\nDTEND;TZID=Asia/Tokyo:20270107T120000")
        + Event("noend", "DTSTART:20270107T150000")
        + "END:VCALENDAR\r\n";
    var events = IcsCalendarService.ParseWeekEvents(ics, new DateTime(2027, 1, 4)).ToDictionary(e => e.Subject);
    var actual = string.Join(" ", new[] { "end", "duration", "weekly", "allday", "allday-noend", "tokyo", "noend" }
        .Select(n => $"{n}={(events[n].End - events[n].Start).TotalMinutes}"));
    Check(actual == "end=90 duration=120 weekly=30 allday=2880 allday-noend=1440 tokyo=90 noend=60", actual);
});

// ───────────── 作業票 (task brief) ─────────────

var briefService = new TaskBriefService();
TaskBrief NewBriefFor(string body = "", string reference = "") =>
    new() { Ref = reference, Assignee = "agent:claude_code", Body = body };

Test("Task brief ID format", () =>
{
    Check(TaskBriefService.IsValidId("T-270101-k3f") && TaskBriefService.IsValidId("T-261228-p9x"), "valid IDs rejected");
    foreach (var bad in new[] { "", "T-270101-K3F", "T-270101-k3", "T-270101-k3fx", "T-271301-k3f", "T-270230-k3f", "t-270101-k3f", "T-27010-k3f", "T-270101-k_f" })
        Check(!TaskBriefService.IsValidId(bad), "invalid ID accepted: " + bad);
    Check(!TaskBriefService.IsValidId(null), "null accepted");
    var id = briefService.GenerateId(_ => false);
    Check(TaskBriefService.IsValidId(id) && id.StartsWith("T-" + DateTimeOffset.Now.ToString("yyMMdd")), "generated: " + id);
    // 衝突したら作り直す
    var suffixes = new Queue<string>(["aaa", "aaa", "bbb"]);
    var fixedDay = new TaskBriefService(() => new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero), () => suffixes.Dequeue());
    Check(fixedDay.GenerateId(x => x == "T-270101-aaa") == "T-270101-bbb", "collision not regenerated");
    Check(TaskBriefService.IsValidRef("local:" + new string('a', 32)) && TaskBriefService.IsValidRef("asana:123456"), "valid refs");
    Check(!TaskBriefService.IsValidRef("local:abc") && !TaskBriefService.IsValidRef("asana:x1") && !TaskBriefService.IsValidRef("local:" + new string('A', 32)), "invalid refs");
});

Test("Assignee validation", () =>
{
    foreach (var ok in new[] { "", "human", "agent:any", "agent:claude_code", "agent:copilot", "agent:codex", "agent:antigravity" })
        Check(TaskBriefAssignee.IsValid(ok), "rejected: " + ok);
    foreach (var bad in new[] { "agent:", "agent:Claude", "agent:a b", "agent:a-b", "robot", "Human", "agent:claude code", "agent:日本語" })
        Check(!TaskBriefAssignee.IsValid(bad), "accepted: " + bad);
    Check(TaskBriefAssignee.Options.All(o => TaskBriefAssignee.IsValid(o.Value)), "dialog option invalid");
    Check(TaskBriefAssignee.CanClaim("agent:any", "codex") && TaskBriefAssignee.CanClaim("agent:codex", "codex")
        && !TaskBriefAssignee.CanClaim("agent:codex", "copilot") && !TaskBriefAssignee.CanClaim("human", "codex"), "claim eligibility");
});

Test("Task brief body round trip (newlines, URL, Japanese, code fence)", () =>
{
    var dir = Dir("brief-rt", "task-briefs");
    var body = TaskBriefBody.Build(
        purpose: "期限の時刻が消えないようにする。\n\n2段落目: https://example.com/spec?a=1&b=2#frag",
        acceptance: "- [ ] 時刻が一致する\n- [x] 既存データが変わらない",
        hints: "```\n## 見出しに見える行\n---\nkey: value\n```\n末尾の行");
    var created = briefService.Create(dir, NewBriefFor(body), TaskBriefActor.Human);
    var loaded = briefService.Load(created.Path);
    Check(loaded.Brief.Body == body, "body changed:\n" + loaded.Brief.Body);
    Check(TaskBriefService.IsValidId(loaded.Brief.Id) && Path.GetFileName(created.Path) == loaded.Brief.Id + ".md", "file name");
    Check(loaded.Brief.Status == "todo" && loaded.Brief.CreatedBy == "human" && loaded.Brief.Schema == 1, "defaults");
    Check(TaskBriefBody.GetSection(loaded.Brief.Body, "進め方のヒント")!.Contains("## 見出しに見える行"), "fenced heading split");
    var progress = TaskBriefBody.ParseAcceptance(loaded.Brief.Body);
    Check(progress.Total == 2 && progress.Completed == 1, $"acceptance {progress.Completed}/{progress.Total}");
    // 保存して読み直しても同じ
    var edited = loaded.Brief.Clone();
    edited.Files = ["src/a.cs", "tests/b, c.cs"];
    edited.Urls = ["https://example.com/x?y=1,2"];
    edited.Repo = "development/source/quote-api";
    edited.Branch = "feat/due-time";
    edited.DependsOn = ["T-261228-p9x"];
    var saved = briefService.Save(new TaskBriefDocument
    {
        Path = loaded.Path, Brief = edited, SourceHash = loaded.SourceHash, Encoding = loaded.Encoding,
        NewLine = loaded.NewLine, LoadedStatus = loaded.LoadedStatus
    }, TaskBriefActor.Human);
    var again = briefService.Load(saved.Path).Brief;
    Check(again.Body == body && again.Files.SequenceEqual(edited.Files) && again.Urls.SequenceEqual(edited.Urls)
        && again.Repo == edited.Repo && again.Branch == edited.Branch && again.DependsOn.SequenceEqual(edited.DependsOn), "fields changed on save");
});

Test("Task brief keeps CRLF and unknown frontmatter keys", () =>
{
    var dir = Dir("brief-unknown", "task-briefs");
    var id = "T-270101-abc";
    var text = "---\nschema: 1\nid: " + id + "\nref:\nstatus: todo\nassignee: human\ndepends_on: []\nrepo:\nbranch:\nfiles: []\nnotes: []\nurls: []\nartifacts: []\n"
        + "created_by: human\nupdated_by: human\ncreated: 2027-01-01T10:00:00+09:00\nupdated: 2027-01-01T10:00:00+09:00\n"
        + "obsidian_color: \"#ff8800\"\nfuture_list: [x, y]\n---\n\n## 目的\n日本語の本文\n";
    var path = Path.Combine(dir, id + ".md");
    File.WriteAllText(path, text.Replace("\n", "\r\n"));
    var doc = briefService.Load(path);
    Check(doc.NewLine == "\r\n", "newline not detected");
    var brief = doc.Brief.Clone();
    brief.Body = TaskBriefBody.SetSection(brief.Body, "引き継ぎメモ", "追記");
    var saved = briefService.Save(new TaskBriefDocument
    {
        Path = path, Brief = brief, SourceHash = doc.SourceHash, Encoding = doc.Encoding, NewLine = doc.NewLine, LoadedStatus = doc.LoadedStatus
    }, TaskBriefActor.Human);
    var onDisk = File.ReadAllText(path);
    Check(onDisk.Contains("obsidian_color: \"#ff8800\"\r\n") && onDisk.Contains("future_list: [x, y]\r\n"), "unknown keys lost:\n" + onDisk);
    Check(!Regex.IsMatch(onDisk, @"(?<!\r)\n"), "mixed newlines");
    Check(saved.Brief.ExtraLines.Count == 2 && saved.Brief.UpdatedBy == "human" && saved.Brief.Body.Contains("## 引き継ぎメモ\n追記"), "reload");
});

Test("Save refuses a brief edited after it was loaded", () =>
{
    var dir = Dir("brief-conflict", "task-briefs");
    var doc = briefService.Create(dir, NewBriefFor("## 目的\nA\n"), TaskBriefActor.Human);
    var manual = File.ReadAllText(doc.Path).Replace("\n## 目的\nA", "\n## 目的\nA (手で編集)");
    File.WriteAllText(doc.Path, manual);
    var changed = doc.Brief.Clone();
    changed.Body = "## 目的\nB\n";
    var threw = false;
    try { briefService.Save(new TaskBriefDocument { Path = doc.Path, Brief = changed, SourceHash = doc.SourceHash, Encoding = doc.Encoding, NewLine = doc.NewLine, LoadedStatus = doc.LoadedStatus }, TaskBriefActor.Human); }
    catch (TaskBriefConflictException) { threw = true; }
    Check(threw, "conflict not detected");
    Check(File.ReadAllText(doc.Path) == manual, "manual edit overwritten");
    Check(Directory.GetFiles(dir, "*.tmp").Length == 0, "temp file left behind");
    // 読み直せば保存できる
    var fresh = briefService.Load(doc.Path);
    var next = fresh.Brief.Clone();
    next.Body = "## 目的\nB\n";
    briefService.Save(new TaskBriefDocument { Path = fresh.Path, Brief = next, SourceHash = fresh.SourceHash, Encoding = fresh.Encoding, NewLine = fresh.NewLine, LoadedStatus = fresh.LoadedStatus }, TaskBriefActor.Human);
    // 削除されたファイルも上書きしない
    var stale = briefService.Load(doc.Path);
    File.Delete(doc.Path);
    threw = false;
    try { briefService.Save(stale, TaskBriefActor.Human); } catch (TaskBriefConflictException) { threw = true; }
    Check(threw && !File.Exists(doc.Path), "deleted file recreated");
});

Test("Create never overwrites an existing brief", () =>
{
    var dir = Dir("brief-createnew", "task-briefs");
    var first = briefService.Create(dir, NewBriefFor("## 目的\n1\n"), TaskBriefActor.Human);
    var before = File.ReadAllText(first.Path);
    var same = NewBriefFor("## 目的\n2\n");
    same.Id = first.Brief.Id;
    var threw = false;
    try { briefService.Create(dir, same, TaskBriefActor.Human); } catch (TaskBriefConflictException) { threw = true; }
    Check(threw && File.ReadAllText(first.Path) == before, "existing brief overwritten");
    // 採番が衝突したら別の ID になる
    var queue = new Queue<string>([first.Brief.Id[^3..], first.Brief.Id[^3..], "zzz"]);
    var clash = new TaskBriefService(() => DateTimeOffset.Now, () => queue.Count > 1 ? queue.Dequeue() : "zzz");
    var second = clash.Create(dir, NewBriefFor(), TaskBriefActor.Human);
    Check(second.Brief.Id != first.Brief.Id && File.Exists(first.Path) && File.ReadAllText(first.Path) == before, "collision");
});

Test("Brief state transitions follow the rules", () =>
{
    var claimed = TaskBriefActor.Agent("claude_code", holdsClaim: true);
    var other = TaskBriefActor.Agent("codex");
    Check(TaskBriefRules.CanTransition("todo", "doing", claimed) && TaskBriefRules.CanTransition("todo", "doing", TaskBriefActor.Human), "todo->doing");
    Check(!TaskBriefRules.CanTransition("todo", "doing", other), "agent without the claim started a task");
    foreach (var to in new[] { "review", "blocked", "todo" })
        Check(TaskBriefRules.CanTransition("doing", to, claimed) && TaskBriefRules.CanTransition("doing", to, TaskBriefActor.Human), "doing->" + to);
    Check(!TaskBriefRules.CanTransition("doing", "review", other), "non-holder submitted");
    foreach (var (from, to) in new[] { ("blocked", "todo"), ("review", "done"), ("review", "todo"), ("done", "todo"), ("cancelled", "todo") })
        Check(TaskBriefRules.CanTransition(from, to, TaskBriefActor.Human) && !TaskBriefRules.CanTransition(from, to, claimed), $"{from}->{to} must be human only");
    foreach (var (from, to) in new[] { ("todo", "done"), ("todo", "review"), ("todo", "blocked"), ("doing", "done"), ("blocked", "doing"), ("review", "doing"), ("done", "doing"), ("done", "cancelled"), ("todo", "todo"), ("todo", "bogus") })
        Check(!TaskBriefRules.CanTransition(from, to, TaskBriefActor.Human), $"{from}->{to} must be rejected even for a human");
    Check(!TaskBriefRules.CanTransition("todo", "doing", new TaskBriefActor("someone")), "invalid actor");
});

Test("Save rejects invalid transitions and invalid values", () =>
{
    var dir = Dir("brief-transition", "task-briefs");
    var doc = briefService.Create(dir, NewBriefFor("## 目的\nX\n"), TaskBriefActor.Human);
    TaskBriefDocument With(Action<TaskBrief> edit)
    {
        var b = doc.Brief.Clone(); edit(b);
        return new TaskBriefDocument { Path = doc.Path, Brief = b, SourceHash = doc.SourceHash, Encoding = doc.Encoding, NewLine = doc.NewLine, LoadedStatus = doc.LoadedStatus };
    }
    void Rejected(Action<TaskBrief> edit, TaskBriefActor actor, string label)
    {
        var before = File.ReadAllText(doc.Path);
        var threw = false;
        try { briefService.Save(With(edit), actor); } catch (TaskBriefValidationException) { threw = true; }
        Check(threw, label + ": accepted");
        Check(File.ReadAllText(doc.Path) == before, label + ": file changed");
    }
    Rejected(b => b.Status = "done", TaskBriefActor.Human, "todo->done");
    Rejected(b => b.Status = "doing", TaskBriefActor.Agent("codex"), "agent without claim");
    Rejected(b => b.Status = "nonsense", TaskBriefActor.Human, "unknown status");
    Rejected(b => b.Assignee = "agent:Bad Kind", TaskBriefActor.Human, "assignee");
    Rejected(b => b.DependsOn = ["not-an-id"], TaskBriefActor.Human, "depends_on");
    Rejected(b => b.Ref = "local:short", TaskBriefActor.Human, "ref");
    Rejected(b => b.Id = "T-270101-zzz", TaskBriefActor.Human, "id change");
    Rejected(b => b.Files = ["a\nb"], TaskBriefActor.Human, "multi-line value");
    Rejected(b => b.Body = new string('あ', 11_000), TaskBriefActor.Human, "body over 32KB");
    // 正しい遷移は通り、updated_by が変わる
    var saved = briefService.Save(With(b => b.Status = "doing"), TaskBriefActor.Agent("claude_code", true));
    Check(saved.Brief.Status == "doing" && saved.Brief.UpdatedBy == "agent:claude_code" && saved.LoadedStatus == "doing", "valid transition");
    // 32KB ちょうどは通る
    var limit = new string('a', TaskBriefService.MaxBodyBytes);
    Check(TaskBriefService.Validate(new TaskBrief { Id = "T-270101-abc", Body = limit }).Count == 0, "32KB rejected");
    Check(TaskBriefService.Validate(new TaskBrief { Id = "T-270101-abc", Body = limit + "a" }).Count == 1, "32KB+1 accepted");
});

Test("Broken briefs are reported without failing the list", () =>
{
    var dir = Dir("brief-list", "task-briefs");
    var ok = briefService.Create(dir, NewBriefFor("## 目的\nok\n", "local:" + new string('1', 32)), TaskBriefActor.Human);
    var asana = briefService.Create(dir, NewBriefFor("", "asana:12345"), TaskBriefActor.Human);
    File.WriteAllText(Path.Combine(dir, "T-270101-bad.md"), "no frontmatter at all");
    File.WriteAllText(Path.Combine(dir, "T-270101-bd2.md"), "---\nschema: 1\nid: T-270101-bd2\nstatus: weird\n---\n");
    File.WriteAllText(Path.Combine(dir, "T-270101-bd3.md"), "---\nschema: 1\nid: T-270101-bd3\nstatus: todo\nfiles:\n  - multi\n---\n");
    File.WriteAllText(Path.Combine(dir, "T-270101-bd4.md"), "---\nschema: 1\nid: T-999999-zzz\nstatus: todo\n---\n");
    File.WriteAllText(Path.Combine(dir, "notes.md"), "# not a brief");
    var result = briefService.List(dir);
    Check(result.Briefs.Count == 2 && result.Errors.Count == 5, $"briefs {result.Briefs.Count}, errors {result.Errors.Count}");
    Check(result.Errors.All(e => e.Message.Length > 0), "empty error message");
    Check(briefService.List(Path.Combine(dir, "missing")).Briefs.Count == 0, "missing dir");
    // ref 検索
    Check(briefService.FindByRef(dir, "local:" + new string('1', 32)).Single().Brief.Id == ok.Brief.Id, "local ref");
    Check(briefService.FindByRef(dir, "asana:12345").Single().Brief.Id == asana.Brief.Id, "asana ref");
    Check(briefService.FindByRef(dir, "asana:999").Count == 0 && briefService.FindByRef(dir, "").Count == 0, "unknown ref");
    // 同じ ref で 2 つ目は作れない
    var threw = false;
    try { briefService.Create(dir, NewBriefFor("", "asana:12345"), TaskBriefActor.Human); } catch (TaskBriefConflictException) { threw = true; }
    Check(threw, "duplicate ref created");
});

// ── メモ → 作業票、旧行への local ID 付与 (CaptureService / TaskCommandService) ──
{
    var root = Dir("brief-capture");
    var projects = Dir("brief-capture", "projects");
    var demo = Dir("brief-capture", "projects", "Demo");
    Dir("brief-capture", "projects", "Demo", "_ai-context", "context", "workstreams", "quote");
    var cfg = new ConfigService(Dir("brief-capture", "settings"));
    cfg.SaveSettings(new AppSettings { LocalProjectsRoot = projects, CloudSyncRoot = Dir("brief-capture", "cloud"), ObsidianVaultRoot = Dir("brief-capture", "vault"), AiEnabled = false });
    var discovery = new ProjectDiscoveryService(cfg);
    var info = discovery.GetProjectInfoListAsync(force: true).GetAwaiter().GetResult().Single();
    var enc = new FileEncodingService();
    var cpaths = new CollaborationPaths(cfg);
    var queue = new TodayQueueService(cfg, enc);
    var commands = new TaskCommandService(discovery, queue, enc, cfg, cpaths);
    var capture = new CaptureService(new LlmClientService(cfg), cfg, enc, discovery, commands, cpaths, null, briefService);
    var briefsDir = cpaths.TaskBriefs(info, "");

    Test("Task brief folder follows the tasks.md location", () =>
    {
        Check(Path.GetFileName(briefsDir) == "task-briefs" && Path.GetDirectoryName(briefsDir) == Path.GetDirectoryName(cpaths.Tasks(info, "")), briefsDir);
        var ws = cpaths.TaskBriefs(info, "quote");
        Check(Path.GetDirectoryName(ws) == Path.GetDirectoryName(cpaths.Tasks(info, "quote")) && ws.Contains("workstreams"), ws);
    });

    Test("Details typed in Add task become a brief linked by local ID", () =>
    {
        var memo = "最初の行\n\n詳細: https://example.com/a?b=1\n- [ ] 条件";
        var result = capture.CreateLocalTaskAsync(new CaptureClassification
        {
            Category = "task", ProjectName = "Demo", Summary = "メモ付きタスク", Body = memo, Assignee = "agent:codex"
        }, "メモ付きタスク").GetAwaiter().GetResult();
        Check(result.Success && result.TaskBriefId != null, "not created: " + result.Message);
        var line = File.ReadAllLines(cpaths.Tasks(info, "")).Single(l => l.Contains("メモ付きタスク"));
        var localId = TaskRow.Parse(line).Id;
        Check(Regex.IsMatch(localId, "^[a-f0-9]{32}$"), "no local ID on row: " + line);
        var brief = briefService.FindByRef(briefsDir, "local:" + localId).Single();
        Check(brief.Brief.Id == result.TaskBriefId && brief.Brief.Assignee == "agent:codex" && brief.Brief.Status == "todo", "brief fields");
        Check(TaskBriefBody.GetSection(brief.Brief.Body, "目的") == memo, "memo lost: " + brief.Brief.Body);
        Check(!line.Contains("https://example.com"), "memo leaked into tasks.md");
    });

    Test("A task without details or assignee creates no brief", () =>
    {
        var before = briefService.List(briefsDir).Briefs.Count;
        var plain = capture.CreateLocalTaskAsync(new CaptureClassification { Category = "task", ProjectName = "Demo", Summary = "メモなし" }, "メモなし").GetAwaiter().GetResult();
        var sameAsTitle = capture.CreateLocalTaskAsync(new CaptureClassification { Category = "task", ProjectName = "Demo", Summary = "題名と同じ", Body = "題名と同じ" }, "題名と同じ").GetAwaiter().GetResult();
        Check(plain.Success && sameAsTitle.Success && plain.TaskBriefId == null && sameAsTitle.TaskBriefId == null, "brief created");
        Check(briefService.List(briefsDir).Briefs.Count == before, "brief count changed");
    });

    Test("Invalid assignee or oversized details create neither row nor brief", () =>
    {
        var tasksBefore = File.ReadAllText(cpaths.Tasks(info, ""));
        var briefsBefore = briefService.List(briefsDir).Briefs.Count;
        var badAssignee = capture.CreateLocalTaskAsync(new CaptureClassification { Category = "task", ProjectName = "Demo", Summary = "bad", Body = "x", Assignee = "robot" }, "bad").GetAwaiter().GetResult();
        var huge = capture.CreateLocalTaskAsync(new CaptureClassification { Category = "task", ProjectName = "Demo", Summary = "huge", Body = new string('a', 40_000) }, "huge").GetAwaiter().GetResult();
        Check(!badAssignee.Success && !huge.Success, "accepted");
        Check(File.ReadAllText(cpaths.Tasks(info, "")) == tasksBefore && briefService.List(briefsDir).Briefs.Count == briefsBefore, "side effects");
    });

    Test("Details in a workstream go to that workstream's task-briefs", () =>
    {
        var result = capture.CreateLocalTaskAsync(new CaptureClassification
        {
            Category = "task", ProjectName = "Demo", Summary = "WS task", Body = "ws detail", WorkstreamHint = "quote"
        }, "WS task").GetAwaiter().GetResult();
        Check(result.Success && result.TaskBriefId != null, result.Message);
        var wsBriefs = briefService.List(cpaths.TaskBriefs(info, "quote")).Briefs;
        Check(wsBriefs.Count == 1 && wsBriefs[0].Brief.Id == result.TaskBriefId, "not in workstream folder");
    });

    Test("Legacy row without local ID gets a fixed ID when details are attached", () =>
    {
        var tasksPath = cpaths.Tasks(info, "");
        var original = File.ReadAllText(tasksPath);
        var legacyLine = "- [ ] 旧ローカル行 (Due: 2027-01-08)";
        File.WriteAllText(tasksPath, original.Replace("## In Progress", "## In Progress\n" + legacyLine));
        var task = queue.ParseTasksFromProject(info).Single(t => t.Title.Contains("旧ローカル行"));
        var result = capture.AttachBriefToTaskAsync(task, "後から書いた詳細", "human").GetAwaiter().GetResult();
        Check(result.Success && result.TaskBriefId != null, "attach failed: " + result.Message);
        var after = File.ReadAllLines(tasksPath).Single(l => l.Contains("旧ローカル行"));
        Check(after.StartsWith(legacyLine) && after.Contains("(Due: 2027-01-08)"), "row changed: " + after);
        var localId = TaskRow.Parse(after).Id;
        Check(Regex.IsMatch(localId, "^[a-f0-9]{32}$") && after.Contains($"<!-- local:{localId} -->"), "fixed ID missing: " + after);
        var brief = briefService.FindByRef(briefsDir, "local:" + localId).Single();
        Check(brief.Brief.Assignee == "human" && TaskBriefBody.GetSection(brief.Brief.Body, "目的") == "後から書いた詳細", "brief");
        Check(File.ReadAllText(tasksPath).Split("旧ローカル行").Length == 2, "row duplicated");
        // 固定 ID は変わらず、2 回目は作業票を増やさない
        var again = capture.AttachBriefToTaskAsync(queue.ParseTasksFromProject(info).Single(t => t.Title.Contains("旧ローカル行")), "二度目").GetAwaiter().GetResult();
        Check(!again.Success && again.TaskBriefId == brief.Brief.Id, "second attach: " + again.Message);
        Check(File.ReadAllLines(tasksPath).Single(l => l.Contains("旧ローカル行")) == after, "row changed on second attach");
        Check(briefService.FindByRef(briefsDir, "local:" + localId).Count == 1, "duplicate brief");
    });

    Test("EnsureLocalId leaves rows that already have an ID alone", () =>
    {
        var task = queue.ParseTasksFromProject(info).First(t => t.Title.Contains("メモ付きタスク"));
        var before = File.ReadAllText(cpaths.Tasks(info, ""));
        var result = commands.EnsureLocalIdAsync(task).GetAwaiter().GetResult();
        Check(result.Success && result.LocalId == task.Row.Id && File.ReadAllText(cpaths.Tasks(info, "")) == before, "existing ID rewritten");
    });

    Test("EnsureLocalId refuses when the row changed after it was read", () =>
    {
        var tasksPath = cpaths.Tasks(info, "");
        File.WriteAllText(tasksPath, File.ReadAllText(tasksPath).Replace("## In Progress", "## In Progress\n- [ ] 競合する行"));
        var task = queue.ParseTasksFromProject(info).Single(t => t.Title.Contains("競合する行"));
        File.WriteAllText(tasksPath, File.ReadAllText(tasksPath).Replace("- [ ] 競合する行", "- [ ] 競合する行 (手編集)"));
        var result = commands.EnsureLocalIdAsync(task).GetAwaiter().GetResult();
        Check(!result.Success && !File.ReadAllText(tasksPath).Contains("local:" + result.LocalId + " "), "stale row accepted");
        Check(!File.ReadAllLines(tasksPath).Single(l => l.Contains("競合する行")).Contains("<!-- local:"), "ID added to a changed row");
    });

    Test("A brief can be attached to an Asana ref without touching tasks.md", () =>
    {
        var before = File.ReadAllText(cpaths.Tasks(info, ""));
        var result = capture.CreateBriefAsync("Demo", "", "asana:1209876543210", "", "agent:any").GetAwaiter().GetResult();
        Check(result.Success && result.TaskBriefId != null, result.Message);
        Check(briefService.FindByRef(briefsDir, "asana:1209876543210").Single().Brief.Assignee == "agent:any", "asana brief");
        Check(File.ReadAllText(cpaths.Tasks(info, "")) == before, "tasks.md changed");
        Check(!capture.CreateBriefAsync("Demo", "", "bogus:1", "", "").GetAwaiter().GetResult().Success, "bad ref accepted");
    });
}

// ── 着手・進捗イベントと MCP (TaskClaimService / MemoryService) ──
{
    var projects = Dir("claim", "projects");
    var demo = Dir("claim", "projects", "Demo");
    Dir("claim", "projects", "Demo", "_ai-context", "context");
    var cfg = new ConfigService(Dir("claim", "settings"));
    cfg.SaveSettings(new AppSettings { LocalProjectsRoot = projects, CloudSyncRoot = Dir("claim", "cloud"), ObsidianVaultRoot = Dir("claim", "vault"), AiEnabled = false });
    var discovery = new ProjectDiscoveryService(cfg);
    var info = discovery.GetProjectInfoListAsync(force: true).GetAwaiter().GetResult().Single();
    var enc = new FileEncodingService();
    var cpaths = new CollaborationPaths(cfg);
    var queue = new TodayQueueService(cfg, enc);
    var commands = new TaskCommandService(discovery, queue, enc, cfg, cpaths);
    var capture = new CaptureService(new LlmClientService(cfg), cfg, enc, discovery, commands, cpaths, null, briefService);
    var memory = new MemoryService(cfg, discovery, cpaths, commands, new AsanaSyncService(cfg), new AsanaTaskParser(), briefService);
    var connection = memory.Refresh(info, "", new MemoryOptions(demo, true, false, true, false, true)).Folder;
    var connectionId = Path.GetFileName(connection);
    var briefsDir = cpaths.TaskBriefs(info, "");
    var tasksPath = cpaths.Tasks(info, "");
    var claimService = new TaskClaimService();

    // MCP の 1 往復ごとに Serve を通す (stdio と同じ経路)
    List<JsonObject> Send(params string[] lines)
    {
        var output = new StringWriter();
        MemoryService.Serve(cfg, connectionId, new StringReader(string.Join("\n", lines) + "\n"), output, demo);
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!.AsObject()).ToList();
    }
    string Request(string method, JsonObject? parameters = null) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToJsonString();
    (bool Ok, string Text) Tool(string name, JsonObject arguments)
    {
        var reply = Send(Request("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments.DeepClone() })).Single();
        return reply["error"] is { } error ? (false, error["message"]!.ToString()) : (true, reply["result"]!["content"]![0]!["text"]!.ToString());
    }
    JsonNode Ok(string name, JsonObject arguments)
    {
        var (ok, text) = Tool(name, arguments);
        Check(ok, name + " failed: " + text);
        return name == "list_tasks" ? JsonValue.Create(text) : JsonNode.Parse(text)!;
    }
    void Refused(string name, JsonObject arguments, string reason)
    {
        var (ok, text) = Tool(name, arguments);
        Check(!ok && text.Contains(reason, StringComparison.OrdinalIgnoreCase), $"{name} should be refused with '{reason}', got: {ok} {text}");
    }
    JsonObject Args(params (string Key, JsonNode? Value)[] values) => new(values.Select(v => KeyValuePair.Create(v.Key, v.Value)));
    JsonObject Get(string task, string source = "claude_code") => Args(("task_id", task), ("source", source));
    JsonObject Claim(string task, string request, string source = "claude_code") =>
        Args(("task_id", task), ("source", source), ("request_id", request));
    JsonObject Update(string task, int claim, string kind, string request, string source = "claude_code", string summary = "作業した") =>
        Args(("task_id", task), ("claim", claim), ("source", source), ("kind", kind), ("summary", summary), ("request_id", request));

    const string criteria = "## 目的\n直す。\n\n## 受け入れ条件\n- [ ] テストが通る";
    string NewTask(string title, string body = criteria, string assignee = "agent:claude_code", params string[] depends)
    {
        var result = capture.CreateLocalTaskAsync(new CaptureClassification
        {
            Category = "task", ProjectName = "Demo", Summary = title, Body = body, Assignee = assignee
        }, title).GetAwaiter().GetResult();
        Check(result.Success && result.TaskBriefId != null, result.Message);
        if (depends.Length > 0)
        {
            var doc = Brief(result.TaskBriefId!);
            var next = doc.Brief.Clone();
            next.DependsOn = [.. depends];
            briefService.Save(doc.With(next), TaskBriefActor.Human);
        }
        memory.SyncTasks(info, "");
        return result.TaskBriefId!;
    }
    TaskBriefDocument Brief(string id) => briefService.Load(TaskBriefService.PathFor(briefsDir, id));
    string Handoff(string id) => TaskBriefBody.GetSection(Brief(id).Brief.Body, TaskBriefBody.Handoff) ?? "";
    string Row(string title) => File.ReadAllLines(tasksPath).Single(l => l.Contains(title));

    Test("Sections written in the details survive brief creation", () =>
    {
        var id = NewTask("section test", "前置き\n\n## 受け入れ条件\n- [ ] A\n\n## 制約・禁止事項\n- push しない");
        var body = Brief(id).Brief.Body;
        Check(TaskBriefBody.GetSection(body, "目的") == "前置き" && TaskBriefBody.GetSection(body, "制約・禁止事項") == "- push しない"
            && TaskBriefBody.ParseAcceptance(body).Total == 1 && TaskBriefBody.Sections.All(x => TaskBriefBody.GetSection(body, x) != null), body);
        var nearLimit = new string('a', TaskBrief.MaxBodyBytes);
        Check(TaskBriefBody.FromDetails(nearLimit) == nearLimit, "a 32 KB body must stay within the limit");
    });

    Test("MCP lists the task tools only with task permission and list_tasks shows the brief", () =>
    {
        var id = NewTask("listed task");
        var tools = Send(Request("tools/list")).Single()["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.ToString()).ToList();
        Check(new[] { "get_task", "claim_task", "update_task", "propose_task_change" }.All(tools.Contains), string.Join(",", tools));
        memory.Refresh(info, "");
        var line = Ok("list_tasks", new()).ToString().Split('\n').Single(l => l.Contains("listed task"));
        Check(line.Contains($" brief={id} brief_status=todo assignee=agent:claude_code version="), line);
        memory.Refresh(info, "", new MemoryOptions(demo, true, false, false, false, true));
        var hidden = Ok("list_tasks", new()).ToString();
        Check(!hidden.Contains("listed task") && hidden.Contains($"brief={id} brief_status=todo assignee=agent:claude_code version="), hidden);
        var got = Ok("get_task", Get(id));
        Check(got["title"]!.ToString() == "" && !got.ToJsonString().Contains("listed task"), "title leaked");
        memory.Refresh(info, "", new MemoryOptions(demo, true, false, true, false, true));
    });

    Test("A second claim is refused and resending the same request is idempotent", () =>
    {
        var id = NewTask("double claim", assignee: "agent:any");
        var first = Ok("claim_task", Claim(id, "dc-1"));
        Check((int)first["claim"]! == 1, first.ToJsonString());
        Check(Ok("claim_task", Claim(id, "dc-1")).ToJsonString() == first.ToJsonString(), "resend differs");
        Refused("claim_task", Claim(id, "dc-2"), "already claimed");
        Refused("claim_task", Claim(id, "dc-3", "codex"), "already claimed");
        Refused("claim_task", Claim(id, "dc-1", "codex"), "request_id");
        memory.SyncTasks(info, "");
        Check(Brief(id).Brief is { Status: "doing", UpdatedBy: "agent:claude_code" }, "claim not recorded");
        Refused("claim_task", Claim(id, "dc-4"), "already claimed");
        // 同じ番号のファイルは新規作成専用で、先に作った側が勝つ
        var raced = NewTask("raced claim");
        var checks = 0;
        var lost = false;
        try
        {
            // 判定の後で別の着手が先に番号を取った場合を再現する
            claimService.Claim(connection, raced, "claude_code", "race-a", _ =>
            {
                if (checks++ == 0) claimService.Claim(connection, raced, "claude_code", "race-b", _ => null);
                return null;
            });
        }
        catch (TaskToolException) { lost = true; }
        Check(lost && claimService.Claims(connection, raced).Single().Info!.RequestId == "race-b", "the loser of the race was accepted");
    });

    Test("Progress keeps the claim, submit goes to review, and events are recorded once", () =>
    {
        var id = NewTask("submit task");
        Ok("claim_task", Claim(id, "sub-claim"));
        var progress = Update(id, 1, "progress", "sub-p1", summary: "調査中");
        var before = DateTimeOffset.Now;
        var reply = Ok("update_task", progress);
        Check(reply["state"]!.ToString() == "pending", reply.ToJsonString());
        Check(claimService.Current(connection, id)!.ExpiresAt >= before + TaskClaimService.Lease, "lease not extended");
        Ok("update_task", progress);
        var submit = Update(id, 1, "submit", "sub-s1", summary: "時刻の保持を修正\n再現テストを追加");
        submit["checks"] = new JsonArray("DueParserTests: 14 passed");
        submit["artifacts"] = new JsonArray("branch:feat/due-time", "commit:3ac91d2");
        submit["remaining"] = "PR は未作成";
        var log = Ok("update_task", submit);
        Check(log["state"]!.ToString() == "pending", log.ToJsonString());
        Refused("update_task", Update(id, 1, "progress", "sub-late"), "ended");
        Refused("claim_task", Claim(id, "sub-again"), "review");
        memory.SyncTasks(info, "");
        var brief = Brief(id).Brief;
        Check(brief.Status == "review" && brief.UpdatedBy == "agent:claude_code" && brief.Artifacts.SequenceEqual(["branch:feat/due-time", "commit:3ac91d2"]),
            brief.Status + " " + string.Join(",", brief.Artifacts));
        Check(Handoff(id).Contains("時刻の保持を修正 再現テストを追加") && Handoff(id).Contains("DueParserTests") && Handoff(id).Contains("PR は未作成"), Handoff(id));
        var text = File.ReadAllText(TaskBriefService.PathFor(briefsDir, id));
        memory.SyncTasks(info, "");
        memory.Refresh(info, "");
        Check(File.ReadAllText(TaskBriefService.PathFor(briefsDir, id)) == text, "event applied twice");
        // 取り込み記録を失っても (保存直後の異常終了)、引き継ぎメモは増えない
        File.Delete(Path.Combine(connection, "task-ledger.json"));
        memory.SyncTasks(info, "");
        Check(Handoff(id).Split("<!-- event:sub-s1 -->").Length == 2 && Brief(id).Brief.Status == "review", "not idempotent:\n" + Handoff(id));
        Check(Ok("update_task", submit)["state"]!.ToString() is "applied", "resend after review");
        submit["summary"] = "changed";
        Refused("update_task", submit, "request_id");
        var got = Ok("get_task", Get(id));
        Check(!got["body"]!.ToString().Contains("引き継ぎメモ") && got["handoff_notes"]!.ToString().Contains("sub-s1")
            && got["untrusted_progress_log"]!.AsArray().Count == 2 && got["status"]!.ToString() == "review", got.ToJsonString());
    });

    Test("Handoff returns the task to todo; the old claim number is refused afterwards", () =>
    {
        var id = NewTask("handoff task", assignee: "agent:any");
        Ok("claim_task", Claim(id, "ho-1"));
        Ok("update_task", Update(id, 1, "handoff", "ho-e1", summary: "半分まで。残りはテスト"));
        // Curia が取り込む前でも、次の担当が着手できる
        var second = Ok("claim_task", Claim(id, "ho-2", "codex"));
        Check((int)second["claim"]! == 2, second.ToJsonString());
        Refused("update_task", Update(id, 1, "submit", "ho-old"), "stale");
        Refused("update_task", Update(id, 2, "submit", "ho-other"), "another agent");
        Refused("update_task", Update(id, 7, "submit", "ho-unknown", "codex"), "stale");
        memory.SyncTasks(info, "");
        Check(Brief(id).Brief is { Status: "doing", UpdatedBy: "agent:codex" } && Handoff(id).Contains("ho-e1"), Handoff(id));
        Ok("update_task", Update(id, 2, "blocked", "ho-e2", "codex", "権限がない"));
        memory.SyncTasks(info, "");
        Check(Brief(id).Brief.Status == "blocked", Brief(id).Brief.Status);
        Refused("claim_task", Claim(id, "ho-3", "codex"), "blocked");
        var unblocked = memory.ReturnTask(info, "", id, "権限を付けた");
        Check(unblocked.Success && Brief(id).Brief.Status == "todo" && Handoff(id).Contains("権限を付けた"), unblocked.Message);
        Check((int)Ok("claim_task", Claim(id, "ho-4"))["claim"]! == 3, "claim number reused");
        // 着手前に書かれたように見せた古い番号の記録は、取り込み時にも拒否する
        claimService.Append(connection, new TaskEvent(1, "ho-forged", id, 2, "codex", "submit", "古い番号", "", "", "", DateTimeOffset.Now));
        memory.SyncTasks(info, "");
        Check(Brief(id).Brief.Status == "doing" && !Handoff(id).Contains("ho-forged"), "stale event applied");
    });

    Test("An expired claim shows no response, refuses updates and is released only by the user", () =>
    {
        var id = NewTask("expired task");
        var past = new TaskClaimService(() => DateTimeOffset.Now - TimeSpan.FromHours(3));
        past.Claim(connection, id, "claude_code", "ex-1", _ => null);
        var state = claimService.Current(connection, id)!;
        Check(state.IsOpen && state.StateAt(DateTimeOffset.Now) == "no_response"
            && state.StateAt(state.ExpiresAt) == "active", state.StateAt(DateTimeOffset.Now));
        Refused("update_task", Update(id, 1, "progress", "ex-late"), "expired");
        Refused("claim_task", Claim(id, "ex-2"), "no_response");
        memory.SyncTasks(info, "");
        memory.Refresh(info, "");
        Check(Brief(id).Brief.Status == "doing" && claimService.Current(connection, id)!.IsOpen, "released automatically");
        Check(File.ReadAllText(Path.Combine(connection, "bridge", "task-briefs.json")).Contains("no_response"), "snapshot state");
        Check(memory.GetTaskBoard(info, "").Items.Single(i => i.Document.Brief.Id == id).ClaimState == "no_response", "board state");
        // 取り込み時にも期限を判定する
        claimService.Append(connection, new TaskEvent(1, "ex-forged", id, 1, "claude_code", "submit", "遅い報告", "", "", "", DateTimeOffset.Now));
        memory.SyncTasks(info, "");
        Check(Brief(id).Brief.Status == "doing", "expired event applied");
        var released = memory.ReleaseTaskClaim(info, "", id);
        Check(released.Success && Brief(id).Brief.Status == "todo" && Handoff(id).Contains("強制解放"), released.Message);
        Check((int)Ok("claim_task", Claim(id, "ex-3"))["claim"]! == 2, "reclaim after release");
    });

    Test("Reports written in time are accepted even when Curia reads them later", () =>
    {
        var id = NewTask("late ingest");
        var started = DateTimeOffset.Now - TimeSpan.FromHours(5);
        new TaskClaimService(() => started).Claim(connection, id, "claude_code", "li-1", _ => null);
        claimService.Append(connection, new TaskEvent(1, "li-p", id, 1, "claude_code", "progress", "途中", "", "", "", started.AddHours(1.5)));
        claimService.Append(connection, new TaskEvent(1, "li-s", id, 1, "claude_code", "submit", "完了", "", "", "", started.AddHours(3)));
        memory.SyncTasks(info, "");
        Check(Brief(id).Brief.Status == "review", Brief(id).Brief.Status);
    });

    Test("Approval completes the local row; send back records the reason", () =>
    {
        var id = NewTask("approve task");
        Check(!memory.ApproveTaskAsync(info, "", id).GetAwaiter().GetResult().Success, "todo approved");
        Ok("claim_task", Claim(id, "ap-1"));
        Ok("update_task", Update(id, 1, "submit", "ap-s1"));
        var returned = memory.ReturnTask(info, "", id, "テストが足りない");
        Check(returned.Success && Brief(id).Brief.Status == "todo" && Handoff(id).Contains("テストが足りない"), returned.Message);
        Check(Ok("get_task", Get(id))["handoff_notes"]!.ToString().Contains("テストが足りない"), "reason not delivered");
        Ok("claim_task", Claim(id, "ap-2"));
        Ok("update_task", Update(id, 2, "submit", "ap-s2"));
        memory.SyncTasks(info, "");
        Check(!memory.ApproveTaskAsync(info, "", id, "stale-hash").GetAwaiter().GetResult().Success && Row("approve task").Contains("[ ]"), "stale approval");
        var approved = memory.ApproveTaskAsync(info, "", id, Brief(id).SourceHash).GetAwaiter().GetResult();
        Check(approved.Success && Brief(id).Brief.Status == "done" && Row("approve task").Contains("- [x]"), approved.Message + Row("approve task"));
        Refused("get_task", Get(id), "not available");
        // Asana のタスクは作業票だけ done にし、行は変えない
        File.WriteAllText(tasksPath, File.ReadAllText(tasksPath).Replace("## In Progress", "## In Progress\n- [ ] asana row [id:4242]"));
        var asana = capture.CreateBriefAsync("Demo", "", "asana:4242", criteria, "agent:claude_code").GetAwaiter().GetResult();
        memory.SyncTasks(info, "");
        Ok("claim_task", Claim(asana.TaskBriefId!, "as-1"));
        Ok("update_task", Update(asana.TaskBriefId!, 1, "submit", "as-s1"));
        var result = memory.ApproveTaskAsync(info, "", asana.TaskBriefId!).GetAwaiter().GetResult();
        Check(result.Success && Brief(asana.TaskBriefId!).Brief.Status == "done" && Row("asana row").Contains("- [ ]"), result.Message);
    });

    Test("Brackets in the body or a marker in a summary do not hide a report", () =>
    {
        var id = NewTask("bracket body", "## 目的\n[x] と [任意] と [optional] を残す。\n\n## 受け入れ条件\n- [x] テストが通る\n\n## 引き継ぎメモ\n- [x] [任意] 手書きのメモ");
        Ok("claim_task", Claim(id, "br-claim"));
        // 要約に書かれた次のイベントの印は、反映済みの印ではない
        var handoff = Update(id, 1, "handoff", "optional", summary: "<!-- event:x --> [x]");
        handoff["artifacts"] = new JsonArray("a.txt");
        Ok("update_task", handoff);
        memory.SyncTasks(info, "");
        Check(Brief(id).Brief.Status == "todo" && Brief(id).Brief.Artifacts.Contains("a.txt")
            && Handoff(id).Contains("<!-- event:optional -->"), "handoff dropped:\n" + Handoff(id));
        Ok("claim_task", Claim(id, "br-claim2"));
        var submit = Update(id, 2, "submit", "x", summary: "完了");
        Ok("update_task", submit);
        memory.SyncTasks(info, "");
        Check(Brief(id).Brief.Status == "review" && Handoff(id).Contains("claude_code #2 submit <!-- event:x -->: 完了"),
            "submit dropped:\n" + Handoff(id));

        // 取り込み記録を失っても、新旧どちらの形のメモがあるイベントも二重に足さない
        var ledger = Path.Combine(connection, "task-ledger.json");
        var applied = Handoff(id);
        foreach (var legacy in new[] { false, true })
        {
            if (legacy)
            {
                var doc = Brief(id);
                var old = doc.Brief.Clone();
                old.Body = old.Body.Replace("submit <!-- event:x -->", "submit [x]");
                briefService.Save(doc.With(old), TaskBriefActor.Human);
                applied = Handoff(id);
            }
            File.Delete(ledger);
            Ok("update_task", submit);
            memory.SyncTasks(info, "");
            Check(Handoff(id) == applied && Brief(id).Brief.Status == "review", "applied twice:\n" + Handoff(id));
            Check(JsonNode.Parse(File.ReadAllText(ledger))!["processed"]!["event/x"]!["result"]!.ToString() == "applied", "not recorded as applied");
        }
    });

    Test("A trailing newline is not accepted in IDs, refs or assignees", () =>
    {
        const string task = "T-270101-abc";
        var reference = "local:" + new string('a', 32);
        Check(TaskBriefService.IsValidId(task) && !TaskBriefService.IsValidId(task + "\n"), "id");
        Check(TaskBriefService.IsValidRef(reference) && !TaskBriefService.IsValidRef(reference + "\n")
            && !TaskBriefService.IsValidRef("asana:1\n"), "ref");
        foreach (var assignee in new[] { "human\n", "agent:any\n", "agent:claude_code\n" })
            Check(!TaskBriefAssignee.IsValid(assignee)
                && TaskBriefService.Validate(new TaskBrief { Id = task, Assignee = assignee }).Count > 0, "assignee " + assignee);
        var refused = false;
        try { TaskBriefService.PathFor(briefsDir, task + "\n"); }
        catch (ArgumentException) { refused = true; }
        Check(refused, "path");

        JsonObject Proposal(string request, string key, string value)
        {
            var args = Args(("request_id", request), ("operation", "create"), ("source", "local"), ("id", ""), ("version", ""), ("title", "newline"));
            args[key] = value;
            return args;
        }
        Refused("propose_task_change", Proposal("nl-1", "assignee", "agent:claude_code\n"), "assignee");
        Refused("propose_task_change", Proposal("nl-2", "origin_task", task + "\n"), "origin_task");
        Refused("get_task", Get(task + "\n"), "task_id");
    });

    Test("A brief that changes while its row is being updated leaves the row as it was", () =>
    {
        var id = NewTask("rollback task");
        Ok("claim_task", Claim(id, "rb-claim"));
        var stale = memory.ReleaseTaskClaim(info, "", id, "stale-hash");
        Check(!stale.Success && stale.Conflict && claimService.Current(connection, id)!.IsOpen, "stale release: " + stale.Message);
        Ok("update_task", Update(id, 1, "submit", "rb-s"));
        memory.SyncTasks(info, "");

        // 行を書き換えた直後、作業票を保存する前に割り込む
        TaskActionResult Interrupted(Action edit, Func<Task<TaskActionResult>> operation)
        {
            Action? once = null;
            once = () => { commands.Changed -= once; edit(); };
            commands.Changed += once;
            try { return operation().GetAwaiter().GetResult(); }
            finally { commands.Changed -= once; }
        }
        var file = TaskBriefService.PathFor(briefsDir, id);
        void Append() => File.AppendAllText(file, "\n外で追記");

        var approve = Interrupted(Append, () => memory.ApproveTaskAsync(info, "", id, Brief(id).SourceHash));
        Check(!approve.Success && approve.Conflict && Brief(id).Brief.Status == "review" && Row("rollback task").Contains("- [ ]"),
            approve.Message + Row("rollback task"));
        Check(memory.ApproveTaskAsync(info, "", id).GetAwaiter().GetResult().Success && Row("rollback task").Contains("- [x]"), "approve");

        var reopen = Interrupted(Append, () => memory.SetTaskStatusAsync(info, "", id, "todo", Brief(id).SourceHash));
        Check(!reopen.Success && reopen.Conflict && Brief(id).Brief.Status == "done" && Row("rollback task").Contains("- [x]"),
            reopen.Message + Row("rollback task"));

        // 先にほかの操作が完了にしていたら、行のチェックは残す
        Check(memory.SetTaskStatusAsync(info, "", id, "todo", Brief(id).SourceHash).GetAwaiter().GetResult().Success, "reopen");
        Ok("claim_task", Claim(id, "rb-claim2"));
        Ok("update_task", Update(id, 2, "submit", "rb-s2"));
        memory.SyncTasks(info, "");
        var raced = Interrupted(() =>
        {
            var doc = Brief(id);
            var done = doc.Brief.Clone();
            done.Status = "done";
            briefService.Save(doc.With(done), TaskBriefActor.Human);
        }, () => memory.ApproveTaskAsync(info, "", id));
        Check(!raced.Success && Brief(id).Brief.Status == "done" && Row("rollback task").Contains("- [x]"), raced.Message + Row("rollback task"));
    });

    Test("get_task and claim_task refuse a task assigned to someone else", () =>
    {
        var codexOnly = NewTask("codex only", assignee: "agent:codex");
        var human = NewTask("human only", assignee: "human");
        Refused("get_task", Get(codexOnly), "not available");
        Refused("claim_task", Claim(codexOnly, "as-x"), "not available");
        Refused("get_task", Get(human, "codex"), "not available");
        Refused("claim_task", Claim(human, "as-y", "codex"), "not available");
        var snapshot = File.ReadAllText(Path.Combine(connection, "bridge", "task-briefs.json"));
        Check(snapshot.Contains(codexOnly) && !snapshot.Contains(human), "snapshot scope");
        Check(Ok("get_task", Get(codexOnly, "codex_cli"))["claimable"]!.GetValue<bool>(), "codex_cli alias");
        Refused("get_task", Get(codexOnly, "any"), "source");
    });

    Test("claim_task needs done dependencies and acceptance criteria", () =>
    {
        var first = NewTask("dependency");
        var second = NewTask("dependent", depends: first);
        Refused("claim_task", Claim(second, "dep-1"), "Dependencies");
        Ok("claim_task", Claim(first, "dep-2"));
        Ok("update_task", Update(first, 1, "submit", "dep-s"));
        memory.SyncTasks(info, "");
        Refused("claim_task", Claim(second, "dep-3"), "Dependencies");
        Check(memory.ApproveTaskAsync(info, "", first).GetAwaiter().GetResult().Success, "approve");
        Ok("claim_task", Claim(second, "dep-4"));
        var vague = NewTask("no criteria", "やっておいて");
        Refused("claim_task", Claim(vague, "dep-5"), "acceptance");
    });

    Test("Completing the row in Curia closes the task for agents", () =>
    {
        var id = NewTask("checked off");
        Ok("claim_task", Claim(id, "co-1"));
        memory.SyncTasks(info, "");
        File.WriteAllText(tasksPath, File.ReadAllText(tasksPath).Replace("- [ ] checked off", "- [x] checked off"));
        memory.SyncTasks(info, "");
        Refused("update_task", Update(id, 1, "progress", "co-p"), "not available");
        Check(!claimService.Current(connection, id)!.IsOpen, "claim still open");
    });

    Test("update_task validates its input", () =>
    {
        var id = NewTask("validated");
        Ok("claim_task", Claim(id, "va-1"));
        Refused("update_task", Update(id, 1, "progress", "va-2", summary: " "), "summary");
        Refused("update_task", Update(id, 1, "progress", "va-3", summary: new string('a', 2001)), "summary");
        Refused("update_task", Update(id, 1, "done", "va-4"), "kind");
        Refused("update_task", Update(id, 1, "progress", "va-5", summary: "api_key=abcd1234efgh5678"), "secret");
        var many = Update(id, 1, "progress", "va-6");
        many["checks"] = new JsonArray(Enumerable.Range(0, 21).Select(i => (JsonNode)"x").ToArray());
        Refused("update_task", many, "checks");
        var multiline = Update(id, 1, "progress", "va-7");
        multiline["artifacts"] = new JsonArray("a\nb");
        Refused("update_task", multiline, "artifacts");
        Check(claimService.Events(connection, id).Count == 0, "invalid events stored");
    });

    Test("An oversized MCP line is rejected and the server keeps reading", () =>
    {
        var replies = Send(Request("ping"), new string('x', MemoryService.MaxRequestLineLength + 10), Request("ping"));
        Check(replies.Count == 3 && replies[0]["result"] != null && replies[1]["error"]!["code"]!.GetValue<int>() == -32600
            && replies[2]["result"] != null, string.Join(" ", replies.Select(r => r.ToJsonString())));
        var over64K = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "ping", ["pad"] = new string('y', 70_000) }.ToJsonString();
        Check(Send(over64K, Request("ping")).Count(r => r["result"] != null) == 2, "lines over 65,536 characters");
    });

    // ── 作成提案 ──
    JsonObject Create(string request, string title, string? body = null, string? assignee = null)
    {
        var args = Args(("request_id", request), ("operation", "create"), ("source", "local"), ("id", ""), ("version", ""), ("title", title));
        if (body != null) args["body"] = body;
        if (assignee != null) args["assignee"] = assignee;
        return args;
    }
    ProposalReceipt Proposal(string request) =>
        MemoryService.Proposals(memory.Refresh(info, "")).Single(p => p.Proposal.RequestId == request);
    string Decide(string request, bool approve) =>
        memory.DecideAsync(info, "", Proposal(request), approve, capture).GetAwaiter().GetResult();

    Test("A proposed body with newlines, URL and Japanese reaches the brief after approval", () =>
    {
        var body = "## 目的\r\n期限の時刻を保持する。\r\n\r\n詳細: https://example.com/spec?a=1&b=2\r\n連絡先 user@example.com、password: 必須項目\r\n\r\n## 受け入れ条件\r\n- [ ] 一致する";
        var args = Create("body-1", "提案タスク", body, "agent:claude_code");
        args["origin_task"] = "T-270101-abc";
        Ok("propose_task_change", args);
        Ok("propose_task_change", args.DeepClone().AsObject());
        Check(!File.ReadAllText(tasksPath).Contains("提案タスク"), "applied without approval");
        Check(Proposal("body-1").Proposal.Body == body.Replace("\r\n", "\n"), "stored body");
        Check(Decide("body-1", true).StartsWith("Applied"), Proposal("body-1").Message);
        var localId = TaskRow.Parse(Row("提案タスク")).Id;
        var brief = briefService.FindByRef(briefsDir, "local:" + localId).Single().Brief;
        Check(brief.Assignee == "agent:claude_code" && brief.ExtraLines.Contains("origin_task: T-270101-abc"), "fields");
        Check(TaskBriefBody.GetSection(brief.Body, "目的")!.Contains("https://example.com/spec?a=1&b=2")
            && TaskBriefBody.ParseAcceptance(brief.Body).Total == 1, brief.Body);
    });

    Test("Proposal bodies over 32 KB or with secrets are rejected; exactly 32 KB passes", () =>
    {
        Refused("propose_task_change", Create("big-1", "too big", new string('a', TaskBrief.MaxBodyBytes + 1)), "too large");
        Refused("propose_task_change", Create("big-2", "too big ja", new string('あ', 11_000)), "too large");
        Refused("propose_task_change", Create("sec-1", "secret", "-----BEGIN RSA PRIVATE KEY-----"), "secret");
        Refused("propose_task_change", Create("sec-2", "secret", "token = ghp_0123456789abcdefghijABCDEFGHIJ"), "secret");
        Refused("propose_task_change", Create("bad-1", "assignee", "x", "robot"), "assignee");
        // すべての文字が \uXXXX に展開されても、1 行の上限に収まる
        var escaped = string.Concat(Enumerable.Repeat("\\u0001", TaskBrief.MaxBodyBytes));
        Check(escaped.Length < MemoryService.MaxRequestLineLength, "line limit too small for a 32 KB body");
        var full = new string('a', TaskBrief.MaxBodyBytes);
        Ok("propose_task_change", Create("full-1", "full body", full));
        Check(Decide("full-1", true).StartsWith("Applied"), Proposal("full-1").Message);
        Ok("propose_task_change", Create("full-2", "full ja body", new string('あ', TaskBrief.MaxBodyBytes / 3)));
        Check(Decide("full-2", false) == "Rejected", "reject");
        var nonCreate = Args(("request_id", "nc-1"), ("operation", "complete"), ("source", "local"), ("id", "abc"), ("version", "def"), ("body", "x"));
        Check(!Tool("propose_task_change", nonCreate).Ok, "body accepted for complete");
    });

    Test("At most five create proposals can be pending", () =>
    {
        for (var i = 1; i <= 5; i++) Ok("propose_task_change", Create("cap-" + i, "cap " + i));
        Refused("propose_task_change", Create("cap-6", "cap 6"), "pending");
        Ok("propose_task_change", Create("cap-5", "cap 5"));
        Check(Decide("cap-1", false) == "Rejected", "reject");
        Ok("propose_task_change", Create("cap-6", "cap 6"));
        for (var i = 2; i <= 6; i++) Decide("cap-" + i, false);
    });

    Test("The same create proposal arriving at once is added once and leaves no temp files", () =>
    {
        var proposals = Path.Combine(connection, "proposals");
        var pending = new List<string>();
        for (var round = 1; round <= 5; round++)
        {
            var request = "race-create-" + round;
            var replies = new (bool Ok, string Text)[8];
            using var start = new Barrier(replies.Length);
            var threads = Enumerable.Range(0, replies.Length).Select(i => new Thread(() =>
            {
                start.SignalAndWait();
                replies[i] = Tool("propose_task_change", Create(request, "race " + request));
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
            // 5 件目は上限ちょうど。後から届いた同じ内容を上限で断らない
            Check(replies.All(r => r.Ok), string.Join(" / ", replies.Where(r => !r.Ok).Select(r => r.Text)));
            pending.Add(request);
        }
        var left = Directory.GetFiles(proposals, "*.tmp");
        Check(left.Length == 0, string.Join(",", left));
        foreach (var request in pending) Check(Decide(request, false) == "Rejected", "reject " + request);
    });

    Test("Proposals saved by earlier versions still load", () =>
    {
        File.WriteAllText(Path.Combine(connection, "proposals", "old-1.json"), """
            { "proposal": { "request_id": "old-1", "operation": "create", "source": "local", "id": "", "version": "",
              "due_on": null, "clear": false, "title": "old proposal", "due_at": null }, "state": "Pending", "message": "" }
            """);
        var old = Proposal("old-1");
        Check(old.Proposal is { Body: null, Assignee: null, OriginTask: null }, "new fields");
        Ok("propose_task_change", Create("old-1", "old proposal"));
        var before = briefService.List(briefsDir).Briefs.Count;
        Check(Decide("old-1", true).StartsWith("Applied") && briefService.List(briefsDir).Briefs.Count == before, "old proposal");
    });

    Test("copilot is accepted as a handoff source", () =>
    {
        memory.Refresh(info, "", new MemoryOptions(demo, true, true, true, false, true, true));
        var note = new MemoryEvent(1, "cp-note", "handoff", "copilot", new("Demo", ""), "Copilot note", "reported", []);
        Ok("propose_handoff", Args(("handoff", JsonSerializer.SerializeToNode(note, MemoryService.Json))));
        Check(memory.Refresh(info, "").Entries.Any(e => e.Note.RequestId == "cp-note"), "not received");
    });

    Test("Removing task permission empties the snapshot and hides the tools", () =>
    {
        var id = NewTask("revoked");
        memory.Refresh(info, "", new MemoryOptions(demo, true, true, true, false, false, true));
        Check(!File.ReadAllText(Path.Combine(connection, "bridge", "task-briefs.json")).Contains(id), "snapshot kept bodies");
        Check(!Tool("get_task", Get(id)).Ok && !Tool("claim_task", Claim(id, "rv-1")).Ok, "tools usable without permission");
        memory.Refresh(info, "", new MemoryOptions(demo, true, false, true, false, true));
        Check(Tool("get_task", Get(id)).Ok, "not restored");
        memory.Disconnect(info, "");
        Check(!File.ReadAllText(Path.Combine(connection, "bridge", "task-briefs.json")).Contains(id), "snapshot kept after disconnect");
    });

    memory.Dispose();
}

// ── Tasks 画面 (TaskCatalog / TasksViewModel / MemoryService の編集) ──
{
    var projects = Dir("tasksui", "projects");
    var demo = Dir("tasksui", "projects", "Demo");
    Dir("tasksui", "projects", "Demo", "_ai-context", "context");
    var cfg = new ConfigService(Dir("tasksui", "settings"));
    cfg.SaveSettings(new AppSettings { LocalProjectsRoot = projects, CloudSyncRoot = Dir("tasksui", "cloud"), ObsidianVaultRoot = Dir("tasksui", "vault"), AiEnabled = false });
    var discovery = new ProjectDiscoveryService(cfg);
    var info = discovery.GetProjectInfoListAsync(force: true).GetAwaiter().GetResult().Single();
    var enc = new FileEncodingService();
    var cpaths = new CollaborationPaths(cfg);
    var queue = new TodayQueueService(cfg, enc);
    var commands = new TaskCommandService(discovery, queue, enc, cfg, cpaths);
    var capture = new CaptureService(new LlmClientService(cfg), cfg, enc, discovery, commands, cpaths, null, briefService);
    var memory = new MemoryService(cfg, discovery, cpaths, commands, new AsanaSyncService(cfg), new AsanaTaskParser(), briefService);
    var connection = memory.Refresh(info, "", new MemoryOptions(demo, true, false, true, false, true)).Folder;
    var briefsDir = cpaths.TaskBriefs(info, "");
    var tasksPath = cpaths.Tasks(info, "");
    var claims = new TaskClaimService();

    string NewTask(string title, string assignee = "agent:claude_code", string body = "## 目的\n直す。\n\n## 受け入れ条件\n- [x] A\n- [ ] B")
    {
        var result = capture.CreateLocalTaskAsync(new CaptureClassification
        {
            Category = "task", ProjectName = "Demo", Summary = title, Body = body, Assignee = assignee
        }, title).GetAwaiter().GetResult();
        Check(result.Success && result.TaskBriefId != null, result.Message);
        memory.SyncTasks(info, "");
        return result.TaskBriefId!;
    }
    TaskBriefDocument Brief(string id) => briefService.Load(TaskBriefService.PathFor(briefsDir, id));
    void SetStatus(string id, params string[] path)
    {
        foreach (var status in path)
        {
            var doc = Brief(id);
            var next = doc.Brief.Clone();
            next.Status = status;
            briefService.Save(doc.With(next), TaskBriefActor.Human);
        }
        memory.SyncTasks(info, "");
    }
    string Row(string title) => File.ReadAllLines(tasksPath).Single(l => l.Contains(title));
    TaskCatalogResult Load() => TaskCatalog.Load([info], memory, queue, cpaths);
    TaskEntry Entry(string title) => Load().Entries.Single(e => e.Title == title);

    var reviewId = NewTask("ui review");
    var doingId = NewTask("ui doing", "agent:any", "## 目的\nログ出力を直す Parser\n\n## 受け入れ条件\n- [ ] A");
    var blockedId = NewTask("ui blocked", "human");
    var todoId = NewTask("ui todo", "agent:codex");
    var cancelledId = NewTask("ui cancelled", "");
    SetStatus(reviewId, "doing", "review");
    SetStatus(doingId, "doing");
    SetStatus(blockedId, "doing", "blocked");
    SetStatus(cancelledId, "cancelled");
    File.AppendAllText(tasksPath, "\n## In Progress\n- [ ] legacy row (Due: 2027-01-05)\n- [ ] broken row [id:1] [id:2]\n## Completed\n- [x] finished row\n");

    Test("Completed rows are read for the task list but not for the Today queue", () =>
    {
        var today = queue.ParseTasksFromProject(info);
        var all = queue.ParseAllTasksFromProject(info);
        Check(today.All(t => !t.IsCompleted && t.Title != "finished row"), "Today includes completed rows");
        Check(all.Single(t => t.Title == "finished row").IsCompleted && all.Count == today.Count + 1,
            string.Join(",", all.Select(t => t.Title)));
    });

    Test("The task list merges briefs with rows and keeps rows without a brief", () =>
    {
        var loaded = Load();
        var entries = loaded.Entries;
        Check(loaded.Errors.Count == 0 && entries.Count == 8, string.Join(",", entries.Select(e => e.Title)) + " " + string.Join(",", loaded.Errors));
        Check(entries.Count(e => e.HasBrief) == 5 && entries.Where(e => e.HasBrief).All(e => e.Row != null && e.CanWrite), "brief rows");
        var legacy = entries.Single(e => e.Title == "legacy row");
        Check(!legacy.HasBrief && legacy.Status == "todo" && legacy.Assignee == "" && legacy.DueText == "2027-01-05", legacy.Status + legacy.DueText);
        Check(entries.Single(e => e.Title == "finished row").Status == "done", "checked row");
        Check(entries.Single(e => e.BriefId == reviewId).Status == "review", "brief status");
    });

    Test("Task filters group by status, count badges and search title and body", () =>
    {
        var entries = Load().Entries;
        var counts = TaskCatalog.Counts(entries, new TaskFilter());
        Check(counts["review"] == 1 && counts["doing"] == 1 && counts["todo"] == 3 && counts["blocked"] == 1 && counts["done"] == 2,
            string.Join(",", counts.Select(c => c.Key + "=" + c.Value)));
        var open = TaskCatalog.Apply(entries, new TaskFilter());
        Check(open.Select(e => e.Group).SequenceEqual(["review", "doing", "todo", "todo", "todo", "blocked"]),
            string.Join(",", open.Select(e => e.Group)));
        Check(open.Where(e => e.Group == "todo").First().Title == "legacy row", "the dated task comes first");
        var done = TaskCatalog.Apply(entries, new TaskFilter("done"));
        Check(done.Count == 2 && done.Any(e => e.Status == "cancelled") && done.Any(e => e.Title == "finished row"), "done group");
        Check(TaskCatalog.Apply(entries, new TaskFilter(Assignee: "agent:any")).Single().BriefId == doingId, "agent:any is exact");
        Check(TaskCatalog.Apply(entries, new TaskFilter(Assignee: "")).Select(e => e.Title).Order().SequenceEqual(["broken row", "legacy row"]), "unassigned");
        Check(TaskCatalog.Apply(entries, new TaskFilter(Search: "parser　ログ")).Single().BriefId == doingId, "body search");
        Check(TaskCatalog.Apply(entries, new TaskFilter(Search: "UI todo")).Single().BriefId == todoId, "title search");
        Check(TaskCatalog.Apply(entries, new TaskFilter(Project: "Other")).Count == 0, "project filter");
        Check(TaskCatalog.Counts(entries, new TaskFilter("review", Search: "legacy"))["todo"] == 1, "counts ignore the status filter");
    });

    Test("Every Today row, including legacy and unreadable ones, opens its entry", () =>
    {
        var entries = Load().Entries;
        foreach (var task in queue.ParseTasksFromProject(info))
        {
            var found = TaskCatalog.Find(entries, TaskTarget.From(task));
            Check(found != null && found.LineIndex == task.SourceLineIndex, "not found: " + task.Title);
        }
        var again = Load().Entries;
        foreach (var entry in entries)
            Check(TaskCatalog.Find(again, entry) is { } same && same.Title == entry.Title, "reload lost: " + entry.Title);
    });

    Test("Only review briefs are counted for the Dashboard", () =>
        Check(memory.CountReviewTasks([info]) == 1, memory.CountReviewTasks([info]).ToString()));

    Test("Saving the body does not overwrite a brief changed elsewhere", () =>
    {
        var shown = Brief(todoId).SourceHash;
        var saved = memory.SaveTaskBody(info, "", todoId, "## 目的\r\n書き直した\r\n", shown);
        Check(saved.Success && Brief(todoId).Brief.Body.Contains("書き直した"), saved.Message);
        var stale = memory.SaveTaskBody(info, "", todoId, "## 目的\n古い画面から", shown);
        Check(!stale.Success && stale.Conflict && !Brief(todoId).Brief.Body.Contains("古い画面から"), stale.Message);
        var assignee = memory.SetTaskAssignee(info, "", todoId, "human", shown);
        Check(!assignee.Success && assignee.Conflict && Brief(todoId).Brief.Assignee == "agent:codex", assignee.Message);
    });

    Test("Reassigning a claimed task releases a claim the new assignee cannot continue", () =>
    {
        var id = NewTask("ui claimed", "agent:claude_code");
        claims.Claim(connection, id, "claude_code", "ui-1", _ => null);
        memory.SyncTasks(info, "");
        Check(Brief(id).Brief.Status == "doing" && Entry("ui claimed").HasOpenClaim, "not claimed");
        var any = memory.SetTaskAssignee(info, "", id, "agent:any", Brief(id).SourceHash);
        Check(any.Success && Brief(id).Brief.Status == "doing" && claims.Current(connection, id)!.IsOpen, "agent:any keeps the claim: " + any.Message);
        var human = memory.SetTaskAssignee(info, "", id, "human", Brief(id).SourceHash);
        Check(human.Success && Brief(id).Brief is { Status: "todo", Assignee: "human" } && !claims.Current(connection, id)!.IsOpen, human.Message);
        Check(Brief(id).Brief.Body.Contains("担当変更"), "no handoff note");
        SetStatus(id, "cancelled");
    });

    Test("Status changes follow the rules and reopening unchecks the local row", () =>
    {
        var id = NewTask("ui reopen");
        TaskActionResult Change(string status) =>
            memory.SetTaskStatusAsync(info, "", id, status, Brief(id).SourceHash).GetAwaiter().GetResult();
        Check(!Change("review").Success, "todo to review");
        SetStatus(id, "doing", "review");
        var direct = Change("todo");
        Check(!direct.Success && Brief(id).Brief.Status == "review", "returning needs a reason");
        var approved = Change("done");
        Check(approved.Success && Row("ui reopen").Contains("- [x]"), approved.Message);
        var reopened = Change("todo");
        Check(reopened.Success && Brief(id).Brief.Status == "todo" && Row("ui reopen").Contains("- [ ]"), reopened.Message + Row("ui reopen"));
        var stale = memory.SetTaskStatusAsync(info, "", id, "cancelled", "stale").GetAwaiter().GetResult();
        Check(!stale.Success && stale.Conflict && Brief(id).Brief.Status == "todo", stale.Message);
        Check(Change("cancelled").Success && Brief(id).Brief.Status == "cancelled", "cancel");
    });

    Test("The Tasks view model keeps a conflicting draft and runs the owner's operations", () =>
    {
        var ui = new FakeUi();
        var previous = AppUi.Platform;
        AppUi.Platform = ui;
        try
        {
            var vm = new TasksViewModel(discovery, memory, queue, cpaths, capture);
            void Wait(Task task) => task.GetAwaiter().GetResult();
            void Open(string title) => Check(vm.TrySelect(vm.VisibleTasks.Single(e => e.Title == title)), "not selected: " + title);

            vm.RequestOpen(null, "review");
            Wait(vm.RefreshAsync(force: true));
            Check(vm.VisibleTasks.Single().BriefId == reviewId && vm.StatusChips.Single(c => c.Status == "review") is { IsSelected: true, Count: 1 }, "review filter");
            vm.ToggleStatusCommand.Execute("review");
            Check(vm.StatusFilter == "" && vm.VisibleTasks.Count > 1, "toggle off");

            // 編集中にほかで変わった本文は上書きせず、下書きを残す
            Open("ui todo");
            vm.BeginEditCommand.Execute(null);
            vm.BodyDraft = "## 目的\n画面の下書き";
            var doc = Brief(todoId);
            var outside = doc.Brief.Clone();
            outside.Body = "## 目的\n外で変更";
            briefService.Save(doc.With(outside), TaskBriefActor.Human);
            Wait(vm.RefreshAsync());
            Check(vm.IsEditingBody && vm.HasUnsavedEdit, "the draft was dropped by a reload");
            Wait(vm.SaveBodyCommand.ExecuteAsync(null));
            Check(vm.IsEditingBody && vm.IsNoticeError && vm.Notice == "Str_Tasks_Conflict" && vm.BodyDraft.Contains("画面の下書き")
                && Brief(todoId).Brief.Body.Contains("外で変更"), vm.Notice);
            ui.ConfirmResult = false;
            Check(!vm.TrySelect(vm.VisibleTasks.Single(e => e.Title == "ui doing")) && vm.Selected!.BriefId == todoId, "left without confirming");
            vm.CancelEditCommand.Execute(null);
            vm.BeginEditCommand.Execute(null);
            vm.BodyDraft = "## 目的\n保存する";
            Wait(vm.SaveBodyCommand.ExecuteAsync(null));
            Check(!vm.IsEditingBody && !vm.IsNoticeError && vm.Body.Contains("保存する") && Brief(todoId).Brief.Body.Contains("保存する"), vm.Notice);

            // 作業票のない行は、担当を選ぶと作業票ができる (旧ローカル行は ID が付く)
            Open("legacy row");
            Check(vm.HasNoBrief && !vm.CanChangeStatus, "legacy row");
            Wait(vm.ChangeAssigneeAsync("human"));
            Check(vm.Selected is { HasBrief: true, Title: "legacy row", Assignee: "human" }, vm.Notice);

            // 差し戻しは理由が必要
            Open("ui review");
            Check(vm.CanApprove && vm.CanReturn && vm.AcceptanceItems.Count == 2, "review actions");
            ui.PromptResult = "  ";
            Wait(vm.ReturnCommand.ExecuteAsync(null));
            Check(vm.IsNoticeError && Brief(reviewId).Brief.Status == "review", "returned without a reason");
            ui.PromptResult = "テストが足りない";
            Wait(vm.ReturnCommand.ExecuteAsync(null));
            Check(Brief(reviewId).Brief.Status == "todo" && vm.Selected!.Status == "todo" && vm.Body.Contains("テストが足りない"), vm.Notice);

            SetStatus(reviewId, "doing", "review");
            Wait(vm.RefreshAsync());
            Wait(vm.ApproveCommand.ExecuteAsync(null));
            Check(Brief(reviewId).Brief.Status == "done" && Row("ui review").Contains("- [x]") && vm.Selected!.Status == "done", vm.Notice);

            Open("ui blocked");
            Check(vm.CanUnblock && !vm.CanApprove, "blocked actions");
            Wait(vm.ReturnCommand.ExecuteAsync(null));
            Check(Brief(blockedId).Brief.Status == "todo", vm.Notice);

            Open("ui doing");
            ui.ConfirmResult = true;
            Check(vm.CanRelease, "release");
            Wait(vm.ReleaseCommand.ExecuteAsync(null));
            Check(Brief(doingId).Brief.Status == "todo", vm.Notice);

            // Today からは完了していても開け、その状態で絞り込む
            var finished = queue.ParseAllTasksFromProject(info).Single(t => t.Title == "finished row");
            vm.RequestOpen(TaskTarget.From(finished));
            Wait(vm.RefreshAsync());
            Check(vm.StatusFilter == "done" && vm.Selected?.Title == "finished row", vm.StatusFilter + vm.Notice);
        }
        finally { AppUi.Platform = previous; }
    });

    memory.Dispose();
}

// ── 協業スキルの配布 (curia-resume / curia-remember / curia-task) ──
{
    string[] skills = ["curia-resume", "curia-remember", "curia-task"];
    var projects = Dir("skills", "projects");
    var demo = Dir("skills", "projects", "Demo");
    Dir("skills", "projects", "Demo", "_ai-context", "context");
    Dir("skills", "projects", "Demo", ".git", "info");
    var cfg = new ConfigService(Dir("skills", "settings"));
    cfg.SaveSettings(new AppSettings { LocalProjectsRoot = projects, CloudSyncRoot = Dir("skills", "cloud"), ObsidianVaultRoot = Dir("skills", "vault"), AiEnabled = false });
    var discovery = new ProjectDiscoveryService(cfg);
    var info = discovery.GetProjectInfoListAsync(force: true).GetAwaiter().GetResult().Single();
    var enc = new FileEncodingService();
    var cpaths = new CollaborationPaths(cfg);
    var queue = new TodayQueueService(cfg, enc);
    var commands = new TaskCommandService(discovery, queue, enc, cfg, cpaths);
    var memory = new MemoryService(cfg, discovery, cpaths, commands, new AsanaSyncService(cfg), new AsanaTaskParser(), briefService);
    var hub = new AgentHubService(cfg);
    string Bundled(string name) => AgentHubService.ReadCclAssetText($"skills/{name}/SKILL.md") ?? throw new Exception(name + " is not embedded");

    Test("Agent Hub extracts the collaboration skills and keeps an edited copy", () =>
    {
        hub.EnsureBuiltInSkills(collaborationOnly: true);
        foreach (var name in skills)
        {
            var text = File.ReadAllText(Path.Combine(hub.SkillsDir, name, "SKILL.md"));
            Check(text == Bundled(name), name + " differs from the bundled skill");
            // いま同梱している版を旧版の一覧に入れると、毎回上書きの対象になってしまう
            Check(!MemoryService.IsEarlierSkill(text), name + " is listed as an earlier version");
            var lines = text.Replace("\r\n", "\n").Split('\n');
            Check(lines[0] == "---" && lines[1] == "name: " + name && lines[3] == "---", name + " frontmatter");
            var description = lines[2]["description: ".Length..];
            Check(description.Length <= 1024 && !description.Contains(": "), name + " description is not a plain YAML value");
        }
        var edited = Path.Combine(hub.SkillsDir, "curia-task", "SKILL.md");
        File.AppendAllText(edited, "\nMy own rule");
        hub.EnsureBuiltInSkills(collaborationOnly: true);
        Check(File.ReadAllText(edited).EndsWith("My own rule"), "edited skill replaced");
    });

    Test("The create template in curia-task is a body Curia can read", () =>
    {
        var skill = Bundled("curia-task").Replace("\r\n", "\n");
        var template = Regex.Match(skill, "```markdown\n(.*?)\n```", RegexOptions.Singleline).Groups[1].Value;
        var missing = TaskBriefBody.Sections.Where(s => s != TaskBriefBody.Handoff && TaskBriefBody.GetSection(template, s) == null).ToList();
        Check(missing.Count == 0, "missing sections: " + string.Join(",", missing));
        Check(TaskBriefBody.ParseAcceptance(template).Total == 1, "acceptance criteria are not readable");
        foreach (var tool in new[] { "get_resume", "list_tasks", "get_task", "claim_task", "update_task", "propose_task_change", "get_proposal_status" })
            Check(skill.Contains(tool), tool + " is not described");
    });

    Test("Setup installs curia-task, names it in the instructions and excludes it from git", () =>
    {
        var closed = memory.Refresh(info, "", new MemoryOptions(demo, true, false, true, false, false));
        Check(!MemoryService.Instructions(info, "", closed).Contains("curia-task"), "curia-task named without task permission");
        var snapshot = memory.Refresh(info, "", new MemoryOptions(demo, true, false, true, false, true));
        Check(MemoryService.Instructions(info, "", snapshot).Contains("use curia-task"), "instructions");
        var message = MemoryService.Install(info, "", snapshot, hub);
        var exclude = File.ReadAllText(Path.Combine(demo, ".git", "info", "exclude"));
        foreach (var name in skills)
        foreach (var root in new[] { ".claude", ".agents" })
        {
            Check(File.ReadAllText(Path.Combine(demo, root, "skills", name, "SKILL.md")) == Bundled(name), $"{root} {name}: {message}");
            Check(exclude.Contains($"/{root}/skills/{name}/"), $"not excluded: {root} {name}");
        }
        Check(File.ReadAllText(Path.Combine(demo, "CLAUDE.local.md")).Contains("curia-task"), "CLAUDE.local.md");
        Check(MemoryService.Install(info, "", snapshot, hub, checkOnly: true).Contains("passed"), "check after install");
        File.Delete(Path.Combine(demo, ".claude", "skills", "curia-task", "SKILL.md"));
        Check(!MemoryService.CheckSetup(info, "", snapshot, hub).Ready("claude"), "a missing curia-task is not reported");

        // Agent Hub からの配置でも、置いてある引き継ぎ用のスキルは上書きしない
        Directory.Delete(Path.Combine(demo, ".claude", "skills", "curia-task"), true);
        var deploy = new AgentDeploymentService(cfg);
        var definition = new SkillDefinition { Id = "curia-task", Name = "Curia Task", ContentDirectory = Path.Combine(hub.SkillsDir, "curia-task") };
        deploy.DeploySkill(info, "", definition, CliTarget.Claude);
        var refused = "";
        try { deploy.DeploySkill(info, "", definition, CliTarget.Claude); }
        catch (IOException ex) { refused = ex.Message; }
        Check(refused.Contains("preserved"), "existing skill overwritten: " + refused);
    });

    memory.Dispose();
}

// ── グローバル MCP 自動解決 & McpGlobalSetupService ──
{
    var projects = Dir("global-mcp", "projects");
    var alpha = Dir("global-mcp", "projects", "Alpha");
    var beta = Dir("global-mcp", "projects", "Beta");
    var unlinked = Dir("global-mcp", "unlinked");
    Dir("global-mcp", "projects", "Alpha", "_ai-context", "context");
    Dir("global-mcp", "projects", "Beta", "_ai-context", "context");
    var cfg = new ConfigService(Dir("global-mcp", "settings"));
    cfg.SaveSettings(new AppSettings
    {
        LocalProjectsRoot = projects,
        CloudSyncRoot = Dir("global-mcp", "cloud"),
        ObsidianVaultRoot = Dir("global-mcp", "vault"),
        AiEnabled = false
    });
    var discovery = new ProjectDiscoveryService(cfg);
    var infos = discovery.GetProjectInfoListAsync(force: true).GetAwaiter().GetResult();
    var alphaInfo = infos.Single(p => p.Name == "Alpha");
    var betaInfo = infos.Single(p => p.Name == "Beta");
    var enc = new FileEncodingService();
    var cpaths = new CollaborationPaths(cfg);
    var queue = new TodayQueueService(cfg, enc);
    var commands = new TaskCommandService(discovery, queue, enc, cfg, cpaths);
    using var memory = new MemoryService(cfg, discovery, cpaths, commands, new AsanaSyncService(cfg), new AsanaTaskParser(), briefService);

    memory.Refresh(alphaInfo, "", new MemoryOptions(alpha, true, false, true, false, true));
    memory.Refresh(betaInfo, "", new MemoryOptions(beta, true, true, true, true, false, true));

    List<JsonObject> SendGlobal(string cwd, params string[] lines)
    {
        var output = new StringWriter();
        MemoryService.Serve(cfg, null, new StringReader(string.Join("\n", lines) + "\n"), output, cwd);
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!.AsObject()).ToList();
    }
    string Req(int id, string method, JsonObject? parameters = null) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString();

    Test("Global --curia-mcp succeeds on initialize and exposes empty tools outside registered roots", () =>
    {
        var replies = SendGlobal(unlinked,
            Req(1, "initialize"),
            Req(2, "ping"),
            Req(3, "tools/list"),
            Req(4, "tools/call", new JsonObject { ["name"] = "get_resume", ["arguments"] = new JsonObject() }));
        Check(replies.Count == 4, $"expected 4 replies, got {replies.Count}");
        Check(replies[0]["result"]?["serverInfo"]?["name"]?.ToString() == "curia", "initialize");
        Check(replies[1]["result"] != null, "ping");
        Check(replies[2]["result"]?["tools"]?.AsArray().Count == 0, "unregistered root has 0 tools");
        Check(replies[3]["error"]?["message"]?.ToString().Contains("No active Curia MCP connection", StringComparison.Ordinal) == true,
            "unregistered call refused cleanly");
    });

    Test("Global --curia-mcp resolves the matching project connection by cwd without cross-project leakage", () =>
    {
        var alphaTools = SendGlobal(alpha, Req(1, "tools/list")).Single()["result"]!["tools"]!.AsArray()
            .Select(t => t!["name"]!.ToString()).ToList();
        var betaTools = SendGlobal(beta, Req(1, "tools/list")).Single()["result"]!["tools"]!.AsArray()
            .Select(t => t!["name"]!.ToString()).ToList();
        Check(alphaTools.Contains("claim_task") && !alphaTools.Contains("propose_handoff"), "alpha tools: " + string.Join(",", alphaTools));
        Check(betaTools.Contains("propose_handoff") && !betaTools.Contains("claim_task"), "beta tools: " + string.Join(",", betaTools));

        var alphaResume = SendGlobal(alpha, Req(1, "tools/call", new JsonObject { ["name"] = "get_resume", ["arguments"] = new JsonObject() }))
            .Single()["result"]!["content"]![0]!["text"]!.ToString();
        var betaResume = SendGlobal(beta, Req(1, "tools/call", new JsonObject { ["name"] = "get_resume", ["arguments"] = new JsonObject() }))
            .Single()["result"]!["content"]![0]!["text"]!.ToString();
        Check(alphaResume.Contains("\"project\": \"Alpha\"") && !alphaResume.Contains("Beta"), alphaResume);
        Check(betaResume.Contains("\"project\": \"Beta\"") && !betaResume.Contains("Alpha"), betaResume);
    });

    Test("McpGlobalSetupService registers, updates, preserves existing configs, and unregisters across all 4 clients", () =>
    {
        var fakeHome = Dir("mcp-setup-home");
        var fakeExe = Path.Combine(fakeHome, "bin", OperatingSystem.IsWindows() ? "Curia.exe" : "Curia.Mac");
        Directory.CreateDirectory(Path.GetDirectoryName(fakeExe)!);
        File.WriteAllText(fakeExe, "stub");
        var currentExe = fakeExe;
        var setupSvc = new McpGlobalSetupService(fakeHome, () => currentExe, "");

        Check(setupSvc.GetAllStatuses().All(s => s.State == McpClientState.NotConfigured), "initially not configured");

        // 既存設定がある状態を用意 (他のサーバーや設定を壊さないことを検証)
        File.WriteAllText(setupSvc.GetConfigPath("claude"),
            """
            {
              "numStartups": 42,
              "mcpServers": {
                "other": { "command": "npx", "args": ["-y", "other-mcp"] }
              }
            }
            """);
        Directory.CreateDirectory(Path.GetDirectoryName(setupSvc.GetConfigPath("codex"))!);
        File.WriteAllText(setupSvc.GetConfigPath("codex"),
            """
            # User comment
            model = "gpt-5"
            note = '''
            [mcp_servers.curia]
            not a real header
            '''

            [mcp_servers.other]
            command = "other-bin"
            args = ["--serve"]
            """);

        foreach (var (key, _) in McpGlobalSetupService.SupportedClients)
        {
            var status = setupSvc.Register(key);
            Check(status.State == McpClientState.Configured, $"{key} should be Configured, got {status.State} ({status.Detail})");
        }

        // Claude の既存キーと他サーバーが維持されていること
        var claudeJson = JsonNode.Parse(File.ReadAllText(setupSvc.GetConfigPath("claude")))!.AsObject();
        Check((int)claudeJson["numStartups"]! == 42, "claude top-level key preserved");
        Check(claudeJson["mcpServers"]!["other"]!["command"]!.ToString() == "npx", "claude other server preserved");
        Check(claudeJson["mcpServers"]!["curia"]!["args"]!.AsArray().Single()!.ToString() == "--curia-mcp", "claude curia global flag");

        // Copilot に type=local と tools=["*"] が入っていること
        var copilotJson = JsonNode.Parse(File.ReadAllText(setupSvc.GetConfigPath("copilot")))!.AsObject();
        Check(copilotJson["mcpServers"]!["curia"]!["type"]!.ToString() == "local", "copilot type");
        Check(copilotJson["mcpServers"]!["curia"]!["tools"]!.AsArray().Single()!.ToString() == "*", "copilot tools");

        // Codex のコメント・複数行文字列・他テーブルが維持されていること
        var codexText = File.ReadAllText(setupSvc.GetConfigPath("codex"));
        Check(codexText.Contains("# User comment") && codexText.Contains("not a real header") && codexText.Contains("[mcp_servers.other]"),
            "codex existing content preserved");

        // Codex のカスタム項目 (startup_timeout_sec) を追加してからパス変更 → Outdated 検出 → 更新でも維持されること
        File.AppendAllText(setupSvc.GetConfigPath("codex"), "startup_timeout_sec = 30\n");
        var movedExe = Path.Combine(fakeHome, "bin-v2", OperatingSystem.IsWindows() ? "Curia.exe" : "Curia.Mac");
        Directory.CreateDirectory(Path.GetDirectoryName(movedExe)!);
        File.WriteAllText(movedExe, "stub2");
        currentExe = movedExe;

        Check(setupSvc.GetAllStatuses().All(s => s.State == McpClientState.Outdated && s.Detail == "path_mismatch"),
            "moved executable reports Outdated (path_mismatch)");
        Check(setupSvc.Register("codex").State == McpClientState.Configured, "codex updated to new path");
        var updatedCodex = File.ReadAllText(setupSvc.GetConfigPath("codex"));
        Check(updatedCodex.Contains("startup_timeout_sec = 30"), "codex custom key preserved on update");

        // 旧 32 桁接続 ID 固定エントリが legacy_connection_id として検出され、更新でグローバル化されること
        var legacyId = "ABCDEF0123456789ABCDEF0123456789";
        File.WriteAllText(setupSvc.GetConfigPath("antigravity"),
            JsonSerializer.Serialize(new
            {
                mcpServers = new
                {
                    curia = new { command = currentExe, args = new[] { "--curia-mcp", legacyId } }
                }
            }));
        var legacyStatus = setupSvc.GetStatus("antigravity");
        Check(legacyStatus.State == McpClientState.Outdated && legacyStatus.Detail == "legacy_connection_id",
            $"legacy id detection: {legacyStatus.State} {legacyStatus.Detail}");
        Check(setupSvc.Register("antigravity").State == McpClientState.Configured, "legacy id upgraded");

        // 壊れた JSON ファイルは InvalidConfig になり、Register が上書き破壊しないこと
        File.WriteAllText(setupSvc.GetConfigPath("copilot"), "{ broken json");
        Check(setupSvc.GetStatus("copilot").State == McpClientState.InvalidConfig, "corrupt json detected");
        var threw = false;
        try { setupSvc.Register("copilot"); } catch (IOException) { threw = true; }
        Check(threw && File.ReadAllText(setupSvc.GetConfigPath("copilot")) == "{ broken json", "corrupt json preserved");

        // 解除で curia のみ消えて他設定が残ること
        Check(setupSvc.Unregister("claude").State == McpClientState.NotConfigured, "claude unregistered");
        var claudeAfter = JsonNode.Parse(File.ReadAllText(setupSvc.GetConfigPath("claude")))!.AsObject();
        Check((int)claudeAfter["numStartups"]! == 42 && claudeAfter["mcpServers"]!["other"] != null && claudeAfter["mcpServers"]!["curia"] == null,
            "claude unregister preserves other data");

        Check(setupSvc.Unregister("codex").State == McpClientState.NotConfigured, "codex unregistered");
        var codexAfter = File.ReadAllText(setupSvc.GetConfigPath("codex"));
        Check(codexAfter.Contains("# User comment") && codexAfter.Contains("[mcp_servers.other]") && !codexAfter.Contains("startup_timeout_sec"),
            "codex unregister removes curia table and preserves rest");

        var guide = setupSvc.BuildManualGuide(legacyId);
        Check(guide.Contains("--curia-mcp") && guide.Contains(currentExe) && guide.Contains(".vscode/mcp.json") && guide.Contains(legacyId),
            "manual guide includes executable, global flag, VS Code snippet and connection ID");
    });
}

// リンクを先に外してから一時フォルダーを消す
void Clean(string dir)
{
    foreach (var sub in Directory.GetDirectories(dir))
    {
        if (OsShell.IsDirectoryLink(sub)) OsShell.DeleteDirectoryLink(sub);
        else Clean(sub);
    }
}
try
{
    Clean(temp);
    foreach (var file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
        File.SetAttributes(file, FileAttributes.Normal);
    Directory.Delete(temp, true);
}
catch (Exception ex) { Console.WriteLine("cleanup: " + ex.Message); }

Console.WriteLine(failures == 0 ? "All tests passed." : $"{failures} test(s) failed.");
return failures == 0 ? 0 : 1;

sealed class FakeUi : IUiPlatform
{
    public bool ConfirmResult = true;
    public string? PromptResult;
    public bool IsAvailable => true;
    public bool CheckAccess() => true;
    public void Invoke(Action action) => action();
    public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
    public IUiTimer CreateTimer(TimeSpan interval, Action tick) => new Timer();
    public string? FindString(string key) => null;
    public void SetClipboardText(string text) { }
    public bool Confirm(string title, string message, string actionLabel, bool isDelete, string? cancelLabel) => ConfirmResult;
    public void ShowWarning(string message) { }
    public Task<string?> PromptAsync(string title, string message, string placeholder) => Task.FromResult(PromptResult);
    public Task<(bool Apply, string? Content)> ReviewProposalAsync(Curia.Models.FileUpdateProposal proposal, string title, string extraInfo)
        => Task.FromResult((false, (string?)null));

    private sealed class Timer : IUiTimer
    {
        public void Start() { }
        public void Stop() { }
    }
}
