using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using Curia.Platform;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;

namespace Curia.ViewModels;

public partial class MemoryViewModel : ObservableObject
{
    private readonly ProjectDiscoveryService _discovery;
    private readonly MemoryService _service;
    private readonly MemoryCatalogService _catalog;
    private readonly AgentHubService _hub;
    private readonly ConfigService _config;
    private readonly CaptureService _capture;
    private readonly TodayQueueService? _queue;
    private readonly McpGlobalSetupService _mcpSetup;

    public MemoryViewModel(ProjectDiscoveryService discovery, MemoryService service,
        MemoryCatalogService catalog, AgentHubService hub, ConfigService config, CaptureService capture,
        TodayQueueService? queue = null, McpGlobalSetupService? mcpSetup = null)
    {
        _discovery = discovery;
        _service = service;
        _catalog = catalog;
        _hub = hub;
        _config = config;
        _capture = capture;
        _queue = queue;
        _mcpSetup = mcpSetup ?? new McpGlobalSetupService();
        SelectedCategory = CategoryOptions.FirstOrDefault();
        SelectedApproveCategory = ApproveCategories[0];
        RefreshMcpSetup();
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) => RefreshLocalizedTexts());
    }

    private void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(ConnectionBadgeLabel));
        OnPropertyChanged(nameof(ReviewSectionLabel));
        OnPropertyChanged(nameof(HandoffsTabLabel));
        OnPropertyChanged(nameof(ProposalsTabLabel));
        OnPropertyChanged(nameof(DuplicatesTabLabel));
        OnPropertyChanged(nameof(ProposalSelectionHint));
        OnPropertyChanged(nameof(SupersedesText));
        OnPropertyChanged(nameof(HeldByText));
        OnPropertyChanged(nameof(ConsolidationReasonLine));
        OnPropertyChanged(nameof(ProposalPreview));
        OnPropertyChanged(nameof(ConsolidationPreview));
        RebuildCategoryOptions();
        RebuildApproveCategories();
        NotifyHandoffListChanged();
        OnPropertyChanged(nameof(ApproveOutcome));
        OnPropertyChanged(nameof(EntryCategoryLabel));
        Filter();
        RebuildSharingItems();
        RebuildOverview();
        RebuildWorkRootCandidates(Project);
        RefreshMcpSetup();
        ProposalPreview?.RefreshAllLocalizedTexts();
        ConsolidationPreview?.RefreshLocalizedTexts();
    }

    [ObservableProperty] private List<ProjectInfo> projects = [];
    [ObservableProperty] private ProjectInfo? project;
    [ObservableProperty] private string[] streams = [];
    [ObservableProperty] private string stream = "(Project)";
    [ObservableProperty] private string query = "";
    [ObservableProperty] private string kind = "All";
    [ObservableProperty] private List<MemoryFile> files = [];
    [ObservableProperty] private MemoryFile? file;
    [ObservableProperty] private List<MemoryFileGroup> fileGroups = [];
    [ObservableProperty] private MemoryFileItem? selectedFileItem;
    [ObservableProperty] private List<MemoryCategoryOption> categoryOptions = BuildCategoryOptions();
    [ObservableProperty] private MemoryCategoryOption? selectedCategory;
    [ObservableProperty] private List<MemoryFileItem> sharingItems = [];
    [ObservableProperty] private MemoryFileItem? selectedSharingItem;
    [ObservableProperty] private string status = "";
    [ObservableProperty] private string root = "";
    private List<string> _additionalRoots = [];
    [ObservableProperty] private List<WorkRootCandidate> workRootCandidates = [];
    public bool HasWorkRootCandidates => WorkRootCandidates.Count > 0;
    [ObservableProperty] private bool enabled;
    [ObservableProperty] private bool intake;
    [ObservableProperty] private bool shareTitles;
    [ObservableProperty] private bool shareHandoffs;
    [ObservableProperty] private bool tasks;
    [ObservableProperty] private bool mcpHandoffs;
    private MemoryEntry? _entry;
    private bool _replacingRows;
    public MemoryEntry? Entry
    {
        get => _entry;
        // The list clears its selection while the selected row is replaced. Keep the record open until the new one is set.
        set { if (!_replacingRows && SetProperty(ref _entry, value)) OnEntryChanged(value); }
    }
    [ObservableProperty] private System.Collections.ObjectModel.ObservableCollection<MemoryEntry> visibleEntries = [];
    [ObservableProperty] private string handoffFilter = "Accepted";
    [ObservableProperty] private string entryError = "";
    [ObservableProperty] private string correction = "";
    [ObservableProperty] private MemorySnapshot? snapshot;
    [ObservableProperty] private bool ready;
    [ObservableProperty] private List<ProposalReceipt> proposals = [];
    [ObservableProperty] private ProposalReceipt? proposal;
    [ObservableProperty] private List<ProposalReceipt> selectedProposals = [];
    [ObservableProperty] private TaskProposalPreview? proposalPreview;
    [ObservableProperty] private List<string> bulkResults = [];
    [ObservableProperty] private bool bulkBusy;
    [ObservableProperty] private List<ConsolidationCandidate> consolidationCandidates = [];
    [ObservableProperty] private ConsolidationCandidate? consolidationCandidate;
    [ObservableProperty] private string mergedText = "";
    [ObservableProperty] private ConsolidationMergePreview? consolidationPreview;
    [ObservableProperty] private bool consolidationBusy;

    // Simplified navigation & settings state
    [ObservableProperty] private string selectedSection = "Sharing";
    [ObservableProperty] private bool isSharingDetail;
    [ObservableProperty] private MemoryOverview? overview;
    private MemorySetupCheck? _setupCheck;
    [ObservableProperty] private string selectedReviewKind = "Handoffs";
    [ObservableProperty] private bool isConnectionOpen;
    [ObservableProperty] private bool showAdvancedConnection;
    [ObservableProperty] private List<ApproveCategoryOption> approveCategories = BuildApproveCategories();
    [ObservableProperty] private ApproveCategoryOption? selectedApproveCategory;

    public bool IsFilesSection => SelectedSection == "Files";
    public bool IsSharingSection => SelectedSection == "Sharing";
    public bool IsReviewSection => SelectedSection == "Review";
    public bool IsHistorySection => SelectedSection == "History";
    /// <summary>The raw text AI tools read, in place of the records.</summary>
    public bool IsRawVisible => IsSharingSection && IsSharingDetail;
    public bool IsListVisible => !IsFilesSection && !IsRawVisible;
    public bool IsRecordsView => IsHistorySection || IsSharingSection || (IsReviewSection && IsHandoffsReview);

    public string ConnectionBadgeTooltip => Loc.Get("Str_Memory_ConnectionTooltip");
    private int SetupMissingCount => Overview?.Tools.Count(t => t.Ready == false) ?? 0;
    /// <summary>Whether the setup files are in place. Curia cannot see whether a tool really read them.</summary>
    public string ConnectionState => Overview == null || _setupCheck == null ? "Off" : SetupMissingCount > 0 ? "Setup" : "Ready";

    /// <summary>Shown above the records only when something keeps them from being shared.</summary>
    public string ConnectionNotice => Snapshot?.Options switch
    {
        null => "",
        { Enabled: false } => Loc.Get("Str_Memory_NoticeOff"),
        { ShareHandoffs: false } => Loc.Get("Str_Memory_NoticeHandoffsOff"),
        _ when SetupMissingCount > 0 => Loc.Format("Str_Memory_NoticeSetupFormat",
            string.Join(Loc.Get("Str_Memory_ListSeparator"), Overview!.Tools.Where(t => t.Ready == false).Select(t => t.Name))),
        _ => ""
    };

    public string ShareHeadline => Snapshot switch
    {
        null => "",
        { Delivered.Count: 0 } => Loc.Get("Str_Memory_ShareHeadlineNone"),
        { Delivered.Count: 1 } => Loc.Get("Str_Memory_ShareHeadlineOne"),
        _ => Loc.Format("Str_Memory_ShareHeadlineFormat", Snapshot.Delivered.Count)
    };

    public string ShareSubline => !IsConnectionEnabled ? ""
        : Snapshot!.SharedTasks.Count > 0 ? Loc.Format("Str_Memory_ShareSublineTasksFormat", Snapshot.SharedTasks.Count)
        : Loc.Get("Str_Memory_ShareSubline");
    public bool IsHandoffsReview => SelectedReviewKind == "Handoffs";
    public bool IsProposalsReview => SelectedReviewKind == "Proposals";
    public bool IsDuplicatesReview => SelectedReviewKind == "Duplicates";

    public bool IsModeOff => !Enabled;
    public bool IsModeReadOnly => Enabled && !Intake && !Tasks;
    public bool IsModeTwoWay => Enabled && (Intake || Tasks);

    public bool IsConnectionEnabled => Snapshot?.Options.Enabled == true;
    public string ConnectionBadgeLabel => Snapshot?.Options switch
    {
        null => Loc.Get("Str_Memory_Connection"),
        { Enabled: false } => Loc.Get("Str_Memory_ConnectionOff"),
        _ when _setupCheck == null => Loc.Get("Str_Memory_ConnectionChecking"),
        _ when SetupMissingCount > 0 => Loc.Format("Str_Memory_ConnectionSetupFormat", SetupMissingCount),
        _ => Loc.Format("Str_Memory_ConnectionReadyFormat", Overview?.Tools.Count ?? 0)
    };
    public bool HasUnsavedConnection
    {
        get
        {
            var saved = Snapshot?.Options;
            if (saved == null) return false;
            var currentRoots = GetSelectedRoots();
            var savedRoots = saved.AllRoots().Select(NormalizePathForCompare).ToList();
            return !currentRoots.SequenceEqual(savedRoots, StringComparer.OrdinalIgnoreCase) ||
                   Enabled != saved.Enabled ||
                   Intake != saved.Intake ||
                   ShareTitles != saved.ShareTitles ||
                   ShareHandoffs != saved.ShareHandoffs ||
                   Tasks != saved.Tasks ||
                   (Intake && McpHandoffs) != saved.McpHandoffs;
        }
    }

    public bool HasFiles => FileGroups.Count > 0;
    public bool HasNoFiles => FileGroups.Count == 0;
    public bool HasSelectedFile => SelectedFileItem != null;
    public bool CanOpenEditor => Project != null && SelectedFileItem?.Source.Editable != null;
    public bool CanOpenFileInExplorer => !string.IsNullOrWhiteSpace(SelectedFileItem?.Source.FilePath);
    public bool CanCopyFile => SelectedFileItem != null && !string.IsNullOrWhiteSpace(SelectedFileItem.Body);
    public bool HasSharingItems => SharingItems.Count > 0;
    public bool HasNoSharingItems => SharingItems.Count == 0;
    public bool HasSelectedSharingItem => SelectedSharingItem != null;
    public bool CanOpenSharingItemInExplorer => !string.IsNullOrWhiteSpace(SelectedSharingItem?.Source.FilePath);
    public bool CanCopySharingItem => SelectedSharingItem != null && !string.IsNullOrWhiteSpace(SelectedSharingItem.Body);
    public bool HasQuery => !string.IsNullOrWhiteSpace(Query) || Kind != "All";
    public bool IsAiPreviewFilter => Kind == "Preview";
    public bool HasWorkstreams => Streams.Length > 1;

    public int HandoffCount => Snapshot?.Entries.Count ?? 0;
    public int PendingHandoffCount => Snapshot?.Entries.Count(e => e.State == "Review") ?? 0;
    public int PendingProposalCount => Proposals.Count(p => p.State is "Pending" or "Check outcome" or "Sync pending" or "Applying");
    public int ConsolidationCount => ConsolidationCandidates.Count;
    public int ReviewBadgeCount => PendingHandoffCount + PendingProposalCount + ConsolidationCount;

    public string ReviewSectionLabel => ReviewBadgeCount > 0
        ? Loc.Format("Str_Memory_ReviewWithCountFormat", ReviewBadgeCount)
        : Loc.Get("Str_Memory_Review");
    public string HandoffsTabLabel => PendingHandoffCount > 0
        ? Loc.Format("Str_Memory_HandoffsWithCountFormat", PendingHandoffCount)
        : Loc.Get("Str_Memory_Handoffs");
    public string ProposalsTabLabel => PendingProposalCount > 0
        ? Loc.Format("Str_Memory_TaskProposalsWithCountFormat", PendingProposalCount)
        : Loc.Get("Str_Memory_TaskProposals");
    public string DuplicatesTabLabel => ConsolidationCount > 0
        ? Loc.Format("Str_Memory_DuplicatesWithCountFormat", ConsolidationCount)
        : Loc.Get("Str_Memory_Duplicates");

    public bool HasHandoffEntries => HandoffCount > 0;
    public bool HasNoHandoffEntries => HandoffCount == 0;
    public bool HasSelectedEntry => Entry != null;
    public bool HasVisibleEntries => VisibleEntries.Count > 0;
    public bool HasNoVisibleEntries => VisibleEntries.Count == 0;

    public bool IsInboxFilter => HandoffFilter == "Inbox";
    public string EmptyFilterTitle => Loc.Get($"Str_Memory_Empty{HandoffFilter}Title");
    public string EmptyFilterHint => Loc.Get($"Str_Memory_Empty{HandoffFilter}Hint");

    public string ClosedRetentionHint => Loc.Format("Str_Memory_ClosedRetentionFormat", MemoryService.ClosedRetentionDays);

    // Which actions apply depends only on the state. Ready disables them while a change is being saved.
    public bool IsEntryOpen => Entry?.State is "Review" or "Daily";
    public bool IsEntryLocked => Entry != null && !IsEntryOpen;
    public bool IsEntryApproved => Entry?.State == "Approved";
    /// <summary>Excluding is rarely needed and cannot be undone, so it is in the menu.</summary>
    public bool HasEntryMenu => IsEntryOpen || IsEntryApproved;
    public bool IsEntryDirty => IsEntryOpen && Correction != Entry!.Text;
    public string EntryCategoryLabel => IsEntryApproved
        ? ApproveCategories.FirstOrDefault(c => c.Key == Entry!.Category)?.Label ?? "" : "";

    /// <summary>What approving the selected handoff changes. For other states the description at the top is enough.</summary>
    public string ApproveOutcome
    {
        get
        {
            if (!IsEntryOpen) return "";
            var category = SelectedApproveCategory?.Key ?? "Fact";
            var file = category == "Decision" ? "decision_log/approved.md" : "memory/" + category + ".md";
            var shared = Snapshot?.Options is { Enabled: true, ShareHandoffs: true };
            return Loc.Format("Str_Memory_ApproveOutcomeFormat", file) + "\n" +
                Loc.Get(shared ? "Str_Memory_ApproveOutcomeShared" : "Str_Memory_ApproveOutcomeNotShared");
        }
    }

    public bool CanKeepAsFollowUp => Ready && Entry?.State == "Review" && Entry.Note.Supersedes != null;
    /// <summary>Which AI tool took the record out, and why.</summary>
    public string HeldByText => Entry is { IsHeldByAi: true, HeldBy: { } by }
        ? Loc.Format("Str_Memory_HeldByFormat", MemoryOverview.ToolName(by.Source), by.Summary) : "";
    public bool HasEntryEvidence => (Entry?.Note.Evidence.Length ?? 0) > 0;
    public bool HasEntryNext => !string.IsNullOrWhiteSpace(Entry?.Note.Next);
    public bool HasEntrySupersedes => !string.IsNullOrWhiteSpace(Entry?.Note.Supersedes);

    public bool HasProposals => Proposals.Count > 0;
    public bool HasNoProposals => Proposals.Count == 0;
    public bool HasBulkResults => BulkResults.Count > 0;
    public string ProposalSelectionHint => SelectedProposals.Count == 0
        ? Loc.Get("Str_Memory_ProposalSelectHint")
        : Loc.Format(SelectedProposals.Count == 1
            ? "Str_Memory_ProposalSelectedOneFormat"
            : "Str_Memory_ProposalSelectedManyFormat", SelectedProposals.Count);

    public bool HasConsolidationCandidates => ConsolidationCandidates.Count > 0;
    public bool HasNoConsolidationCandidates => ConsolidationCandidates.Count == 0;
    public bool HasProposalPreview => ProposalPreview != null;
    public bool HasConsolidationCandidate => ConsolidationCandidate != null;
    public bool HasConsolidationPreview => ConsolidationPreview != null;
    public bool CanSingleDecide => Ready && !BulkBusy && !ConsolidationBusy;
    public bool CanBulkPreview => Ready && !BulkBusy && SelectedProposals.Count > 0;
    public bool CanBulkDecide => Ready && !BulkBusy && ProposalPreview != null;
    public bool CanPreviewConsolidation => Ready && !ConsolidationBusy && ConsolidationCandidate != null && !string.IsNullOrWhiteSpace(MergedText);
    public bool CanConfirmConsolidation => Ready && !ConsolidationBusy && ConsolidationPreview != null;
    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);

    public string SupersedesText => Entry?.Note.Supersedes is { Length: > 0 } text
        ? Loc.Format("Str_Memory_SupersedesFormat", text)
        : "";

    public string ConsolidationReasonLine => ConsolidationCandidate == null
        ? ""
        : Loc.Format("Str_Memory_ReasonFormat", ConsolidationCandidate.Reason);

    public Action? ClearProposalSelection;
    /// <summary>Raised after a handoff was handled, so the page can move the keyboard focus to the next one.</summary>
    public Action? EntryAdvanced;

    [RelayCommand]
    private void SelectSection(string section)
    {
        if (section is not ("Files" or "Sharing" or "Review" or "History")) return;
        SelectedSection = section;
        IsSharingDetail = false;
        IsConnectionOpen = false;
        // Clicking the selected segment must not clear it.
        OnSelectedSectionChanged(section);
        if (section == "Review") AutoSelectNonEmptyReviewKind();
    }

    /// <summary>Shows the raw resume, the exclusion rules or the setup text behind the records.</summary>
    [RelayCommand]
    private void ShowSharingDetail(string? name)
    {
        SelectedSection = "Sharing";
        IsSharingDetail = true;
        IsConnectionOpen = false;
        SelectedSharingItem = SharingItems.FirstOrDefault(i => i.Source.Name == name) ?? SelectedSharingItem;
    }

    [RelayCommand]
    private void CloseSharingDetail() => IsSharingDetail = false;

    /// <summary>Turns sharing of one record on or off. The list keeps its order, so the row does not move away.</summary>
    public async Task SetSharedAsync(string id, bool shared)
    {
        // Switches clicked in quick succession are saved one after another.
        await _sharing.WaitAsync();
        try
        {
            if (!Ready || Snapshot?.Entries.FirstOrDefault(e => e.Note.RequestId == id) is not { } target) return;
            // Show why it is or is not shared, unless an edit of another record would be lost.
            if (!IsEntryDirty) Entry = VisibleEntries.FirstOrDefault(e => e.Note.RequestId == id) ?? Entry;
            await ReloadAsync(false, action: shared ? "Unhold" : "Hold", target: target);
        }
        finally { _sharing.Release(); }
    }

    private readonly SemaphoreSlim _sharing = new(1, 1);

    private void RebuildOverview()
    {
        Overview = Snapshot is { Options.Enabled: true } data
            ? MemoryOverview.Build(data, _setupCheck, PendingHandoffCount) : null;
        foreach (var name in new[] { nameof(ConnectionState), nameof(ConnectionNotice), nameof(ConnectionBadgeLabel),
            nameof(ConnectionBadgeTooltip), nameof(ShareHeadline), nameof(ShareSubline) })
            OnPropertyChanged(name);
    }

    partial void OnIsSharingDetailChanged(bool value)
    {
        OnPropertyChanged(nameof(IsRawVisible));
        OnPropertyChanged(nameof(IsListVisible));
    }

    [RelayCommand]
    private void SelectFileItem(MemoryFileItem? item)
    {
        if (item == null) return;
        SelectedFileItem = item;
        File = item.Source;
    }

    /// <summary>Opens a relative link of the shown file when it points to another record on this page.</summary>
    public void OpenRecordLink(string link)
    {
        var relative = Uri.UnescapeDataString(link.Split('#')[0]);
        if (relative == "" || Path.GetDirectoryName(SelectedFileItem?.Source.FilePath) is not { } folder) return;
        string target;
        try { target = Path.GetFullPath(Path.Combine(folder, relative)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { target = ""; }
        // Stored paths can mix both kinds of slashes.
        bool IsTarget(MemoryFile f) => target != "" && f.FilePath != null &&
            string.Equals(Path.GetFullPath(f.FilePath), target, StringComparison.OrdinalIgnoreCase);
        MemoryFileItem? Find() => FileGroups.SelectMany(g => g.Items).FirstOrDefault(i => IsTarget(i.Source));
        if (Find() == null && _all.Any(IsTarget))
            ClearSearch();
        if (Find() is { } item)
        {
            var group = FileGroups.First(g => g.Items.Contains(item));
            group.IsExpanded = true;
            if (!group.VisibleItems.Contains(item)) group.IsShowingAll = true;
            SelectFileItem(item);
        }
        else Status = Loc.Format("Str_Memory_LinkNotFoundFormat", relative);
    }

    [RelayCommand]
    private void OpenFileInExplorer() => RevealInExplorer(SelectedFileItem?.Source.FilePath);

    [RelayCommand]
    private void OpenSharingItemInExplorer() => RevealInExplorer(SelectedSharingItem?.Source.FilePath);

    private void RevealInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (System.IO.File.Exists(path))
            {
                OsShell.RevealFile(path);
                return;
            }
            var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                OsShell.OpenFolder(dir);
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    [RelayCommand]
    private void CopyFileContent()
    {
        if (SelectedFileItem == null || string.IsNullOrWhiteSpace(SelectedFileItem.Body)) return;
        try
        {
            AppUi.SetClipboardText(SelectedFileItem.Body);
            Status = Loc.Get("Str_Memory_CopiedStatus");
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    [RelayCommand]
    private void CopySharingContent()
    {
        if (SelectedSharingItem == null || string.IsNullOrWhiteSpace(SelectedSharingItem.Body)) return;
        try
        {
            AppUi.SetClipboardText(SelectedSharingItem.Body);
            Status = Loc.Get("Str_Memory_CopiedStatus");
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    [RelayCommand]
    private void SelectReviewKind(string reviewKind)
    {
        if (reviewKind is not ("Handoffs" or "Proposals" or "Duplicates")) return;
        SelectedReviewKind = reviewKind;
    }

    private static string FilterOf(MemoryEntry e) => e.State switch
    {
        "Review" => "Inbox",
        "Daily" or "Approved" => "Accepted",
        // Stale is here too: there is nothing left to decide once the evidence changed.
        _ => "Done"
    };

    /// <summary>What is shared next comes first. With keepOrder the rows stay where they are and new ones go on top.</summary>
    private void RebuildVisibleEntries(IReadOnlyList<string>? keepOrder = null)
    {
        var list = (Snapshot?.Entries ?? []).Where(e => FilterOf(e) == HandoffFilter);
        if (HandoffFilter == "Accepted")
        {
            var order = keepOrder?.ToList();
            list = order != null ? list.OrderBy(e => order.IndexOf(e.Note.RequestId))
                : list.OrderBy(e => e.Delivery == "Focus" ? 0 : e.IsDelivered ? 1 : e.Held ? 3 : 2);
        }
        else list = list.OrderBy(_ => 0);
        var rows = ((IOrderedEnumerable<MemoryEntry>)list).ThenByDescending(e => e.Received).ToList();
        if (!rows.Select(e => e.Note.RequestId).SequenceEqual(VisibleEntries.Select(e => e.Note.RequestId)))
        {
            VisibleEntries = [.. rows];
            return;
        }
        // Same records: replace only the rows that changed, so the list does not flash or lose its scroll position.
        _replacingRows = true;
        try
        {
            for (var i = 0; i < rows.Count; i++)
                if (!SameRow(VisibleEntries[i], rows[i])) VisibleEntries[i] = rows[i];
        }
        finally { _replacingRows = false; }
        NotifyHandoffListChanged();
    }

    private static bool SameRow(MemoryEntry a, MemoryEntry b) =>
        a.Version == b.Version && a.State == b.State && a.Held == b.Held && a.HeldBy?.RequestId == b.HeldBy?.RequestId && a.Delivery == b.Delivery &&
        a.Category == b.Category && a.Correction == b.Correction && a.Received == b.Received && a.Closed == b.Closed &&
        a.EvidenceVersions.SequenceEqual(b.EvidenceVersions);

    /// <summary>Keeps the same record selected while it is listed, otherwise moves on to the one below it.</summary>
    private void SelectEntry(string? id, IReadOnlyList<string> previousOrder)
    {
        var index = id == null ? -1 : previousOrder.ToList().IndexOf(id);
        var candidates = new[] { id }.Concat(index < 0 ? []
            : previousOrder.Skip(index + 1).Concat(previousOrder.Take(index).Reverse()));
        Entry = candidates.Select(c => VisibleEntries.FirstOrDefault(e => e.Note.RequestId == c))
            .FirstOrDefault(e => e != null) ?? VisibleEntries.FirstOrDefault();
    }

    partial void OnHandoffFilterChanged(string value)
    {
        RebuildVisibleEntries();
        SelectEntry(null, []);
    }

    partial void OnVisibleEntriesChanged(System.Collections.ObjectModel.ObservableCollection<MemoryEntry> value) => NotifyHandoffListChanged();

    private void NotifyHandoffListChanged()
    {
        foreach (var name in new[] { nameof(HasVisibleEntries), nameof(HasNoVisibleEntries), nameof(IsInboxFilter),
            nameof(EmptyFilterTitle), nameof(EmptyFilterHint) })
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private void ToggleConnection()
    {
        IsConnectionOpen = !IsConnectionOpen;
        if (IsConnectionOpen)
        {
            McpSetupStatus = "";
            RefreshMcpSetup();
        }
    }

    [RelayCommand]
    private void ToggleAdvancedConnection() => ShowAdvancedConnection = !ShowAdvancedConnection;

    // ───────────── グローバル MCP セットアップ ─────────────

    [ObservableProperty] private List<McpClientItem> mcpClients = [];
    [ObservableProperty] private string mcpSetupStatus = "";
    [ObservableProperty] private bool showMcpManualGuide;

    public bool HasMcpSetupStatus => !string.IsNullOrWhiteSpace(McpSetupStatus);
    public string McpExecutablePath => _mcpSetup.GetExecutablePath() ?? "";
    public bool HasMcpExecutablePath => !string.IsNullOrWhiteSpace(McpExecutablePath);
    public bool IsCurrentScopeMcpEnabled => Snapshot?.Options is { Enabled: true } o && (o.Tasks || o.Intake && o.McpHandoffs);
    public bool ShowScopeMcpHint => !IsCurrentScopeMcpEnabled;
    public bool CanRegisterAllMcp => HasMcpExecutablePath && McpClients.Any(c => c.CanRegister && !c.IsConfigured);
    public string McpManualGuideText => _mcpSetup.BuildManualGuide(
        Snapshot is { Options.Enabled: true } s ? Path.GetFileName(s.Folder) : null);

    partial void OnMcpSetupStatusChanged(string value) => OnPropertyChanged(nameof(HasMcpSetupStatus));
    partial void OnMcpClientsChanged(List<McpClientItem> value) => OnPropertyChanged(nameof(CanRegisterAllMcp));

    [RelayCommand]
    private void RefreshMcpSetup()
    {
        var hasExe = HasMcpExecutablePath;
        var statuses = _mcpSetup.GetAllStatuses();
        McpClients = statuses.Select(s => BuildMcpClientItem(s, hasExe)).ToList();
        OnPropertyChanged(nameof(McpExecutablePath));
        OnPropertyChanged(nameof(HasMcpExecutablePath));
        OnPropertyChanged(nameof(McpManualGuideText));
        OnPropertyChanged(nameof(CanRegisterAllMcp));
    }

    [RelayCommand]
    private void RegisterMcpClient(string? clientKey)
    {
        if (string.IsNullOrWhiteSpace(clientKey)) return;
        try
        {
            var status = _mcpSetup.Register(clientKey);
            RefreshMcpSetup();
            McpSetupStatus = Loc.Format("Str_Memory_McpRegisteredFormat", status.Name);
        }
        catch (Exception ex)
        {
            RefreshMcpSetup();
            McpSetupStatus = ex.Message;
        }
    }

    [RelayCommand]
    private void UnregisterMcpClient(string? clientKey)
    {
        if (string.IsNullOrWhiteSpace(clientKey)) return;
        try
        {
            var status = _mcpSetup.Unregister(clientKey);
            RefreshMcpSetup();
            McpSetupStatus = Loc.Format("Str_Memory_McpUnregisteredFormat", status.Name);
        }
        catch (Exception ex)
        {
            RefreshMcpSetup();
            McpSetupStatus = ex.Message;
        }
    }

    [RelayCommand]
    private void RegisterAllMcpClients()
    {
        var targets = McpClients.Where(c => c.CanRegister && !c.IsConfigured).ToList();
        if (targets.Count == 0)
        {
            McpSetupStatus = Loc.Get("Str_Memory_McpAllAlreadyConfigured");
            return;
        }

        var succeeded = new List<string>();
        var errors = new List<string>();
        foreach (var target in targets)
        {
            try
            {
                var status = _mcpSetup.Register(target.Key);
                succeeded.Add(status.Name);
            }
            catch (Exception ex)
            {
                errors.Add($"{target.Name}: {ex.Message}");
            }
        }

        RefreshMcpSetup();
        if (errors.Count == 0)
        {
            McpSetupStatus = Loc.Format("Str_Memory_McpRegisteredAllFormat", string.Join(", ", succeeded));
        }
        else if (succeeded.Count > 0)
        {
            McpSetupStatus = Loc.Format("Str_Memory_McpRegisteredPartialFormat",
                string.Join(", ", succeeded), string.Join(" / ", errors));
        }
        else
        {
            McpSetupStatus = string.Join(" / ", errors);
        }
    }

    [RelayCommand]
    private void CopyMcpSnippet(string? target)
    {
        try
        {
            var text = string.IsNullOrWhiteSpace(target) || target == "all"
                ? McpManualGuideText
                : _mcpSetup.BuildSnippet(target);
            AppUi.SetClipboardText(text);
            McpSetupStatus = Loc.Get("Str_Memory_McpCopied");
        }
        catch (Exception ex)
        {
            McpSetupStatus = ex.Message;
        }
    }

    [RelayCommand]
    private void ToggleMcpManualGuide() => ShowMcpManualGuide = !ShowMcpManualGuide;

    [RelayCommand]
    private void OpenMcpConfigFolder(string? configPath) => RevealInExplorer(configPath);

    private McpClientItem BuildMcpClientItem(McpClientStatus status, bool hasExe)
    {
        var stateLabel = status.State switch
        {
            McpClientState.Configured => Loc.Get("Str_Memory_McpStateConfigured"),
            McpClientState.Outdated => Loc.Get("Str_Memory_McpStateOutdated"),
            McpClientState.InvalidConfig => Loc.Get("Str_Memory_McpStateInvalid"),
            _ => Loc.Get("Str_Memory_McpStateNotConfigured")
        };

        var detailReason = status.State switch
        {
            McpClientState.Configured => Loc.Get("Str_Memory_McpDetailConfigured"),
            McpClientState.Outdated => status.Detail switch
            {
                "legacy_connection_id" => Loc.Get("Str_Memory_McpDetailLegacyId"),
                "path_mismatch" => Loc.Get("Str_Memory_McpDetailPathChanged"),
                _ => Loc.Get("Str_Memory_McpDetailOutdated")
            },
            McpClientState.InvalidConfig => Loc.Format("Str_Memory_McpDetailInvalidFormat", status.Detail ?? ""),
            _ => Loc.Get("Str_Memory_McpDetailNotConfigured")
        };

        var detailText = $"{status.ConfigPath} · {detailReason}";
        var actionLabel = status.State switch
        {
            McpClientState.Outdated => Loc.Get("Str_Memory_McpUpdate"),
            McpClientState.Configured => Loc.Get("Str_Memory_McpReapply"),
            _ => Loc.Get("Str_Memory_McpRegister")
        };

        var canRegister = hasExe && status.State != McpClientState.InvalidConfig;
        var canUnregister = status.State is McpClientState.Configured or McpClientState.Outdated;

        return new McpClientItem(
            status.Key,
            status.Name,
            status.ConfigPath,
            status.State,
            stateLabel,
            detailText,
            actionLabel,
            canRegister,
            canUnregister,
            _mcpSetup.BuildSnippet(status.Key));
    }

    [RelayCommand]
    private void SetConnectionMode(string mode)
    {
        switch (mode)
        {
            case "Off":
                Enabled = false;
                ShareTitles = false;
                Intake = false;
                ShareHandoffs = false;
                Tasks = false;
                McpHandoffs = false;
                break;
            case "ReadOnly":
                Enabled = true;
                ShareTitles = true;
                Intake = false;
                ShareHandoffs = false;
                Tasks = false;
                McpHandoffs = false;
                break;
            case "TwoWay":
                Enabled = true;
                ShareTitles = true;
                Intake = true;
                ShareHandoffs = true;
                break;
        }
    }

    [RelayCommand]
    private void ToggleAiPreviewFilter() => Kind = Kind == "Preview" ? "All" : "Preview";

    [RelayCommand]
    private void ClearSearch()
    {
        Query = "";
        Kind = "All";
        SelectedCategory = CategoryOptions.FirstOrDefault();
    }

    [RelayCommand]
    private Task ApproveEntryAsync() => Entry == null ? Task.CompletedTask : ReloadAsync(false, action: SelectedApproveCategory?.Key ?? "Fact");

    [RelayCommand]
    private async Task DecideAsync(string action)
    {
        var current = Project;
        var id = Id;
        if (current == null || Proposal == null) return;
        var scopeGen = _scopeGeneration;
        try
        {
            var outcome = await _service.DecideAsync(current, id, Proposal, action == "Approve", _capture);
            if (_scopeGeneration != scopeGen || Project != current || Id != id) return;
            await ReloadAsync(false);
            if (_scopeGeneration == scopeGen && Project == current && Id == id)
            {
                ProposalPreview = null;
                SelectedProposals = [];
                BulkResults = [];
                Proposal = null;
                ClearProposalSelection?.Invoke();
                Status = outcome;
            }
        }
        catch (Exception ex) { if (_scopeGeneration == scopeGen && Project == current && Id == id) Status = ex.Message; }
    }

    public string[] Kinds { get; } = ["All","Preview","Activity","Setup","Focus","Summary","Issues","Tasks","Index","Daily","Memory","Decision","History"];
    private List<MemoryFile> _all = [];
    private CancellationTokenSource? _read;
    private bool _switching;
    private int _generation;
    private int _scopeGeneration;
    private string Id => Stream == "(Project)" ? "" : Stream;
    public Action<ProjectInfo,string>? OpenEditor;
    public Action<ProjectInfo>? OpenWiki;

    public async Task OpenAsync(ProjectInfo? target = null, string? ws = null, string? section = null)
    {
        var request = ++_generation;
        // Switch the tab first so it survives a newer open request (page Loaded).
        if (section != null) SelectSectionCommand.Execute(section);
        try
        {
            var all = await _discovery.GetProjectInfoListAsync();
            if (request != _generation) return;
            var hidden = _config.LoadHiddenProjects();
            var key = target?.Path ?? Project?.Path;
            _switching = true;
            Projects = all.Where(p => !hidden.Contains(p.HiddenKey)).ToList();
            Project = Projects.FirstOrDefault(p => p.Path == key) ?? (target == null ? Projects.FirstOrDefault() : null);
            _switching = false;
            var loading = SelectProject(ws);
            await loading;
            // Review counts are only known after loading.
            if (section == "Review" && IsReviewSection) AutoSelectNonEmptyReviewKind();
        }
        catch (Exception ex) { if (request == _generation) Status = ex.Message; }
    }

    partial void OnProjectChanged(ProjectInfo? value)
    {
        OnPropertyChanged(nameof(CanOpenEditor));
        _additionalRoots = [];
        Root = "";
        RebuildWorkRootCandidates(value);
        if (!_switching) _ = SelectProject();
    }

    private Task SelectProject(string? ws = null)
    {
        _switching = true;
        Streams = ["(Project)", .. Project?.Workstreams.Where(w => !w.IsClosed).Select(w => w.Id) ?? []];
        if (!string.IsNullOrEmpty(ws) && !Streams.Contains(ws))
        {
            Project = null;
            Streams = ["(Project)"];
        }
        Stream = Streams.Contains(ws) ? ws! : Streams[0];
        _switching = false;
        return ReloadAsync(true);
    }

    partial void OnStreamsChanged(string[] value) => OnPropertyChanged(nameof(HasWorkstreams));
    partial void OnStreamChanged(string value) { if (!_switching && value != null) _ = ReloadAsync(true); }
    partial void OnQueryChanged(string value) { Filter(); OnPropertyChanged(nameof(HasQuery)); }
    partial void OnKindChanged(string value) { Filter(); OnPropertyChanged(nameof(HasQuery)); OnPropertyChanged(nameof(IsAiPreviewFilter)); }
    partial void OnSelectedCategoryChanged(MemoryCategoryOption? value)
    {
        if (value != null && Kind != value.Key) Kind = value.Key;
    }
    partial void OnFilesChanged(List<MemoryFile> value) { OnPropertyChanged(nameof(HasFiles)); OnPropertyChanged(nameof(HasNoFiles)); }
    partial void OnFileGroupsChanged(List<MemoryFileGroup> value) { OnPropertyChanged(nameof(HasFiles)); OnPropertyChanged(nameof(HasNoFiles)); }
    partial void OnFileChanged(MemoryFile? value) { OnPropertyChanged(nameof(HasSelectedFile)); OnPropertyChanged(nameof(CanOpenEditor)); }
    partial void OnSelectedFileItemChanged(MemoryFileItem? oldValue, MemoryFileItem? newValue)
    {
        if (oldValue != null) oldValue.IsSelected = false;
        if (newValue != null) newValue.IsSelected = true;
        File = newValue?.Source;
        OnPropertyChanged(nameof(HasSelectedFile));
        OnPropertyChanged(nameof(CanOpenEditor));
        OnPropertyChanged(nameof(CanOpenFileInExplorer));
        OnPropertyChanged(nameof(CanCopyFile));
    }
    partial void OnSharingItemsChanged(List<MemoryFileItem> value) { OnPropertyChanged(nameof(HasSharingItems)); OnPropertyChanged(nameof(HasNoSharingItems)); }
    partial void OnSelectedSharingItemChanged(MemoryFileItem? value)
    {
        OnPropertyChanged(nameof(HasSelectedSharingItem));
        OnPropertyChanged(nameof(CanOpenSharingItemInExplorer));
        OnPropertyChanged(nameof(CanCopySharingItem));
    }
    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnSelectedSectionChanged(string value)
    {
        OnPropertyChanged(nameof(IsFilesSection));
        OnPropertyChanged(nameof(IsSharingSection));
        OnPropertyChanged(nameof(IsReviewSection));
        OnPropertyChanged(nameof(IsHistorySection));
        OnPropertyChanged(nameof(IsRawVisible));
        OnPropertyChanged(nameof(IsListVisible));
        OnPropertyChanged(nameof(IsRecordsView));
        HandoffFilter = value switch { "Review" => "Inbox", "History" => "Done", "Sharing" => "Accepted", _ => HandoffFilter };
    }

    partial void OnSelectedReviewKindChanged(string value)
    {
        OnPropertyChanged(nameof(IsHandoffsReview));
        OnPropertyChanged(nameof(IsProposalsReview));
        OnPropertyChanged(nameof(IsDuplicatesReview));
        OnPropertyChanged(nameof(IsRecordsView));
    }

    partial void OnRootChanged(string value)
    {
        OnPropertyChanged(nameof(HasUnsavedConnection));
        UpdateWorkRootSelection();
    }

    partial void OnWorkRootCandidatesChanged(List<WorkRootCandidate> value)
        => OnPropertyChanged(nameof(HasWorkRootCandidates));

    [RelayCommand]
    private void SelectWorkRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var target = NormalizePathForCompare(path);
        var current = GetSelectedRoots();
        var existingIndex = current.FindIndex(r => string.Equals(r, target, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            if (current.Count <= 1) return;
            current.RemoveAt(existingIndex);
        }
        else
        {
            current.Add(target);
        }
        ApplySelectedRoots(current);
    }

    public void AddOrSelectWorkRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var target = NormalizePathForCompare(path);
        var current = GetSelectedRoots();
        if (!current.Contains(target, StringComparer.OrdinalIgnoreCase))
            current.Add(target);
        ApplySelectedRoots(current);
        RebuildWorkRootCandidates(Project);
    }

    private List<string> GetSelectedRoots()
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? p)
        {
            var n = NormalizePathForCompare(p);
            if (!string.IsNullOrEmpty(n) && seen.Add(n)) list.Add(n);
        }
        Add(Root);
        foreach (var r in _additionalRoots) Add(r);
        return list;
    }

    private void ApplySelectedRoots(List<string> roots)
    {
        _additionalRoots = roots.Count > 1 ? roots.Skip(1).ToList() : [];
        var primary = roots.Count > 0 ? roots[0] : "";
        if (!string.Equals(Root, primary, StringComparison.Ordinal))
            Root = primary;
        else
        {
            OnPropertyChanged(nameof(HasUnsavedConnection));
            UpdateWorkRootSelection();
        }
    }

    private void RebuildWorkRootCandidates(ProjectInfo? project)
    {
        var items = new List<WorkRootCandidate>();
        if (project != null && Directory.Exists(project.Path))
        {
            var projectRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.Path));
            items.Add(new WorkRootCandidate(Loc.Get("Str_Memory_WorkRootProjectRoot"), projectRoot));

            var repos = new List<(string Label, string FullPath, bool IsGit)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { projectRoot };

            void AddSubDirs(string parentDir, bool onlyGit)
            {
                if (!Directory.Exists(parentDir) || IsReparsePoint(parentDir)) return;
                try
                {
                    foreach (var dir in Directory.GetDirectories(parentDir))
                    {
                        var name = Path.GetFileName(dir);
                        if (string.IsNullOrEmpty(name) || name.StartsWith(".", StringComparison.Ordinal)) continue;
                        if (IsReparsePoint(dir)) continue;

                        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
                        if (!seen.Add(full)) continue;

                        var isGit = Directory.Exists(Path.Combine(full, ".git")) || System.IO.File.Exists(Path.Combine(full, ".git"));
                        if (onlyGit && !isGit) continue;

                        var rel = Path.GetRelativePath(projectRoot, full);
                        var label = isGit ? $"{rel} (Git)" : rel;
                        repos.Add((label, full, isGit));
                    }
                }
                catch { }
            }

            AddSubDirs(Path.Combine(projectRoot, "development", "source"), onlyGit: false);
            AddSubDirs(Path.Combine(projectRoot, "development"), onlyGit: true);

            foreach (var r in repos.OrderByDescending(x => x.IsGit).ThenBy(x => x.Label, StringComparer.OrdinalIgnoreCase))
                items.Add(new WorkRootCandidate(r.Label, r.FullPath));

            foreach (var selected in GetSelectedRoots())
            {
                if (!seen.Add(selected)) continue;
                var rel = Path.GetRelativePath(projectRoot, selected);
                var label = rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? selected : rel;
                items.Add(new WorkRootCandidate(label, selected));
            }
        }

        WorkRootCandidates = items;
        UpdateWorkRootSelection();
    }

    private void UpdateWorkRootSelection()
    {
        var selectedSet = GetSelectedRoots().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var item in WorkRootCandidates)
            item.IsSelected = selectedSet.Contains(NormalizePathForCompare(item.FullPath));
    }

    private static string NormalizePathForCompare(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())); }
        catch { return path.Trim().TrimEnd('\\', '/'); }
    }

    private static bool IsReparsePoint(string path)
    {
        try { return (System.IO.File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return false; }
    }
    partial void OnEnabledChanged(bool value) => NotifyConnectionModeChanged();
    partial void OnIntakeChanged(bool value) => NotifyConnectionModeChanged();
    partial void OnShareTitlesChanged(bool value) => OnPropertyChanged(nameof(HasUnsavedConnection));
    partial void OnShareHandoffsChanged(bool value) => OnPropertyChanged(nameof(HasUnsavedConnection));
    partial void OnTasksChanged(bool value) => NotifyConnectionModeChanged();
    partial void OnMcpHandoffsChanged(bool value) => OnPropertyChanged(nameof(HasUnsavedConnection));

    private void NotifyConnectionModeChanged()
    {
        OnPropertyChanged(nameof(IsModeOff));
        OnPropertyChanged(nameof(IsModeReadOnly));
        OnPropertyChanged(nameof(IsModeTwoWay));
        OnPropertyChanged(nameof(HasUnsavedConnection));
    }

    partial void OnSnapshotChanged(MemorySnapshot? value)
    {
        OnPropertyChanged(nameof(IsConnectionEnabled));
        OnPropertyChanged(nameof(ConnectionBadgeLabel));
        OnPropertyChanged(nameof(HasUnsavedConnection));
        OnPropertyChanged(nameof(IsCurrentScopeMcpEnabled));
        OnPropertyChanged(nameof(ShowScopeMcpHint));
        OnPropertyChanged(nameof(McpManualGuideText));
        NotifyReviewCountsChanged();
        RebuildOverview();
        RebuildVisibleEntries(_keepOrder);
    }

    private IReadOnlyList<string>? _keepOrder;

    partial void OnCorrectionChanged(string value) => OnPropertyChanged(nameof(IsEntryDirty));

    partial void OnSelectedApproveCategoryChanged(ApproveCategoryOption? value) => OnPropertyChanged(nameof(ApproveOutcome));

    private void OnEntryChanged(MemoryEntry? value)
    {
        Correction = value?.Text ?? "";
        EntryError = "";
        OnPropertyChanged(nameof(HasSelectedEntry));
        OnPropertyChanged(nameof(IsEntryOpen));
        OnPropertyChanged(nameof(IsEntryLocked));
        OnPropertyChanged(nameof(IsEntryApproved));
        OnPropertyChanged(nameof(HasEntryMenu));
        OnPropertyChanged(nameof(HeldByText));
        OnPropertyChanged(nameof(IsEntryDirty));
        OnPropertyChanged(nameof(EntryCategoryLabel));
        OnPropertyChanged(nameof(ApproveOutcome));
        OnPropertyChanged(nameof(CanKeepAsFollowUp));
        OnPropertyChanged(nameof(HasEntryEvidence));
        OnPropertyChanged(nameof(HasEntryNext));
        OnPropertyChanged(nameof(HasEntrySupersedes));
        OnPropertyChanged(nameof(SupersedesText));
    }

    partial void OnProposalsChanged(List<ProposalReceipt> value)
    {
        OnPropertyChanged(nameof(HasProposals));
        OnPropertyChanged(nameof(HasNoProposals));
        NotifyReviewCountsChanged();
    }

    partial void OnSelectedProposalsChanged(List<ProposalReceipt> value)
    {
        OnPropertyChanged(nameof(CanBulkPreview));
        OnPropertyChanged(nameof(ProposalSelectionHint));
    }

    partial void OnBulkResultsChanged(List<string> value) => OnPropertyChanged(nameof(HasBulkResults));

    partial void OnProposalPreviewChanged(TaskProposalPreview? value)
    {
        OnPropertyChanged(nameof(HasProposalPreview));
        OnPropertyChanged(nameof(CanBulkDecide));
    }

    partial void OnConsolidationCandidatesChanged(List<ConsolidationCandidate> value)
    {
        OnPropertyChanged(nameof(HasConsolidationCandidates));
        OnPropertyChanged(nameof(HasNoConsolidationCandidates));
        NotifyReviewCountsChanged();
    }

    partial void OnConsolidationCandidateChanged(ConsolidationCandidate? value)
    {
        ConsolidationPreview = null;
        MergedText = value?.Keep.Text ?? "";
        OnPropertyChanged(nameof(HasConsolidationCandidate));
        OnPropertyChanged(nameof(ConsolidationReasonLine));
        OnPropertyChanged(nameof(CanPreviewConsolidation));
        OnPropertyChanged(nameof(CanConfirmConsolidation));
    }

    partial void OnMergedTextChanged(string value)
    {
        if (ConsolidationPreview != null && !string.Equals(ConsolidationPreview.MergedText, value, StringComparison.Ordinal))
            ConsolidationPreview = null;
        OnPropertyChanged(nameof(CanPreviewConsolidation));
    }

    partial void OnConsolidationPreviewChanged(ConsolidationMergePreview? value)
    {
        OnPropertyChanged(nameof(HasConsolidationPreview));
        OnPropertyChanged(nameof(CanConfirmConsolidation));
    }

    partial void OnBulkBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSingleDecide));
        OnPropertyChanged(nameof(CanBulkPreview));
        OnPropertyChanged(nameof(CanBulkDecide));
    }

    partial void OnConsolidationBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSingleDecide));
        OnPropertyChanged(nameof(CanPreviewConsolidation));
        OnPropertyChanged(nameof(CanConfirmConsolidation));
    }

    partial void OnReadyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSingleDecide));
        OnPropertyChanged(nameof(CanBulkPreview));
        OnPropertyChanged(nameof(CanBulkDecide));
        OnPropertyChanged(nameof(CanPreviewConsolidation));
        OnPropertyChanged(nameof(CanConfirmConsolidation));
        OnPropertyChanged(nameof(CanKeepAsFollowUp));
    }

    private void NotifyReviewCountsChanged()
    {
        OnPropertyChanged(nameof(HandoffCount));
        OnPropertyChanged(nameof(PendingHandoffCount));
        OnPropertyChanged(nameof(PendingProposalCount));
        OnPropertyChanged(nameof(ConsolidationCount));
        OnPropertyChanged(nameof(ReviewBadgeCount));
        OnPropertyChanged(nameof(ReviewSectionLabel));
        OnPropertyChanged(nameof(HandoffsTabLabel));
        OnPropertyChanged(nameof(ProposalsTabLabel));
        OnPropertyChanged(nameof(DuplicatesTabLabel));
        OnPropertyChanged(nameof(HasHandoffEntries));
        OnPropertyChanged(nameof(HasNoHandoffEntries));
    }

    private void AutoSelectNonEmptyReviewKind()
    {
        // Go where something is waiting. Without pending work, keep the current tab.
        bool currentHasItems = SelectedReviewKind switch
        {
            "Handoffs" => PendingHandoffCount > 0,
            "Proposals" => PendingProposalCount > 0,
            "Duplicates" => ConsolidationCandidates.Count > 0,
            _ => false
        };
        if (currentHasItems) return;
        if (PendingHandoffCount > 0) SelectedReviewKind = "Handoffs";
        else if (PendingProposalCount > 0) SelectedReviewKind = "Proposals";
        else if (ConsolidationCount > 0) SelectedReviewKind = "Duplicates";
    }

    public void SetSelectedProposals(IEnumerable<ProposalReceipt> items)
    {
        var ids = items.Where(i => i.State == "Pending").Select(i => i.Proposal.RequestId).ToHashSet();
        var selected = Proposals.Where(p => p.State == "Pending" && ids.Contains(p.Proposal.RequestId)).ToList();
        if (SelectedProposals.SequenceEqual(selected)) return;
        SelectedProposals = selected;
        if (ProposalPreview != null && !SelectionMatchesPreview(ProposalPreview))
            ProposalPreview = null;
    }

    [RelayCommand]
    private void PreviewProposals()
    {
        var current = Project;
        if (current == null || BulkBusy) return;
        var selected = SelectedProposals.Where(p => p.State == "Pending").ToList();
        if (selected.Count == 0) { Status = Loc.Get("Str_Memory_SelectPendingProposals"); return; }
        if (selected.Count != SelectedProposals.Count || selected.Any(p => !Proposals.Contains(p)))
        {
            Status = Loc.Get("Str_Memory_SelectionStale");
            return;
        }
        var ws = Id;
        var scope = ScopeLabel(current, ws);
        try
        {
            var items = selected.Select(receipt => BuildPreviewItem(current, ws, scope, receipt)).ToList();
            ProposalPreview = new TaskProposalPreview(current.Path, ws, scope, items);
            BulkResults = [];
            Status = Loc.Format(items.Count == 1 ? "Str_Memory_PreviewReadyOneFormat" : "Str_Memory_PreviewReadyManyFormat", items.Count, scope);
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    [RelayCommand]
    private Task ApproveSelectedAsync() => DecideSelectedAsync(true);

    [RelayCommand]
    private Task RejectSelectedAsync() => DecideSelectedAsync(false);

    private async Task DecideSelectedAsync(bool approve)
    {
        var preview = ProposalPreview;
        if (preview == null) { Status = Loc.Get("Str_Memory_PreviewFirst"); return; }
        var current = Project;
        if (current == null || BulkBusy) return;
        var ws = Id;
        if (current.Path != preview.ProjectPath || ws != preview.Workstream)
        {
            Status = Loc.Get("Str_Memory_ScopeChangedPreview");
            return;
        }
        if (!SelectionMatchesPreview(preview))
        {
            Status = Loc.Get("Str_Memory_SelectionMismatchPreview");
            return;
        }
        if (!PreviewMatchesCurrent(preview))
        {
            Status = Loc.Get("Str_Memory_ProposalsChangedPreview");
            return;
        }
        BulkBusy = true;
        BulkResults = [];
        var scopeGen = _scopeGeneration;
        var results = new List<string>();
        var succeeded = 0;
        var conflicts = 0;
        var failed = 0;
        try
        {
            Status = Loc.Format(approve ? "Str_Memory_ApprovingFormat" : "Str_Memory_RejectingFormat", preview.Items.Count);
            foreach (var item in preview.Items)
            {
                if (_scopeGeneration != scopeGen || Project != current || Id != ws) return;
                string outcome;
                try { outcome = await _service.DecideAsync(current, ws, item.Receipt, approve, _capture); }
                catch (Exception ex) { outcome = Loc.Format("Str_Memory_ErrorFormat", ex.Message); }
                if (_scopeGeneration != scopeGen || Project != current || Id != ws) return;
                results.Add($"{item.RequestId} - {item.TargetTitle}: {outcome}");
                if (IsSuccess(outcome, approve)) succeeded++;
                else if (IsConflict(outcome)) conflicts++;
                else failed++;
                BulkResults = results.ToList();
            }
            ProposalPreview = null;
            SelectedProposals = [];
            Proposal = null;
            ClearProposalSelection?.Invoke();
            await ReloadAsync(false);
            if (_scopeGeneration != scopeGen || Project != current || Id != ws) return;
            var resultText = Loc.Format(
                approve ? "Str_Memory_ApprovedResultFormat" : "Str_Memory_RejectedResultFormat",
                succeeded, preview.Items.Count);
            Status = conflicts == 0 && failed == 0
                ? resultText
                : resultText + " " + Loc.Format("Str_Memory_ResultWithIssuesFormat", conflicts, failed);
        }
        finally
        {
            if (_scopeGeneration == scopeGen && Project == current && Id == ws) BulkBusy = false;
        }
    }

    [RelayCommand]
    private void PreviewConsolidation()
    {
        var current = Project;
        var candidate = ConsolidationCandidate;
        if (current == null || candidate == null || ConsolidationBusy) return;
        if (!Ready) { Status = Loc.Get("Str_Memory_NotReady"); return; }
        if (string.IsNullOrWhiteSpace(MergedText)) { Status = Loc.Get("Str_Memory_EnterMergedText"); return; }
        var ws = Id;
        if (!ConsolidationCandidates.Any(c => SameCandidate(c, candidate)))
        {
            Status = Loc.Get("Str_Memory_CandidateStale");
            return;
        }
        var scope = ScopeLabel(current, ws);
        ConsolidationPreview = new ConsolidationMergePreview(current.Path, ws, scope, candidate, MergedText,
            candidate.Keep.Text, candidate.Fold.Text, candidate.Reason,
            EvidenceText(candidate.Keep.Note.Evidence), EvidenceText(candidate.Fold.Note.Evidence));
        Status = Loc.Format("Str_Memory_MergePreviewReadyFormat", scope);
    }

    [RelayCommand]
    private async Task ConfirmConsolidationAsync()
    {
        var preview = ConsolidationPreview;
        var current = Project;
        if (current == null || preview == null || ConsolidationBusy)
        {
            if (preview == null) Status = Loc.Get("Str_Memory_PreviewMergeFirst");
            return;
        }
        var ws = Id;
        if (current.Path != preview.ProjectPath || ws != preview.Workstream)
        {
            Status = Loc.Get("Str_Memory_ScopeChangedMerge");
            return;
        }
        if (ConsolidationCandidate == null || !SameCandidate(ConsolidationCandidate, preview.Candidate) ||
            !ConsolidationCandidates.Any(c => SameCandidate(c, preview.Candidate)))
        {
            Status = Loc.Get("Str_Memory_SelectionChangedMerge");
            return;
        }
        if (!string.Equals(MergedText, preview.MergedText, StringComparison.Ordinal))
        {
            Status = Loc.Get("Str_Memory_MergedTextChangedMerge");
            return;
        }
        ConsolidationBusy = true;
        var scopeGen = _scopeGeneration;
        try
        {
            Status = Loc.Get("Str_Memory_Merging");
            _ = await Task.Run(() => _service.Consolidate(current, ws, preview.Candidate, preview.MergedText));
            if (_scopeGeneration != scopeGen || Project != current || Id != ws) return;
            ConsolidationPreview = null;
            ConsolidationCandidate = null;
            MergedText = "";
            await ReloadAsync(false);
            if (_scopeGeneration == scopeGen && Project == current && Id == ws)
                Status = Loc.Format("Str_Memory_MergedResultFormat", preview.Candidate.Keep.Note.RequestId, preview.Candidate.Fold.Note.RequestId);
        }
        catch (Exception ex) { if (_scopeGeneration == scopeGen && Project == current && Id == ws) Status = ex.Message; }
        finally { if (_scopeGeneration == scopeGen && Project == current && Id == ws) ConsolidationBusy = false; }
    }

    private bool SelectionMatchesPreview(TaskProposalPreview preview)
    {
        var selected = SelectedProposals.Where(p => p.State == "Pending").ToList();
        return selected.Count == SelectedProposals.Count && selected.Count == preview.Items.Count &&
            selected.Select(p => p.Proposal.RequestId).OrderBy(x => x, StringComparer.Ordinal)
                .SequenceEqual(preview.Items.Select(i => i.RequestId).OrderBy(x => x, StringComparer.Ordinal));
    }

    private bool PreviewMatchesCurrent(TaskProposalPreview preview) =>
        preview.Items.All(i => Proposals.Any(p => p.State == "Pending" &&
            p.Proposal.RequestId == i.RequestId && p == i.Receipt));

    private TaskProposalPreviewItem BuildPreviewItem(ProjectInfo project, string ws, string scope, ProposalReceipt receipt)
    {
        var p = receipt.Proposal;
        string title, currentDates, due = "", at = "";
        bool found;
        if (p.Operation == "create")
        {
            found = true;
            title = string.IsNullOrWhiteSpace(p.Title) ? Loc.Get("Str_Memory_UntitledTask") : p.Title!;
            currentDates = Loc.Get("Str_Memory_NewTask");
        }
        else
        {
            (title, due, at, found) = ResolveTask(project, ws, p);
            currentDates = found ? FormatDates(due, at) : Loc.Get("Str_Memory_Unknown");
        }
        var targetTitle = found ? title : Loc.Format("Str_Memory_NotFoundFormat", p.Source, p.Id);
        var proposedDates = p.Operation switch
        {
            "create" => string.IsNullOrWhiteSpace(p.DueOn) ? Loc.Get("Str_Memory_NoDueDate") : p.DueOn!,
            "change_due" => p.Clear ? Loc.Get("Str_Memory_Cleared") : !string.IsNullOrWhiteSpace(p.DueAt) ? p.DueAt! : p.DueOn ?? Loc.Get("Str_Memory_Unchanged"),
            "complete" => found ? Loc.Format("Str_Memory_CompletedDatesFormat", currentDates) : Loc.Get("Str_Memory_CompletedNoDates"),
            _ => Loc.Get("Str_Memory_Unknown")
        };
        return new TaskProposalPreviewItem(p.RequestId, OperationLabel(p.Operation), scope, targetTitle,
            currentDates, proposedDates, p.Source, p.Id, receipt);
    }

    private (string Title, string Due, string DueAt, bool Found) ResolveTask(ProjectInfo project, string ws, TaskProposal proposal)
    {
        if (_queue != null)
        {
            try
            {
                var match = _queue.ParseTasksFromProject(project).FirstOrDefault(t =>
                    t.Row.Source == proposal.Source && t.Row.Id == proposal.Id &&
                    (t.WorkstreamId ?? "") == ws);
                if (match != null) return (match.Title, match.Row.Due, match.Row.DueAt, true);
            }
            catch { }
        }
        try
        {
            var root = Path.Combine(project.AiContextPath, "obsidian_notes");
            var path = string.IsNullOrEmpty(ws) ? Path.Combine(root, "tasks.md") : Path.Combine(root, "workstreams", ws, "tasks.md");
            if (!System.IO.File.Exists(path)) return ("", "", "", false);
            foreach (var line in System.IO.File.ReadLines(path))
            {
                var row = TaskRow.Parse(line);
                if (row.Source != proposal.Source || row.Id != proposal.Id) continue;
                var clean = TaskRow.Clean(line);
                clean = Regex.Replace(clean, @"^\s*-\s*\[[ x]\]\s*", "");
                clean = Regex.Replace(clean, @"^\[(?:Owner|Collab|Other)\]\s*", "");
                return (string.IsNullOrWhiteSpace(clean) ? Loc.Get("Str_Memory_UntitledTask") : clean, row.Due, row.DueAt, true);
            }
        }
        catch { }
        return ("", "", "", false);
    }

    private static string OperationLabel(string operation) => operation switch
    {
        "create" => Loc.Get("Str_Memory_OperationCreate"),
        "change_due" => Loc.Get("Str_Memory_OperationChangeDue"),
        "complete" => Loc.Get("Str_Memory_OperationComplete"),
        _ => operation
    };

    private static string FormatDates(string due, string at)
    {
        var parts = new[] { due, at }.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        return parts.Length == 0 ? Loc.Get("Str_Memory_NoDueDate") : string.Join(" · ", parts);
    }

    private static string ScopeLabel(ProjectInfo project, string ws) =>
        string.IsNullOrEmpty(ws) ? project.DisplayName : $"{project.DisplayName} / {ws}";

    private static string EvidenceText(string[] evidence) =>
        evidence.Length == 0 ? Loc.Get("Str_Memory_None") : string.Join(", ", evidence);

    private static bool IsSuccess(string outcome, bool approve) =>
        approve
            ? outcome.StartsWith("Applied ·", StringComparison.Ordinal) || outcome.StartsWith("Sync pending ·", StringComparison.Ordinal)
            : outcome == "Rejected";

    private static bool IsConflict(string outcome) =>
        outcome.StartsWith("Conflict", StringComparison.Ordinal) ||
        outcome.Contains("Already handled or changed", StringComparison.Ordinal) ||
        outcome.Contains("changed", StringComparison.OrdinalIgnoreCase);

    private static bool SameCandidate(ConsolidationCandidate a, ConsolidationCandidate b) =>
        a.Keep.Note.RequestId == b.Keep.Note.RequestId && a.Keep.Version == b.Keep.Version &&
        a.Fold.Note.RequestId == b.Fold.Note.RequestId && a.Fold.Version == b.Fold.Version &&
        a.Keep.Text == b.Keep.Text && a.Fold.Text == b.Fold.Text && a.Reason == b.Reason;

    private static bool SameCandidateList(List<ConsolidationCandidate> a, List<ConsolidationCandidate> b) =>
        a.Count == b.Count && a.Zip(b).All(pair => SameCandidate(pair.First, pair.Second));

    private bool HasReviewInteraction =>
        IsEntryDirty || Proposal != null || SelectedProposals.Count > 0 || ProposalPreview != null ||
        BulkBusy || ConsolidationCandidate != null || ConsolidationPreview != null ||
        !string.IsNullOrEmpty(MergedText) || ConsolidationBusy;

    private void ClearReviewState()
    {
        ProposalPreview = null;
        SelectedProposals = [];
        BulkResults = [];
        BulkBusy = false;
        ConsolidationPreview = null;
        ConsolidationCandidate = null;
        MergedText = "";
        ConsolidationCandidates = [];
        ConsolidationBusy = false;
        Correction = "";
        ClearProposalSelection?.Invoke();
    }

    private static readonly HashSet<string> SharingKinds = ["Preview", "Setup", "Activity"];
    private static readonly Dictionary<string, bool> DefaultGroupExpanded = new()
    {
        ["Core"] = true,
        ["Decision"] = true,
        ["DailyMemory"] = true,
        ["History"] = false,
    };
    private readonly Dictionary<string, bool> _groupExpandedState = new(DefaultGroupExpanded);
    private readonly Dictionary<string, bool> _groupShowAllState = new();

    private static List<MemoryCategoryOption> BuildCategoryOptions() =>
    [
        new("All", Loc.Get("Str_Memory_CategoryAll")),
        new("Core", Loc.Get("Str_Memory_CategoryCore")),
        new("DailyMemory", Loc.Get("Str_Memory_CategoryDailyMemory")),
        new("Decision", Loc.Get("Str_Memory_CategoryDecisions")),
        new("History", Loc.Get("Str_Memory_CategoryHistory")),
    ];

    private void RebuildCategoryOptions()
    {
        var currentKey = SelectedCategory?.Key ?? Kind;
        CategoryOptions = BuildCategoryOptions();
        SelectedCategory = CategoryOptions.FirstOrDefault(o => o.Key == currentKey) ?? CategoryOptions[0];
    }

    // Key is persisted in ledger.json and used in generated file names, so only the label is localized.
    private static List<ApproveCategoryOption> BuildApproveCategories() =>
    [
        new("Fact", Loc.Get("Str_Memory_ApproveFact"), Loc.Get("Str_Memory_ApproveFactDesc")),
        new("Lesson", Loc.Get("Str_Memory_ApproveLesson"), Loc.Get("Str_Memory_ApproveLessonDesc")),
        new("Preference", Loc.Get("Str_Memory_ApprovePreference"), Loc.Get("Str_Memory_ApprovePreferenceDesc")),
        new("Decision", Loc.Get("Str_Memory_ApproveDecision"), Loc.Get("Str_Memory_ApproveDecisionDesc")),
    ];

    private void RebuildApproveCategories()
    {
        var currentKey = SelectedApproveCategory?.Key;
        ApproveCategories = BuildApproveCategories();
        SelectedApproveCategory = ApproveCategories.FirstOrDefault(o => o.Key == currentKey) ?? ApproveCategories[0];
    }

    private static string GroupKeyFor(MemoryFile file) => file.Kind switch
    {
        "Focus" or "Summary" or "Issues" or "Tasks" => "Core",
        "Decision" => "Decision",
        "Daily" or "Memory" or "Index" => "DailyMemory",
        "History" => "History",
        _ => "DailyMemory",
    };

    private static string GroupTitleFor(string key) => key switch
    {
        "Core" => Loc.Get("Str_Memory_CategoryCore"),
        "Decision" => Loc.Get("Str_Memory_CategoryDecisions"),
        "DailyMemory" => Loc.Get("Str_Memory_CategoryDailyMemory"),
        "History" => Loc.Get("Str_Memory_CategoryHistory"),
        _ => key,
    };

    private static bool MatchesCategory(MemoryFile file, string kindFilter) => kindFilter switch
    {
        "All" => true,
        "Core" => GroupKeyFor(file) == "Core",
        "Decision" => file.Kind == "Decision",
        "DailyMemory" => GroupKeyFor(file) == "DailyMemory",
        "History" => file.Kind == "History",
        _ => file.Kind == kindFilter,
    };

    private MemoryFileItem CreateRecordItem(MemoryFile f)
    {
        string badge;
        string title;
        string? secondary = null;

        switch (f.Kind)
        {
            case "Focus":
                badge = Loc.Get("Str_Memory_KindFocus");
                title = f.Name;
                break;
            case "Summary":
                badge = Loc.Get("Str_Memory_KindSummary");
                title = f.Name;
                break;
            case "Issues":
                badge = Loc.Get("Str_Memory_KindIssues");
                title = f.Name;
                break;
            case "Tasks":
                badge = Loc.Get("Str_Memory_KindTasks");
                title = f.Name;
                break;
            case "Decision":
                var decFile = f.Name.StartsWith("decision_log/", StringComparison.OrdinalIgnoreCase)
                    ? f.Name["decision_log/".Length..]
                    : f.Name;
                if (decFile.Equals("TEMPLATE.md", StringComparison.OrdinalIgnoreCase))
                {
                    badge = Loc.Get("Str_Memory_TemplateBadge");
                    title = decFile;
                }
                else
                {
                    var match = Regex.Match(decFile, @"^(\d{4}-\d{2}-\d{2})[_-](.+)\.md$");
                    if (match.Success)
                    {
                        badge = match.Groups[1].Value;
                        title = match.Groups[2].Value.Replace('_', ' ');
                        secondary = decFile;
                    }
                    else
                    {
                        badge = Loc.Get("Str_Memory_KindDecision");
                        title = decFile.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? decFile[..^3] : decFile;
                    }
                }
                break;
            case "Daily":
                badge = Loc.Get("Str_Memory_KindDaily");
                title = f.Name.StartsWith("daily/", StringComparison.OrdinalIgnoreCase)
                    ? f.Name["daily/".Length..]
                    : f.Name;
                break;
            case "Memory":
                badge = Loc.Get("Str_Memory_KindMemory");
                title = f.Name.StartsWith("memory/", StringComparison.OrdinalIgnoreCase)
                    ? f.Name["memory/".Length..]
                    : f.Name;
                break;
            case "Index":
                badge = Loc.Get("Str_Memory_KindIndex");
                title = f.Editable != null
                    ? Loc.Get("Str_Memory_IndexManual")
                    : f.Details.StartsWith("Missing", StringComparison.Ordinal)
                        ? Loc.Get("Str_Memory_IndexMissing")
                        : Loc.Get("Str_Memory_IndexGenerated");
                break;
            case "History":
                badge = Loc.Get("Str_Memory_KindHistory");
                title = f.Name.StartsWith("history/", StringComparison.OrdinalIgnoreCase)
                    ? f.Name["history/".Length..]
                    : f.Name;
                break;
            default:
                badge = f.Kind;
                title = f.Name;
                break;
        }

        var isMissing = f.Details.StartsWith("Missing", StringComparison.Ordinal);
        var statusBadge = isMissing
            ? Loc.Get("Str_Memory_BadgeMissing")
            : f.Editable != null
                ? Loc.Get("Str_Memory_BadgeEditable")
                : Loc.Get("Str_Memory_BadgeGenerated");

        return new MemoryFileItem(f, badge, title, secondary, statusBadge, f.Details, f.Body,
            isEditable: f.Editable != null, isMissing: isMissing, isSharedWithAi: false);
    }

    private MemoryFileItem CreateSharingItem(MemoryFile f)
    {
        if (f.Kind == "Preview" && f.Name == "Claude Code + Copilot")
        {
            return new MemoryFileItem(f, Loc.Get("Str_Memory_BadgeSharedWithAi"),
                Loc.Get("Str_Memory_SharingResumeTitle"),
                Loc.Get("Str_Memory_SharingResumeSub"),
                Loc.Get("Str_Memory_BadgeSharedWithAi"),
                Loc.Get("Str_Memory_SharingResumeSub"),
                f.Body, isEditable: false, isMissing: false, isSharedWithAi: true);
        }
        if (f.Kind == "Preview" && f.Name == "Exclusions")
        {
            var opts = Snapshot?.Options;
            var localizedBody = opts == null
                ? f.Body
                : string.Join("\n",
                    Loc.Get("Str_Memory_ExclusionsAlwaysHeader"),
                    Loc.Get("Str_Memory_ExclusionsAlwaysBody"),
                    "",
                    Loc.Get("Str_Memory_ExclusionsCurrentHeader"),
                    opts.ShareTitles ? Loc.Get("Str_Memory_ExclusionsTitlesOn") : Loc.Get("Str_Memory_ExclusionsTitlesOff"),
                    opts.ShareHandoffs ? Loc.Get("Str_Memory_ExclusionsHandoffsOn") : Loc.Get("Str_Memory_ExclusionsHandoffsOff"));
            return new MemoryFileItem(f, Loc.Get("Str_Memory_BadgeLocalPolicy"),
                Loc.Get("Str_Memory_SharingExclusionsTitle"),
                Loc.Get("Str_Memory_SharingExclusionsSub"),
                Loc.Get("Str_Memory_BadgeLocalPolicy"),
                Loc.Get("Str_Memory_SharingExclusionsSub"),
                localizedBody, isEditable: false, isMissing: false, isSharedWithAi: false);
        }
        if (f.Kind == "Setup")
        {
            return new MemoryFileItem(f, Loc.Get("Str_Memory_BadgeSetupGuide"),
                Loc.Get("Str_Memory_SharingSetupTitle"),
                Loc.Get("Str_Memory_SharingSetupSub"),
                Loc.Get("Str_Memory_BadgeSetupGuide"),
                Loc.Get("Str_Memory_SharingSetupSub"),
                f.Body, isEditable: false, isMissing: false, isSharedWithAi: false);
        }
        if (f.Kind == "Activity" && f.Name == "Check-ins")
        {
            return new MemoryFileItem(f, Loc.Get("Str_Memory_BadgeLocalPolicy"),
                Loc.Get("Str_Memory_SharingCheckinsTitle"),
                Loc.Get("Str_Memory_SharingCheckinsSub"),
                Loc.Get("Str_Memory_BadgeLocalPolicy"),
                Loc.Get("Str_Memory_SharingCheckinsSub"),
                f.Body, isEditable: false, isMissing: false, isSharedWithAi: false);
        }
        return new MemoryFileItem(f, Loc.Get("Str_Memory_BadgeLocalPolicy"),
            Loc.Get("Str_Memory_SharingActivityTitle"),
            Loc.Get("Str_Memory_SharingActivitySub"),
            Loc.Get("Str_Memory_BadgeLocalPolicy"),
            Loc.Get("Str_Memory_SharingActivitySub"),
            f.Body, isEditable: false, isMissing: false, isSharedWithAi: false);
    }

    private void RebuildSharingItems()
    {
        var previousLabel = SelectedSharingItem?.Source.Label;
        var items = _all.Where(f => SharingKinds.Contains(f.Kind)).Select(CreateSharingItem).ToList();
        SharingItems = items;
        SelectedSharingItem = items.FirstOrDefault(i => i.Source.Label == previousLabel) ?? items.FirstOrDefault();
    }

    private void Filter()
    {
        var currentLabel = SelectedFileItem?.Source.Label ?? File?.Label;
        var isSearching = !string.IsNullOrWhiteSpace(Query);
        var isCategoryFiltered = Kind != "All";

        // Save current expanded / show-all states before rebuilding groups
        foreach (var g in FileGroups)
        {
            _groupExpandedState[g.Key] = g.IsExpanded;
            _groupShowAllState[g.Key] = g.IsShowingAll;
        }

        var hasExistingIndex = _all.Any(f => f.Kind == "Index" && !f.Details.StartsWith("Missing", StringComparison.Ordinal));
        var recordFiles = _all
            .Where(f => !SharingKinds.Contains(f.Kind))
            .Where(f => !(hasExistingIndex && f.Kind == "Index" && f.Details.StartsWith("Missing", StringComparison.Ordinal)))
            .Where(f => MatchesCategory(f, Kind))
            .Where(f => !isSearching ||
                        f.Name.Contains(Query, StringComparison.OrdinalIgnoreCase) ||
                        f.Body.Contains(Query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Files = recordFiles;

        var groupOrder = new[] { "Core", "DailyMemory", "Decision", "History" };
        var groups = new List<MemoryFileGroup>();
        var allItems = new List<MemoryFileItem>();

        foreach (var key in groupOrder)
        {
            var groupFiles = recordFiles.Where(f => GroupKeyFor(f) == key).ToList();
            if (groupFiles.Count == 0) continue;

            // Keep TEMPLATE.md at the bottom of Decision logs so real dated decisions appear first
            if (key == "Decision")
            {
                groupFiles = groupFiles
                    .OrderBy(f => f.Name.EndsWith("TEMPLATE.md", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ToList();
            }

            var items = groupFiles.Select(CreateRecordItem).ToList();
            allItems.AddRange(items);

            var expanded = isSearching || isCategoryFiltered ||
                           (_groupExpandedState.TryGetValue(key, out var savedExpanded) ? savedExpanded : DefaultGroupExpanded.GetValueOrDefault(key, true));
            var showAll = isSearching || isCategoryFiltered ||
                          (_groupShowAllState.TryGetValue(key, out var savedShowAll) && savedShowAll);

            groups.Add(new MemoryFileGroup(key, GroupTitleFor(key), items, expanded, showAll, forceShowAll: isSearching || isCategoryFiltered));
        }

        FileGroups = groups;
        var next = allItems.FirstOrDefault(i => i.Source.Label == currentLabel) ?? allItems.FirstOrDefault();
        SelectedFileItem = next;
    }

    [RelayCommand] private Task RefreshAsync() => ReloadAsync(false);
    [RelayCommand] private Task SaveAsync() => ReloadAsync(false,
        new(Root, Enabled, Intake, ShareTitles, ShareHandoffs, Tasks, Intake && McpHandoffs,
            _additionalRoots.Count > 0 ? _additionalRoots.ToArray() : null));
    [RelayCommand] private Task ReviewAsync(string action) => Entry == null ? Task.CompletedTask : ReloadAsync(false, action: action);
    [RelayCommand] private void Editor() { if (Project != null && File?.Editable != null) OpenEditor?.Invoke(Project, File.Editable); }
    [RelayCommand] private void Wiki() { if (Project != null) OpenWiki?.Invoke(Project); }
    [ObservableProperty] private string connectionReport = "";
    private string? _probeId;

    [RelayCommand]
    private async Task SetupConnectionAsync()
    {
        var project = Project;
        var stream = Id;
        if (project == null || !Ready || !Enabled) return;
        await SaveAsync();
        if (Project != project || Id != stream || !Ready || HasUnsavedConnection || Snapshot == null) return;
        try
        {
            var installed = MemoryService.Install(project, stream, Snapshot, _hub);
            ConnectionReport = installed + "\n" + MemoryService.Install(project, stream, Snapshot, _hub, checkOnly: true);
            _setupCheck = MemoryService.CheckSetup(project, stream, Snapshot, _hub);
            RebuildOverview();
        }
        catch (Exception ex) { ConnectionReport = ex.Message; }
    }

    [RelayCommand]
    private void TestConnection()
    {
        if (Project == null || Snapshot == null || !Ready) return;
        if (HasUnsavedConnection) { ConnectionReport = "Save settings before testing."; return; }
        try
        {
            ConnectionReport = MemoryService.Install(Project, Id, Snapshot, _hub, checkOnly: true)
                + "\nClient permissions are separate. Copy the test prompt and run it in a new session at the work root.";
        }
        catch (Exception ex) { ConnectionReport = ex.Message; }
    }

    [RelayCommand]
    private void CopyTestPrompt()
    {
        if (!Ready || !IsConnectionEnabled || HasUnsavedConnection)
        {
            ConnectionReport = "Save an enabled connection before testing.";
            return;
        }
        try
        {
            var id = "probe-" + Guid.NewGuid().ToString("N");
            var prompt = "Use curia-resume to report only the project, workstream and generation time. " +
                "If unavailable or mismatched, stop." + (Intake ?
                $" Then use curia-remember once via the authorized route with request_id {id}, summary exactly 'Curia connection test', verification reported, evidence [], no task or next. This is a connection test." : "");
            AppUi.SetClipboardText(prompt);
            _probeId = Intake ? id : null;
            ConnectionReport = "Paste the copied prompt in the assistant at the work root. " +
                (Intake ? "Waiting for a test handoff. If none arrives, check the client's bridge permissions or MCP setup." :
                "Read-only. Compare the reply with Preview.");
        }
        catch (Exception ex) { ConnectionReport = ex.Message; }
    }

    public void AutoRefresh()
    {
        if (Ready && _sharing.CurrentCount > 0 && !HasReviewInteraction && Snapshot?.Options.Enabled == true) _ = ReloadAsync(false, passive: true);
    }

    private async Task ReloadAsync(bool changed, MemoryOptions? save = null, string action = "", bool passive = false, MemoryEntry? target = null)
    {
        _read?.Cancel();
        var request = ++_generation;
        using var source = new CancellationTokenSource();
        _read = source;
        var ct = source.Token;
        var p = Project;
        var id = Id;
        var selected = target ?? Entry;
        var text = Correction;
        var order = changed ? [] : VisibleEntries.Select(e => e.Note.RequestId).ToList();
        var wasReady = Ready;
        // Background refreshes and share switches must not disable the page, show a status line or touch the settings form.
        var quiet = passive || target != null;
        if (!quiet) Ready = false;
        if (changed || save != null) { ConnectionReport = ""; _probeId = null; }
        if (changed)
        {
            _scopeGeneration++;
            _all = []; Files = []; File = null; FileGroups = []; SelectedFileItem = null;
            SharingItems = []; SelectedSharingItem = null;
            Entry = null; _setupCheck = null; Snapshot = null; Proposals = []; Proposal = null;
            ClearReviewState();
            Query = ""; Kind = "All"; SelectedCategory = CategoryOptions.FirstOrDefault(); _additionalRoots = []; Root = "";
            RebuildWorkRootCandidates(p);
            Enabled = Intake = ShareTitles = ShareHandoffs = Tasks = McpHandoffs = false;
        }
        try
        {
            if (p == null) { Status = Loc.Get("Str_Memory_NoVisibleProject"); return; }
            if (!quiet) Status = Loc.Get("Str_Memory_Reading");
            var data = await Task.Run(() => _service.Refresh(p, id, save, action == "" ? null : selected, action, text),
                // Once started, a change is always saved, even when a newer read replaces this one.
                action == "" ? ct : CancellationToken.None);
            if (request != _generation) return;
            var pending = await Task.Run(() => MemoryService.Proposals(data), ct);
            if (request != _generation) return;
            var candidates = await Task.Run(() => MemoryService.FindCandidates(data), ct);
            if (request != _generation) return;
            var items = await Task.Run(() => _catalog.ReadAsync(p, id, data, ct), ct);
            if (request != _generation) return;
            // The setup files rarely change and can be on a network drive, so quiet refreshes reuse the result.
            var setup = !data.Options.Enabled ? null : quiet && _setupCheck != null ? _setupCheck
                : await Task.Run(() => MemoryService.CheckSetup(p, id, data, _hub), ct);
            if (request != _generation) return;
            if (passive && HasReviewInteraction) return;
            // The list drops its selection when the records are replaced, so remember it.
            var openEntry = Entry;
            var draft = (action == "" || target != null) && IsEntryDirty ? Correction : null;
            _setupCheck = setup;
            _keepOrder = target != null || passive ? order : null;
            Snapshot = data;
            _keepOrder = null;
            if (_probeId != null && data.LastProbe?.StartsWith(_probeId + " · ", StringComparison.Ordinal) == true)
            {
                ConnectionReport = "Test handoff received · " + data.LastProbe[(_probeId.Length + 3)..];
                _probeId = null;
            }
            if (!Proposals.SequenceEqual(pending)) Proposals = pending;
            if (!SameCandidateList(ConsolidationCandidates, candidates)) ConsolidationCandidates = candidates;
            if (!quiet)
            {
                var o = data.Options;
                _additionalRoots = o.AdditionalRoots?.ToList() ?? [];
                Root = o.Root; Enabled = o.Enabled; Intake = o.Intake; ShareTitles = o.ShareTitles;
                ShareHandoffs = o.ShareHandoffs; Tasks = o.Tasks; McpHandoffs = o.McpHandoffs;
                RebuildWorkRootCandidates(p);
                OnPropertyChanged(nameof(HasUnsavedConnection));
            }
            _all = items;
            RebuildSharingItems();
            // Proposals and duplicates are part of the pending count.
            RebuildOverview();
            Filter();
            SelectEntry(openEntry?.Note.RequestId, order);
            if (draft != null && IsEntryOpen && Entry!.Note.RequestId == openEntry!.Note.RequestId && Entry.Version == openEntry.Version)
                Correction = draft;
            Status = data.IntakeErrors.Count > 0
                ? Loc.Format("Str_Memory_IntakeErrorsFormat", data.IntakeErrors.Count, string.Join(", ", data.IntakeErrors.Take(3)))
                : items.Count == 0 ? Loc.Get("Str_Memory_NoFilesYet") : "";
            if (!quiet) Ready = true;
            if (action != "" && target == null) EntryAdvanced?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request == _generation)
            {
                Status = ex.Message;
                if (action != "" && target == null) EntryError = ex.Message;
                if (save != null) ConnectionReport = ex.Message;
                if (!quiet && !changed && Snapshot != null) Ready = wasReady;
            }
        }
        finally { if (_read == source) _read = null; }
    }

    public sealed record TaskProposalPreview(string ProjectPath, string Workstream, string Scope,
        IReadOnlyList<TaskProposalPreviewItem> Items) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Summary => Loc.Format(Items.Count == 1 ? "Str_Memory_PreviewSummaryOneFormat" : "Str_Memory_PreviewSummaryManyFormat", Scope, Items.Count);

        public void RefreshAllLocalizedTexts()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
            foreach (var item in Items)
                item.RefreshLocalizedTexts();
        }
    }

    public sealed record TaskProposalPreviewItem(string RequestId, string OperationLabel, string Scope,
        string TargetTitle, string CurrentDates, string ProposedDates, string Source, string Id,
        ProposalReceipt Receipt) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Label => Loc.Format("Str_Memory_ItemLabelFormat", OperationLabel, TargetTitle);
        public string DatesLine => Loc.Format("Str_Memory_DatesLineFormat", CurrentDates, ProposedDates);
        public string DetailLine => Loc.Format("Str_Memory_DetailLineFormat", Scope, Source, Id, RequestId);

        /// <summary>作成提案の担当・提案元・本文。承認するとそのままエージェントに配られるので、全文を見せる。</summary>
        public string BriefText
        {
            get
            {
                var p = Receipt.Proposal;
                var lines = new List<string>();
                if (p.Assignee is { Length: > 0 } assignee)
                {
                    var key = TaskBriefAssignee.Options.FirstOrDefault(o => o.Value == assignee).LabelKey;
                    lines.Add(Loc.Format("Str_Memory_ProposalAssigneeFormat", key == null ? assignee : Loc.Get(key)));
                }
                if (p.OriginTask is { Length: > 0 } origin) lines.Add(Loc.Format("Str_Memory_ProposalOriginFormat", origin));
                if (p.Body is { Length: > 0 } body) lines.Add(body);
                return string.Join("\n", lines);
            }
        }
        public bool HasBriefText => BriefText.Length > 0;

        public void RefreshLocalizedTexts()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DatesLine)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailLine)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BriefText)));
        }
    }

    public sealed record ConsolidationMergePreview(string ProjectPath, string Workstream, string Scope,
        ConsolidationCandidate Candidate, string MergedText, string KeepText, string FoldText, string Reason,
        string KeepEvidence, string FoldEvidence) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Summary => Loc.Format("Str_Memory_MergePreviewSummaryFormat", Scope);
        public string ReasonLine => Loc.Format("Str_Memory_ReasonFormat", Reason);
        public string KeepLine => Loc.Format("Str_Memory_KeepLineFormat", Candidate.Keep.Note.RequestId, KeepText);
        public string FoldLine => Loc.Format("Str_Memory_FoldLineFormat", Candidate.Fold.Note.RequestId, FoldText);
        public string KeepEvidenceLine => Loc.Format("Str_Memory_KeepEvidenceLineFormat", KeepEvidence);
        public string FoldEvidenceLine => Loc.Format("Str_Memory_FoldEvidenceLineFormat", FoldEvidence);

        public void RefreshLocalizedTexts()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReasonLine)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(KeepLine)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FoldLine)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(KeepEvidenceLine)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FoldEvidenceLine)));
        }
    }
}

public sealed record MemoryCategoryOption(string Key, string Label);

public sealed record ApproveCategoryOption(string Key, string Label, string Description)
{
    // Read by screen readers as the item name.
    public override string ToString() => Label;
}

public sealed partial class MemoryFileItem : ObservableObject
{
    public MemoryFile Source { get; }
    public string BadgeText { get; }
    public string DisplayTitle { get; }
    public string? SecondaryText { get; }
    public string StatusBadgeText { get; }
    public string DetailsText { get; }
    public string Body { get; }
    public bool IsEditable { get; }
    public bool IsMissing { get; }
    public bool IsSharedWithAi { get; }
    public bool HasSecondaryText => !string.IsNullOrWhiteSpace(SecondaryText);

    [ObservableProperty] private bool isSelected;

    public MemoryFileItem(MemoryFile source, string badgeText, string displayTitle, string? secondaryText,
        string statusBadgeText, string detailsText, string body,
        bool isEditable, bool isMissing, bool isSharedWithAi)
    {
        Source = source;
        BadgeText = badgeText;
        DisplayTitle = displayTitle;
        SecondaryText = secondaryText;
        StatusBadgeText = statusBadgeText;
        DetailsText = detailsText;
        Body = body;
        IsEditable = isEditable;
        IsMissing = isMissing;
        IsSharedWithAi = isSharedWithAi;
    }
}

public sealed partial class MemoryFileGroup : ObservableObject
{
    public const int CompactLimit = 6;
    private readonly List<MemoryFileItem> _allItems;
    private readonly bool _forceShowAll;

    public string Key { get; }
    public string Title { get; }
    public int TotalCount => _allItems.Count;
    public IReadOnlyList<MemoryFileItem> Items => _allItems;

    [ObservableProperty] private bool isExpanded;
    [ObservableProperty] private bool isShowingAll;

    public IReadOnlyList<MemoryFileItem> VisibleItems =>
        _forceShowAll || IsShowingAll || _allItems.Count <= CompactLimit
            ? _allItems
            : _allItems.Take(CompactLimit).ToList();

    public bool HasMoreToggle => !_forceShowAll && _allItems.Count > CompactLimit;

    public string MoreToggleLabel => IsShowingAll
        ? Loc.Get("Str_Memory_ShowLess")
        : Loc.Format("Str_Memory_ShowMoreFormat", _allItems.Count - CompactLimit);

    public MemoryFileGroup(string key, string title, List<MemoryFileItem> items, bool isExpanded, bool isShowingAll, bool forceShowAll)
    {
        Key = key;
        Title = title;
        _allItems = items;
        _forceShowAll = forceShowAll;
        this.isExpanded = isExpanded;
        this.isShowingAll = isShowingAll;
    }

    partial void OnIsShowingAllChanged(bool value)
    {
        OnPropertyChanged(nameof(VisibleItems));
        OnPropertyChanged(nameof(MoreToggleLabel));
    }

    [RelayCommand]
    private void ToggleShowAll() => IsShowingAll = !IsShowingAll;
}

public partial class WorkRootCandidate : ObservableObject
{
    public string Label { get; }
    public string FullPath { get; }
    [ObservableProperty] private bool isSelected;

    public WorkRootCandidate(string label, string fullPath)
    {
        Label = label;
        FullPath = fullPath;
    }
}

public sealed class McpClientItem
{
    public string Key { get; }
    public string Name { get; }
    public string ConfigPath { get; }
    public McpClientState State { get; }
    public string StateKey => State.ToString();
    public string StateLabel { get; }
    public string DetailText { get; }
    public string PrimaryActionLabel { get; }
    public bool CanRegister { get; }
    public bool CanUnregister { get; }
    public bool IsConfigured => State == McpClientState.Configured;
    public bool IsOutdated => State == McpClientState.Outdated;
    public bool IsInvalid => State == McpClientState.InvalidConfig;
    public string Snippet { get; }

    public McpClientItem(string key, string name, string configPath, McpClientState state,
        string stateLabel, string detailText, string primaryActionLabel,
        bool canRegister, bool canUnregister, string snippet)
    {
        Key = key;
        Name = name;
        ConfigPath = configPath;
        State = state;
        StateLabel = stateLabel;
        DetailText = detailText;
        PrimaryActionLabel = primaryActionLabel;
        CanRegister = canRegister;
        CanUnregister = canUnregister;
        Snippet = snippet;
    }
}
