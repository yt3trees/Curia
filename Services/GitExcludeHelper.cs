using System.IO;
using System.Text;

namespace Curia.Services;

internal sealed record GitExcludeInfo(string GitRoot, string ExcludePath);

internal static class GitExcludeHelper
{
    public const string CollaborationHeader = "# Curia local collaboration";
    public const string AgentHubHeader = "# Curia Agent Hub";

    public static GitExcludeInfo? TryFind(string targetPath, string? boundRoot = null)
    {
        try
        {
            var fullTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetPath));
            var startDir = Directory.Exists(fullTarget) ? fullTarget : Path.GetDirectoryName(fullTarget);
            if (string.IsNullOrEmpty(startDir)) return null;

            string? bound = string.IsNullOrWhiteSpace(boundRoot)
                ? null
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(boundRoot));

            var current = startDir;
            while (!string.IsNullOrEmpty(current))
            {
                if (bound != null)
                {
                    var relToBound = Path.GetRelativePath(bound, current);
                    if (Path.IsPathRooted(relToBound) || relToBound == ".." ||
                        relToBound.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                        break;
                }

                var dotGit = Path.Combine(current, ".git");
                if (Directory.Exists(dotGit))
                    return new(current, Path.Combine(dotGit, "info", "exclude"));

                if (File.Exists(dotGit))
                {
                    var line = File.ReadLines(dotGit)
                        .FirstOrDefault(l => l.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase));
                    var raw = line?["gitdir:".Length..].Trim();
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        var gitDir = Path.IsPathRooted(raw)
                            ? Path.GetFullPath(raw)
                            : Path.GetFullPath(Path.Combine(current, raw));
                        var commonFile = Path.Combine(gitDir, "commondir");
                        var targetGitDir = gitDir;
                        if (File.Exists(commonFile))
                        {
                            var commonRaw = File.ReadAllText(commonFile).Trim();
                            if (!string.IsNullOrWhiteSpace(commonRaw))
                                targetGitDir = Path.IsPathRooted(commonRaw)
                                    ? Path.GetFullPath(commonRaw)
                                    : Path.GetFullPath(Path.Combine(gitDir, commonRaw));
                        }
                        if (Directory.Exists(targetGitDir))
                            return new(current, Path.Combine(targetGitDir, "info", "exclude"));
                    }
                    return null;
                }

                if (bound != null && string.Equals(current, bound, StringComparison.OrdinalIgnoreCase))
                    break;

                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    break;
                current = parent;
            }
        }
        catch { }
        return null;
    }

    public static string? BuildPattern(string gitRoot, string targetPath, bool isDirectory)
    {
        var fullGitRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gitRoot));
        var fullTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetPath));
        var rel = Path.GetRelativePath(fullGitRoot, fullTarget);
        if (string.IsNullOrEmpty(rel) || rel == "." || Path.IsPathRooted(rel) ||
            rel == ".." || rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return null;

        var posix = rel.Replace('\\', '/').Trim('/');
        if (string.IsNullOrEmpty(posix)) return null;
        return "/" + posix + (isDirectory ? "/" : "");
    }

    public static bool HasAllPatterns(string excludePath, IEnumerable<string> patterns)
    {
        if (!File.Exists(excludePath)) return false;
        var existing = File.ReadAllLines(excludePath)
            .Select(l => l.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return patterns.All(existing.Contains);
    }

    public static void AddPatterns(string excludePath, string sectionHeader, IEnumerable<string> patterns)
    {
        var patternList = patterns.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (patternList.Length == 0) return;

        var lines = File.Exists(excludePath)
            ? File.ReadAllLines(excludePath).ToList()
            : [];
        var existing = lines.Select(l => l.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = patternList.Where(p => !existing.Contains(p)).ToArray();
        if (missing.Length == 0) return;

        var headerIndex = lines.FindIndex(l => string.Equals(l.Trim(), sectionHeader, StringComparison.OrdinalIgnoreCase));
        if (headerIndex >= 0)
        {
            var insertAt = headerIndex + 1;
            while (insertAt < lines.Count &&
                   !string.IsNullOrWhiteSpace(lines[insertAt]) &&
                   !lines[insertAt].TrimStart().StartsWith('#'))
            {
                insertAt++;
            }
            lines.InsertRange(insertAt, missing);
        }
        else
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1]))
                lines.Add("");
            lines.Add(sectionHeader);
            lines.AddRange(missing);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(excludePath)!);
        File.WriteAllText(excludePath, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
    }

    public static void RemovePatterns(string excludePath, string sectionHeader, IEnumerable<string> patterns)
    {
        if (!File.Exists(excludePath)) return;
        var toRemove = patterns.Where(p => !string.IsNullOrWhiteSpace(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (toRemove.Count == 0) return;

        var lines = File.ReadAllLines(excludePath).ToList();
        var headerIndex = lines.FindIndex(l => string.Equals(l.Trim(), sectionHeader, StringComparison.OrdinalIgnoreCase));
        if (headerIndex < 0) return;

        var sectionEnd = headerIndex + 1;
        while (sectionEnd < lines.Count &&
               !string.IsNullOrWhiteSpace(lines[sectionEnd]) &&
               !lines[sectionEnd].TrimStart().StartsWith('#'))
        {
            sectionEnd++;
        }

        var removed = 0;
        for (int i = sectionEnd - 1; i > headerIndex; i--)
        {
            if (toRemove.Contains(lines[i].Trim()))
            {
                lines.RemoveAt(i);
                removed++;
            }
        }
        if (removed == 0) return;

        // Remove the section header if it no longer has any entries beneath it.
        var hasEntry = headerIndex + 1 < lines.Count &&
                       !string.IsNullOrWhiteSpace(lines[headerIndex + 1]) &&
                       !lines[headerIndex + 1].TrimStart().StartsWith('#');
        if (!hasEntry)
        {
            lines.RemoveAt(headerIndex);
            if (headerIndex == 0)
            {
                while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0]))
                    lines.RemoveAt(0);
            }
            else if (string.IsNullOrWhiteSpace(lines[headerIndex - 1]))
            {
                // Collapse blank lines left by removing the section.
                while (headerIndex < lines.Count && string.IsNullOrWhiteSpace(lines[headerIndex]))
                    lines.RemoveAt(headerIndex);
                if (headerIndex == lines.Count && string.IsNullOrWhiteSpace(lines[^1]))
                    lines.RemoveAt(lines.Count - 1);
            }
            else if (headerIndex == lines.Count && string.IsNullOrWhiteSpace(lines[^1]))
            {
                lines.RemoveAt(lines.Count - 1);
            }
        }

        var content = lines.Count == 0 ? "" : string.Join("\n", lines) + "\n";
        File.WriteAllText(excludePath, content, new UTF8Encoding(false));
    }
}
