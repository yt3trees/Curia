using System.IO;
using Curia.Models;
using Curia.Services.Agent;

namespace Curia.Services;

public sealed class CollaborationPaths(ConfigService config)
{
    internal sealed class NestedLinkException(string message) : IOException(message);

    public static string Child(string root, string relative)
    {
        if (!Path.IsPathFullyQualified(root) || Path.IsPathRooted(relative)) throw new IOException("Invalid root.");
        var path = root;
        foreach (var name in relative.Split('/','\\'))
        {
            if (name is "" or "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                name.EndsWith('.') || name.EndsWith(' ')) throw new IOException("Invalid relative path.");
            path = Path.Combine(path, name);
            if (new FileInfo(path).LinkTarget != null || new DirectoryInfo(path).LinkTarget != null ||
                ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
                throw new NestedLinkException("Nested links are not allowed.");
        }
        return path;
    }

    public string Resolve(ProjectInfo project, string ws, bool notes)
    {
        var root = notes ? Path.Combine(project.AiContextPath, "obsidian_notes") : project.AiContextContentPath;
        var vault = config.GetObsidianProjectPath(project);
        if (!new AgentPathGuard(config).TryResolveWithinRoots(root,
            [project.Path, Path.IsPathFullyQualified(vault) ? vault : null], out var resolved, out var error))
            throw new IOException(error);
        if (ws.Length == 0) return resolved;
        if (!project.Workstreams.Any(w => !w.IsClosed && w.Id == ws) || Path.GetFileName(ws) != ws)
            throw new IOException("Unknown or closed workstream.");
        return Child(resolved, "workstreams/" + ws);
    }

    public string Tasks(ProjectInfo project, string ws) => Child(Resolve(project, ws, true), "tasks.md");

    /// <summary>作業票のフォルダー (obsidian_notes/task-briefs/)。workstream を指定すると tasks.md と同じ workstream 配下になる。</summary>
    public string TaskBriefs(ProjectInfo project, string ws) => Child(Resolve(project, ws, true), TaskBriefService.DirectoryName);
}
