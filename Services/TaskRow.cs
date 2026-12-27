using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Helpers;

namespace Curia.Services;

public sealed record TaskRow(string Source, string Id, string Version, string Priority, string Due, string DueAt)
{
    public bool Writable => Source != "unknown";
    public static readonly object Gate = new();
    private static readonly Regex Link = new(@"\[\[Asana\]\(https://app\.asana\.com/(?:[0-9]+/)+([0-9]+)/?(?:\?[^)]*)?\)\]", RegexOptions.IgnoreCase);
    private static readonly Regex Tag = new(@"\[id:([0-9]+)\]");
    private static readonly Regex Local = new(@"<!-- local:([a-f0-9]{32}) -->");
    private static readonly Regex Date = new(@"\(Due:\s*(\d{4}-\d\d-\d\d)\)");
    private static readonly Regex Time = new(@"<!-- due_at:([^ ]+) -->");
    private static readonly Regex PriorityTag = new(@"\[(High|Medium|Low)\]");

    public static string Hash(string value) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static TaskRow Parse(string line)
    {
        line = line.TrimEnd('\r','\n');
        var version = Hash(line);
        var ids = Link.Matches(line).Concat(Tag.Matches(line)).Select(m => m.Groups[1].Value).Distinct().ToArray();
        var local = Local.Match(line);
        var residue = Clean(line);
        var invalid = ids.Length > 1 || local.Success && ids.Length > 0 || Local.Count(line) > 1
            || Regex.IsMatch(residue, @"(?i)asana\.com/|\[Asana\]|\[id:|<!-- local:|\(Due:|<!-- due_at:")
            || Date.Count(line) > 1 || Time.Count(line) > 1
            || ids.Length == 0 && Regex.IsMatch(line, @"\[(Owner|Collab|Other)\]");
        var at = Time.Match(line).Groups[1].Value;
        var due = Date.Match(line).Groups[1].Value;
        if (due != "" && !DateOnly.TryParseExact(due, "yyyy-MM-dd", out _) ||
            at != "" && (!Regex.IsMatch(at, @"^\d{4}-\d\d-\d\dT[\d:.]+(Z|[+-]\d\d:\d\d)$") ||
                !DateTimeOffset.TryParse(at, out _))) invalid = true;
        var source = invalid ? "unknown" : ids.Length == 1 ? "asana" : "local";
        // Untagged legacy tasks retain their reference when their checkbox or deadline changes.
        // Duplicate legacy titles are deliberately ambiguous until the user assigns IDs.
        var id = invalid ? "" : ids.FirstOrDefault() ?? (local.Success ? local.Groups[1].Value :
            "legacy-" + Hash(Regex.Replace(residue, @"^-\s+\[[ x]\]\s*", ""))[..20]);
        return new(source, id, version, PriorityTag.Match(line).Groups[1].Value,
            due, invalid ? "" : at);
    }

    public static string Clean(string line)
    {
        foreach (var rx in new[] { Link, Tag, Local, Date, Time, PriorityTag })
            line = rx.Replace(line, "");
        return Regex.Replace(line, @"<!-- completed: [^>]+ -->", "").Trim();
    }

    public static string WithDue(string line, string due, string at)
    {
        var clean = Regex.Replace(line, @" ?\(Due:\s*\d{4}-\d\d-\d\d\)| ?<!-- due_at:[^ ]+ -->", "").TrimEnd();
        if (due.Length == 0) return clean;
        var suffix = $" (Due: {due})" + (at.Length == 0 ? "" : $" <!-- due_at:{at} -->");
        return clean + suffix;
    }

    // Preserve BOM, line endings and handwritten text. Reject changes made during preparation.
    public static void Replace(string path, string original, string updated, string encoding)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        EncodingDetector.WriteFile(tmp, updated, encoding);
        if (EncodingDetector.ReadFile(tmp).content != updated ||
            EncodingDetector.ReadFile(path) != (original, encoding))
            throw new IOException("File changed or encoding cannot preserve this text. Refresh and retry.");
        File.Move(tmp, path, true);
    }
}
