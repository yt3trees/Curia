using System.Buffers;
using System.IO;
using System.Text;

namespace Curia.Services.Adapters;

internal static class MarkdownPrefixReader
{
    internal const int DefaultPrefixChars = 4096;

    /// <summary>
    /// Reads up to <paramref name="maxChars"/> characters from the beginning of a UTF-8 file
    /// without reading the entire file. Preserves BOM detection and original line endings
    /// identically to <see cref="File.ReadAllTextAsync(string, Encoding, CancellationToken)"/>.
    /// </summary>
    internal static async Task<string> ReadPrefixAsync(string path, int maxChars, CancellationToken ct)
    {
        if (maxChars <= 0)
            return "";

        using var stream = new FileStream(
            path,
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

        var buffer = ArrayPool<char>.Shared.Rent(maxChars);
        try
        {
            int totalRead = 0;
            while (totalRead < maxChars)
            {
                int read = await reader.ReadAsync(buffer.AsMemory(totalRead, maxChars - totalRead), ct)
                    .ConfigureAwait(false);
                if (read == 0)
                    break;
                totalRead += read;
            }

            return totalRead == 0 ? "" : new string(buffer, 0, totalRead);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    internal static string ExtractDecisionTitle(string prefix, string fallbackFilePath)
    {
        string? firstHeading = null;
        int start = 0;

        while (start <= prefix.Length)
        {
            int nl = prefix.IndexOf('\n', start);
            int len = nl >= 0 ? nl - start : prefix.Length - start;
            var line = prefix.AsSpan(start, len);

            if (line.StartsWith("# Decision:", StringComparison.OrdinalIgnoreCase))
            {
                var title = line.TrimStart("# ").Trim().ToString();
                return string.IsNullOrEmpty(title)
                    ? Path.GetFileNameWithoutExtension(fallbackFilePath)
                    : title;
            }

            if (firstHeading == null && line.StartsWith("#"))
            {
                firstHeading = line.TrimStart("# ").Trim().ToString();
            }

            if (nl < 0)
                break;
            start = nl + 1;
        }

        return string.IsNullOrEmpty(firstHeading)
            ? Path.GetFileNameWithoutExtension(fallbackFilePath)
            : firstHeading;
    }

    internal static string ExtractFirstHeadingTitle(string prefix, string fallbackFilePath)
    {
        int start = 0;

        while (start <= prefix.Length)
        {
            int nl = prefix.IndexOf('\n', start);
            int len = nl >= 0 ? nl - start : prefix.Length - start;
            var line = prefix.AsSpan(start, len);

            if (line.StartsWith("#"))
            {
                var title = line.TrimStart("# ").Trim().ToString();
                return string.IsNullOrEmpty(title)
                    ? Path.GetFileNameWithoutExtension(fallbackFilePath)
                    : title;
            }

            if (nl < 0)
                break;
            start = nl + 1;
        }

        return Path.GetFileNameWithoutExtension(fallbackFilePath);
    }

    internal static string ExtractWikiTitle(string prefix, string fallbackFilePath)
    {
        int start = 0;

        while (start <= prefix.Length)
        {
            int nl = prefix.IndexOf('\n', start);
            int len = nl >= 0 ? nl - start : prefix.Length - start;
            var line = prefix.AsSpan(start, len).TrimEnd('\r');
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("title:", StringComparison.OrdinalIgnoreCase))
                return trimmed["title:".Length..].Trim().Trim('"').ToString();
            if (trimmed.StartsWith("#"))
                return trimmed.TrimStart('#').Trim().ToString();

            if (nl < 0)
                break;
            start = nl + 1;
        }

        return Path.GetFileNameWithoutExtension(fallbackFilePath);
    }
}
