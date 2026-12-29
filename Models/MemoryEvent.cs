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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? Closed = null,
    // The user took the record out of the resume. Its state is kept, so this can be undone.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Held = false,
    // The request of the AI tool that took it out. Null when the user did.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MemoryEvent? HeldBy = null,
    // The user turned it back on after an AI tool took it out, so AI tools cannot take it out again.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Keep = false)
{
    [JsonIgnore] public bool IsHeldByAi => Held && HeldBy != null;
    /// <summary>Why this record is or is not in the generated resume. Set on snapshots only, never saved.</summary>
    [JsonIgnore] public string Delivery { get; init; } = "";
    [JsonIgnore] public bool IsDelivered => Delivery is "Focus" or "Related";
    /// <summary>The user's choice only. Whether it fits in the resume this time is <see cref="Delivery"/>.</summary>
    [JsonIgnore] public bool IsShared => !Held;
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
/// <summary>A task line of the resume. Title is the task ID when titles are not shared.</summary>
public sealed record MemorySharedTask(string Title, string Due, bool InProgress);
public sealed record MemorySnapshot(MemoryOptions Options, string Folder, string Resume,
    IReadOnlyList<MemoryEntry> Entries, string Status)
{
    public string? LastProbe { get; init; }
    /// <summary>Records in the resume, in the order AI tools read them.</summary>
    public IReadOnlyList<MemoryEntry> Delivered { get; init; } = [];
    public IReadOnlyList<MemorySharedTask> SharedTasks { get; init; } = [];
    public int OpenTaskCount { get; init; }
    public IReadOnlyList<string> IntakeErrors { get; init; } = [];
}
