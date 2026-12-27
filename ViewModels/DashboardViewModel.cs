using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;

namespace Curia.ViewModels;

// アクティビティバーの1日分
public class ActivityDay
{
    public bool IsActive { get; init; }
}

// Workstream カード行のモデル
public class WorkstreamCardItem
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string? FocusFile { get; set; }
    public string FocusFreshness { get; set; } = "missing";
    public string FocusAgeText { get; set; } = "-";
    public bool IsFocusOld { get; set; }
    public int DecisionLogCount { get; set; }
    public string DecisionText => DecisionLogCount switch
    {
        0 => "No decisions",
        1 => "1 decision",
        _ => $"{DecisionLogCount} decisions",
    };
    public bool IsClosed { get; set; }
    public bool HasTeamView { get; set; }
    public Models.TeamViewConfig? WorkstreamTeamView { get; set; }
}

/// <summary>完了 1 回分の記録。Undo はこれだけを見て戻す。</summary>
public sealed class TaskCompletion(TodayQueueTask task, TaskFileChange? change)
{
    public TodayQueueTask Task { get; } = task;
    public TaskFileChange? Change { get; } = change;

    // Asana は戻せたがファイルで失敗したとき、やり直しで Asana を二度呼ばないための印
    public bool IsAsanaReopened { get; set; }
}

public sealed record CompletionResult(bool Success, string Message, TaskCompletion? Completion);

public sealed record UndoResult(bool Success, string Message, bool CanRetry);

// プロジェクトカードのViewModel
public partial class ProjectCardViewModel : ObservableObject
{
    [ObservableProperty]
    private bool isHidden;

    [ObservableProperty]
    private bool isAutoUpdatingFocus;

    public ProjectInfo Info { get; private set; }

    public string DisplayName => Info.DisplayName;
    public string Tier => Info.Tier;
    public string Category => Info.Category;
    public int? FocusAge => Info.FocusAge;
    public int? SummaryAge => Info.SummaryAge;
    public string? FocusFile => Info.FocusFile;
    public string? SummaryFile => Info.SummaryFile;
    public string JunctionShared => Info.JunctionShared;
    public string JunctionObsidian => Info.JunctionObsidian;
    public string JunctionContext => Info.JunctionContext;
    public int DecisionLogCount => Info.DecisionLogCount;
    public bool HasUncommittedChanges => Info.HasUncommittedChanges;
    public int UncommittedRepoCount => Info.UncommittedRepoPaths.Count;
    public string UncommittedText => $"{UncommittedRepoCount} uncommitted";
    public string UncommittedChangesTooltip => HasUncommittedChanges
        ? $"Uncommitted changes detected:\n{string.Join("\n", Info.UncommittedRepoPaths.Select(p => $"- {p}"))}"
        : "No uncommitted changes.";
    public IReadOnlyList<ActivityDay> ActivityDays { get; private set; }

    public string FocusAgeText => FocusAge.HasValue ? $"{FocusAge}d" : "-";
    public string SummaryAgeText => SummaryAge.HasValue ? $"{SummaryAge}d" : "-";

    // ---- 一覧の 2 行目と「Needs attention」 ----

    public const int OldFocusDays = 15;
    public bool IsFocusOld => FocusAge >= OldFocusDays;

    private IReadOnlyList<string> BrokenLinks
    {
        get
        {
            var broken = new List<string>();
            if (JunctionShared == "Broken") broken.Add("Shared folder link broken");
            if (JunctionObsidian == "Broken") broken.Add("Obsidian link broken");
            if (JunctionContext == "Broken") broken.Add("Context link broken");
            return broken;
        }
    }

    public bool HasBrokenLink => BrokenLinks.Count > 0;
    public bool NeedsAttention => HasBrokenLink || HasUncommittedChanges || IsFocusOld;

    // "link" | "uncommitted" | "none"。重い方だけを 2 行目に出す
    public string IssueKind => HasBrokenLink ? "link" : HasUncommittedChanges ? "uncommitted" : "none";

    public string SubText => IssueKind switch
    {
        "link" => BrokenLinks[0],
        "uncommitted" => UncommittedText,
        _ => string.Join(" · ", new[]
        {
            Tier == "mini" ? "Mini" : "",
            Category == "domain" ? "Domain" : "",
            DecisionText,
        }.Where(s => s.Length > 0)),
    };

    public string DecisionText => DecisionLogCount switch
    {
        0 => "No decisions",
        1 => "1 decision",
        _ => $"{DecisionLogCount} decisions",
    };

    public string SubToolTip => IssueKind == "none"
        ? "View decisions"
        : string.Join("\n", BrokenLinks
            .Append(HasUncommittedChanges ? UncommittedChangesTooltip : "")
            .Append(DecisionText)
            .Where(s => s.Length > 0));

    public string FocusName => FocusAge.HasValue
        ? $"{Info.Name}, focus updated {FocusAge} days ago. Open current_focus.md"
        : $"{Info.Name}, no focus file";
    public string SummaryName => SummaryAge.HasValue
        ? $"{Info.Name}, summary updated {SummaryAge} days ago. Open project_summary.md"
        : $"{Info.Name}, no summary file";
    public string ActivityName => $"{Info.Name}, active on {ActivityDays.Count(d => d.IsActive)} of the last 30 days. Open Timeline";
    public string ClosedWorkstreamsLabel => ShowClosedWorkstreams
        ? "Hide closed"
        : $"Show closed ({_allWorkstreams.Count(w => w.IsClosed)})";

    // "fresh" | "ok" | "aging" | "stale" | "missing"
    public string FocusFreshness => GetFreshness(FocusAge);
    public string SummaryFreshness => GetFreshness(SummaryAge);
    // FocusAge がある (current_focus.md が存在する) 前提で、fresh/ok (7日以内) を超えたら対象。
    // 30日超で FocusFreshness が "missing" になるケースも含める。ファイル自体が無い場合は FocusAge が null なので対象外。
    public bool IsFocusStale => FocusAge.HasValue && FocusAge.Value > 7;

    // ---- Workstream ----
    public ObservableCollection<WorkstreamCardItem> Workstreams { get; } = [];
    private List<WorkstreamCardItem> _allWorkstreams = [];
    public bool HasWorkstreams => _allWorkstreams.Count > 0;
    public bool HasClosedWorkstreams => _allWorkstreams.Any(w => w.IsClosed);
    public int ActiveWorkstreamCount => _allWorkstreams.Count(w => !w.IsClosed);

    public bool HasTeamView { get; private set; }
    public string TeamTasksFilePath { get; private set; }

    [ObservableProperty]
    private bool isWorkstreamExpanded = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClosedWorkstreamsLabel))]
    private bool showClosedWorkstreams = false;

    partial void OnShowClosedWorkstreamsChanged(bool value) => RebuildVisibleWorkstreams();

    private void RebuildVisibleWorkstreams()
    {
        Workstreams.Clear();
        var src = ShowClosedWorkstreams ? _allWorkstreams : _allWorkstreams.Where(w => !w.IsClosed);
        foreach (var w in src) Workstreams.Add(w);
    }

    public ProjectCardViewModel(
        ProjectInfo info,
        bool hasTeamView = false,
        string teamTasksFilePath = "",
        Models.TeamViewConfig? teamViewConfig = null)
    {
        Info = info;
        // project_gids がある場合のみプロジェクトカードに [Team] ボタンを表示
        HasTeamView = hasTeamView && (teamViewConfig?.ProjectGids.Count > 0);
        TeamTasksFilePath = teamTasksFilePath;
        ActivityDays = BuildActivityDays(info);
        _allWorkstreams = BuildWorkstreams(info, teamViewConfig);

        // 初期表示はアクティブのみ
        foreach (var w in _allWorkstreams.Where(w => !w.IsClosed)) Workstreams.Add(w);
    }

    public void Update(
        ProjectInfo info,
        bool hasTeamView,
        string teamTasksFilePath,
        Models.TeamViewConfig? teamViewConfig,
        bool isHidden)
    {
        var oldName = Info.Name;
        var oldDisplayName = DisplayName;
        var oldTier = Tier;
        var oldCategory = Category;
        var oldFocusAge = FocusAge;
        var oldFocusFile = FocusFile;
        var oldSummaryAge = SummaryAge;
        var oldSummaryFile = SummaryFile;
        var oldJunctionShared = JunctionShared;
        var oldJunctionObsidian = JunctionObsidian;
        var oldJunctionContext = JunctionContext;
        var oldDecisionLogCount = DecisionLogCount;
        var oldHasUncommitted = HasUncommittedChanges;
        var oldUncommittedPaths = Info.UncommittedRepoPaths;
        var oldHasTeamView = HasTeamView;

        var newHasTeamView = hasTeamView && (teamViewConfig?.ProjectGids.Count > 0);
        var newActivityDays = BuildActivityDays(info);
        var activityChanged = ActivityDays.Count != newActivityDays.Count
            || !ActivityDays.Zip(newActivityDays, (a, b) => a.IsActive == b.IsActive).All(eq => eq);

        var newWorkstreams = BuildWorkstreams(info, teamViewConfig);
        var workstreamsChanged = !WorkstreamsEqual(_allWorkstreams, newWorkstreams);

        Info = info;
        HasTeamView = newHasTeamView;
        TeamTasksFilePath = teamTasksFilePath;
        IsHidden = isHidden;

        if (!string.Equals(oldName, info.Name, StringComparison.Ordinal))
            OnPropertyChanged(nameof(Info));
        if (!string.Equals(oldDisplayName, DisplayName, StringComparison.Ordinal))
            OnPropertyChanged(nameof(DisplayName));
        if (!string.Equals(oldTier, Tier, StringComparison.Ordinal))
            OnPropertyChanged(nameof(Tier));
        if (!string.Equals(oldCategory, Category, StringComparison.Ordinal))
            OnPropertyChanged(nameof(Category));

        if (HasTeamView != oldHasTeamView)
            OnPropertyChanged(nameof(HasTeamView));

        var focusChanged = FocusAge != oldFocusAge
            || !string.Equals(FocusFile, oldFocusFile, StringComparison.Ordinal);
        if (focusChanged)
        {
            OnPropertyChanged(nameof(FocusAge));
            OnPropertyChanged(nameof(FocusFile));
            OnPropertyChanged(nameof(FocusAgeText));
            OnPropertyChanged(nameof(IsFocusOld));
            OnPropertyChanged(nameof(FocusFreshness));
            OnPropertyChanged(nameof(IsFocusStale));
            OnPropertyChanged(nameof(FocusName));
        }

        var summaryChanged = SummaryAge != oldSummaryAge
            || !string.Equals(SummaryFile, oldSummaryFile, StringComparison.Ordinal);
        if (summaryChanged)
        {
            OnPropertyChanged(nameof(SummaryAge));
            OnPropertyChanged(nameof(SummaryFile));
            OnPropertyChanged(nameof(SummaryAgeText));
            OnPropertyChanged(nameof(SummaryFreshness));
            OnPropertyChanged(nameof(SummaryName));
        }

        var junctionChanged = !string.Equals(JunctionShared, oldJunctionShared, StringComparison.Ordinal)
            || !string.Equals(JunctionObsidian, oldJunctionObsidian, StringComparison.Ordinal)
            || !string.Equals(JunctionContext, oldJunctionContext, StringComparison.Ordinal);
        if (junctionChanged)
        {
            OnPropertyChanged(nameof(JunctionShared));
            OnPropertyChanged(nameof(JunctionObsidian));
            OnPropertyChanged(nameof(JunctionContext));
            OnPropertyChanged(nameof(HasBrokenLink));
        }

        var decisionChanged = DecisionLogCount != oldDecisionLogCount;
        if (decisionChanged)
        {
            OnPropertyChanged(nameof(DecisionLogCount));
            OnPropertyChanged(nameof(DecisionText));
        }

        var uncommittedChanged = HasUncommittedChanges != oldHasUncommitted
            || !oldUncommittedPaths.SequenceEqual(info.UncommittedRepoPaths, StringComparer.Ordinal);
        if (uncommittedChanged)
        {
            OnPropertyChanged(nameof(HasUncommittedChanges));
            OnPropertyChanged(nameof(UncommittedRepoCount));
            OnPropertyChanged(nameof(UncommittedText));
            OnPropertyChanged(nameof(UncommittedChangesTooltip));
        }

        if (focusChanged || junctionChanged || uncommittedChanged)
            OnPropertyChanged(nameof(NeedsAttention));

        if (junctionChanged || uncommittedChanged || decisionChanged
            || !string.Equals(oldTier, Tier, StringComparison.Ordinal)
            || !string.Equals(oldCategory, Category, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(IssueKind));
            OnPropertyChanged(nameof(SubText));
            OnPropertyChanged(nameof(SubToolTip));
        }

        if (activityChanged)
        {
            ActivityDays = newActivityDays;
            OnPropertyChanged(nameof(ActivityDays));
            OnPropertyChanged(nameof(ActivityName));
        }

        if (workstreamsChanged)
        {
            _allWorkstreams = newWorkstreams;
            RebuildVisibleWorkstreams();
            if (!HasWorkstreams && IsWorkstreamExpanded)
                IsWorkstreamExpanded = false;
            OnPropertyChanged(nameof(HasWorkstreams));
            OnPropertyChanged(nameof(HasClosedWorkstreams));
            OnPropertyChanged(nameof(ActiveWorkstreamCount));
            OnPropertyChanged(nameof(ClosedWorkstreamsLabel));
        }
    }

    private static List<ActivityDay> BuildActivityDays(ProjectInfo info)
    {
        var today = DateTime.Today;
        var activeDates = info.FocusHistoryDates
            .Concat(info.DecisionLogDates)
            .Select(d => d.Date)
            .ToHashSet();
        var days = new List<ActivityDay>(30);
        for (int i = 29; i >= 0; i--)
            days.Add(new ActivityDay { IsActive = activeDates.Contains(today.AddDays(-i)) });
        return days;
    }

    private static List<WorkstreamCardItem> BuildWorkstreams(ProjectInfo info, Models.TeamViewConfig? teamViewConfig)
    {
        // Workstream カードを構築 (workstream 単位の TeamView 情報も設定)
        var wsTeamGids = teamViewConfig?.WorkstreamProjectGids
            ?? new Dictionary<string, List<string>>();
        return info.Workstreams.Select(ws =>
        {
            wsTeamGids.TryGetValue(ws.Id, out var wsGids);
            var hasWsTeamView = teamViewConfig?.Enabled == true
                && wsGids?.Count > 0;
            Models.TeamViewConfig? wsTeamView = hasWsTeamView
                ? new Models.TeamViewConfig
                {
                    Enabled = true,
                    ProjectGids = wsGids!,
                    WorkstreamProjectGids = []
                }
                : null;
            return new WorkstreamCardItem
            {
                Id = ws.Id,
                Label = ws.Label,
                FocusFile = ws.FocusFile,
                FocusFreshness = GetFreshness(ws.FocusAge),
                FocusAgeText = ws.FocusAge.HasValue ? $"{ws.FocusAge}d" : "-",
                IsFocusOld = ws.FocusAge >= OldFocusDays,
                DecisionLogCount = ws.DecisionLogCount,
                IsClosed = ws.IsClosed,
                HasTeamView = hasWsTeamView,
                WorkstreamTeamView = wsTeamView,
            };
        }).ToList();
    }

    private static bool WorkstreamsEqual(List<WorkstreamCardItem> a, List<WorkstreamCardItem> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (!string.Equals(x.Id, y.Id, StringComparison.Ordinal)
                || !string.Equals(x.Label, y.Label, StringComparison.Ordinal)
                || !string.Equals(x.FocusFile, y.FocusFile, StringComparison.Ordinal)
                || !string.Equals(x.FocusFreshness, y.FocusFreshness, StringComparison.Ordinal)
                || !string.Equals(x.FocusAgeText, y.FocusAgeText, StringComparison.Ordinal)
                || x.IsFocusOld != y.IsFocusOld
                || x.DecisionLogCount != y.DecisionLogCount
                || x.IsClosed != y.IsClosed
                || x.HasTeamView != y.HasTeamView)
                return false;

            var xGids = x.WorkstreamTeamView?.ProjectGids;
            var yGids = y.WorkstreamTeamView?.ProjectGids;
            if ((xGids == null) != (yGids == null)) return false;
            if (xGids != null && !xGids.SequenceEqual(yGids!, StringComparer.Ordinal))
                return false;
        }
        return true;
    }

    private static string GetFreshness(int? age) => age switch
    {
        null => "missing",
        <= 3 => "fresh",
        <= 7 => "ok",
        <= 14 => "aging",
        <= 30 => "stale",
        _ => "missing"
    };
}

public partial class DashboardViewModel : ObservableObject
{
    private readonly ProjectDiscoveryService _discoveryService;
    private readonly ConfigService _configService;
    private readonly TodayQueueService _todayQueueService;
    private readonly StateSnapshotService _stateSnapshotService;
    private readonly SilenceAlertService _silenceAlertService;
    private readonly FocusSignalCollectorService _focusSignalCollectorService;
    private readonly FocusUpdateService _focusUpdateService;
    private readonly ProposalInboxService _proposalInboxService;
    private readonly SharedPinService _sharedPinService;
    private readonly ToastService _toastService;
    private System.Timers.Timer? _refreshTimer;
    private readonly AsyncInitializationGate _initialization = new();
    private List<string> _hiddenKeys = [];
    private List<ProjectCardViewModel> _allCards = [];

    [ObservableProperty]
    private ObservableCollection<ProjectCardViewModel> projects = [];

    [ObservableProperty]
    private bool isLoading;

    [ObservableProperty]
    private ObservableCollection<TodayQueueTask> todayQueueTasks = [];

    [ObservableProperty]
    private string todayQueueStatus = "Today Queue: -";

    [ObservableProperty]
    private bool showAllTasks = false;

    [ObservableProperty]
    private ObservableCollection<string> projectFilterItems = ["All Projects"];

    [ObservableProperty]
    private string selectedProjectFilter = "All Projects";

    [ObservableProperty]
    private ObservableCollection<string> workstreamFilterItems = ["All Workstreams"];

    [ObservableProperty]
    private string selectedWorkstreamFilter = "All Workstreams";

    private List<TodayQueueTask> _cachedAllTasks = [];

    // 完了と Undo の最中のタスク。一覧を読み直しても押せないままにし、二重の操作を防ぐ
    private readonly HashSet<string> _busyTaskKeys = [];

    // tasks.md を変えるたびに増やす。読んでいる間に変わったら、古い中身を出さずに読み直す
    private int _taskFileVersion;

    /// <summary>今の絞り込みに合うが、上限で出していないものも含めた件数。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAllButtonLabel))]
    [NotifyPropertyChangedFor(nameof(CanToggleShowAll))]
    private int matchingTaskCount;

    /// <summary>タスクがないとき、読めなかったときに一覧の代わりに出す文。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTodayMessage))]
    private string todayMessage = "";

    public bool HasTodayMessage => TodayMessage.Length > 0;
    public bool HasWorkstreamFilter => !string.IsNullOrEmpty(SelectedWorkstreamFilter)
                                       && SelectedWorkstreamFilter != "All Workstreams";

    [ObservableProperty]
    private bool showHidden = false;

    // ---------- Pinned Folders ----------

    private List<PinnedFolder> _pinnedFoldersList = [];

    [ObservableProperty]
    private ObservableCollection<PinnedFolder> pinnedFolders = [];

    public bool HasPinnedFolders => PinnedFolders.Count > 0;

    partial void OnShowHiddenChanged(bool value) => ApplyFilter();

    public int HiddenCount => _allCards.Count(c => c.IsHidden);
    public string HiddenMenuLabel => $"Show hidden projects ({HiddenCount})";

    // ---------- All / Needs attention ----------

    [ObservableProperty]
    private bool showNeedsAttentionOnly;

    partial void OnShowNeedsAttentionOnlyChanged(bool value) => ApplyFilter();

    private IEnumerable<ProjectCardViewModel> ListedCards => _allCards.Where(c => ShowHidden || !c.IsHidden);

    public string AllProjectsLabel => $"All {ListedCards.Count()}";
    public string NeedsAttentionLabel => $"Needs attention {ListedCards.Count(c => c.NeedsAttention)}";

    /// <summary>一覧が空のときに出す文。</summary>
    public string ProjectsMessage
    {
        get
        {
            if (Projects.Count > 0 || !_hasLoadedProjects) return "";
            if (_allCards.Count == 0) return "No projects yet. Create one in Setup.";
            return ShowNeedsAttentionOnly && ListedCards.Any()
                ? "Nothing needs attention."
                : "All projects are hidden.";
        }
    }

    public bool HasProjectsMessage => ProjectsMessage.Length > 0;
    private bool _hasLoadedProjects;

    private void NotifyProjectCounts()
    {
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(HiddenMenuLabel));
        OnPropertyChanged(nameof(AllProjectsLabel));
        OnPropertyChanged(nameof(NeedsAttentionLabel));
        OnPropertyChanged(nameof(ProjectsMessage));
        OnPropertyChanged(nameof(HasProjectsMessage));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSnoozed))]
    [NotifyPropertyChangedFor(nameof(SnoozeSummary))]
    private int snoozeCount;

    public string SnoozeSummary => $"{SnoozeCount} snoozed";

    // Snooze カウントが 0 より大きい場合のみ表示用
    public bool HasSnoozed => SnoozeCount > 0;

    [ObservableProperty]
    private bool isAiEnabled;

    [ObservableProperty]
    private bool focusAutoUpdateBadgeEnabled;

    // ---------- Silence Alerts ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSilenceAlerts))]
    [NotifyPropertyChangedFor(nameof(SilenceAlertSummary))]
    private ObservableCollection<SilenceAlert> silenceAlerts = [];

    public bool HasSilenceAlerts => SilenceAlerts.Count > 0;
    public string SilenceAlertSummary => SilenceAlerts.Count == 1
        ? "1 project may need a check-in"
        : $"{SilenceAlerts.Count} projects may need a check-in";

    // まとめの行を開いているか
    [ObservableProperty]
    private bool isSilenceAlertsOpen;

    [ObservableProperty]
    private bool isProposalsOpen;

    // ---------- Proposal Inbox ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingProposals))]
    [NotifyPropertyChangedFor(nameof(ProposalSummary))]
    private ObservableCollection<ProposalItem> pendingProposals = [];

    public bool HasPendingProposals => PendingProposals.Count > 0;
    public string ProposalSummary => PendingProposals.Count == 1
        ? "1 focus update to review"
        : $"{PendingProposals.Count} focus updates to review";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoRefreshLabel))]
    private int autoRefreshMinutes;

    public string AutoRefreshLabel => AutoRefreshMinutes > 0
        ? $"Auto refresh: {AutoRefreshMinutes} min"
        : "Auto refresh: Off";

    public int TodayQueueLimit { get; set; }

    // Dashboard -> Editor 遷移コールバック
    public Action<ProjectInfo>? OnOpenInEditor;

    // Dashboard -> Timeline 遷移コールバック
    public Action<ProjectInfo>? OnOpenInTimeline;

    public DashboardViewModel(
        ProjectDiscoveryService discoveryService,
        ConfigService configService,
        TodayQueueService todayQueueService,
        StateSnapshotService stateSnapshotService,
        SilenceAlertService silenceAlertService,
        FocusSignalCollectorService focusSignalCollectorService,
        FocusUpdateService focusUpdateService,
        ProposalInboxService proposalInboxService,
        SharedPinService sharedPinService,
        ToastService toastService)
    {
        _discoveryService = discoveryService;
        _configService = configService;
        _todayQueueService = todayQueueService;
        _stateSnapshotService = stateSnapshotService;
        _silenceAlertService = silenceAlertService;
        _focusSignalCollectorService = focusSignalCollectorService;
        _focusUpdateService = focusUpdateService;
        _proposalInboxService = proposalInboxService;
        _sharedPinService = sharedPinService;
        _toastService = toastService;
        var settings = configService.LoadSettings();
        AutoRefreshMinutes = settings.DashboardAutoRefreshMinutes;
        TodayQueueLimit = settings.DashboardTodayQueueLimit;
        _hiddenKeys = configService.LoadHiddenProjects();

        _pinnedFoldersList = configService.LoadPinnedFolders();
        foreach (var pf in _pinnedFoldersList) PinnedFolders.Add(pf);
        PinnedFolders.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasPinnedFolders));

        IsAiEnabled = settings.AiEnabled;
        FocusAutoUpdateBadgeEnabled = settings.FocusAutoUpdateBadgeEnabled;
        WeakReferenceMessenger.Default.Register<AiEnabledChangedMessage>(this,
            (_, msg) =>
            {
                IsAiEnabled = msg.Enabled;
                _ = LoadPendingProposalsAsync();
            });
        WeakReferenceMessenger.Default.Register<ProposalInboxChangedMessage>(this,
            (_, _) => _ = LoadPendingProposalsAsync());
        // Settings で保存された間隔をすぐに使う
        WeakReferenceMessenger.Default.Register<AutoRefreshChangedMessage>(this,
            (_, msg) =>
            {
                if (AutoRefreshMinutes == msg.Minutes) return;
                AutoRefreshMinutes = msg.Minutes;
                SetupAutoRefresh();
            });

        SilenceAlerts = new ObservableCollection<SilenceAlert>(_silenceAlertService.CurrentAlerts);
        _silenceAlertService.AlertsUpdated += OnSilenceAlertsUpdated;
    }

    private void OnSilenceAlertsUpdated(List<SilenceAlert> alerts)
    {
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            SilenceAlerts = new ObservableCollection<SilenceAlert>(alerts));
    }

    public void DismissSilenceAlert(SilenceAlert alert)
        => _silenceAlertService.Dismiss(alert.ProjectId);

    public void SnoozeSilenceAlert(SilenceAlert alert)
        => _silenceAlertService.Snooze(alert.ProjectId);

    public void OpenSilenceAlertProject(SilenceAlert alert)
    {
        var card = _allCards.FirstOrDefault(c => c.Info.Name == alert.ProjectId);
        if (card != null) OnOpenInEditor?.Invoke(card.Info);
    }

    public async Task ForceRefreshSilenceAlertsAsync()
        => await _silenceAlertService.ForceRefreshAsync();

    public List<TodayQueueTask> GetTopTasksForAi(int limit = 30)
        => _cachedAllTasks.Take(limit).ToList();

    public async Task RefreshAsync(bool force = false)
    {
        IsLoading = true;
        try
        {
            var list = await _discoveryService.GetProjectInfoListAsync(force: force);
            var cardData = await Task.Run(() => list.Select(p =>
            {
                var teamConfig = _configService.LoadAsanaProjectConfig(p);
                var teamView = teamConfig?.TeamView;
                var hasTeamView = teamView?.Enabled == true;
                var teamTasksFile = hasTeamView
                    ? System.IO.Path.Combine(_configService.GetObsidianProjectPath(p), "team-tasks.md")
                    : "";
                return (Info: p, HasTeamView: hasTeamView, TeamTasksFile: teamTasksFile, TeamView: teamView);
            }).ToList());

            Application.Current?.Dispatcher.Invoke(() =>
            {
                UpdateAllCards(cardData);
                _hasLoadedProjects = true;
                ApplyFilterCore();
            });
            // Today Queue もキャッシュ済みリストで更新
            await LoadTodayQueueInternalAsync(list);
            // Proposal Inbox の Pending 一覧を更新
            await LoadPendingProposalsAsync();
            // State Snapshot をバックグラウンドで書き出す
            _ = _stateSnapshotService.ExportAsync(list);
            // リモート共有ピンの状態をバックグラウンドで更新
            _ = RefreshSharedPinStateAsync();
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void UpdateAllCards(
        List<(ProjectInfo Info, bool HasTeamView, string TeamTasksFile, Models.TeamViewConfig? TeamView)> cardData)
    {
        var existingByKey = new Dictionary<string, Queue<ProjectCardViewModel>>(StringComparer.Ordinal);
        foreach (var card in _allCards)
        {
            if (!existingByKey.TryGetValue(card.Info.HiddenKey, out var queue))
            {
                queue = new Queue<ProjectCardViewModel>();
                existingByKey[card.Info.HiddenKey] = queue;
            }
            queue.Enqueue(card);
        }

        var nextCards = new List<ProjectCardViewModel>(cardData.Count);
        foreach (var item in cardData)
        {
            var isHidden = _hiddenKeys.Contains(item.Info.HiddenKey);
            if (existingByKey.TryGetValue(item.Info.HiddenKey, out var queue) && queue.Count > 0)
            {
                var reused = queue.Dequeue();
                reused.Update(item.Info, item.HasTeamView, item.TeamTasksFile, item.TeamView, isHidden);
                nextCards.Add(reused);
            }
            else
            {
                nextCards.Add(new ProjectCardViewModel(item.Info, item.HasTeamView, item.TeamTasksFile, item.TeamView)
                {
                    IsHidden = isHidden
                });
            }
        }

        _allCards = nextCards;
    }

    public Task EnsureInitializedAsync()
        => _initialization.EnsureAsync(async () =>
        {
            await RefreshAsync();
            SetupAutoRefresh();
        });

    // ---------- Focus Auto-Update ----------

    public async Task<FocusUpdateResult> GenerateAutoUpdateFocusProposalAsync(
        ProjectCardViewModel card, CancellationToken ct)
    {
        var signals = await _focusSignalCollectorService.CollectAsync(card.Info, ct);
        return await _focusUpdateService.GenerateProposalAsync(card.Info, workstreamId: null, ct, signals: signals);
    }

    public async Task<string> RefineAutoUpdateFocusProposalAsync(
        FocusUpdateResult result,
        string instructions,
        List<(string instruction, string result)> refineHistory,
        CancellationToken ct)
    {
        var refined = await _focusUpdateService.RefineAsync(
            result.DebugUserPrompt, result.ProposedContent, instructions, refineHistory, ct);
        refineHistory.Add((instructions, refined));
        return refined;
    }

    public async Task ApplyAutoUpdateFocusProposalAsync(FocusUpdateResult result, string content, CancellationToken ct)
    {
        await _focusUpdateService.ApplyProposalAsync(result, content, ct);
        await RefreshAsync(force: true);
    }

    // ---------- Proposal Inbox ----------

    /// <summary>Pending 提案を読み込む。表示前に陳腐化チェックを行う。</summary>
    public async Task LoadPendingProposalsAsync()
    {
        try
        {
            var aiEnabled = _configService.LoadSettings().AiEnabled;
            var pending = new List<ProposalItem>();
            if (aiEnabled)
            {
                await _proposalInboxService.ExpireStaleAsync();
                pending = await _proposalInboxService.LoadPendingAsync();
            }
            Application.Current?.Dispatcher.Invoke(() =>
                PendingProposals = new ObservableCollection<ProposalItem>(pending));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] LoadPendingProposalsAsync failed: {ex}");
        }
    }

    /// <summary>
    /// 提案を適用する。適用直前に陳腐化を再チェックし、ズレていたら適用せず Expired に落とす。
    /// </summary>
    public async Task<(bool ok, string message)> AcceptProposalAsync(
        ProposalItem item, string content, CancellationToken ct = default)
    {
        if (ProposalInboxService.IsStale(item))
        {
            await _proposalInboxService.UpdateStatusAsync(item, ProposalStatus.Expired);
            return (false, "This proposal has expired: current_focus.md was modified after it was generated.");
        }

        await _focusUpdateService.ApplyProposalAsync(item.ToFocusUpdateResult(), content, ct);
        await _proposalInboxService.UpdateStatusAsync(item, ProposalStatus.Accepted);
        await RefreshAsync(force: true);
        return (true, "Proposal applied.");
    }

    public Task RejectProposalAsync(ProposalItem item)
        => _proposalInboxService.UpdateStatusAsync(item, ProposalStatus.Rejected);

    /// <summary>Reject を取り消す。対象のファイルが変わっていたら戻せず false。</summary>
    public Task<bool> RestoreProposalAsync(ProposalItem item)
        => _proposalInboxService.RestoreRejectedAsync(item);

    public Task ExpireProposalAsync(ProposalItem item)
        => _proposalInboxService.UpdateStatusAsync(item, ProposalStatus.Expired);

    public async Task LoadTodayQueueAsync()
    {
        TodayQueueStatus = "Today Queue: Loading...";
        try
        {
            var list = await _discoveryService.GetProjectInfoListAsync();
            await LoadTodayQueueInternalAsync(list);
        }
        catch (Exception ex)
        {
            TodayQueueStatus = $"Today Queue: Error - {ex.Message}";
            TodayMessage = $"Tasks couldn’t be loaded. {ex.Message}";
        }
    }

    private async Task LoadTodayQueueInternalAsync(List<ProjectInfo> projects)
    {
        try
        {
            TodayQueueLimit = _configService.LoadSettings().DashboardTodayQueueLimit;
            List<TodayQueueTask> allTasks;
            int version;
            do
            {
                version = Volatile.Read(ref _taskFileVersion);
                allTasks = await Task.Run(() =>
                {
                    _todayQueueService.EnsureSnoozeLoaded();
                    return _todayQueueService.GetAllTasksSorted(projects, 10000);
                });
            }
            while (version != Volatile.Read(ref _taskFileVersion));
            lock (_busyTaskKeys)
            {
                foreach (var t in allTasks) t.IsBusy = _busyTaskKeys.Contains(t.CompletionKey);
                _cachedAllTasks = allTasks;
            }

            // フィルタ一覧を更新 (現在の選択値を保持)
            var projectNames = allTasks
                .Select(t => t.ProjectShortName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct()
                .OrderBy(n => n)
                .ToList();

            var workstreamNames = allTasks
                .Where(t => t.HasWorkstream)
                .Select(t => t.WorkstreamLabel!)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct()
                .OrderBy(n => n)
                .ToList();

            Application.Current.Dispatcher.Invoke(() =>
            {
                var currentProject = SelectedProjectFilter;
                var currentWorkstream = SelectedWorkstreamFilter;
                ProjectFilterItems.Clear();
                ProjectFilterItems.Add("All Projects");
                foreach (var name in projectNames)
                    if (!ProjectFilterItems.Contains(name))
                        ProjectFilterItems.Add(name);

                WorkstreamFilterItems.Clear();
                WorkstreamFilterItems.Add("All Workstreams");
                foreach (var name in workstreamNames)
                    if (!WorkstreamFilterItems.Contains(name))
                        WorkstreamFilterItems.Add(name);

                SelectedProjectFilter = ProjectFilterItems.Contains(currentProject) ? currentProject : "All Projects";
                SelectedWorkstreamFilter = WorkstreamFilterItems.Contains(currentWorkstream) ? currentWorkstream : "All Workstreams";
            });

            ApplyProjectFilter();
        }
        catch (Exception ex)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                TodayQueueStatus = $"Today Queue: Error - {ex.Message}";
                TodayMessage = $"Tasks couldn’t be loaded. {ex.Message}";
            });
        }
    }

    partial void OnSelectedProjectFilterChanged(string value) => ApplyProjectFilter();
    partial void OnSelectedWorkstreamFilterChanged(string value)
    {
        OnPropertyChanged(nameof(HasWorkstreamFilter));
        ApplyProjectFilter();
    }

    private void ApplyProjectFilter()
    {
        var tasks = _cachedAllTasks;
        var projectFilter = SelectedProjectFilter;
        var workstreamFilter = SelectedWorkstreamFilter;
        var isProjectFiltered = projectFilter != "All Projects" && !string.IsNullOrEmpty(projectFilter);
        var isWorkstreamFiltered = workstreamFilter != "All Workstreams" && !string.IsNullOrEmpty(workstreamFilter);

        if (isProjectFiltered)
        {
            var normalizedFilter = projectFilter.Trim();

            // "Project / Workstream" 指定なら完全一致。
            // "Project" 指定なら配下の "Project / xxx" も含める。
            if (normalizedFilter.Contains(" / ", StringComparison.Ordinal))
            {
                tasks = tasks.Where(t =>
                    string.Equals(t.ProjectFilterLabel.Trim(), normalizedFilter, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            else
            {
                tasks = tasks.Where(t =>
                {
                    var project = t.ProjectShortName.Trim();
                    var composite = t.ProjectFilterLabel.Trim();
                    return string.Equals(project, normalizedFilter, StringComparison.OrdinalIgnoreCase)
                        || composite.StartsWith($"{normalizedFilter} / ", StringComparison.OrdinalIgnoreCase);
                }).ToList();
            }
        }

        if (isWorkstreamFiltered)
        {
            var normalizedWorkstream = workstreamFilter.Trim();
            tasks = tasks.Where(t =>
                !string.IsNullOrWhiteSpace(t.WorkstreamLabel) &&
                string.Equals(t.WorkstreamLabel.Trim(), normalizedWorkstream, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var limit = ShowAllTasks ? int.MaxValue : TodayQueueLimit;
        var active = tasks.Where(t => !_todayQueueService.IsSnoozed(t.SnoozeKey)).ToList();
        var visible = active.Take(limit).ToList();
        var snoozed = tasks.Count - active.Count;

        Application.Current.Dispatcher.Invoke(() =>
        {
            SyncTasks(visible);
            SnoozeCount = snoozed;
            MatchingTaskCount = active.Count;
            TodayMessage = visible.Count > 0 ? ""
                : snoozed > 0 ? "Everything here is snoozed until tomorrow."
                : isProjectFiltered || isWorkstreamFiltered ? "No tasks match this filter."
                : "No open tasks.";

            string status;
            if (visible.Count == 0 && snoozed == 0)
                status = "Today Queue: No tasks";
            else if (visible.Count == 0)
                status = $"Today Queue: {snoozed} snoozed";
            else
            {
                var suffixParts = new List<string>();
                if (isProjectFiltered) suffixParts.Add(projectFilter);
                if (isWorkstreamFiltered) suffixParts.Add(workstreamFilter);
                var suffix = suffixParts.Count > 0
                    ? $" ({string.Join(" / ", suffixParts)})"
                    : (ShowAllTasks ? "" : $" (Top {TodayQueueLimit})");
                status = $"Today Queue: {visible.Count} items{suffix}";
                if (snoozed > 0) status += $", {snoozed} snoozed";
            }
            TodayQueueStatus = status;
        });
    }

    // 残る行のオブジェクトはそのままにして、増えた行と減った行だけを動かす (フォーカスと位置を保つ)
    private void SyncTasks(List<TodayQueueTask> target)
    {
        var keep = target.ToHashSet();
        for (int i = TodayQueueTasks.Count - 1; i >= 0; i--)
            if (!keep.Contains(TodayQueueTasks[i])) TodayQueueTasks.RemoveAt(i);

        for (int i = 0; i < target.Count; i++)
        {
            if (i < TodayQueueTasks.Count && ReferenceEquals(TodayQueueTasks[i], target[i])) continue;
            var current = TodayQueueTasks.IndexOf(target[i]);
            if (current >= 0) TodayQueueTasks.RemoveAt(current);
            TodayQueueTasks.Insert(i, target[i]);
        }
    }

    // 始められたら true。同じタスクがすでに処理中なら false
    private bool TryBeginTask(string key)
    {
        lock (_busyTaskKeys)
        {
            if (!_busyTaskKeys.Add(key)) return false;
            SetBusy(key, true);
            return true;
        }
    }

    private void EndTask(string key)
    {
        lock (_busyTaskKeys)
        {
            _busyTaskKeys.Remove(key);
            SetBusy(key, false);
        }
    }

    private void SetBusy(string key, bool busy)
    {
        foreach (var t in _cachedAllTasks.Where(t => t.CompletionKey == key)) t.IsBusy = busy;
    }

    /// <summary>
    /// タスクをすぐに完了にする。Asana のタスクは Asana を先に変え、成功してから tasks.md を変える。
    /// 同じタスクを処理中なら null を返す。
    /// </summary>
    public async Task<CompletionResult?> CompleteTaskAsync(TodayQueueTask task)
    {
        var key = task.CompletionKey;
        if (!TryBeginTask(key)) return null;
        try
        {
            TaskFileChange? change;
            string? fileError;
            if (task.IsLocalOnly)
            {
                TodayQueueStatus = "Today Queue: Completing local task...";
                (change, fileError) = await Task.Run(() => _todayQueueService.MarkLocalTaskCompletedInFile(task));
                if (change == null)
                {
                    TodayQueueStatus = "Today Queue: Task not completed.";
                    return new CompletionResult(false, fileError ?? "", null);
                }
            }
            else
            {
                TodayQueueStatus = "Today Queue: Submitting to Asana...";
                var (ok, msg) = await _todayQueueService.CompleteAsanaTaskAsync(task.AsanaTaskGid!);
                TodayQueueStatus = $"Today Queue: {msg}";
                if (!ok) return new CompletionResult(false, msg, null);
                (change, fileError) = await Task.Run(() => _todayQueueService.MarkTaskCompletedInFile(task));
            }

            Interlocked.Increment(ref _taskFileVersion);
            _cachedAllTasks.RemoveAll(t => t.CompletionKey == key);
            ApplyProjectFilter();
            if (task.IsLocalOnly) TodayQueueStatus = "Today Queue: Task completed.";
            return new CompletionResult(true, fileError ?? "", new TaskCompletion(task, change));
        }
        finally
        {
            EndTask(key);
        }
    }

    /// <summary>
    /// 完了を取り消す。Asana のタスクは Asana を先に戻し、成功してから tasks.md の変えた行だけを戻す。
    /// </summary>
    public async Task<UndoResult> UndoCompletionAsync(TaskCompletion completion)
    {
        var task = completion.Task;
        var key = task.CompletionKey;
        if (!TryBeginTask(key)) return new UndoResult(false, "This task is still being updated.", true);
        try
        {
            if (!task.IsLocalOnly && !completion.IsAsanaReopened)
            {
                var (ok, msg) = await _todayQueueService.SetAsanaTaskCompletedAsync(task.AsanaTaskGid!, false);
                if (!ok) return new UndoResult(false, msg, true);
                completion.IsAsanaReopened = true;
            }

            var result = completion.Change == null
                ? TaskFileRestoreResult.Restored
                : await Task.Run(() => _todayQueueService.RestoreLinesInFile(completion.Change));
            Interlocked.Increment(ref _taskFileVersion);

            var prefix = task.IsLocalOnly ? "" : "Reopened in Asana. ";
            if (result == TaskFileRestoreResult.Failed)
                return new UndoResult(false, $"{prefix}tasks.md couldn’t be written.", true);
            if (result == TaskFileRestoreResult.FileChanged)
            {
                await LoadTodayQueueAsync();
                return new UndoResult(false, $"{prefix}The file changed, so it wasn’t restored.", false);
            }
        }
        finally
        {
            EndTask(key);
        }
        await LoadTodayQueueAsync();
        return new UndoResult(true, "", false);
    }

    public async Task<(bool Success, string Message)> ChangeDueDateAsync(
        TodayQueueTask task, string dueOn, string dueAt = "")
    {
        TodayQueueStatus = "Today Queue: Updating due date...";
        var (ok, msg) = await _todayQueueService.UpdateDueDateAsync(task.AsanaTaskGid!, dueOn, dueAt);
        if (ok)
        {
            // tasks.md のファイルも更新してから再読み込み
            var dateOnly = string.IsNullOrWhiteSpace(dueOn)
                ? (dueAt.Length >= 10 ? dueAt[..10] : "")
                : dueOn;
            await Task.Run(() => _todayQueueService.UpdateDueDateInFile(task, dateOnly));
            await LoadTodayQueueAsync();
        }
        else
            TodayQueueStatus = $"Today Queue: {msg}";
        return (ok, msg);
    }

    public async Task SnoozeTaskAsync(TodayQueueTask task)
    {
        await Task.Run(() => _todayQueueService.SnoozeTask(task.SnoozeKey));
        ApplyProjectFilter();
    }

    public async Task UnsnoozeAllAsync()
    {
        await Task.Run(() => _todayQueueService.UnsnoozeAll());
        ApplyProjectFilter();
    }

    public void SetupAutoRefresh()
    {
        _refreshTimer?.Stop();
        _refreshTimer?.Dispose();
        _refreshTimer = null;
        if (AutoRefreshMinutes <= 0) return;
        _refreshTimer = new System.Timers.Timer(AutoRefreshMinutes * 60_000);
        _refreshTimer.Elapsed += async (_, _) => await RefreshAsync(force: true);
        _refreshTimer.AutoReset = true;
        _refreshTimer.Start();
    }

    /// <summary>自動更新の間隔を変えて保存する。Settings の表示にも反映される。</summary>
    public void SetAutoRefreshMinutes(int minutes)
    {
        if (AutoRefreshMinutes == minutes) return;
        AutoRefreshMinutes = minutes;
        SetupAutoRefresh();
        var settings = _configService.LoadSettings();
        settings.DashboardAutoRefreshMinutes = minutes;
        _configService.SaveSettings(settings);
        WeakReferenceMessenger.Default.Send(new AutoRefreshChangedMessage(minutes));
    }

    private void ApplyFilter()
    {
        Application.Current?.Dispatcher.Invoke(ApplyFilterCore);
    }

    private void ApplyFilterCore()
    {
        var target = ListedCards
            .Where(c => !ShowNeedsAttentionOnly || c.NeedsAttention)
            .ToList();
        SyncProjects(target);
        NotifyProjectCounts();
    }

    // 既存カードインスタンスを極力維持し、追加・削除・並べ替えだけを反映する
    private void SyncProjects(List<ProjectCardViewModel> target)
    {
        var keep = target.ToHashSet();
        for (int i = Projects.Count - 1; i >= 0; i--)
            if (!keep.Contains(Projects[i])) Projects.RemoveAt(i);

        for (int i = 0; i < target.Count; i++)
        {
            if (i < Projects.Count && ReferenceEquals(Projects[i], target[i])) continue;
            var current = Projects.IndexOf(target[i]);
            if (current >= 0) Projects.Move(current, i);
            else Projects.Insert(i, target[i]);
        }
    }

    public void HideProject(ProjectCardViewModel card)
    {
        if (!_hiddenKeys.Contains(card.Info.HiddenKey))
        {
            _hiddenKeys.Add(card.Info.HiddenKey);
            _configService.SaveHiddenProjects(_hiddenKeys);
        }
        card.IsHidden = true;
        if (!ShowHidden)
            Projects.Remove(card);
        NotifyProjectCounts();
    }

    public void UnhideProject(ProjectCardViewModel card)
    {
        _hiddenKeys.Remove(card.Info.HiddenKey);
        _configService.SaveHiddenProjects(_hiddenKeys);
        // 更新でカードが作り直されていることがあるので、今のカードも探して戻す
        card.IsHidden = false;
        foreach (var c in _allCards.Where(c => c.Info.HiddenKey == card.Info.HiddenKey)) c.IsHidden = false;
        ApplyFilter();
    }

    public void OpenDirectory(ProjectCardViewModel card)
    {
        if (Directory.Exists(card.Info.Path))
            Process.Start("explorer.exe", $"\"{card.Info.Path}\"");
    }

    public void OpenTerminal(ProjectCardViewModel card)
    {
        if (Directory.Exists(card.Info.Path))
            OpenTerminalAtPath(card.Info.Path);
    }

    // ---------- Pinned Folders: ピン操作 ----------

    public void PinFolder(ProjectCardViewModel card, WorkstreamCardItem? workstream, string folderName, string fullPath)
    {
        // 重複チェック
        if (_pinnedFoldersList.Any(p =>
            p.Project == card.Info.Name &&
            p.Workstream == workstream?.Id &&
            p.Folder == folderName))
            return;

        var pf = new PinnedFolder
        {
            Project = card.Info.Name,
            Workstream = workstream?.Id,
            Folder = folderName,
            FullPath = fullPath,
            PinnedAt = DateTime.Today.ToString("yyyy-MM-dd"),
        };
        _pinnedFoldersList.Add(pf);
        _configService.SavePinnedFolders(_pinnedFoldersList);
        Application.Current.Dispatcher.Invoke(() => PinnedFolders.Add(pf));
        _ = RefreshSharedPinStateAsync();
    }

    public void MovePinnedFolder(PinnedFolder source, PinnedFolder target)
    {
        var fromIndex = _pinnedFoldersList.IndexOf(source);
        var toIndex = _pinnedFoldersList.IndexOf(target);
        if (fromIndex < 0 || toIndex < 0 || fromIndex == toIndex) return;
        _pinnedFoldersList.RemoveAt(fromIndex);
        _pinnedFoldersList.Insert(toIndex, source);
        _configService.SavePinnedFolders(_pinnedFoldersList);
        PinnedFolders.Move(fromIndex, toIndex);
    }

    public void UnpinFolder(PinnedFolder pf)
    {
        _pinnedFoldersList.Remove(pf);
        _configService.SavePinnedFolders(_pinnedFoldersList);
        PinnedFolders.Remove(pf);
        _ = RefreshSharedPinStateAsync();
    }

    /// <summary>今のピンの並び。Undo で順番を戻すときに使う。</summary>
    public IReadOnlyList<PinnedFolder> SnapshotPinnedFolders() => [.. _pinnedFoldersList];

    /// <summary>
    /// 外したピンを、外す前の並び (before) の位置に戻す。その間に足したピンや変えた並びは残す。
    /// </summary>
    public void RestorePinnedFolders(IReadOnlyList<PinnedFolder> before, IEnumerable<PinnedFolder> removed)
    {
        var targets = removed.ToHashSet();
        for (int i = 0; i < before.Count; i++)
        {
            var pf = before[i];
            if (!targets.Contains(pf) || _pinnedFoldersList.Any(p =>
                    p.Project == pf.Project && p.Workstream == pf.Workstream && p.Folder == pf.Folder))
                continue;

            // 直前にあったピンの後ろ。なければ、直後にあったピンの前
            int index = -1;
            for (int j = i - 1; j >= 0 && index < 0; j--)
                index = _pinnedFoldersList.IndexOf(before[j]) is var p and >= 0 ? p + 1 : -1;
            for (int j = i + 1; j < before.Count && index < 0; j++)
                index = _pinnedFoldersList.IndexOf(before[j]);
            if (index < 0) index = 0;

            _pinnedFoldersList.Insert(index, pf);
            PinnedFolders.Insert(index, pf);
        }
        _configService.SavePinnedFolders(_pinnedFoldersList);
        _ = RefreshSharedPinStateAsync();
    }

    public void ClearPinnedFolders()
    {
        _pinnedFoldersList.Clear();
        _configService.SavePinnedFolders(_pinnedFoldersList);
        PinnedFolders.Clear();
        _ = RefreshSharedPinStateAsync();
    }

    public void OpenPinnedFolder(PinnedFolder pf)
    {
        if (Directory.Exists(pf.FullPath))
        {
            pf.FolderExists = true;
            Process.Start("explorer.exe", $"\"{pf.FullPath}\"");
        }
        else
        {
            pf.FolderExists = false;
            _toastService.ShowError($"“{pf.FullPath}” no longer exists. Unpin it, or restore the folder.");
        }
    }

    // ---------- Pinned Folders: リモート共有 (PC 間同期) ----------

    private List<RemotePinCandidate> _remotePinCandidates = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemotePinCandidates))]
    [NotifyPropertyChangedFor(nameof(RemotePinImportLabel))]
    private int remotePinCandidateCount;

    public bool HasRemotePinCandidates => RemotePinCandidateCount > 0;

    public string RemotePinImportLabel => RemotePinCandidateCount == 1
        ? "Import 1 remote pin"
        : $"Import {RemotePinCandidateCount} remote pins";

    public List<RemotePinCandidate> GetRemotePinCandidates() => [.. _remotePinCandidates];

    private string? GetProjectPath(string projectName)
        => _allCards.FirstOrDefault(c =>
            string.Equals(c.Info.Name, projectName, StringComparison.OrdinalIgnoreCase))?.Info.Path;

    /// <summary>
    /// ローカルピンの共有済みフラグと、他 PC からの取り込み候補を再計算する。
    /// </summary>
    public async Task RefreshSharedPinStateAsync()
    {
        try
        {
            var projects = _allCards.Select(c => (c.Info.Name, c.Info.Path)).ToList();
            var pathByProject = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, path) in projects)
                pathByProject.TryAdd(name, path);

            var pins = _pinnedFoldersList.ToList();
            var flags = await Task.Run(() =>
            {
                var entriesByProject = new Dictionary<string, List<SharedPinEntry>>(StringComparer.OrdinalIgnoreCase);
                var result = new List<(PinnedFolder Pin, bool IsShared, bool FolderExists)>();
                foreach (var pf in pins)
                {
                    var folderExists = !string.IsNullOrEmpty(pf.FullPath) && Directory.Exists(pf.FullPath);
                    if (!pathByProject.TryGetValue(pf.Project, out var projectPath))
                    {
                        result.Add((pf, false, folderExists));
                        continue;
                    }
                    if (!entriesByProject.TryGetValue(pf.Project, out var entries))
                    {
                        entries = _sharedPinService.LoadSharedPins(projectPath);
                        entriesByProject[pf.Project] = entries;
                    }
                    result.Add((pf, entries.Any(e => SharedPinService.Matches(e, pf)), folderExists));
                }
                return result;
            });

            var candidates = await _sharedPinService.CollectCandidatesAsync(projects, pins);

            Application.Current?.Dispatcher.Invoke(() =>
            {
                foreach (var (pin, isShared, folderExists) in flags)
                {
                    pin.IsShared = isShared;
                    pin.FolderExists = folderExists;
                }
                _remotePinCandidates = candidates;
                RemotePinCandidateCount = candidates.Count;
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] RefreshSharedPinStateAsync failed: {ex}");
        }
    }

    /// <summary>ピンをプロジェクトの shared 側設定に登録し、他 PC から取り込めるようにする。</summary>
    public void SharePinnedFolder(PinnedFolder pf)
    {
        var projectPath = GetProjectPath(pf.Project);
        if (projectPath == null || !_sharedPinService.SharePin(projectPath, pf))
        {
            _toastService.ShowError("The pin wasn’t shared because the project’s shared folder wasn’t found. Check the project in Setup.");
            return;
        }
        pf.IsShared = true;
    }

    /// <summary>ピンの shared 側登録を解除する (ローカルのピンは残る)。</summary>
    public void UnsharePinnedFolder(PinnedFolder pf)
    {
        var projectPath = GetProjectPath(pf.Project);
        if (projectPath == null) return;
        _sharedPinService.UnsharePin(projectPath, pf);
        pf.IsShared = false;
    }

    /// <summary>他 PC が共有したピンをローカルの Pinned Folders に取り込む。</summary>
    public void ImportRemotePins(IEnumerable<RemotePinCandidate> selected)
    {
        var added = false;
        foreach (var candidate in selected.ToList())
        {
            var alreadyPinned = _pinnedFoldersList.Any(p =>
                string.Equals(p.Project, candidate.Pin.Project, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.Workstream, candidate.Pin.Workstream, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.Folder, candidate.Pin.Folder, StringComparison.OrdinalIgnoreCase));
            if (!alreadyPinned)
            {
                candidate.Pin.IsShared = true;
                _pinnedFoldersList.Add(candidate.Pin);
                PinnedFolders.Add(candidate.Pin);
                added = true;
            }
            _remotePinCandidates.Remove(candidate);
        }
        if (added)
            _configService.SavePinnedFolders(_pinnedFoldersList);
        RemotePinCandidateCount = _remotePinCandidates.Count;
    }

    public async Task<List<(string FolderName, string FullPath)>> GetRecentWorkFoldersAsync(string projectPath, string? workstreamId, int limit = 10)
    {
        return await Task.Run(() =>
        {
            var results = new List<(string, string)>();
            try
            {
                bool isWorkstream = !string.IsNullOrWhiteSpace(workstreamId);
                IEnumerable<string> yearMonthDirs;

                if (isWorkstream)
                {
                    var baseRoot = Path.Combine(projectPath, "shared", "_work", workstreamId!);
                    if (!Directory.Exists(baseRoot)) return results;

                    yearMonthDirs = Directory.GetDirectories(baseRoot)
                        .Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d{6}$"))
                        .OrderByDescending(d => d);
                }
                else
                {
                    var baseRoot = Path.Combine(projectPath, "shared", "_work");
                    if (!Directory.Exists(baseRoot)) return results;

                    // year/yearMonth 構造をフラット化して降順に並べる
                    var allYM = new List<string>();
                    foreach (var yearDir in Directory.GetDirectories(baseRoot)
                        .Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d{4}$"))
                        .OrderByDescending(d => d))
                    {
                        allYM.AddRange(
                            Directory.GetDirectories(yearDir)
                                .Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d{6}$"))
                                .OrderByDescending(d => d));
                    }
                    yearMonthDirs = allYM;
                }

                foreach (var ymDir in yearMonthDirs)
                {
                    if (results.Count >= limit) break;
                    foreach (var workDir in Directory.GetDirectories(ymDir)
                        .Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d{8}_"))
                        .OrderByDescending(d => d))
                    {
                        results.Add((Path.GetFileName(workDir), workDir));
                        if (results.Count >= limit) break;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Dashboard] GetRecentWorkFolders error: {ex}");
            }
            return results;
        });
    }

    public void OpenVSCode(ProjectCardViewModel card)
    {
        if (!Directory.Exists(card.Info.Path)) return;
        TryStart("code", $"\"{card.Info.Path}\"");
    }

    public void OpenWorkRoot(ProjectCardViewModel card)
    {
        var workRoot = Path.Combine(card.Info.Path, "shared", "_work");
        if (Directory.Exists(workRoot))
            Process.Start("explorer.exe", $"\"{workRoot}\"");
        else
            _toastService.ShowError($"“{card.Info.Name}” has no shared\\_work folder yet. Create a work folder first.");
    }

    public void OpenWorkstreamWorkRoot(ProjectCardViewModel card, WorkstreamCardItem workstream)
    {
        var workstreamRoot = Path.Combine(card.Info.Path, "shared", "_work", workstream.Id);
        if (Directory.Exists(workstreamRoot))
            Process.Start("explorer.exe", $"\"{workstreamRoot}\"");
        else
            _toastService.ShowError($"“{workstream.Label}” has no work folder yet. Create one first.");
    }

    public string? CreateTodayGeneralWorkFolder(ProjectCardViewModel card, string featureName)
    {
        return CreateTodayWorkFolder(card.Info.Path, workstreamId: null, featureName);
    }

    public string? CreateTodayWorkstreamWorkFolder(ProjectCardViewModel card, WorkstreamCardItem workstream, string featureName)
    {
        return CreateTodayWorkFolder(card.Info.Path, workstream.Id, featureName);
    }

    public void OpenAgentTerminal(ProjectCardViewModel card, string agent)
    {
        if (!Directory.Exists(card.Info.Path)) return;
        OpenAgentAtPath(card.Info.Path, agent);
    }

    private string? CreateTodayWorkFolder(string projectPath, string? workstreamId, string featureName)
    {
        try
        {
            var today = DateTime.Today;
            var year = today.ToString("yyyy");
            var yearMonth = today.ToString("yyyyMM");
            var day = today.ToString("yyyyMMdd");
            var safeFeature = NormalizeWorkFolderSuffix(featureName);
            if (string.IsNullOrWhiteSpace(safeFeature))
            {
                _toastService.ShowError("The work folder wasn’t created because it has no name.");
                return null;
            }

            var baseRoot = string.IsNullOrWhiteSpace(workstreamId)
                ? Path.Combine(projectPath, "shared", "_work")
                : Path.Combine(projectPath, "shared", "_work", workstreamId);

            var target = string.IsNullOrWhiteSpace(workstreamId)
                ? Path.Combine(baseRoot, year, yearMonth, $"{day}_{safeFeature}")
                : Path.Combine(baseRoot, yearMonth, $"{day}_{safeFeature}");
            Directory.CreateDirectory(target);
            return target;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] Failed to create today work folder: {ex}");
            _toastService.ShowError($"The work folder wasn’t created. {ex.Message}");
            return null;
        }
    }

    private static string NormalizeWorkFolderSuffix(string value)
    {
        var trimmed = value.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return "";
        return Regex.Replace(trimmed, @"[\\/:*?""<>|]", "_");
    }

    private static void OpenTerminalAtPath(string path)
    {
        if (TryStart("wt.exe", $"-d \"{path}\"")) return;
        if (TryStart("pwsh.exe", $"-NoExit -Command \"Set-Location '{path}'\"")) return;
        TryStart("powershell.exe", $"-NoExit -Command \"Set-Location '{path}'\"");
    }

    private static void OpenAgentAtPath(string path, string agent)
    {
        if (TryStart("wt.exe", $"-d \"{path}\" -- pwsh.exe -NoExit -Command \"{agent}\"")) return;
        if (TryStart("pwsh.exe", $"-NoExit -Command \"Set-Location '{path}'; {agent}\"")) return;
        TryStart("powershell.exe", $"-NoExit -Command \"Set-Location '{path}'; {agent}\"");
    }

    private static bool TryStart(string exe, string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
            return true;
        }
        catch { return false; }
    }

    public void OpenInEditor(ProjectCardViewModel card) => OnOpenInEditor?.Invoke(card.Info);

    public void OpenInTimeline(ProjectCardViewModel card) => OnOpenInTimeline?.Invoke(card.Info);

    public string ShowAllButtonLabel => ShowAllTasks
        ? $"Show top {TodayQueueLimit}"
        : $"Show all {MatchingTaskCount}";

    public bool CanToggleShowAll => ShowAllTasks || MatchingTaskCount > TodayQueueLimit;

    [RelayCommand]
    private void ToggleShowAll()
    {
        ShowAllTasks = !ShowAllTasks;
        OnPropertyChanged(nameof(ShowAllButtonLabel));
        OnPropertyChanged(nameof(CanToggleShowAll));
        ApplyProjectFilter();
    }
}
