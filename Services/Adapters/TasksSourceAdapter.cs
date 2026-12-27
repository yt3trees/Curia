using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Models;

namespace Curia.Services.Adapters;

public class TasksSourceAdapter : ICuriaSourceAdapter
{
    private static readonly Regex TaskLineRegex = new(
        @"^- (?:\[[ x]\]|🔄|✅)\s+(?<title>.+)$",
        RegexOptions.Compiled);

    private static readonly Regex CleanTagRegex = new(
        @"\[(High|Medium|Low|Collab|id:[^\]]+)\]|\(Due:\s*\d{4}-\d{2}-\d{2}\)",
        RegexOptions.Compiled);

    public CuriaSourceType SourceType => CuriaSourceType.Tasks;

    public async Task<List<CuriaCandidateMeta>> EnumerateCandidatesAsync(
        IEnumerable<ProjectInfo> projects,
        DateTime since,
        CancellationToken ct)
    {
        var result = new List<CuriaCandidateMeta>();

        foreach (var proj in projects)
        {
            var tasksFile = Path.Combine(proj.AiContextPath, "obsidian_notes", "tasks.md");
            if (!File.Exists(tasksFile)) continue;

            var lastMod = File.GetLastWriteTime(tasksFile);
            if (lastMod < since) continue;

            try
            {
                using var stream = new FileStream(
                    tasksFile,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite,
                    bufferSize: 4096,
                    options: FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var reader = new StreamReader(
                    stream,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: true,
                    bufferSize: 4096,
                    leaveOpen: false);

                string? currentSection = null;
                int lineNumber = 0;

                int pendingLineNumber = 0;
                string? pendingTitle = null;
                string? pendingSection = null;
                List<string>? pendingSnippetParts = null;
                int pendingRemaining = 0;

                void FlushPending()
                {
                    if (pendingTitle == null || pendingSnippetParts == null) return;
                    if (pendingSection != null)
                        pendingSnippetParts.Add($"[{pendingSection}]");

                    result.Add(new CuriaCandidateMeta
                    {
                        Path = $"{tasksFile}#{pendingLineNumber}",
                        SourceType = CuriaSourceType.Tasks,
                        ProjectId = proj.Name,
                        Title = pendingTitle,
                        Snippet = string.Join(" / ", pendingSnippetParts.Where(s => !string.IsNullOrEmpty(s))),
                        LastModified = lastMod,
                    });

                    pendingTitle = null;
                    pendingSection = null;
                    pendingSnippetParts = null;
                    pendingRemaining = 0;
                }

                while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    ct.ThrowIfCancellationRequested();
                    lineNumber++;

                    if (pendingTitle != null)
                    {
                        if (pendingRemaining > 0)
                        {
                            if (line.TrimStart().StartsWith("> "))
                            {
                                pendingSnippetParts!.Add(line.Trim().TrimStart('>').Trim());
                                pendingRemaining--;
                                continue;
                            }
                            if (string.IsNullOrWhiteSpace(line))
                            {
                                pendingRemaining--;
                                continue;
                            }
                        }

                        FlushPending();
                    }

                    if (line.StartsWith("## ") || line.StartsWith("# "))
                    {
                        currentSection = line.TrimStart('#', ' ').Trim();
                        continue;
                    }

                    // top-level tasks only (no leading spaces)
                    if (!line.StartsWith("- ")) continue;
                    var match = TaskLineRegex.Match(line);
                    if (!match.Success) continue;

                    var rawTitle = match.Groups["title"].Value.Trim();
                    var cleanTitle = CleanTagRegex.Replace(rawTitle, "").Trim();

                    // collect description lines (blockquotes following this task)
                    pendingLineNumber = lineNumber;
                    pendingTitle = cleanTitle;
                    pendingSection = currentSection;
                    pendingSnippetParts = [cleanTitle];
                    pendingRemaining = 4;
                }

                FlushPending();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch { }
        }

        return result;
    }

    public async Task<string> ReadFullContentAsync(string path, CancellationToken ct)
    {
        var hashIdx = path.LastIndexOf('#');
        var filePath = hashIdx >= 0 ? path[..hashIdx] : path;
        int? lineHint = hashIdx >= 0 && int.TryParse(path[(hashIdx + 1)..], out var ln) ? ln : null;

        if (!File.Exists(filePath)) return "";

        var content = await File.ReadAllTextAsync(filePath, Encoding.UTF8, ct);
        if (lineHint == null)
            return content.Length > 200_000 ? content[..200_000] : content;

        var lines = content.Split('\n');
        int startIdx = lineHint.Value - 1;
        if (startIdx >= lines.Length) return "";

        var sb = new StringBuilder();
        sb.AppendLine(lines[startIdx]);
        for (int i = startIdx + 1; i < lines.Length; i++)
        {
            var l = lines[i];
            // Stop at next top-level task line
            if (l.StartsWith("- ") && TaskLineRegex.IsMatch(l)) break;
            sb.AppendLine(l);
        }

        return sb.ToString();
    }
}
