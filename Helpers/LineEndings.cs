using System.Text;

namespace Curia.Helpers;

/// <summary>Keeps a file's line endings when an editor hands its text back with LF only.</summary>
public static class LineEndings
{
    public static string ToLf(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>
    /// Returns <paramref name="edited"/> (LF only) with the line endings of <paramref name="previous"/>.
    /// Existing lines, edited or not, keep their own ending; added lines get the most common one.
    /// </summary>
    public static string Restore(string previous, string edited)
    {
        var (oldLines, oldEnds) = Split(previous);
        var newLines = edited.Split('\n');
        // A text without any line break has no ending to follow, so new lines use the Windows one.
        var common = oldEnds.Count == 0 ? "\r\n" : oldEnds.GroupBy(e => e).MaxBy(g => g.Count())!.Key;

        var head = 0;
        var limit = Math.Min(oldLines.Count, newLines.Length);
        while (head < limit && oldLines[head] == newLines[head]) head++;
        var tail = 0;
        while (tail < limit - head && oldLines[^(tail + 1)] == newLines[^(tail + 1)]) tail++;

        var result = new StringBuilder(edited.Length + newLines.Length);
        for (var i = 0; i < newLines.Length; i++)
        {
            result.Append(newLines[i]);
            if (i == newLines.Length - 1) break;
            var fromEnd = newLines.Length - 1 - i;
            var old = fromEnd < tail ? oldLines.Count - 1 - fromEnd : i < oldLines.Count - tail ? i : -1;
            result.Append(old >= 0 && old < oldEnds.Count ? oldEnds[old] : common);
        }
        return result.ToString();
    }

    private static (List<string> Lines, List<string> Ends) Split(string text)
    {
        var lines = new List<string>();
        var ends = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\r' or '\n')) continue;
            var end = text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : text[i].ToString();
            lines.Add(text[start..i]);
            ends.Add(end);
            i += end.Length - 1;
            start = i + 1;
        }
        lines.Add(text[start..]);
        return (lines, ends);
    }
}
