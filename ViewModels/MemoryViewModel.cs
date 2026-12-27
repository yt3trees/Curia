using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curia.Models;
using Curia.Services;

namespace Curia.ViewModels;

public partial class MemoryViewModel(ProjectDiscoveryService discovery, MemoryService service,
    MemoryCatalogService catalog, AgentHubService hub, ConfigService config, CaptureService capture,
    TodayQueueService? queue = null) : ObservableObject
{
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
        null or { Enabled: false } => "Connection off",
        { Intake: false, Tasks: false } => "Read-only",
        _ => "Two-way"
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

    public string ReviewSectionLabel => ReviewBadgeCount > 0 ? $"Review ({ReviewBadgeCount})" : "Review";
    public string HandoffsTabLabel => PendingHandoffCount > 0 ? $"Handoffs ({PendingHandoffCount})" :
        HandoffCount > 0 ? $"Handoffs ({HandoffCount})" : "Handoffs";
    public string ProposalsTabLabel => PendingProposalCount > 0 ? $"Task proposals ({PendingProposalCount})" : "Task proposals";
    public string DuplicatesTabLabel => ConsolidationCount > 0 ? $"Duplicates ({ConsolidationCount})" : "Duplicates";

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
        ? "Select one or more pending proposals to preview and approve."
        : $"{SelectedProposals.Count} pending proposal{(SelectedProposals.Count == 1 ? "" : "s")} selected.";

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
            var outcome = await service.DecideAsync(current, id, Proposal, action == "Approve", capture);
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
            var all = await discovery.GetProjectInfoListAsync();
            if (request != _generation) return;
            var hidden = config.LoadHiddenProjects();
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
        if (selected.Count == 0) { Status = "Select one or more pending task proposals."; return; }
        if (selected.Count != SelectedProposals.Count || selected.Any(p => !Proposals.Contains(p)))
        {
            Status = "Selection is stale. Refresh and select pending proposals again.";
            return;
        }
        var ws = Id;
        var scope = ScopeLabel(current, ws);
        try
        {
            var items = selected.Select(receipt => BuildPreviewItem(current, ws, scope, receipt)).ToList();
            ProposalPreview = new TaskProposalPreview(current.Path, ws, scope, items);
            BulkResults = [];
            Status = $"Preview ready for {items.Count} pending change{(items.Count == 1 ? "" : "s")} in {scope}. Review before approving or rejecting.";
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
        if (preview == null) { Status = "Preview the selected changes first."; return; }
        var current = Project;
        if (current == null || BulkBusy) return;
        var ws = Id;
        if (current.Path != preview.ProjectPath || ws != preview.Workstream)
        {
            Status = "Scope changed after preview. Preview the selected changes again.";
            return;
        }
        if (!SelectionMatchesPreview(preview))
        {
            Status = "Selection does not match the preview. Preview the selected changes again.";
            return;
        }
        if (!PreviewMatchesCurrent(preview))
        {
            Status = "Proposals changed after preview. Preview the selected changes again.";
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
            Status = $"{(approve ? "Approving" : "Rejecting")} {preview.Items.Count} selected proposal(s)...";
            foreach (var item in preview.Items)
            {
                if (Project != current || Id != ws) return;
                string outcome;
                try { outcome = await service.DecideAsync(current, ws, item.Receipt, approve, capture); }
                catch (Exception ex) { outcome = "Error: " + ex.Message; }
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
            var verb = approve ? "Approved" : "Rejected";
            Status = conflicts == 0 && failed == 0
                ? $"{verb} {succeeded} of {preview.Items.Count} selected proposal(s)."
                : $"{verb} {succeeded} of {preview.Items.Count}. {conflicts} conflict(s), {failed} failed. Review the results below.";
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
        if (!Ready) { Status = "Memory is not ready."; return; }
        if (string.IsNullOrWhiteSpace(MergedText)) { Status = "Enter merged text before previewing."; return; }
        var ws = Id;
        if (!ConsolidationCandidates.Any(c => SameCandidate(c, candidate)))
        {
            Status = "Candidate is stale. Refresh and select it again.";
            return;
        }
        var scope = ScopeLabel(current, ws);
        ConsolidationPreview = new ConsolidationMergePreview(current.Path, ws, scope, candidate, MergedText,
            candidate.Keep.Text, candidate.Fold.Text, candidate.Reason,
            EvidenceText(candidate.Keep.Note.Evidence), EvidenceText(candidate.Fold.Note.Evidence));
        Status = $"Merge preview ready for {scope}. Confirm to combine the two records.";
    }

    [RelayCommand]
    private async Task ConfirmConsolidationAsync()
    {
        var preview = ConsolidationPreview;
        var current = Project;
        if (current == null || preview == null || ConsolidationBusy)
        {
            if (preview == null) Status = "Preview the merge first.";
            return;
        }
        var ws = Id;
        if (current.Path != preview.ProjectPath || ws != preview.Workstream)
        {
            Status = "Scope changed after preview. Preview the merge again.";
            return;
        }
        if (ConsolidationCandidate == null || !SameCandidate(ConsolidationCandidate, preview.Candidate) ||
            !ConsolidationCandidates.Any(c => SameCandidate(c, preview.Candidate)))
        {
            Status = "Selection changed after preview. Preview the merge again.";
            return;
        }
        if (!string.Equals(MergedText, preview.MergedText, StringComparison.Ordinal))
        {
            Status = "Merged text changed after preview. Preview the merge again.";
            return;
        }
        ConsolidationBusy = true;
        try
        {
            Status = "Merging memory records...";
            _ = await Task.Run(() => service.Consolidate(current, ws, preview.Candidate, preview.MergedText));
            if (Project != current || Id != ws) return;
            ConsolidationPreview = null;
            ConsolidationCandidate = null;
            MergedText = "";
            await ReloadAsync(false);
            if (Project == current && Id == ws)
                Status = $"Merged into {preview.Candidate.Keep.Note.RequestId} and folded {preview.Candidate.Fold.Note.RequestId}.";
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
            title = string.IsNullOrWhiteSpace(p.Title) ? "(untitled task)" : p.Title!;
            currentDates = "(new task)";
        }
        else
        {
            (title, due, at, found) = ResolveTask(project, ws, p);
            currentDates = found ? FormatDates(due, at) : "(unknown)";
        }
        var targetTitle = found ? title : $"(not found: {p.Source} {p.Id})";
        var proposedDates = p.Operation switch
        {
            "create" => string.IsNullOrWhiteSpace(p.DueOn) ? "(no due date)" : p.DueOn!,
            "change_due" => p.Clear ? "(cleared)" : !string.IsNullOrWhiteSpace(p.DueAt) ? p.DueAt! : p.DueOn ?? "(unchanged)",
            "complete" => found ? currentDates + " (completed; dates unchanged)" : "Completed; dates unchanged",
            _ => "(unknown)"
        };
        return new TaskProposalPreviewItem(p.RequestId, OperationLabel(p.Operation), scope, targetTitle,
            currentDates, proposedDates, p.Source, p.Id, receipt);
    }

    private (string Title, string Due, string DueAt, bool Found) ResolveTask(ProjectInfo project, string ws, TaskProposal proposal)
    {
        if (queue != null)
        {
            try
            {
                var match = queue.ParseTasksFromProject(project).FirstOrDefault(t =>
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
                return (string.IsNullOrWhiteSpace(clean) ? "(untitled task)" : clean, row.Due, row.DueAt, true);
            }
        }
        catch { }
        return ("", "", "", false);
    }

    private static string OperationLabel(string operation) => operation switch
    {
        "create" => "Create task",
        "change_due" => "Change deadline",
        "complete" => "Complete task",
        _ => operation
    };

    private static string FormatDates(string due, string at)
    {
        var parts = new[] { due, at }.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        return parts.Length == 0 ? "(no due date)" : string.Join(" · ", parts);
    }

    private static string ScopeLabel(ProjectInfo project, string ws) =>
        string.IsNullOrEmpty(ws) ? project.DisplayName : $"{project.DisplayName} / {ws}";

    private static string EvidenceText(string[] evidence) =>
        evidence.Length == 0 ? "(none)" : string.Join(", ", evidence);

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
        try { Status = MemoryService.Install(Project, Id, Snapshot, hub); }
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
            if (p == null) { Status = "No visible project."; return; }
            if (!passive) Status = "Reading memory…";
            var data = await Task.Run(() => service.Refresh(p, id, save, action == "" ? null : selected, action, text), ct);
            if (request != _generation) return;
            var pending = await Task.Run(() => MemoryService.Proposals(data), ct);
            if (request != _generation) return;
            var candidates = await Task.Run(() => MemoryService.FindCandidates(data), ct);
            if (request != _generation) return;
            var items = await Task.Run(() => catalog.ReadAsync(p, id, data, ct), ct);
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
            Status = data.Status + (items.Count == 0 ? " · No memory files created yet." : "");
            Ready = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (request == _generation) Status = ex.Message; }
        finally { if (_read == source) _read = null; }
    }

    public sealed record TaskProposalPreview(string ProjectPath, string Workstream, string Scope,
        IReadOnlyList<TaskProposalPreviewItem> Items)
    {
        public string Summary => $"Preview · Scope: {Scope} · {Items.Count} pending change{(Items.Count == 1 ? "" : "s")}";
    }

    public sealed record TaskProposalPreviewItem(string RequestId, string OperationLabel, string Scope,
        string TargetTitle, string CurrentDates, string ProposedDates, string Source, string Id,
        ProposalReceipt Receipt)
    {
        public string Label => $"{OperationLabel}: {TargetTitle}";
        public string DatesLine => $"Dates: {CurrentDates} -> {ProposedDates}";
        public string DetailLine => $"Scope: {Scope} · {Source} {Id} · request {RequestId}";
    }

    public sealed record ConsolidationMergePreview(string ProjectPath, string Workstream, string Scope,
        ConsolidationCandidate Candidate, string MergedText, string KeepText, string FoldText, string Reason,
        string KeepEvidence, string FoldEvidence)
    {
        public string Summary => $"Merge preview · Scope: {Scope}";
        public string ReasonLine => $"Reason: {Reason}";
        public string KeepLine => $"Keep {Candidate.Keep.Note.RequestId}: {KeepText}";
        public string FoldLine => $"Fold {Candidate.Fold.Note.RequestId}: {FoldText}";
        public string KeepEvidenceLine => $"Keep evidence: {KeepEvidence}";
        public string FoldEvidenceLine => $"Fold evidence: {FoldEvidence}";
    }
}
