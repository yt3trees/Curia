using System.IO;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using Curia.Models;

namespace Curia.Services.Agent.Tools;

internal static class AgentToolArguments
{
    private static readonly JsonSerializerOptions JsonDisplayOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string String(JsonObject arguments, string name) => arguments[name]?.GetValue<string>()?.Trim() ?? "";

    public static ProjectInfo? ResolveProject(IEnumerable<ProjectInfo> projects, string requested, out string? error)
    {
        error = null;
        var matches = projects.Where(p => p.Name.Equals(requested, StringComparison.OrdinalIgnoreCase)
            || p.DisplayName.Equals(requested, StringComparison.OrdinalIgnoreCase)
            || p.HiddenKey.Equals(requested, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 1) return matches[0];
        error = matches.Count == 0 ? $"Project not found: {requested}" : $"Project name is ambiguous: {requested}. Use the exact display name.";
        return null;
    }

    public static AgentToolResult JsonResult(object value, string summary) => new()
    {
        Success = true,
        Content = JsonSerializer.Serialize(value, JsonDisplayOptions),
        DisplaySummary = summary
    };
}

public class ListProjectsTool : ICuriaAgentTool
{
    private readonly ProjectDiscoveryService _discovery;
    public ListProjectsTool(ProjectDiscoveryService discovery) => _discovery = discovery;
    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "list_projects", RiskLevel = ToolRiskLevel.ReadOnly,
        Description = "Lists managed projects with tier, category, focus age, decision-log count, and git-change status.",
        ParametersSchema = """{"type":"object","properties":{},"additionalProperties":false}"""
    };
    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var projects = await _discovery.GetProjectInfoListAsync(ct: ct);
        return AgentToolArguments.JsonResult(projects.Select(p => new
        {
            p.Name, p.DisplayName, p.Tier, p.Category, p.FocusAge, p.DecisionLogCount, p.HasUncommittedChanges,
            Workstreams = p.Workstreams.Where(w => !w.IsClosed).Select(w => new { w.Id, w.Label })
        }), $"{projects.Count} projects found");
    }
}

public class GetTodayTasksTool : ICuriaAgentTool
{
    private readonly ProjectDiscoveryService _discovery;
    private readonly TodayQueueService _queue;
    public GetTodayTasksTool(ProjectDiscoveryService discovery, TodayQueueService queue) => (_discovery, _queue) = (discovery, queue);
    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "get_today_tasks", IsAdvertised = false, DeprecatedSince = "2026-07-12", RiskLevel = ToolRiskLevel.ReadOnly,
        Description = "Gets prioritized outstanding tasks. Optionally filter bucket: overdue, today, soon, or normal.",
        ParametersSchema = """{"type":"object","properties":{"bucket":{"type":"string","enum":["overdue","today","soon","normal"],"description":"Optional due bucket filter."},"limit":{"type":"integer","description":"Optional maximum number of tasks."}},"additionalProperties":false}"""
    };
    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var bucket = AgentToolArguments.String(arguments, "bucket").ToLowerInvariant();
        if (bucket is not "" and not "overdue" and not "today" and not "soon" and not "normal")
            return new AgentToolResult { Success = false, Content = "bucket must be overdue, today, soon, or normal.", DisplaySummary = "Invalid bucket" };
        var limit = arguments["limit"]?.GetValue<int?>() ?? 50;
        limit = Math.Clamp(limit, 1, 200);
        var projects = await _discovery.GetProjectInfoListAsync(ct: ct);
        var tasks = await Task.Run(() => _queue.GetAllTasksSorted(projects, limit), ct);
        if (bucket.Length > 0) tasks = tasks.Where(t => t.DueBucket == bucket).ToList();
        return AgentToolArguments.JsonResult(tasks.Select(t => new
        {
            Project = t.ProjectDisplayName, t.WorkstreamLabel, t.Title, t.ParentTitle, DueDate = t.DueDate?.ToString("yyyy-MM-dd"), t.DueBucket, t.AsanaUrl, t.IsSubtask
        }), $"{tasks.Count} tasks found");
    }
}

public class GetProjectTasksTool : ICuriaAgentTool
{
    private readonly ProjectDiscoveryService _discovery;
    private readonly AsanaTaskParser _parser;
    public GetProjectTasksTool(ProjectDiscoveryService discovery, AsanaTaskParser parser) => (_discovery, _parser) = (discovery, parser);
    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "get_project_tasks", IsAdvertised = false, DeprecatedSince = "2026-07-12", RiskLevel = ToolRiskLevel.ReadOnly,
        Description = "Gets parsed tasks from a project's tasks.md. Optional workstream and status filters are supported.",
        ParametersSchema = """{"type":"object","properties":{"project":{"type":"string","description":"Project name."},"workstream":{"type":"string","description":"Optional workstream id."},"status":{"type":"string","enum":["in_progress","not_started","completed","collaborating"],"description":"Optional task status filter."}},"required":["project"],"additionalProperties":false}"""
    };
    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var requested = AgentToolArguments.String(arguments, "project");
        if (requested.Length == 0) return new AgentToolResult { Success = false, Content = "project is required.", DisplaySummary = "Project required" };
        var projects = await _discovery.GetProjectInfoListAsync(ct: ct);
        var project = AgentToolArguments.ResolveProject(projects, requested, out var error);
        if (project == null) return new AgentToolResult { Success = false, Content = error!, DisplaySummary = "Project not found" };

        var workstream = AgentToolArguments.String(arguments, "workstream");
        var status = AgentToolArguments.String(arguments, "status").ToLowerInvariant();
        var paths = new List<(string label, string path)>();
        if (workstream.Length == 0) paths.Add(("", Path.Combine(project.AiContextPath, "obsidian_notes", "tasks.md")));
        foreach (var ws in project.Workstreams.Where(w => !w.IsClosed && (workstream.Length == 0 || w.Id.Equals(workstream, StringComparison.OrdinalIgnoreCase))))
            paths.Add((ws.Id, Path.Combine(project.AiContextPath, "obsidian_notes", "workstreams", ws.Id, "tasks.md")));
        if (workstream.Length > 0 && paths.Count == 0)
            return new AgentToolResult { Success = false, Content = $"Workstream not found: {workstream}", DisplaySummary = "Workstream not found" };

        var all = new List<object>();
        foreach (var (label, path) in paths.Where(p => File.Exists(p.path)))
        {
            ct.ThrowIfCancellationRequested();
            var parsed = _parser.ParseFile(path);
            Add(parsed.InProgress, "in_progress"); Add(parsed.NotStarted, "not_started"); Add(parsed.Completed, "completed"); Add(parsed.Collaborating, "collaborating");
            void Add(IEnumerable<ParsedAsanaTask> tasks, string taskStatus)
            {
                if (status.Length > 0 && status != taskStatus) return;
                all.AddRange(tasks.Select(t => (object)new { Workstream = label, Status = taskStatus, t.Title, t.ParentTitle, t.Priority, t.DueDate, t.Description, t.Id }));
            }
        }
        return AgentToolArguments.JsonResult(all, $"{all.Count} tasks found in {project.DisplayName}");
    }
}

public class SearchDecisionLogsTool : ICuriaAgentTool
{
    private readonly ProjectDiscoveryService _discovery;
    private readonly DecisionLogService _decisionLogs;
    public SearchDecisionLogsTool(ProjectDiscoveryService discovery, DecisionLogService decisionLogs) => (_discovery, _decisionLogs) = (discovery, decisionLogs);
    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "search_decision_logs", IsAdvertised = false, DeprecatedSince = "2026-07-12", RiskLevel = ToolRiskLevel.ReadOnly,
        Description = "Searches decision logs by keyword, optionally restricted to one project.",
        ParametersSchema = """{"type":"object","properties":{"query":{"type":"string","description":"Search keywords."},"project":{"type":"string","description":"Optional project name."}},"required":["query"],"additionalProperties":false}"""
    };
    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var query = AgentToolArguments.String(arguments, "query");
        if (query.Length == 0) return new AgentToolResult { Success = false, Content = "query is required.", DisplaySummary = "Query required" };
        var projects = await _discovery.GetProjectInfoListAsync(ct: ct);
        var requested = AgentToolArguments.String(arguments, "project");
        if (requested.Length > 0)
        {
            var project = AgentToolArguments.ResolveProject(projects, requested, out var error);
            if (project == null) return new AgentToolResult { Success = false, Content = error!, DisplaySummary = "Project not found" };
            projects = [project];
        }
        var results = new List<object>();
        foreach (var project in projects)
        {
            ct.ThrowIfCancellationRequested();
            var logs = await _decisionLogs.GetDecisionLogsAsync(project.AiContextContentPath);
            results.AddRange(logs.Where(item => Matches(item, query)).Select(item => (object)new
            {
                Project = project.DisplayName, item.Title, item.Date, item.Status, item.Trigger, item.ChosenSummary, item.WhySummary, item.FilePath
            }));
        }
        return AgentToolArguments.JsonResult(results, $"{results.Count} decision logs found");
    }
    private static bool Matches(DecisionLogItem item, string query) => new[] { item.Title, item.Trigger, item.ChosenSummary, item.WhySummary }
        .Any(value => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);
}

public class AskKnowledgeBaseTool : ICuriaAgentTool
{
    private readonly CuriaQueryService _query;
    public AskKnowledgeBaseTool(CuriaQueryService query) => _query = query;
    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "ask_knowledge_base", IsAdvertised = false, DeprecatedSince = "2026-07-12", RiskLevel = ToolRiskLevel.ReadOnly,
        Description = "Answers open-ended questions from indexed project knowledge, with source citations.",
        ParametersSchema = """{"type":"object","properties":{"question":{"type":"string","description":"Question to answer."}},"required":["question"],"additionalProperties":false}"""
    };
    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var question = AgentToolArguments.String(arguments, "question");
        if (question.Length == 0) return new AgentToolResult { Success = false, Content = "question is required.", DisplaySummary = "Question required" };
        var answer = await _query.AskAsync(question, null, null, ct);
        return AgentToolArguments.JsonResult(new
        {
            answer.AnswerText,
            Citations = answer.Citations.Select(c => new { c.Path, Source = c.SourceType.ToString(), c.ProjectId, c.LineHint, c.Excerpt })
        }, answer.Citations.Count == 0 ? "Knowledge-base answer" : $"Knowledge-base answer with {answer.Citations.Count} citations");
    }
}

public class GetTasksTool : ICuriaAgentTool
{
    private readonly ProjectDiscoveryService _discovery;
    private readonly TodayQueueService _queue;
    private readonly AsanaTaskParser _parser;

    public GetTasksTool(ProjectDiscoveryService discovery, TodayQueueService queue, AsanaTaskParser parser)
        => (_discovery, _queue, _parser) = (discovery, queue, parser);

    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "get_tasks", RiskLevel = ToolRiskLevel.ReadOnly,
        Description = "Gets task references from the prioritized today queue or a project's tasks.md.",
        ParametersSchema = """{"type":"object","properties":{"scope":{"type":"string","enum":["today_queue","project"],"description":"Task scope."},"project":{"type":"string","description":"Optional project name; required when scope is project."},"workstream":{"type":"string","description":"Optional workstream id."},"status":{"type":"string","enum":["in_progress","not_started","completed","collaborating"],"description":"Optional task status filter."},"due_bucket":{"type":"string","enum":["overdue","today","soon","normal"],"description":"Optional due bucket filter."},"limit":{"type":"integer","description":"Optional maximum number of tasks."}},"required":["scope"],"additionalProperties":false}"""
    };

    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var scope = AgentToolArguments.String(arguments, "scope").ToLowerInvariant();
        var limit = Math.Clamp(arguments["limit"]?.GetValue<int?>() ?? 50, 1, 200);
        var projects = await _discovery.GetProjectInfoListAsync(ct: ct);
        if (scope == "today_queue")
        {
            var bucket = AgentToolArguments.String(arguments, "due_bucket").ToLowerInvariant();
            var tasks = await Task.Run(() => _queue.GetAllTasksSorted(projects, limit), ct);
            if (bucket.Length > 0) tasks = tasks.Where(task => task.DueBucket == bucket).ToList();
            var references = tasks.Select(task => new AgentTaskReference
            {
                TaskId = task.Row.Id, Source = task.Row.Source, Version = task.Row.Version,
                Priority = task.Row.Priority, DueAt = task.Row.DueAt,
                Project = task.ProjectDisplayName, Workstream = task.WorkstreamId ?? "", Status = "not_started",
                Title = task.Title, ParentTitle = task.ParentTitle, Due = task.Row.Due,
                DueBucket = task.DueBucket, CanComplete = task.CanComplete
            });
            return AgentToolArguments.JsonResult(references, $"{tasks.Count} task references found");
        }
        if (scope != "project") return new AgentToolResult { Success = false, Code = "invalid_scope", Content = "scope must be today_queue or project.", DisplaySummary = "Invalid scope" };

        var project = AgentToolArguments.ResolveProject(projects, AgentToolArguments.String(arguments, "project"), out var error);
        if (project == null) return new AgentToolResult { Success = false, Code = "project_not_found", Content = error!, DisplaySummary = "Project not found" };
        var requestedWorkstream = AgentToolArguments.String(arguments, "workstream");
        var requestedStatus = AgentToolArguments.String(arguments, "status").ToLowerInvariant();
        var paths = new List<(string Workstream, string Path)>();
        if (requestedWorkstream.Length == 0) paths.Add(("", Path.Combine(project.AiContextPath, "obsidian_notes", "tasks.md")));
        paths.AddRange(project.Workstreams.Where(item => !item.IsClosed && (requestedWorkstream.Length == 0 || item.Id.Equals(requestedWorkstream, StringComparison.OrdinalIgnoreCase)))
            .Select(item => (item.Id, Path.Combine(project.AiContextPath, "obsidian_notes", "workstreams", item.Id, "tasks.md"))));
        var results = new List<AgentTaskReference>();
        foreach (var (workstream, path) in paths.Where(item => File.Exists(item.Path)))
        {
            var parsed = _parser.ParseFile(path);
            Add(parsed.InProgress, "in_progress"); Add(parsed.NotStarted, "not_started"); Add(parsed.Completed, "completed"); Add(parsed.Collaborating, "collaborating");
            void Add(IEnumerable<ParsedAsanaTask> tasks, string status)
            {
                if (requestedStatus.Length > 0 && requestedStatus != status) return;
                results.AddRange(tasks.Select(task => new AgentTaskReference
                {
                    TaskId = task.Id ?? "", Source = TaskRow.Parse(task.RawLine).Source, Project = project.DisplayName,
                    Version = TaskRow.Parse(task.RawLine).Version, Priority = task.Priority, DueAt = TaskRow.Parse(task.RawLine).DueAt,
                    Workstream = workstream, Status = status, Title = task.Title, ParentTitle = task.ParentTitle,
                    Due = task.DueDate, CanComplete = status == "not_started" && !string.IsNullOrWhiteSpace(task.Id) && !task.RawLine.Contains("[Other]")
                }));
            }
        }
        return AgentToolArguments.JsonResult(results.Take(limit), $"{results.Count} task references found in {project.DisplayName}");
    }
}

public class SearchKnowledgeTool : ICuriaAgentTool
{
    private readonly CuriaQueryService _query;
    public SearchKnowledgeTool(CuriaQueryService query) => _query = query;
    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "search_knowledge", RiskLevel = ToolRiskLevel.ReadOnly,
        Description = "Searches primary project knowledge and returns source citations without generating an LLM answer.",
        ParametersSchema = """{"type":"object","properties":{"query":{"type":"string","description":"Search text."},"source_types":{"type":"array","items":{"type":"string","enum":["decision","wiki","task","focus","notes"]},"description":"Optional source type filters."},"project":{"type":"string","description":"Optional project name."},"limit":{"type":"integer","description":"Optional maximum number of results."},"include_content":{"type":"boolean","description":"Whether to include source content."}},"required":["query"],"additionalProperties":false}"""
    };

    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var query = AgentToolArguments.String(arguments, "query");
        if (query.Length == 0) return new AgentToolResult { Success = false, Code = "query_required", Content = "query is required.", DisplaySummary = "Query required" };
        var names = arguments["source_types"] is JsonArray supplied ? supplied.Select(value => value?.GetValue<string>() ?? "") : [];
        var map = new Dictionary<string, CuriaSourceType>(StringComparer.OrdinalIgnoreCase)
        {
            ["decision"] = CuriaSourceType.DecisionLog, ["wiki"] = CuriaSourceType.Wiki, ["task"] = CuriaSourceType.Tasks,
            ["focus"] = CuriaSourceType.FocusHistory, ["notes"] = CuriaSourceType.ObsidianNotes
        };
        if (names.Any(name => !map.ContainsKey(name))) return new AgentToolResult { Success = false, Code = "invalid_source_type", Content = "source_types must contain decision, wiki, task, focus, or notes.", DisplaySummary = "Invalid source type" };
        var matches = await _query.SearchSourcesAsync(query, names.Any() ? new CuriaQueryOptions { SourceTypes = names.Select(name => map[name]).ToList() } : null,
            AgentToolArguments.String(arguments, "project"), arguments["limit"]?.GetValue<int?>() ?? 20,
            arguments["include_content"]?.GetValue<bool?>() ?? false, ct);
        return AgentToolArguments.JsonResult(matches, $"{matches.Count} knowledge sources found");
    }
}
