using System.IO;
using Curia.Models;

namespace Curia.Services;

public sealed record MemoryFile(string Kind, string Name, string Body, string Details, string? Editable = null, string? FilePath = null)
{
    public string Label => Kind + "   /   " + Name;
}

public sealed class MemoryCatalogService(CollaborationPaths paths, FileEncodingService files, FocusSignalCollectorService? signals = null, TodayQueueService? queue = null)
{
    public async Task<List<MemoryFile>> ReadAsync(ProjectInfo project, string ws, MemorySnapshot snapshot, CancellationToken ct)
    {
        List<MemoryFile> list = [];
        if (snapshot.Options.Enabled)
        {
            var resumePath = CollaborationPaths.Child(snapshot.Folder, "bridge/focus.generated.md");
            list.Add(new("Preview", "Claude Code + Copilot", snapshot.Resume, "Shared · focus.generated.md · cached",
                FilePath: File.Exists(resumePath) ? resumePath : snapshot.Folder));
            list.Add(new("Preview", "Exclusions",
                "Excluded from both clients: personal check-ins, Capture log, conversations, raw Focus, private history, other projects and workstreams.\n" +
                (snapshot.Options.ShareTitles ? "Task titles enabled.\n" : "Task titles excluded.\n") +
                (snapshot.Options.ShareHandoffs ? "Recent Daily and Approved records plus bounded older Approved knowledge are included." : "Handoffs excluded."),
                "Local · sharing policy"));
            list.Add(new("Setup", "Project instructions", MemoryService.Instructions(project, ws, snapshot),
                "Local paths · review before adding to existing instructions"));
        }
        if (queue != null)
        {
            var followups = queue.ParseTasksFromProject(project).Where(t => (t.WorkstreamId ?? "") == ws)
                .Select(t => (t.Title, Date: queue.CheckAgain(t.SnoozeKey), Reason: queue.Reason(t.SnoozeKey))).Where(t => t.Date.HasValue);
            var body = string.Join("\n", followups.Select(t => $"- {t.Date:yyyy-MM-dd} · {t.Title} {t.Reason}"));
            if (body.Length != 0) list.Add(new("Activity", "Check-ins", body, "Private · reminders only"));
        }
        if (ws == "" && signals != null && snapshot.Options.Enabled)
        {
            var activity = await signals.CollectAsync(project, ct);
            list.Add(new("Activity", "Project activity", $"""
                Since {activity.Since:d}
                Pinned folder files · {activity.PinnedFolderFiles.Count}
                Dated work folders · {activity.RecentWorkFolders.Count}
                Commits · {activity.RecentCommits.Count}
                Uncommitted files · {activity.UncommittedFiles.Count}
                Related captures · {activity.Captures.Count}
                """, "Private · activity counts, no inferred decisions"));
        }
        var context = paths.Resolve(project, ws, false);
        await Read(context, "current_focus.md", "Focus", true);
        await Read(context, "project_summary.md", "Summary", true);
        await Read(context, "open_issues.md", "Issues", true);
        await Read(paths.Resolve(project, ws, true), "tasks.md", "Tasks", true);
        foreach (var root in new[] { context, snapshot.Folder })
        {
            var editable = root == context;
            await Read(root, "MEMORY.md", "Index", editable);
            foreach (var (dir, kind) in new[] { ("daily","Daily"), ("decision_log","Decision"), ("memory","Memory"), ("history","History") })
            {
                if (editable && dir == "history") continue;
                var path = CollaborationPaths.Child(root, dir);
                if (!Directory.Exists(path)) continue;
                foreach (var name in Directory.EnumerateFiles(path, "*.md").OrderDescending().Take(120))
                    await Read(root, dir + "/" + Path.GetFileName(name), kind, editable);
            }
        }
        return list;

        async Task Read(string root, string relative, string kind, bool editable)
        {
            ct.ThrowIfCancellationRequested();
            var path = CollaborationPaths.Child(root, relative);
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                if (editable) list.Add(new(kind, relative, "Not created yet.", "Missing · " + relative, FilePath: Path.GetDirectoryName(path)));
                return;
            }
            var body = info.Length == 0 ? "Empty file." : info.Length > 2_000_000 ? "Too large for preview." : (await files.ReadFileAsync(path, ct)).content;
            list.Add(new(kind, relative, body, $"{(editable ? "Source" : "Generated")} · Local · {info.LastWriteTime:g} · {relative}",
                editable ? path : null, path));
        }
    }
}
