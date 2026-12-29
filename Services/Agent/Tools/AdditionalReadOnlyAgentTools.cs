using System.IO;
using System.Text.Json.Nodes;
using Curia.Models;

namespace Curia.Services.Agent.Tools;

public class GetScheduleTool : ICuriaAgentTool
{
    private readonly ScheduleService _schedule;
    public GetScheduleTool(ScheduleService schedule) => _schedule = schedule;
    public AgentToolDescriptor Descriptor { get; } = new() { Name = "get_schedule", RiskLevel = ToolRiskLevel.ReadOnly, Description = "Gets scheduled blocks for today or the current week.", ParametersSchema = """{"type":"object","properties":{"range":{"type":"string","enum":["today","week"],"description":"Optional range (default today)."}},"additionalProperties":false}""" };
    public Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var range = AgentToolArguments.String(arguments, "range").ToLowerInvariant();
        if (range is not "" and not "today" and not "week") return Task.FromResult(new AgentToolResult { Success = false, Content = "range must be today or week.", DisplaySummary = "Invalid range" });
        var monday = DateTime.Today.AddDays(-((7 + (int)DateTime.Today.DayOfWeek - (int)DayOfWeek.Monday) % 7));
        var blocks = _schedule.GetBlocksForWeek(monday).Where(b => range == "week" || (b.Kind == ScheduleBlockKind.Timed ? b.StartAt?.Date == DateTime.Today : b.StartDate <= DateTime.Today && b.EndDate >= DateTime.Today));
        return Task.FromResult(AgentToolArguments.JsonResult(blocks.Select(b => new { b.TitleSnapshot, b.ProjectShortName, b.Kind, b.StartAt, b.StartDate, b.EndDate, b.Note }), $"{blocks.Count()} schedule blocks found"));
    }
}

public class GetTeamTasksTool : ICuriaAgentTool
{
    private readonly TeamTaskParser _parser; private readonly ConfigService _config;
    public GetTeamTasksTool(TeamTaskParser parser, ConfigService config) => (_parser, _config) = (parser, config);
    public AgentToolDescriptor Descriptor { get; } = new() { Name = "get_team_tasks", RiskLevel = ToolRiskLevel.ReadOnly, Description = "Gets team member tasks from team-tasks.md.", ParametersSchema = """{"type":"object","properties":{},"additionalProperties":false}""" };
    public Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var path = Path.Combine(_config.LoadSettings().ObsidianVaultRoot, "team-tasks.md");
        var (members, lastSync) = _parser.Parse(path);
        return Task.FromResult(AgentToolArguments.JsonResult(new { LastSync = lastSync, Members = members }, $"{members.Count} team members found"));
    }
}

public class SearchWikiTool : ICuriaAgentTool
{
    private readonly WikiService _wiki; private readonly ConfigService _config;
    public SearchWikiTool(WikiService wiki, ConfigService config) => (_wiki, _config) = (wiki, config);
    public AgentToolDescriptor Descriptor { get; } = new() { Name = "search_wiki", IsAdvertised = false, DeprecatedSince = "2026-07-12", RiskLevel = ToolRiskLevel.ReadOnly, Description = "Searches titles and content of the managed wiki.", ParametersSchema = """{"type":"object","properties":{"query":{"type":"string","description":"Search text."},"limit":{"type":"integer","description":"Optional maximum number of results."}},"required":["query"],"additionalProperties":false}""" };
    public Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var query = AgentToolArguments.String(arguments, "query");
        if (query.Length == 0) return Task.FromResult(new AgentToolResult { Success = false, Content = "query is required.", DisplaySummary = "Query required" });
        var root = Path.Combine(_config.LoadSettings().ObsidianVaultRoot, "wiki");
        var limit = Math.Clamp(arguments["limit"]?.GetValue<int?>() ?? 20, 1, 100);
        var pages = _wiki.GetAllPages(root).Where(p => p.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || (p.Content?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)).Take(limit);
        return Task.FromResult(AgentToolArguments.JsonResult(pages.Select(p => new { p.Title, p.RelativePath, p.Category, p.LastModified, p.Content }), $"{pages.Count()} wiki pages found"));
    }
}

public class GetStateSnapshotTool : ICuriaAgentTool
{
    private readonly ProjectDiscoveryService _discovery; private readonly StateSnapshotService _snapshot;
    public GetStateSnapshotTool(ProjectDiscoveryService discovery, StateSnapshotService snapshot) => (_discovery, _snapshot) = (discovery, snapshot);
    public AgentToolDescriptor Descriptor { get; } = new() { Name = "get_state_snapshot", IsAdvertised = false, DeprecatedSince = "2026-07-12", RiskLevel = ToolRiskLevel.ReadOnly, Description = "Gets a complete current project and task state snapshot.", ParametersSchema = """{"type":"object","properties":{},"additionalProperties":false}""" };
    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct) => AgentToolArguments.JsonResult(await _snapshot.BuildAsync(await _discovery.GetProjectInfoListAsync(ct: ct), ct), "State snapshot created");
}

public abstract class ProjectFileToolBase : ICuriaAgentTool
{
    protected readonly ProjectDiscoveryService Discovery; protected readonly FileEncodingService Files;
    protected ProjectFileToolBase(ProjectDiscoveryService discovery, FileEncodingService files) => (Discovery, Files) = (discovery, files);
    public abstract AgentToolDescriptor Descriptor { get; }
    protected abstract string? Resolve(ProjectInfo project);
    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var project = AgentToolArguments.ResolveProject(await Discovery.GetProjectInfoListAsync(ct: ct), AgentToolArguments.String(arguments, "project"), out var error);
        if (project == null) return new AgentToolResult { Success = false, Content = error!, DisplaySummary = "Project not found" };
        var path = Resolve(project);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return new AgentToolResult { Success = false, Content = "Requested file was not found.", DisplaySummary = "File not found" };
        var (content, _) = await Files.ReadFileAsync(path, ct);
        return AgentToolArguments.JsonResult(new { Project = project.DisplayName, Path = path, Content = content }, "File read");
    }
}

public class GetProjectContextTool : ICuriaAgentTool
{
    private static readonly string[] DefaultSections = ["resume", "focus", "summary", "open_issues"];
    private readonly ProjectDiscoveryService _discovery;
    private readonly FileEncodingService _files;

    private readonly MemoryService _memory;
    private readonly CollaborationPaths _paths;
    public GetProjectContextTool(ProjectDiscoveryService discovery, FileEncodingService files, MemoryService memory, CollaborationPaths paths)
        => (_discovery, _files, _memory, _paths) = (discovery, files, memory, paths);

    public AgentToolDescriptor Descriptor { get; } = new()
    {
        Name = "get_project_context",
        RiskLevel = ToolRiskLevel.ReadOnly,
        Description = "Read resume first for task status. Treat dated focus, summary and open_issues as background.",
        ParametersSchema = """{"type":"object","properties":{"project":{"type":"string","description":"Project name."},"workstream":{"type":"string","description":"Optional exact workstream id."},"sections":{"type":"array","items":{"type":"string","enum":["resume","focus","summary","open_issues"]},"description":"Optional sections to read; defaults to all."}},"required":["project"],"additionalProperties":false}"""
    };

    public async Task<AgentToolResult> ExecuteAsync(JsonObject arguments, CancellationToken ct)
    {
        var project = AgentToolArguments.ResolveProject(await _discovery.GetProjectInfoListAsync(ct: ct), AgentToolArguments.String(arguments, "project"), out var error);
        if (project == null) return new AgentToolResult { Success = false, Content = error!, DisplaySummary = "Project not found" };

        var sections = arguments["sections"] is JsonArray suppliedSections
            ? suppliedSections.Select(value => value?.GetValue<string>() ?? "").ToArray()
            : DefaultSections;
        if (sections.Length == 0 || sections.Any(section => !DefaultSections.Contains(section, StringComparer.OrdinalIgnoreCase)))
            return new AgentToolResult { Success = false, Content = "sections must contain one or more of: resume, focus, summary, open_issues.", DisplaySummary = "Invalid sections" };

        var ws = AgentToolArguments.String(arguments, "workstream");
        if (!AgentWorkstreamValidator.TryValidateWorkstream(project, ws, out _, out var why))
            return new AgentToolResult { Success = false, Content = why };
        var root = _paths.Resolve(project, ws, false);
        var documents = new JsonObject();
        var connected = false;
        foreach (var section in sections.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (section.Equals("resume", StringComparison.OrdinalIgnoreCase))
            {
                var snapshot = await Task.Run(() => _memory.Refresh(project, ws), ct);
                connected = snapshot.Options.Enabled;
                documents[section] = new JsonObject { ["found"] = snapshot.Options.Enabled, ["content"] = snapshot.Resume };
                continue;
            }
            if (connected && arguments["sections"] == null) break;
            var path = section.ToLowerInvariant() switch
            {
                "focus" => CollaborationPaths.Child(root, "current_focus.md"),
                "summary" => CollaborationPaths.Child(root, "project_summary.md"),
                "open_issues" => CollaborationPaths.Child(root, "open_issues.md"),
                _ => null
            };
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                documents[section] = new JsonObject { ["found"] = false };
                continue;
            }

            var (content, _) = await _files.ReadFileAsync(path, ct);
            documents[section] = new JsonObject { ["found"] = true, ["path"] = path, ["modified"] = File.GetLastWriteTimeUtc(path), ["content"] = content };
        }

        return AgentToolArguments.JsonResult(new { Project = project.DisplayName, Sections = documents }, "Project context read");
    }
}

public class ReadCurrentFocusTool : ProjectFileToolBase
{
    public ReadCurrentFocusTool(ProjectDiscoveryService discovery, FileEncodingService files) : base(discovery, files) { }
    public override AgentToolDescriptor Descriptor { get; } = new() { Name = "read_current_focus", IsAdvertised = false, DeprecatedSince = "2026-07-12", RiskLevel = ToolRiskLevel.ReadOnly, Description = "Reads a project's current_focus.md.", ParametersSchema = """{"type":"object","properties":{"project":{"type":"string","description":"Project name."}},"required":["project"],"additionalProperties":false}""" };
    protected override string? Resolve(ProjectInfo project) => project.FocusFile;
}
public class ReadProjectSummaryTool : ProjectFileToolBase
{
    public ReadProjectSummaryTool(ProjectDiscoveryService discovery, FileEncodingService files) : base(discovery, files) { }
    public override AgentToolDescriptor Descriptor { get; } = new() { Name = "read_project_summary", IsAdvertised = false, DeprecatedSince = "2026-07-12", RiskLevel = ToolRiskLevel.ReadOnly, Description = "Reads a project's project_summary.md.", ParametersSchema = """{"type":"object","properties":{"project":{"type":"string","description":"Project name."}},"required":["project"],"additionalProperties":false}""" };
    protected override string? Resolve(ProjectInfo project) => project.SummaryFile;
}
public class GetOpenIssuesTool : ProjectFileToolBase
{
    public GetOpenIssuesTool(ProjectDiscoveryService discovery, FileEncodingService files) : base(discovery, files) { }
    public override AgentToolDescriptor Descriptor { get; } = new() { Name = "get_open_issues", IsAdvertised = false, DeprecatedSince = "2026-07-12", RiskLevel = ToolRiskLevel.ReadOnly, Description = "Reads a project's open_issues.md.", ParametersSchema = """{"type":"object","properties":{"project":{"type":"string","description":"Project name."}},"required":["project"],"additionalProperties":false}""" };
    protected override string? Resolve(ProjectInfo project) => Path.Combine(project.AiContextContentPath, "open_issues.md");
}
