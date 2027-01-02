using Curia.Services;
using Curia.Services.Adapters;
using Curia.Services.Agent;
using Curia.Services.Agent.Tools;
using Curia.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Curia.Platform;

/// <summary>Windows 版と Mac 版で共通の DI 登録。画面側は、このほかに Tray / Hotkey / Localization とページを登録する。</summary>
public static class CoreServiceRegistration
{
    public static IServiceCollection AddCuriaCore(this IServiceCollection services)
    {
        // Core services
        services.AddSingleton<ConfigService>();
        services.AddSingleton<ScriptRunnerService>();
        services.AddSingleton<ProjectDiscoveryService>();
        services.AddSingleton<ContextCompressionLayerService>();
        services.AddSingleton<FileEncodingService>();
        services.AddSingleton<TodayQueueService>();
        services.AddSingleton<CollaborationPaths>();
        services.AddSingleton<TaskBriefService>();
        services.AddSingleton<TaskClaimService>();
        services.AddSingleton<TaskCommandService>();
        services.AddSingleton<ICuriaAgentTool, ChangeTaskDueTool>();
        services.AddSingleton<StandupGeneratorService>();
        services.AddSingleton<AsanaSyncService>();
        services.AddSingleton<TeamTaskParser>();
        services.AddSingleton<LlmClientService>();
        services.AddSingleton<AsanaTaskParser>();
        services.AddSingleton<FocusUpdateService>();
        services.AddSingleton<FocusSignalCollectorService>();
        services.AddSingleton<ProposalInboxService>();
        services.AddSingleton<ProposalSchedulerService>();
        services.AddSingleton<DecisionLogGeneratorService>();
        services.AddSingleton<DecisionLogService>();
        services.AddSingleton<CaptureService>();
        services.AddSingleton<MeetingNotesService>();
        services.AddSingleton<StateSnapshotService>();
        services.AddSingleton<SharedPinService>();
        services.AddSingleton<AgentHubService>();
        services.AddSingleton<AgentDeploymentService>();
        services.AddSingleton<WikiService>();
        services.AddSingleton<WikiIngestService>();
        services.AddSingleton<WikiQueryService>();
        services.AddSingleton<WikiLintService>();

        // Curia cross-project query
        services.AddSingleton<ICuriaSourceAdapter, DecisionLogSourceAdapter>();
        services.AddSingleton<ICuriaSourceAdapter, FocusHistorySourceAdapter>();
        services.AddSingleton<ICuriaSourceAdapter, ObsidianNotesSourceAdapter>();
        services.AddSingleton<ICuriaSourceAdapter, TasksSourceAdapter>();
        services.AddSingleton<ICuriaSourceAdapter, WikiSourceAdapter>();
        services.AddSingleton<CuriaQueryService>();
        services.AddSingleton<ScheduleService>();
        services.AddSingleton<ScheduleNotificationService>();
        services.AddSingleton<SilenceAlertService>();
        services.AddSingleton<OutlookCalendarService>();
        services.AddSingleton<IcsCalendarService>();
        services.AddSingleton<MeetingFollowupService>();
        services.AddSingleton<PomodoroService>();
        services.AddSingleton<AgentCompatibilityService>();
        services.AddSingleton<AgentChatHistoryService>();
        services.AddSingleton<AgentPathGuard>();
        services.AddSingleton<AgentUiActions>();
        services.AddSingleton<AgentToolUsageLogService>();
        services.AddSingleton<TaskCompletionUndoStore>();
        services.AddSingleton<ToastService>();
        services.AddSingleton<UpdateClient>();
        services.AddSingleton<UpdateService>();
        services.AddSingleton<ICuriaAgentTool, ListProjectsTool>();
        services.AddSingleton<ICuriaAgentTool, GetTodayTasksTool>();
        services.AddSingleton<ICuriaAgentTool, GetProjectTasksTool>();
        services.AddSingleton<ICuriaAgentTool, GetTasksTool>();
        services.AddSingleton<ICuriaAgentTool, SearchDecisionLogsTool>();
        services.AddSingleton<ICuriaAgentTool, AskKnowledgeBaseTool>();
        services.AddSingleton<ICuriaAgentTool, SearchKnowledgeTool>();
        services.AddSingleton<ICuriaAgentTool, ReadFileTool>();
        services.AddSingleton<ICuriaAgentTool, GetScheduleTool>();
        services.AddSingleton<ICuriaAgentTool, GetTeamTasksTool>();
        services.AddSingleton<ICuriaAgentTool, SearchWikiTool>();
        services.AddSingleton<ICuriaAgentTool, GetStateSnapshotTool>();
        services.AddSingleton<ICuriaAgentTool, GetProjectContextTool>();
        services.AddSingleton<ICuriaAgentTool, ReadCurrentFocusTool>();
        services.AddSingleton<ICuriaAgentTool, ReadProjectSummaryTool>();
        services.AddSingleton<ICuriaAgentTool, GetOpenIssuesTool>();
        services.AddSingleton<ICuriaAgentTool, CreateTaskTool>();
        services.AddSingleton<ICuriaAgentTool, CaptureNoteTool>();
        services.AddSingleton<ICuriaAgentTool, AppendToFileTool>();
        services.AddSingleton<ICuriaAgentTool, SyncAsanaTool>();
        services.AddSingleton<ICuriaAgentTool, UpdateCurrentFocusTool>();
        services.AddSingleton<ICuriaAgentTool, AppendDecisionLogTool>();
        services.AddSingleton<ICuriaAgentTool, CompleteTaskTool>();
        services.AddSingleton<ICuriaAgentTool, UndoTaskCompletionTool>();
        services.AddSingleton<ICuriaAgentTool, OpenInEditorTool>();
        services.AddSingleton<ICuriaAgentTool, NavigateToPageTool>();
        services.AddSingleton<AgentToolRegistry>();
        services.AddSingleton<AgentOrchestratorService>();

        // ViewModels
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<EditorViewModel>();
        services.AddSingleton<TimelineViewModel>();
        services.AddSingleton<GitReposViewModel>();
        services.AddSingleton<AsanaSyncViewModel>();
        services.AddSingleton<SetupViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<CommandPaletteViewModel>();
        services.AddSingleton<PomodoroViewModel>();
        services.AddSingleton<AgentHubViewModel>();
        services.AddSingleton<WikiViewModel>();
        services.AddSingleton<WeeklyScheduleViewModel>();
        services.AddSingleton<AgentChatViewModel>();
        services.AddSingleton<MemoryService>();
        services.AddSingleton<MemoryCatalogService>();
        services.AddSingleton<McpGlobalSetupService>();
        services.AddSingleton<MemoryViewModel>();
        services.AddSingleton<TasksViewModel>();
        return services;
    }
}
