using System.Globalization;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;

namespace Curia.ViewModels;

/// <summary>State of one AI tool. Curia only sees what a tool sends, never whether it read the resume.</summary>
public sealed record MemoryToolStatus(string Name, string Detail, string State, string StateLabel, string FlowLabel, string SetupLabel,
    bool? Ready)
{
    public bool HasReceived => State == "Received";
}

/// <summary>Read-only facts for the connection view, rebuilt whenever the snapshot changes.</summary>
public sealed record MemoryOverview(
    string ReceivedCount, string ReceivedDetail, string PendingCount, string AcceptedCount, string HistoryCount,
    string DeliveredCount, string DeliveredDetail, bool HasResumeContent, IReadOnlyList<MemoryToolStatus> Tools)
{
    private static readonly (string Key, string Name, string[] Sources)[] KnownTools =
    [
        ("claude", "Claude Code", ["claude_code"]),
        ("copilot", "GitHub Copilot", ["copilot", "copilot_cli", "copilot_chat"]),
        ("codex", "Codex", ["codex_cli"]),
        ("antigravity", "Antigravity", ["antigravity"])
    ];

    internal static string ToolName(string source) =>
        KnownTools.FirstOrDefault(t => t.Sources.Contains(source)).Name ?? source;

    private static string Time(DateTimeOffset value) => value.LocalDateTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);

    public static MemoryOverview Build(MemorySnapshot data, MemorySetupCheck? setup, int pending)
    {
        var entries = data.Entries;
        return new(
            Loc.Format("Str_Memory_OverviewCountFormat", entries.Count),
            entries.Count == 0 ? Loc.Get(data.Options.Intake ? "Str_Memory_OverviewNothingReceived" : "Str_Memory_OverviewIntakeOff")
                : Loc.Format("Str_Memory_OverviewLastReceivedFormat", Time(entries.Max(e => e.Received))),
            Loc.Format("Str_Memory_OverviewCountFormat", pending),
            // Together with the pending ones these add up to the received count.
            Loc.Format("Str_Memory_OverviewCountFormat", entries.Count(e => e.State is "Daily" or "Approved")),
            Loc.Format("Str_Memory_OverviewCountFormat", entries.Count(e => e.State is "Rejected" or "Excluded" or "Superseded" or "Stale")),
            Loc.Format("Str_Memory_OverviewCountFormat", data.Delivered.Count),
            Loc.Format("Str_Memory_OverviewTasksFormat", data.SharedTasks.Count),
            data.Delivered.Count > 0 || data.SharedTasks.Count > 0,
            KnownTools.Select(t => Tool(t.Key, t.Name, t.Sources, data, setup)).ToList());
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
            }), ready);
    }
}
