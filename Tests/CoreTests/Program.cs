using System.Diagnostics;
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
