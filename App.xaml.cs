using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui;
using Wpf.Ui.Appearance;
using Curia.Helpers;
using Curia.Services;
using Curia.Services.Adapters;
using Curia.Services.Agent;
using Curia.Services.Agent.Tools;
using Curia.ViewModels;
using Curia.Views;
using Curia.Views.Pages;
using AppPageService = Curia.Services.PageService;
using WpfApplication = System.Windows.Application;

namespace Curia;

public partial class App : WpfApplication
{
    private const string MutexName = "Global\\Curia_SingleInstance";
    private Mutex? _mutex;
    private bool _ownsMutex;
    private IServiceProvider? _serviceProvider;
    public IServiceProvider Services => _serviceProvider ?? throw new InvalidOperationException("Services are not initialized.");

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        if (e.Args is ["--curia-mcp", var connection])
        {
            MemoryService.Serve(new ConfigService(), connection);
            Shutdown();
            return;
        }
        base.OnStartup(e);

        // 保存された表示言語を早い段階で適用する (シングルインスタンスのメッセージにも反映するため)
        var startupConfig = new ConfigService();
        var startupLocalization = new LocalizationService();
        startupLocalization.ApplyLanguage(startupConfig.LoadSettings().Language);

        // アクセントカラーを color.accentFill (#2F6BD8) に統一し、PC ごとのシステム設定に左右されないようにする
        ApplicationAccentColorManager.Apply(
            System.Windows.Media.Color.FromRgb(0x2F, 0x6B, 0xD8),
            ApplicationTheme.Dark,
            false);

        // シングルインスタンス制御
        _mutex = new Mutex(true, MutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
            System.Windows.MessageBox.Show(
                Loc.Get("Str_Main_AlreadyRunning"),
                "Curia",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
            Shutdown();
            return;
        }

        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

        // アップデーターからの再起動時はハンドシェイク引数を分離して元の起動引数を保持する
        string? handshakeEvent = null;
        string[] originalArgs;
        if (e.Args.Length >= 2 && e.Args[0] == "--update-handshake")
        {
            handshakeEvent = e.Args[1];
            originalArgs = e.Args[2..];
        }
        else
        {
            originalArgs = e.Args;
        }

        // DI コンテナ構築
        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();
        _serviceProvider.GetRequiredService<UpdateService>().ConfigureStartupArgs(originalArgs, handshakeEvent);

        // 登録済みサービスにも初期言語を適用する
        var configService = _serviceProvider.GetRequiredService<ConfigService>();
        var localizationService = _serviceProvider.GetRequiredService<LocalizationService>();
        localizationService.ApplyLanguage(configService.LoadSettings().Language);

        // MainWindow 表示
        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        // 画面外に配置してから Show() することで、DWM 初期化時のフラッシュを防ぐ。
        // OnLoaded で MoveOnScreen() が呼ばれ、画面中央に移動する。
        mainWindow.Left = -32000;
        mainWindow.Top = -32000;
        mainWindow.Show();
        var memory = _serviceProvider.GetRequiredService<MemoryService>();
        memory.Start();
        mainWindow.Activated += (_, _) => memory.Wake();

        // スケジューラ類・起動後メンテナンスは初回描画後に開始し、起動直後の IO/CPU 競合を抑える
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ContextIdle,
            new Action(StartBackgroundSchedulers));
    }

    private void StartBackgroundSchedulers()
    {
        var sp = _serviceProvider;
        if (sp == null || Dispatcher.HasShutdownStarted)
            return;

        // Standup タイマー起動
        var standup = sp.GetRequiredService<StandupGeneratorService>();
        standup.StartScheduler();

        // Silence Alert スケジューラー起動
        var silenceAlert = sp.GetRequiredService<SilenceAlertService>();
        silenceAlert.StartScheduler();

        // Asana Sync スケジュールタイマー起動
        var asanaSync = sp.GetRequiredService<AsanaSyncViewModel>();
        asanaSync.StartScheduler();

        // Proposal Inbox: 陳腐化チェック + アーカイブ整理 + スケジューラ起動
        var proposalInbox = sp.GetRequiredService<ProposalInboxService>();
        _ = proposalInbox.InitializeAsync();
        var proposalScheduler = sp.GetRequiredService<ProposalSchedulerService>();
        proposalScheduler.StartScheduler();

        // スケジュール通知タイマー起動 (TrayService は MainWindow.Show 内で初期化済み)
        var scheduleNotification = sp.GetRequiredService<ScheduleNotificationService>();
        scheduleNotification.Start();

        // 会議終了フォローアップタイマー起動
        var meetingFollowup = sp.GetRequiredService<MeetingFollowupService>();
        meetingFollowup.Start();

        // ポモドーロ古いログのアーカイブ
        var pomodoroService = sp.GetRequiredService<PomodoroService>();
        _ = pomodoroService.ArchiveOldLogsAsync();

        // 自動更新チェック
        sp.GetRequiredService<UpdateService>().Start();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Core services
        services.AddSingleton<ConfigService>();
        services.AddSingleton<LocalizationService>();
        services.AddSingleton<HotkeyService>();
        services.AddSingleton<TrayService>();
        services.AddSingleton<ScriptRunnerService>();
        services.AddSingleton<ProjectDiscoveryService>();
        services.AddSingleton<ContextCompressionLayerService>();
        services.AddSingleton<FileEncodingService>();
        services.AddSingleton<TodayQueueService>();
        services.AddSingleton<CollaborationPaths>();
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

        // Pages
        services.AddSingleton<DashboardPage>();
        services.AddSingleton<EditorPage>();
        services.AddSingleton<TimelinePage>();
        services.AddSingleton<GitReposPage>();
        services.AddSingleton<AsanaSyncPage>();
        services.AddSingleton<SetupPage>();
        services.AddSingleton<SettingsPage>();
        services.AddSingleton<AgentHubPage>();
        services.AddSingleton<WikiPage>();
        services.AddSingleton<MemoryService>();
        services.AddSingleton<MemoryCatalogService>();
        services.AddSingleton<MemoryPage>();
        services.AddSingleton<MemoryViewModel>();
        services.AddSingleton<WeeklySchedulePage>();
        services.AddSingleton<AgentChatPage>();

        // wpf-ui: IPageService for DI-based page resolution
        services.AddSingleton<IPageService, AppPageService>();
        services.AddSingleton<IContentDialogService, ContentDialogService>();

        // MainWindow
        services.AddSingleton<MainWindow>();
    }

    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        if (_serviceProvider is IDisposable disposable)
            disposable.Dispose();
        _serviceProvider = null;

        if (_ownsMutex)
        {
            try { _mutex?.ReleaseMutex(); }
            catch (ApplicationException) { /* not owned or already released */ }
            _ownsMutex = false;
        }
        _mutex?.Dispose();
        _mutex = null;

        base.OnExit(e);
    }
}
