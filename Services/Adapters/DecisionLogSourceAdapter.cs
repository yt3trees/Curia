using System.IO;
using System.Text;
using Curia.Models;

namespace Curia.Services.Adapters;

public class DecisionLogSourceAdapter : ICuriaSourceAdapter
{
    private const int MaxSnippetLength = 500;

    public CuriaSourceType SourceType => CuriaSourceType.DecisionLog;

    public async Task<List<CuriaCandidateMeta>> EnumerateCandidatesAsync(
        IEnumerable<ProjectInfo> projects,
        DateTime since,
        CancellationToken ct)
    {
        var result = new List<CuriaCandidateMeta>();

        foreach (var proj in projects)
        {
            var logDirs = new List<string>
            {
                Path.Combine(proj.AiContextContentPath, "decision_log"),
            };
            var workstreamsDir = Path.Combine(proj.AiContextContentPath, "workstreams");
            if (Directory.Exists(workstreamsDir))
            {
                try
                {
                    foreach (var wsDir in Directory.EnumerateDirectories(workstreamsDir))
                        logDirs.Add(Path.Combine(wsDir, "decision_log"));
                }
                catch { }
            }

            foreach (var logDir in logDirs)
            {
                if (!Directory.Exists(logDir)) continue;

                foreach (var file in Directory.EnumerateFiles(logDir, "*.md", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var lastMod = File.GetLastWriteTime(file);
                    if (lastMod < since) continue;

                    try
                    {
                        var prefix = await MarkdownPrefixReader.ReadPrefixAsync(
                            file, MarkdownPrefixReader.DefaultPrefixChars, ct);
                        var title = MarkdownPrefixReader.ExtractDecisionTitle(prefix, file);
                        var snippet = prefix.Length > MaxSnippetLength ? prefix[..MaxSnippetLength] : prefix;

                        result.Add(new CuriaCandidateMeta
                        {
                            Path = file,
                            SourceType = CuriaSourceType.DecisionLog,
                            ProjectId = proj.Name,
                            Title = title,
                            Snippet = snippet,
                            LastModified = lastMod,
                        });
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch { }
                }
            }
        }

        return result;
    }

    public async Task<string> ReadFullContentAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return "";
        var content = await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
        if (content.Length > 200_000) content = content[..200_000];
        return content;
    }
}
