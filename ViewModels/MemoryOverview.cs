using System.Globalization;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;

namespace Curia.ViewModels;

/// <summary>State of one AI tool. Curia only sees what a tool sends, never whether it read the resume.</summary>
public sealed record MemoryToolStatus(string Name, string Detail, string State, string StateLabel, string FlowLabel, string SetupLabel)
{
    public bool HasReceived => State == "Received";
}

public sealed record MemoryDeliveredItem(string RequestId, string Text, string Next, string Meta, string Reason)
{
    public bool HasNext => Next != "";
}

public sealed record MemoryTaskLine(string Title, string Detail);

/// <summary>Read-only facts for the connections view, rebuilt whenever the snapshot changes.</summary>
public sealed record MemoryOverview(
    string ReceivedCount, string ReceivedDetail, string PendingCount, string PendingDetail,
    string DeliveredCount, string DeliveredDetail, string UpdatedText, string WithheldText,
    IReadOnlyList<MemoryToolStatus> Tools, IReadOnlyList<MemoryDeliveredItem> Delivered,
    IReadOnlyList<MemoryTaskLine> Tasks, string MoreTasks)
{
    private static readonly (string Key, string Name, string[] Sources)[] KnownTools =
    [
        ("claude", "Claude Code", ["claude_code"]),
        ("copilot", "GitHub Copilot", ["copilot_cli", "copilot_chat"]),
        ("codex", "Codex", ["codex_cli"]),
        ("antigravity", "Antigravity", ["antigravity"])
    ];

    public bool HasDelivered => Delivered.Count > 0;
    public bool HasNoDelivered => Delivered.Count == 0;
    public bool HasTasks => Tasks.Count > 0;
    public bool HasResumeContent => HasDelivered || HasTasks;
    public bool HasNoTasks => Tasks.Count == 0;

    private static string ToolName(string source) =>
        KnownTools.FirstOrDefault(t => t.Sources.Contains(source)).Name ?? source;

    private static string Time(DateTimeOffset value) => value.LocalDateTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);

    public static MemoryOverview Build(MemorySnapshot data, MemorySetupCheck? setup, int pending)
    {
        var entries = data.Entries;
        var withheld = entries.Count(e => !e.IsDelivered);
        var firstLine = data.Resume.Split('\n')[0].Trim();
        var at = firstLine.LastIndexOf(' ') + 1;
        var updated = DateTimeOffset.TryParse(firstLine[at..], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? Loc.Format("Str_Memory_OverviewUpdatedFormat", Time(time)) : "";

        return new(
            Loc.Format("Str_Memory_OverviewCountFormat", entries.Count),
            entries.Count == 0 ? Loc.Get(data.Options.Intake ? "Str_Memory_OverviewNothingReceived" : "Str_Memory_OverviewIntakeOff")
                : Loc.Format("Str_Memory_OverviewLastReceivedFormat", Time(entries.Max(e => e.Received))),
            Loc.Format("Str_Memory_OverviewCountFormat", pending),
            Loc.Format("Str_Memory_OverviewHandledFormat",
                entries.Count(e => e.State == "Approved"), entries.Count(e => e.State == "Daily"),
                entries.Count(e => e.State is "Rejected" or "Excluded" or "Superseded")),
            Loc.Format("Str_Memory_OverviewCountFormat", data.Delivered.Count),
            Loc.Format("Str_Memory_OverviewTasksFormat", data.SharedTasks.Count),
            updated,
            withheld == 0 ? "" : Loc.Format("Str_Memory_OverviewWithheldFormat", withheld),
            KnownTools.Select(t => Tool(t.Key, t.Name, t.Sources, data, setup)).ToList(),
            data.Delivered.Select(e => new MemoryDeliveredItem(e.Note.RequestId, e.Text,
                // The resume drops the next step of an edited record too.
                e.Correction == null ? e.Note.Next ?? "" : "",
                $"{ToolName(e.Note.Source)} · {Time(e.Received)}",
                Loc.Get(e.Delivery == "Focus" ? "Str_Memory_DeliveryFocus" : "Str_Memory_DeliveryRelated"))).ToList(),
            data.SharedTasks.Select(t => new MemoryTaskLine(t.Title, string.Join(" · ", new[]
            {
                t.InProgress ? Loc.Get("Str_Memory_OverviewTaskInProgress") : "",
                t.Due == "" ? "" : Loc.Format("Str_Memory_OverviewTaskDueFormat", t.Due)
            }.Where(s => s != "")))).ToList(),
            data.OpenTaskCount > data.SharedTasks.Count
                ? Loc.Format("Str_Memory_OverviewMoreTasksFormat", data.OpenTaskCount - data.SharedTasks.Count) : "");
    }

    private static MemoryToolStatus Tool(string key, string name, string[] sources, MemorySnapshot data, MemorySetupCheck? setup)
    {
        var received = data.Entries.Where(e => sources.Contains(e.Note.Source)).ToList();
        // Stored as "probe ID · source · time".
        var probe = data.LastProbe?.Split(" · ", 3) is [_, var source, var probeTime] && sources.Contains(source) ? probeTime : null;
        var ready = setup?.Ready(key);
        var detail = Loc.Get(ready switch
        {
            null => "Str_Memory_ToolSetupChecking",
            true => "Str_Memory_ToolSetupReady",
            false => "Str_Memory_ToolSetupMissing"
        }) + " · " + (received.Count > 0
            ? Loc.Format("Str_Memory_ToolReceivedFormat", received.Count, Time(received.Max(e => e.Received)))
            : probe != null ? Loc.Format("Str_Memory_ToolProbeFormat", probe) : Loc.Get("Str_Memory_ToolNothingReceived"));
        var state = received.Count > 0 || probe != null ? "Received"
            : ready == false ? "Setup" : data.Options.Intake ? "Unknown" : "ReadOnly";
        return new(name, detail, state, Loc.Get("Str_Memory_ToolState" + state),
            received.Count > 0 ? Loc.Format("Str_Memory_ToolFlowCountFormat", received.Count)
            : Loc.Get(probe != null ? "Str_Memory_ToolStateReceived" : "Str_Memory_ToolNothingReceived"),
            Loc.Get(ready switch
            {
                null => "Str_Memory_ToolReaderChecking",
                true => "Str_Memory_ToolReaderReady",
                false => "Str_Memory_ToolStateSetup"
            }));
    }
}
