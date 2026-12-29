using System.Text.Json.Nodes;
using System.Collections.Concurrent;
using System.IO;
using Curia.Models;
using Curia.Services;

namespace Curia.Services.Agent.Tools;

/// <summary>
/// Generates a focus update only after the standard Agent approval, then requires
/// the existing diff review dialog to apply the proposed content.
/// </summary>
public class UpdateCurrentFocusTool : ICuriaAgentTool
{
    private readonly ProjectDiscoveryService _discovery;
    private readonly FocusUpdateService _focusUpdate;
    private readonly FocusSignalCollectorService _focusSignalCollector;
    private readonly AgentUiActions _uiActions;

    public UpdateCurrentFocusTool(
        ProjectDiscoveryService discovery,
        FocusUpdateService focusUpdate,
        FocusSignalCollectorService focusSignalCollector,
        AgentUiActions uiActions)
        => (_discovery, _focusUpdate, _focusSignalCollector, _uiActions) = (discovery, focusUpdate, focusSignalCollector, uiActions);

    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "update_current_focus",
        CapabilityRequirements = AgentToolCapability.Asana | AgentToolCapability.UiReview,
        RiskLevel = ToolRiskLevel.Write,
        Description = "Generates a current_focus.md update from Asana data plus recent activity signals (pinned folder files, work folders, git, quick captures). After approval, a diff review must be applied before any file is changed.",
        ParametersSchema = """{"type":"object","properties":{"project":{"type":"string","description":"Project name."},"workstream":{"type":"string","description":"Optional workstream id."},"context":{"type":"string","description":"Optional user context to prioritize."}},"required":["project"],"additionalProperties":false}"""
    };

    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var projects = await _discovery.GetProjectInfoListAsync(ct: ct);
        var project = AgentToolArguments.ResolveProject(projects, AgentToolArguments.String(arguments, "project"), out var error);
        if (project == null) return Failure(error!);
        if (_uiActions.ReviewFocusUpdateAsync == null)
            return Failure("Focus update review is unavailable. Open Agent Chat from the Curia window and try again.");

        var workstream = AgentToolArguments.String(arguments, "workstream");
        if (!AgentWorkstreamValidator.TryValidateWorkstream(project, workstream, out var validatedWorkstream, out error)) return Failure(error);
        var signals = await _focusSignalCollector.CollectAsync(project, ct);
        var result = await _focusUpdate.GenerateProposalAsync(
            project,
            validatedWorkstream,
            ct,
            AgentToolArguments.String(arguments, "context"),
            signals);

        var refinementHistory = new List<(string instruction, string result)>();
        var (apply, content) = await _uiActions.ReviewFocusUpdateAsync(result, async (_, instructions) =>
        {
            var refined = await _focusUpdate.RefineAsync(
                result.DebugUserPrompt,
                result.ProposedContent,
                instructions,
                refinementHistory,
                ct);
            refinementHistory.Add((instructions, refined));
            return refined;
        });
        if (!apply) return new AgentToolResult { Success = false, Content = "The focus update was not applied during diff review.", DisplaySummary = "Focus update skipped" };

        await _focusUpdate.ApplyProposalAsync(result, content ?? result.ProposedContent, ct);
        return new AgentToolResult
        {
            Success = true,
            Content = $"Updated {result.TargetFocusPath}.\n{result.Summary}",
            DisplaySummary = "Focus update applied"
        };
    }

    private static AgentToolResult Failure(string content) => new() { Success = false, Content = content, DisplaySummary = "Focus update unavailable" };
}

public class AppendDecisionLogTool : ICuriaAgentTool
{
    private readonly ProjectDiscoveryService _discovery;
    private readonly DecisionLogGeneratorService _decisionLogs;
    private readonly AgentUiActions _uiActions;

    public AppendDecisionLogTool(ProjectDiscoveryService discovery, DecisionLogGeneratorService decisionLogs, AgentUiActions uiActions)
        => (_discovery, _decisionLogs, _uiActions) = (discovery, decisionLogs, uiActions);

    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "create_decision_log",
        CapabilityRequirements = AgentToolCapability.UiReview,
        Aliases = ["append_decision_log"],
        RiskLevel = ToolRiskLevel.Write,
        Description = "Generates a structured decision log draft and saves it only after the user accepts the review dialog.",
        ParametersSchema = """{"type":"object","properties":{"project":{"type":"string","description":"Project name."},"decision":{"type":"string","description":"Decision details."},"workstream":{"type":"string","description":"Optional workstream id."},"status":{"type":"string","enum":["Confirmed","Tentative"],"description":"Optional decision status (default Confirmed)."},"trigger":{"type":"string","description":"Optional decision trigger."}},"required":["project","decision"],"additionalProperties":false}"""
    };

    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var projects = await _discovery.GetProjectInfoListAsync(ct: ct);
        var project = AgentToolArguments.ResolveProject(projects, AgentToolArguments.String(arguments, "project"), out var error);
        if (project == null) return Failure(error!);
        var decision = AgentToolArguments.String(arguments, "decision");
        if (string.IsNullOrWhiteSpace(decision)) return Failure("decision is required.");
        if (_uiActions.ReviewDecisionLogAsync == null)
            return Failure("Decision log review is unavailable. Open Agent Chat from the Curia window and try again.");

        var workstream = AgentToolArguments.String(arguments, "workstream");
        if (!AgentWorkstreamValidator.TryValidateWorkstream(project, workstream, out var validatedWorkstream, out error)) return Failure(error);
        var draft = await _decisionLogs.GenerateDraftAsync(
            decision,
            [],
            string.IsNullOrWhiteSpace(AgentToolArguments.String(arguments, "status")) ? "Confirmed" : AgentToolArguments.String(arguments, "status"),
            string.IsNullOrWhiteSpace(AgentToolArguments.String(arguments, "trigger")) ? "Agent chat" : AgentToolArguments.String(arguments, "trigger"),
            project,
            validatedWorkstream,
            ct: ct);
        var proposal = new FileUpdateProposal
        {
            CurrentContent = "",
            ProposedContent = draft.DraftContent,
            Summary = $"Decision log: {draft.SuggestedFileName}",
            DebugSystemPrompt = draft.DebugSystemPrompt,
            DebugUserPrompt = draft.DebugUserPrompt,
            DebugResponse = draft.DebugResponse
        };
        var refinements = new List<(string instruction, string result)>();
        var (apply, content) = await _uiActions.ReviewDecisionLogAsync(proposal, async (_, instructions) =>
        {
            var refined = await _decisionLogs.RefineAsync(draft.DebugUserPrompt, draft.DraftContent, instructions, refinements, ct);
            refinements.Add((instructions, refined));
            return refined;
        });
        if (!apply) return new AgentToolResult { Success = false, Content = "The decision log was not saved during review.", DisplaySummary = "Decision log skipped" };

        var path = await _decisionLogs.SaveDraftAsync(project, validatedWorkstream, draft, content, ct: ct);
        return new AgentToolResult { Success = true, Content = $"Saved decision log: {path}", DisplaySummary = "Decision log saved" };
    }

    private static AgentToolResult Failure(string content) => new() { Success = false, Content = content, DisplaySummary = "Decision log unavailable" };
}

public class CompleteTaskTool(TaskCommandService commands, TaskCompletionUndoStore undo) : ICuriaAgentTool
{
    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "complete_task", RiskLevel = ToolRiskLevel.Write,
        Description = "Complete one task after approval. Copy exact references from get_tasks. Undo expires after 15 minutes.",
        ParametersSchema = """{"type":"object","properties":{"task_id":{"type":"string","description":"Task id from get_tasks."},"project":{"type":"string","description":"Project display name."},"workstream":{"type":"string","description":"Workstream id or empty string."},"version":{"type":"string","description":"Row version from get_tasks."}},"required":["task_id","version"],"additionalProperties":false}"""
    };

    internal static Task<TodayQueueTask?> Resolve(TaskCommandService service, JsonObject args, CancellationToken ct)
    {
        string Arg(string key) => AgentToolArguments.String(args, key);
        var id = Arg("task_id");
        if (id == "" && Arg("task_gid") != "") return service.FindAsync(Arg("task_gid"), "", "", "", ct);
        if (Arg("project") == "" || Arg("version") == "") return Task.FromResult<TodayQueueTask?>(null);
        return service.FindAsync(id, Arg("project"), Arg("workstream"), Arg("version"), ct);
    }

    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var task = await Resolve(commands, arguments, ct);
        if (task == null) return new() { Success = false, Content = "Missing, ambiguous or changed task. Refresh with get_tasks." };
        var result = await commands.ApplyAsync(task, "complete", ct: ct);
        var message = result.Message;
        if (result.Change != null) message += " Undo token: " + undo.Create(new(task, result)).Token;
        return new() { Success = result.Success, Content = message, DisplaySummary = result.Message };
    }
}

public class ChangeTaskDueTool(TaskCommandService commands) : ICuriaAgentTool
{
    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "change_task_due", RiskLevel = ToolRiskLevel.Write,
        Description = "Change a task deadline after approval. Never use for a personal reminder or check-in.",
        ParametersSchema = """{"type":"object","properties":{"task_id":{"type":"string","description":"Task id from get_tasks."},"project":{"type":"string","description":"Project display name."},"workstream":{"type":"string","description":"Workstream id or empty string."},"version":{"type":"string","description":"Row version from get_tasks."},"due_on":{"type":"string","description":"Optional YYYY-MM-DD deadline."},"due_at":{"type":"string","description":"Optional ISO timestamp with offset."},"clear":{"type":"boolean","description":"Supply true to clear the deadline. Supply exactly one deadline or explicit clear."}},"required":["task_id","version"],"additionalProperties":false}"""
    };

    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var task = await CompleteTaskTool.Resolve(commands, arguments, ct);
        var due = AgentToolArguments.String(arguments, "due_on");
        var time = AgentToolArguments.String(arguments, "due_at");
        var clear = arguments["clear"]?.GetValue<bool>() == true;
        if (task == null || !arguments.ContainsKey("task_id") || (clear ? 1 : 0) + (due == "" ? 0 : 1) + (time == "" ? 0 : 1) != 1)
            return new() { Success = false, Content = "Check get_tasks and specify exactly one change." };
        var result = await commands.ApplyAsync(task, "change_due", due, time, ct: ct);
        return new() { Success = result.Success, Content = result.Message, DisplaySummary = result.Message };
    }
}

public record UndoItem(TodayQueueTask Task, TaskResult Result);

public class UndoTaskCompletionTool : ICuriaAgentTool
{
    private readonly TaskCommandService _todayQueue;
    private readonly TaskCompletionUndoStore _undoStore;

    public UndoTaskCompletionTool(TaskCommandService todayQueue, TaskCompletionUndoStore undoStore) => (_todayQueue, _undoStore) = (todayQueue, undoStore);

    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "undo_task_completion",
        RiskLevel = ToolRiskLevel.Write,
        Description = "Restores a task completed by complete_task, using its unexpired undo token.",
        ParametersSchema = """{"type":"object","properties":{"undo_token":{"type":"string","description":"Token returned by complete_task."}},"required":["undo_token"],"additionalProperties":false}"""
    };

    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var token = AgentToolArguments.String(arguments, "undo_token");
        if (!_undoStore.TryStartUndo(token, out var taskGid, out var error)) return Failure(error);
        try
        {
            var result = await _todayQueue.ApplyAsync(taskGid.Task, "undo", undo: taskGid.Result, ct: ct);
            var (success, message) = (result.Success, result.Message);
            if (success)
            {
                _undoStore.Consume(token);
                return new AgentToolResult { Success = true, Content = message, DisplaySummary = "Task restored" };
            }
            _undoStore.CancelUndo(token);
            return Failure(message);
        }
        catch (OperationCanceledException)
        {
            _undoStore.CancelUndo(token);
            throw;
        }
    }

    private static AgentToolResult Failure(string content) => new() { Success = false, Content = content, DisplaySummary = "Task update failed" };
}

public class TaskCompletionUndoStore
{
    private sealed record CompletionUndo(UndoItem TaskGid, DateTime ExpiresAt, bool InProgress = false);
    private readonly ConcurrentDictionary<string, CompletionUndo> _records = new(StringComparer.Ordinal);

    public (string Token, DateTime ExpiresAt) Create(UndoItem taskGid)
    {
        var now = DateTime.Now;
        foreach (var expired in _records.Where(pair => pair.Value.ExpiresAt < now))
            _records.TryRemove(expired.Key, out _);

        var token = Guid.NewGuid().ToString("N");
        var expiresAt = now.AddMinutes(15);
        _records[token] = new CompletionUndo(taskGid, expiresAt);
        return (token, expiresAt);
    }

    public bool TryStartUndo(string token, out UndoItem taskGid, out string error)
    {
        taskGid = null!;
        error = "";
        if (string.IsNullOrWhiteSpace(token) || !_records.TryGetValue(token, out var record))
        {
            error = "The undo token was not found or has already been used.";
            return false;
        }
        if (record.ExpiresAt < DateTime.Now)
        {
            _records.TryRemove(token, out _);
            error = "The undo token has expired.";
            return false;
        }
        if (record.InProgress || !_records.TryUpdate(token, record with { InProgress = true }, record))
        {
            error = "The undo token is already being used. Try again shortly.";
            return false;
        }
        taskGid = record.TaskGid;
        return true;
    }

    public void CancelUndo(string token)
    {
        if (_records.TryGetValue(token, out var record) && record.InProgress)
            _records.TryUpdate(token, record with { InProgress = false }, record);
    }

    public void Consume(string token) => _records.TryRemove(token, out _);
}

internal static class AgentWorkstreamValidator
{
    public static bool TryValidateWorkstream(ProjectInfo project, string? suppliedId, out string? workstreamId, out string error)
    {
        workstreamId = null;
        error = "";
        if (string.IsNullOrWhiteSpace(suppliedId)) return true;
        if (Path.IsPathRooted(suppliedId) || suppliedId.Contains("..", StringComparison.Ordinal)
            || suppliedId.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0
            || suppliedId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            error = "Invalid workstream id.";
            return false;
        }
        if (!project.Workstreams.Any(workstream => string.Equals(workstream.Id, suppliedId, StringComparison.Ordinal)))
        {
            error = $"Unknown workstream id for project {project.DisplayName}.";
            return false;
        }
        workstreamId = suppliedId;
        return true;
    }
}
