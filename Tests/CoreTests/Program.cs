using System.Diagnostics;
using System.Text.RegularExpressions;
using Curia.Models;
using Curia.Platform;
using Curia.Services;
using Curia.Services.Agent;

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
