using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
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

    public MemoryViewModel(ProjectDiscoveryService discovery, MemoryService service,
        MemoryCatalogService catalog, AgentHubService hub, ConfigService config, CaptureService capture,
        TodayQueueService? queue = null)
    {
        _discovery = discovery;
        _service = service;
        _catalog = catalog;
        _hub = hub;
        _config = config;
        _capture = capture;
        _queue = queue;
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
        OnPropertyChanged(nameof(ConsolidationReasonLine));
        OnPropertyChanged(nameof(ProposalPreview));
        OnPropertyChanged(nameof(ConsolidationPreview));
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
    [ObservableProperty] private string status = "";
    [ObservableProperty] private string root = "";
    [ObservableProperty] private bool enabled;
    [ObservableProperty] private bool intake;
    [ObservableProperty] private bool shareTitles;
    [ObservableProperty] private bool shareHandoffs;
    [ObservableProperty] private bool tasks;
    [ObservableProperty] private bool mcpHandoffs;
    [ObservableProperty] private MemoryEntry? entry;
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
    [ObservableProperty] private string selectedSection = "Files";
    [ObservableProperty] private string selectedReviewKind = "Handoffs";
    [ObservableProperty] private bool isConnectionOpen;
    [ObservableProperty] private bool showAdvancedConnection;
    [ObservableProperty] private string selectedApproveCategory = "Fact";

    public string[] ApproveCategories { get; } = ["Fact", "Lesson", "Preference", "Decision"];

    public bool IsFilesSection => SelectedSection == "Files";
    public bool IsReviewSection => SelectedSection == "Review";
    public bool IsHandoffsReview => SelectedReviewKind == "Handoffs";
    public bool IsProposalsReview => SelectedReviewKind == "Proposals";
    public bool IsDuplicatesReview => SelectedReviewKind == "Duplicates";

    public bool IsModeOff => !Enabled;
    public bool IsModeReadOnly => Enabled && !Intake && !Tasks;
    public bool IsModeTwoWay => Enabled && (Intake || Tasks);

    public bool IsConnectionEnabled => Snapshot?.Options.Enabled == true;
    public string ConnectionBadgeLabel => Snapshot?.Options switch
    {
        null or { Enabled: false } => Loc.Get("Str_Memory_ConnectionOff"),
        { Intake: false, Tasks: false } => Loc.Get("Str_Memory_ReadOnly"),
        _ => Loc.Get("Str_Memory_TwoWay")
    };
    public bool HasUnsavedConnection
    {
        get
        {
            var saved = Snapshot?.Options;
            if (saved == null) return false;
            return !string.Equals(Root, saved.Root, StringComparison.Ordinal) ||
                   Enabled != saved.Enabled ||
                   Intake != saved.Intake ||
                   ShareTitles != saved.ShareTitles ||
                   ShareHandoffs != saved.ShareHandoffs ||
                   Tasks != saved.Tasks ||
                   (Intake && McpHandoffs) != saved.McpHandoffs;
        }
    }

    public bool HasFiles => Files.Count > 0;
    public bool HasNoFiles => Files.Count == 0;
    public bool HasSelectedFile => File != null;
    public bool CanOpenEditor => Project != null && File?.Editable != null;
    public bool HasQuery => !string.IsNullOrWhiteSpace(Query) || Kind != "All";
    public bool IsAiPreviewFilter => Kind == "Preview";
    public bool HasWorkstreams => Streams.Length > 1;

    public int HandoffCount => Snapshot?.Entries.Count ?? 0;
    public int PendingHandoffCount => Snapshot?.Entries.Count(e => e.State is "Review" or "Stale") ?? 0;
    public int PendingProposalCount => Proposals.Count(p => p.State is "Pending" or "Check outcome" or "Sync pending" or "Applying");
    public int ConsolidationCount => ConsolidationCandidates.Count;
    public int ReviewBadgeCount => PendingHandoffCount + PendingProposalCount + ConsolidationCount;

    public string ReviewSectionLabel => ReviewBadgeCount > 0
        ? Loc.Format("Str_Memory_ReviewWithCountFormat", ReviewBadgeCount)
        : Loc.Get("Str_Memory_Review");
    public string HandoffsTabLabel => PendingHandoffCount > 0
        ? Loc.Format("Str_Memory_HandoffsWithCountFormat", PendingHandoffCount)
        : HandoffCount > 0
            ? Loc.Format("Str_Memory_HandoffsWithCountFormat", HandoffCount)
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
    public bool CanActOnEntry => Ready && Entry != null && Entry.State is not ("Excluded" or "Rejected" or "Superseded");
    public bool CanKeepAsFollowUp => CanActOnEntry && Entry?.State == "Review" && Entry.Note.Supersedes != null;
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

    [RelayCommand]
    private void SelectSection(string section)
    {
        if (section is not ("Files" or "Review")) return;
        SelectedSection = section;
        if (section == "Review") AutoSelectNonEmptyReviewKind();
    }

    [RelayCommand]
    private void SelectReviewKind(string reviewKind)
    {
        if (reviewKind is not ("Handoffs" or "Proposals" or "Duplicates")) return;
        SelectedReviewKind = reviewKind;
    }

    [RelayCommand]
    private void ToggleConnection() => IsConnectionOpen = !IsConnectionOpen;

    [RelayCommand]
    private void ToggleAdvancedConnection() => ShowAdvancedConnection = !ShowAdvancedConnection;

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
    }

    [RelayCommand]
    private Task ApproveEntryAsync() => Entry == null ? Task.CompletedTask : ReloadAsync(false, action: SelectedApproveCategory);

    [RelayCommand]
    private async Task DecideAsync(string action)
    {
        var current = Project;
        var id = Id;
        if (current == null || Proposal == null) return;
        try
        {
            var outcome = await _service.DecideAsync(current, id, Proposal, action == "Approve", _capture);
            if (Project != current || Id != id) return;
            await ReloadAsync(false);
            if (Project == current && Id == id)
            {
                ProposalPreview = null;
                SelectedProposals = [];
                BulkResults = [];
                Proposal = null;
                ClearProposalSelection?.Invoke();
                Status = outcome;
            }
        }
        catch (Exception ex) { if (Project == current && Id == id) Status = ex.Message; }
    }

    public string[] Kinds { get; } = ["All","Preview","Activity","Setup","Focus","Summary","Issues","Tasks","Index","Daily","Memory","Decision","History"];
    private List<MemoryFile> _all = [];
    private CancellationTokenSource? _read;
    private bool _switching;
    private int _generation;
    private string Id => Stream == "(Project)" ? "" : Stream;
    public Action<ProjectInfo,string>? OpenEditor;
    public Action<ProjectInfo>? OpenWiki;

    public async Task OpenAsync(ProjectInfo? target = null, string? ws = null)
    {
        var request = ++_generation;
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
            SelectProject(ws);
        }
        catch (Exception ex) { if (request == _generation) Status = ex.Message; }
    }

    partial void OnProjectChanged(ProjectInfo? value)
    {
        OnPropertyChanged(nameof(CanOpenEditor));
        if (!_switching) SelectProject();
    }

    private void SelectProject(string? ws = null)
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
        _ = ReloadAsync(true);
    }

    partial void OnStreamsChanged(string[] value) => OnPropertyChanged(nameof(HasWorkstreams));
    partial void OnStreamChanged(string value) { if (!_switching && value != null) _ = ReloadAsync(true); }
    partial void OnQueryChanged(string value) { Filter(); OnPropertyChanged(nameof(HasQuery)); }
    partial void OnKindChanged(string value) { Filter(); OnPropertyChanged(nameof(HasQuery)); OnPropertyChanged(nameof(IsAiPreviewFilter)); }
    partial void OnFilesChanged(List<MemoryFile> value) { OnPropertyChanged(nameof(HasFiles)); OnPropertyChanged(nameof(HasNoFiles)); }
    partial void OnFileChanged(MemoryFile? value) { OnPropertyChanged(nameof(HasSelectedFile)); OnPropertyChanged(nameof(CanOpenEditor)); }
    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    partial void OnSelectedSectionChanged(string value)
    {
        OnPropertyChanged(nameof(IsFilesSection));
        OnPropertyChanged(nameof(IsReviewSection));
    }

    partial void OnSelectedReviewKindChanged(string value)
    {
        OnPropertyChanged(nameof(IsHandoffsReview));
        OnPropertyChanged(nameof(IsProposalsReview));
        OnPropertyChanged(nameof(IsDuplicatesReview));
    }

    partial void OnRootChanged(string value) => OnPropertyChanged(nameof(HasUnsavedConnection));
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
        NotifyReviewCountsChanged();
    }

    partial void OnEntryChanged(MemoryEntry? value)
    {
        Correction = value?.Text ?? "";
        OnPropertyChanged(nameof(HasSelectedEntry));
        OnPropertyChanged(nameof(CanActOnEntry));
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
        OnPropertyChanged(nameof(CanActOnEntry));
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
        bool currentHasItems = SelectedReviewKind switch
        {
            "Handoffs" => HandoffCount > 0,
            "Proposals" => Proposals.Count > 0,
            "Duplicates" => ConsolidationCandidates.Count > 0,
            _ => false
        };
        if (currentHasItems) return;
        if (PendingHandoffCount > 0 || HandoffCount > 0) SelectedReviewKind = "Handoffs";
        else if (PendingProposalCount > 0 || Proposals.Count > 0) SelectedReviewKind = "Proposals";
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
        var results = new List<string>();
        var succeeded = 0;
        var conflicts = 0;
        var failed = 0;
        try
        {
            Status = Loc.Format(approve ? "Str_Memory_ApprovingFormat" : "Str_Memory_RejectingFormat", preview.Items.Count);
            foreach (var item in preview.Items)
            {
                if (Project != current || Id != ws) return;
                string outcome;
                try { outcome = await _service.DecideAsync(current, ws, item.Receipt, approve, _capture); }
                catch (Exception ex) { outcome = Loc.Format("Str_Memory_ErrorFormat", ex.Message); }
                if (Project != current || Id != ws) return;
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
            if (Project != current || Id != ws) return;
            var resultText = Loc.Format(
                approve ? "Str_Memory_ApprovedResultFormat" : "Str_Memory_RejectedResultFormat",
                succeeded, preview.Items.Count);
            Status = conflicts == 0 && failed == 0
                ? resultText
                : resultText + " " + Loc.Format("Str_Memory_ResultWithIssuesFormat", conflicts, failed);
        }
        finally
        {
            if (Project == current && Id == ws) BulkBusy = false;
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
        try
        {
            Status = Loc.Get("Str_Memory_Merging");
            _ = await Task.Run(() => _service.Consolidate(current, ws, preview.Candidate, preview.MergedText));
            if (Project != current || Id != ws) return;
            ConsolidationPreview = null;
            ConsolidationCandidate = null;
            MergedText = "";
            await ReloadAsync(false);
            if (Project == current && Id == ws)
                Status = Loc.Format("Str_Memory_MergedResultFormat", preview.Candidate.Keep.Note.RequestId, preview.Candidate.Fold.Note.RequestId);
        }
        catch (Exception ex) { if (Project == current && Id == ws) Status = ex.Message; }
        finally { if (Project == current && Id == ws) ConsolidationBusy = false; }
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
        Entry != null || Proposal != null || SelectedProposals.Count > 0 || ProposalPreview != null ||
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

    private void Filter()
    {
        var current = File;
        Files = _all.Where(f => (Kind == "All" || f.Kind == Kind) &&
            (f.Name.Contains(Query, StringComparison.OrdinalIgnoreCase) || f.Body.Contains(Query, StringComparison.OrdinalIgnoreCase))).ToList();
        File = Files.FirstOrDefault(f => f.Label == current?.Label) ?? Files.FirstOrDefault();
    }

    [RelayCommand] private Task RefreshAsync() => ReloadAsync(false);
    [RelayCommand] private Task SaveAsync() => ReloadAsync(false, new(Root, Enabled, Intake, ShareTitles, ShareHandoffs, Tasks, Intake && McpHandoffs));
    [RelayCommand] private Task ReviewAsync(string action) => Entry == null ? Task.CompletedTask : ReloadAsync(false, action: action);
    [RelayCommand] private void Editor() { if (Project != null && File?.Editable != null) OpenEditor?.Invoke(Project, File.Editable); }
    [RelayCommand] private void Wiki() { if (Project != null) OpenWiki?.Invoke(Project); }
    [RelayCommand] private void Install()
    {
        if (Project == null || Snapshot == null || !Ready) return;
        try { Status = MemoryService.Install(Project, Id, Snapshot, _hub); }
        catch (Exception ex) { Status = ex.Message; }
    }

    public void AutoRefresh()
    {
        if (Ready && !HasReviewInteraction && Snapshot?.Options.Enabled == true) _ = ReloadAsync(false, passive: true);
    }

    private async Task ReloadAsync(bool changed, MemoryOptions? save = null, string action = "", bool passive = false)
    {
        _read?.Cancel();
        var request = ++_generation;
        using var source = new CancellationTokenSource();
        _read = source;
        var ct = source.Token;
        var p = Project;
        var id = Id;
        var selected = Entry;
        var text = Correction;
        var wasReady = Ready;
        Ready = false;
        if (changed)
        {
            _all = []; Files = []; File = null; Entry = null; Snapshot = null; Proposals = []; Proposal = null;
            ClearReviewState();
            Query = ""; Kind = "All"; Root = "";
            Enabled = Intake = ShareTitles = ShareHandoffs = Tasks = McpHandoffs = false;
        }
        try
        {
            if (p == null) { Status = Loc.Get("Str_Memory_NoVisibleProject"); return; }
            if (!passive) Status = Loc.Get("Str_Memory_Reading");
            var data = await Task.Run(() => _service.Refresh(p, id, save, action == "" ? null : selected, action, text), ct);
            if (request != _generation) return;
            var pending = await Task.Run(() => MemoryService.Proposals(data), ct);
            if (request != _generation) return;
            var candidates = await Task.Run(() => MemoryService.FindCandidates(data), ct);
            if (request != _generation) return;
            var items = await Task.Run(() => _catalog.ReadAsync(p, id, data, ct), ct);
            if (request != _generation) return;
            if (passive && HasReviewInteraction) { Ready = wasReady; return; }
            Snapshot = data;
            if (!Proposals.SequenceEqual(pending)) Proposals = pending;
            if (!SameCandidateList(ConsolidationCandidates, candidates)) ConsolidationCandidates = candidates;
            if (!passive)
            {
                var o = data.Options;
                Root = o.Root; Enabled = o.Enabled; Intake = o.Intake; ShareTitles = o.ShareTitles;
                ShareHandoffs = o.ShareHandoffs; Tasks = o.Tasks; McpHandoffs = o.McpHandoffs;
                OnPropertyChanged(nameof(HasUnsavedConnection));
            }
            _all = items;
            Filter();
            Entry = null;
            Status = items.Count == 0
                ? Loc.Format("Str_Memory_StatusNoteFormat", data.Status, Loc.Get("Str_Memory_NoFilesYet"))
                : data.Status;
            Ready = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (request == _generation) Status = ex.Message; }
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

        public void RefreshLocalizedTexts()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DatesLine)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailLine)));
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
