using System.IO;
using System.Text;
using Curia.Models;

namespace Curia.Services.Adapters;

/// <summary>
/// Exposes managed Wiki pages as durable cross-project knowledge-base documents.
/// Wiki pages intentionally bypass the working-log recency window because they
/// contain reference knowledge that remains relevant after it becomes old.
/// </summary>
public class WikiSourceAdapter : ICuriaSourceAdapter
{
    private const int MaxSnippetLength = 500;
    private const int MaxContentLength = 200_000;

    public CuriaSourceType SourceType => CuriaSourceType.Wiki;

    public async Task<List<CuriaCandidateMeta>> EnumerateCandidatesAsync(
        IEnumerable<ProjectInfo> projects,
        DateTime since,
        CancellationToken ct)
    {
        var result = new List<CuriaCandidateMeta>();

        foreach (var project in projects)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var domain in WikiService.GetDomains(project.AiContextContentPath))
            {
                ct.ThrowIfCancellationRequested();
                var wikiRoot = WikiService.GetWikiRoot(project.AiContextContentPath, domain);
                var pagesDir = WikiService.GetPagesDir(wikiRoot);
                if (!Directory.Exists(pagesDir)) continue;

                foreach (var fullPath in Directory.EnumerateFiles(pagesDir, "*.md", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var prefix = await MarkdownPrefixReader.ReadPrefixAsync(
                            fullPath, MarkdownPrefixReader.DefaultPrefixChars, ct);
                        var title = MarkdownPrefixReader.ExtractWikiTitle(prefix, fullPath);
                        var snippet = prefix.Length > MaxSnippetLength ? prefix[..MaxSnippetLength] : prefix;

                        result.Add(new CuriaCandidateMeta
                        {
                            Path = fullPath,
                            SourceType = SourceType,
                            ProjectId = project.Name,
                            Title = $"{domain}: {title}",
                            Snippet = snippet,
                            LastModified = File.GetLastWriteTime(fullPath),
                        });
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        return result;
    }

    public async Task<string> ReadFullContentAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return "";
        var content = await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
        return content.Length > MaxContentLength ? content[..MaxContentLength] : content;
    }
}
