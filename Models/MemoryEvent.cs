using System.Text.Json.Serialization;

namespace Curia.Models;

public sealed record MemoryScope(string Project, string Workstream);
public sealed record MemoryTask(string Source, string Id);
public sealed record MemoryEvent(
    int Schema, string RequestId, string Kind, string Source, MemoryScope Scope,
    string Summary, string Verification, string[] Evidence,
    string? Next = null, MemoryTask? Task = null, string? Supersedes = null, int? ExpectedVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FollowUp = null);

public sealed record MemoryEntry(
    MemoryEvent Note, DateTimeOffset Received, string State, int Version,
    string[] EvidenceVersions, string? Category = null, string? Correction = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Closed = null)
{
    [JsonIgnore] public string Text => Correction ?? Note.Summary;
    [JsonIgnore] public string Label => $"{State} · {Note.Source} · {Text}";
}

public sealed record MemoryOptions(string Root, bool Enabled = false, bool Intake = false,
    bool ShareTitles = false, bool ShareHandoffs = false, bool Tasks = false, bool McpHandoffs = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? AdditionalRoots = null)
{
    public IReadOnlyList<string> AllRoots()
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            var normalized = System.IO.Path.TrimEndingDirectorySeparator(path.Trim());
            if (seen.Add(normalized)) list.Add(normalized);
        }
        Add(Root);
        if (AdditionalRoots != null)
            foreach (var r in AdditionalRoots) Add(r);
        return list;
    }
}
public sealed record MemorySnapshot(MemoryOptions Options, string Folder, string Resume,
    IReadOnlyList<MemoryEntry> Entries, string Status)
{
    public string? LastProbe { get; init; }
}
