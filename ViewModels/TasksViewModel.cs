using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curia.Helpers;
using Curia.Models;
using Curia.Platform;
using Curia.Services;

namespace Curia.ViewModels;

/// <summary>絞り込みと担当の選択肢。Value の null は「すべて」。</summary>
public sealed record TaskOption(string? Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>状態フィルタ 1 つ分 (件数付き)。</summary>
public sealed record TaskStatusChip(string Status, string Label, int Count, bool IsSelected);

/// <summary>詳細の履歴 1 件。</summary>
public sealed record TaskHistoryLine(string Who, string When, string What, string Detail);

/// <summary>
/// 全案件のタスク一覧と詳細。読み直しはページを開いたときと更新ボタンだけ。
/// 作業票への書き込みは、画面で見た内容のハッシュと照合する。
/// </summary>
public partial class TasksViewModel : ObservableObject
{
    private readonly ProjectDiscoveryService _discovery;
    private readonly MemoryService _memory;
    private readonly TodayQueueService _queue;
    private readonly CollaborationPaths _paths;
    private readonly CaptureService _capture;
    private IReadOnlyList<TaskEntry> _all = [];
    private TaskTarget? _target;
    private int _generation;
    private bool _syncing;
    // 本文の編集を始めたときの内容。保存はこれと照合するので、途中の読み直しで上書きしない
    private TaskEntry? _editing;
    private string _editOriginal = "";

    public TasksViewModel(ProjectDiscoveryService discovery, MemoryService memory, TodayQueueService queue,
        CollaborationPaths paths, CaptureService capture)
    {
        _discovery = discovery;
        _memory = memory;
        _queue = queue;
        _paths = paths;
        _capture = capture;
    }

    // ───────────── 一覧 ─────────────

    [ObservableProperty] private IReadOnlyList<TaskEntry> visibleTasks = [];
    [ObservableProperty] private IReadOnlyList<TaskStatusChip> statusChips = [];
    [ObservableProperty] private IReadOnlyList<TaskOption> projectOptions = [];
    [ObservableProperty] private IReadOnlyList<TaskOption> assigneeOptions = [];
    [ObservableProperty] private TaskOption? selectedProject;
    [ObservableProperty] private TaskOption? selectedAssignee;
    [ObservableProperty] private string statusFilter = "";
    [ObservableProperty] private string searchText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasListMessage))]
    private string listMessage = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadWarning))]
    private string loadWarning = "";

    [ObservableProperty] private string loadWarningDetail = "";
    [ObservableProperty] private bool isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string notice = "";

    [ObservableProperty] private bool isNoticeError;

    public bool IsIdle => !IsBusy;
    public bool HasListMessage => ListMessage.Length > 0;
    public bool HasLoadWarning => LoadWarning.Length > 0;
    public bool HasNotice => Notice.Length > 0;

    partial void OnSelectedProjectChanged(TaskOption? value) { if (!_syncing && value != null) Filter(); }
    partial void OnSelectedAssigneeChanged(TaskOption? value) { if (!_syncing && value != null) Filter(); }
    partial void OnStatusFilterChanged(string value) { if (!_syncing) Filter(); }
    partial void OnSearchTextChanged(string value) { if (!_syncing) Filter(); }

    /// <summary>絞り込み中の案件の名前 (追加ダイアログの初期値)。</summary>
    public string? SelectedProjectName =>
        _all.FirstOrDefault(e => e.ProjectName == SelectedProject?.Value)?.Project.Name;

    private TaskFilter CurrentFilter => new(StatusFilter, SelectedProject?.Value, SelectedAssignee?.Value, SearchText);

    private void Filter()
    {
        var filter = CurrentFilter;
        var counts = TaskCatalog.Counts(_all, filter);
        StatusChips = TaskGroups.Order
            .Select(g => new TaskStatusChip(g, Loc.Get(TaskGroups.LabelKey(g)), counts[g], StatusFilter == g))
            .ToList();
        VisibleTasks = TaskCatalog.Apply(_all, filter);
        ListMessage = VisibleTasks.Count > 0 ? ""
            : Loc.Get(_all.Count == 0 ? "Str_Tasks_Empty" : "Str_Tasks_NoMatch");
    }

    /// <summary>同じ状態をもう一度選ぶと解除 (完了以外すべて)。</summary>
    [RelayCommand]
    private void ToggleStatus(string status)
    {
        var next = StatusFilter == status ? "" : status;
        // チップの表示を必ず作り直す (押した ToggleButton が自分で切り替えた状態を戻す)
        if (next == StatusFilter) Filter();
        else StatusFilter = next;
    }

    /// <summary>次の読み込みの後でこのタスクを開く。status を指定するとその状態で絞る。</summary>
    public void RequestOpen(TaskTarget? target, string status = "")
    {
        _target = target;
        _syncing = true;
        SearchText = "";
        SelectedProject = ProjectOptions.FirstOrDefault();
        SelectedAssignee = AssigneeOptions.FirstOrDefault();
        StatusFilter = status;
        _syncing = false;
    }

    /// <summary>ページを開いたときは案件の走査結果を使い回し、更新ボタン (force) では走査し直す。</summary>
    public async Task RefreshAsync(bool force = false)
    {
        var generation = ++_generation;
        IsLoading = true;
        try
        {
            var projects = await _discovery.GetProjectInfoListAsync(force);
            var result = await Task.Run(() => TaskCatalog.Load(projects, _memory, _queue, _paths));
            if (generation != _generation) return;
            Apply(result);
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            LoadWarning = Loc.Format("Str_Tasks_LoadErrorFormat", ex.Message);
            LoadWarningDetail = ex.Message;
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    [RelayCommand]
    private Task Reload() => RefreshAsync(force: true);

    private void Apply(TaskCatalogResult result)
    {
        _all = result.Entries;
        LoadWarning = result.Errors.Count == 0 ? "" : Loc.Format("Str_Tasks_ReadErrorsFormat", result.Errors.Count);
        LoadWarningDetail = string.Join("\n", result.Errors.Take(20));
        BuildOptions();

        var target = _target;
        _target = null;
        TaskEntry? wanted = null;
        if (target != null)
        {
            wanted = TaskCatalog.Find(_all, target);
            if (wanted == null) Show(Loc.Get("Str_Tasks_NotFound"), error: true);
            else if (StatusFilter.Length > 0 || wanted.Group == TaskBriefStatus.Done)
            {
                _syncing = true;
                StatusFilter = wanted.Group;
                _syncing = false;
            }
        }
        Filter();

        if (wanted != null && TrySelect(wanted)) return;
        var current = Selected == null ? null : TaskCatalog.Find(_all, Selected);
        // 編集中の下書きは、対象が一覧から消えても残す (保存すると競合として知らせる)
        if (current != null || !IsEditingBody) Show(current);
        else OnPropertyChanged(nameof(Selected));
    }

    private void BuildOptions()
    {
        _syncing = true;
        var project = SelectedProject?.Value;
        ProjectOptions = _all.Select(e => e.ProjectName).Distinct()
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .Select(n => new TaskOption(n, n))
            .Prepend(new TaskOption(null, Loc.Get("Str_Tasks_AllProjects")))
            .ToList();
        SelectedProject = ProjectOptions.FirstOrDefault(o => o.Value == project) ?? ProjectOptions[0];

        var assignee = SelectedAssignee?.Value;
        AssigneeOptions = Assignees(_all.Select(e => e.Assignee))
            .Prepend(new TaskOption(null, Loc.Get("Str_Tasks_AllAssignees")))
            .ToList();
        SelectedAssignee = AssigneeOptions.FirstOrDefault(o => o.Value == assignee) ?? AssigneeOptions[0];
        _syncing = false;
    }

    // 決まった担当に、データにだけある種類 (agent:<kind>) を足す
    private static IEnumerable<TaskOption> Assignees(IEnumerable<string> used) =>
        TaskBriefAssignee.Options.Select(o => o.Value)
            .Concat(used.Order(StringComparer.Ordinal))
            .Distinct()
            .Select(v => new TaskOption(v, TaskGroups.AssigneeLabel(v)));

    // ───────────── 詳細 ─────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(HasBrief), nameof(HasNoBrief), nameof(CanEdit),
        nameof(CanApprove), nameof(CanReturn), nameof(CanUnblock), nameof(CanRelease), nameof(CanChangeStatus),
        nameof(DetailSubText), nameof(AcceptanceText), nameof(HasAcceptance), nameof(AcceptanceItems),
        nameof(ClaimText), nameof(HasClaim), nameof(History), nameof(HasHistory), nameof(Artifacts),
        nameof(HasArtifacts), nameof(Body), nameof(CreatedText))]
    private TaskEntry? selected;

    [ObservableProperty] private IReadOnlyList<TaskOption> detailAssigneeOptions = [];
    [ObservableProperty] private TaskOption? detailAssignee;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewingBody), nameof(HasNoBrief))]
    private bool isEditingBody;

    [ObservableProperty] private string bodyDraft = "";

    public bool HasSelection => Selected != null;
    public bool HasBrief => Selected?.HasBrief == true;
    public bool HasNoBrief => Selected is { HasBrief: false } && !IsEditingBody;
    public bool IsViewingBody => !IsEditingBody;
    public bool CanEdit => Selected is { CanWrite: true } s && (s.HasBrief || s.Row is { CanComplete: true });
    public bool CanApprove => HasWritableBrief && Selected!.Status == TaskBriefStatus.Review;
    public bool CanReturn => CanApprove;
    public bool CanUnblock => HasWritableBrief && Selected!.Status == TaskBriefStatus.Blocked;
    public bool CanRelease => HasWritableBrief && (Selected!.HasOpenClaim || Selected.Status == TaskBriefStatus.Doing);
    public bool CanChangeStatus => HasWritableBrief && StatusTargets.Count > 0;
    private bool HasWritableBrief => Selected is { CanWrite: true, HasBrief: true };
    public bool HasUnsavedEdit => IsEditingBody && TaskBriefBody.Normalize(BodyDraft) != _editOriginal;
    public string Body => Selected?.Body ?? "";

    /// <summary>この状態から Yuto が移せる先。</summary>
    public IReadOnlyList<TaskOption> StatusTargets => Selected is not { HasBrief: true } s ? []
        : TaskBriefStatus.All.Where(to => TaskBriefRules.CanTransition(s.Status, to, TaskBriefActor.Human))
            .Select(to => new TaskOption(to, Loc.Get(TaskGroups.LabelKey(to))))
            .ToList();

    public string DetailSubText => Selected is not { } s ? "" : string.Join(" · ", new[]
        {
            s.ProjectLabel,
            s.DueText.Length == 0 ? "" : Loc.Format("Str_Tasks_DueFormat", s.DueText),
            s.Priority.Length == 0 ? "" : Loc.Format("Str_Tasks_PriorityFormat", s.Priority),
            s.BriefId,
        }.Where(x => x.Length > 0));

    public IReadOnlyList<AcceptanceItem> AcceptanceItems => Selected?.Brief is { } b
        ? TaskBriefBody.ParseAcceptance(b.Body).Items : [];
    public bool HasAcceptance => AcceptanceItems.Count > 0;
    public string AcceptanceText => Loc.Format("Str_Tasks_AcceptanceFormat",
        AcceptanceItems.Count(i => i.Done), AcceptanceItems.Count);

    public bool HasClaim => Selected?.HasOpenClaim == true;
    public string ClaimText => Selected is not { HasOpenClaim: true } s ? "" : Loc.Format(
        s.IsNoResponse ? "Str_Tasks_ClaimNoResponseFormat" : "Str_Tasks_ClaimActiveFormat",
        s.Board!.Claim!.Source, s.Board.Claim.Number, Time(s.Board.Claim.ExpiresAt));

    public IReadOnlyList<TaskHistoryLine> History => Selected?.Board is not { } board ? []
        : board.History.Reverse().Select(e => new TaskHistoryLine(
            $"{e.Source} #{e.Claim}", Time(e.CreatedAt), Loc.Get(e.Kind switch
            {
                TaskEventKind.Blocked => "Str_Tasks_EventBlocked",
                TaskEventKind.Handoff => "Str_Tasks_EventHandoff",
                TaskEventKind.Submit => "Str_Tasks_EventSubmit",
                _ => "Str_Tasks_EventProgress",
            }),
            string.Join("\n", new[]
            {
                e.Summary,
                e.Checks.Length == 0 ? "" : Loc.Format("Str_Tasks_ChecksFormat", string.Join("; ", TaskEvent.Lines(e.Checks))),
                e.Artifacts.Length == 0 ? "" : Loc.Format("Str_Tasks_ArtifactsFormat", string.Join("; ", TaskEvent.Lines(e.Artifacts))),
                e.Remaining.Length == 0 ? "" : Loc.Format("Str_Tasks_RemainingFormat", e.Remaining),
            }.Where(x => x.Length > 0)))).ToList();
    public bool HasHistory => History.Count > 0;

    public IReadOnlyList<string> Artifacts => Selected?.Brief?.Artifacts ?? [];
    public bool HasArtifacts => Artifacts.Count > 0;

    public string CreatedText => Selected?.Brief is not { Created: { } created, Updated: { } updated } b ? ""
        : Loc.Format("Str_Tasks_CreatedFormat", b.CreatedBy, Time(created), b.UpdatedBy, Time(updated));

    private static string Time(DateTimeOffset at) =>
        at.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    // 詳細を差し替える。編集中の下書きは呼び出し側が扱う
    private void Show(TaskEntry? entry)
    {
        _syncing = true;
        Selected = entry;
        DetailAssigneeOptions = entry == null ? [] : Assignees([entry.Assignee]).ToList();
        DetailAssignee = DetailAssigneeOptions.FirstOrDefault(o => o.Value == entry?.Assignee);
        _syncing = false;
    }

    /// <summary>一覧で選ぶ。保存していない本文があれば確認し、やめた場合は false。</summary>
    public bool TrySelect(TaskEntry entry)
    {
        if (Selected != null && TaskCatalog.Find(_all, Selected) == entry)
        {
            Show(entry);
            return true;
        }
        if (HasUnsavedEdit && !AppUi.Confirm(Loc.Get("Str_Common_DiscardChangesTitle"),
                Loc.Get("Str_Common_DiscardChangesMessage"), Loc.Get("Str_Common_DiscardChangesAction"),
                isDelete: true, Loc.Get("Str_Common_KeepEditing")))
            return false;
        EndEdit();
        Notice = "";
        Show(entry);
        return true;
    }

    private void Show(string message, bool error)
    {
        IsNoticeError = error;
        Notice = message;
    }

    // ───────────── 本文の編集 ─────────────

    /// <summary>作業票がなければ、見出しだけの本文から始める (保存すると作業票ができる)。</summary>
    [RelayCommand]
    private void BeginEdit()
    {
        if (!CanEdit || IsEditingBody) return;
        var entry = Selected!;
        _editing = entry;
        _editOriginal = entry.HasBrief ? TaskBriefBody.Normalize(entry.Body) : TaskBriefBody.Build();
        BodyDraft = _editOriginal;
        Notice = "";
        IsEditingBody = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        if (!IsEditingBody) return;
        EndEdit();
        Notice = "";
    }

    private void EndEdit()
    {
        IsEditingBody = false;
        _editing = null;
        BodyDraft = _editOriginal = "";
    }

    /// <summary>照合して保存する。失敗した場合は下書きを残す。</summary>
    [RelayCommand]
    private async Task SaveBody()
    {
        if (!IsEditingBody || _editing is not { } entry || IsBusy) return;
        var body = BodyDraft;
        await RunAsync(entry, async () =>
        {
            if (entry.Board is { } board)
                return await Task.Run(() => _memory.SaveTaskBody(entry.Project, entry.Workstream, entry.BriefId,
                    body, board.Document.SourceHash));
            return await AttachAsync(entry, body, "");
        }, Loc.Get("Str_Tasks_Saved"), keepEditOnFailure: true);
    }

    // ───────────── 操作 (Yuto) ─────────────

    partial void OnDetailAssigneeChanged(TaskOption? value)
    {
        if (!_syncing && value?.Value is { } assignee && Selected != null && assignee != Selected.Assignee)
            _ = ChangeAssigneeLaterAsync(Selected, assignee);
    }

    // 確認ダイアログを、ComboBox の選択を反映している最中に出さない
    private async Task ChangeAssigneeLaterAsync(TaskEntry entry, string assignee)
    {
        await Task.Yield();
        if (Selected == entry) await ChangeAssigneeAsync(assignee);
    }

    public async Task ChangeAssigneeAsync(string assignee)
    {
        if (Selected is not { } entry || !CanEdit || IsBusy || !LeaveEdit()) { Show(Selected); return; }
        if (entry.Board is { } board)
        {
            if (entry.HasOpenClaim && !TaskBriefAssignee.CanClaim(assignee, board.Claim!.Source)
                && !AppUi.Confirm(Loc.Get("Str_Tasks_ReassignTitle"),
                    Loc.Format("Str_Tasks_ReassignMessageFormat", board.Claim.Source),
                    Loc.Get("Str_Tasks_ReassignAction"), isDelete: false))
            {
                Show(entry);
                return;
            }
            await RunAsync(entry, () => Task.Run(() => _memory.SetTaskAssignee(entry.Project, entry.Workstream,
                entry.BriefId, assignee, board.Document.SourceHash)), Loc.Get("Str_Tasks_Saved"));
        }
        else await RunAsync(entry, () => AttachAsync(entry, "", assignee), Loc.Get("Str_Tasks_Saved"));
    }

    [RelayCommand]
    private async Task Approve()
    {
        if (!CanApprove || IsBusy || !LeaveEdit()) return;
        var entry = Selected!;
        await RunAsync(entry, () => Task.Run(() => _memory.ApproveTaskAsync(entry.Project, entry.Workstream,
            entry.BriefId, entry.Board!.Document.SourceHash)), result =>
            // Asana のタスクは Asana を変えないので、手で完了にする案内を出す
            entry.Brief!.Ref.StartsWith("asana:", StringComparison.Ordinal) ? Loc.Get("Str_Tasks_ApprovedAsana")
            // 行が見つからないなどの知らせがあれば、そのまま出す
            : result.Message == "Approved." ? Loc.Get("Str_Tasks_Approved") : result.Message);
    }

    /// <summary>差し戻し (確認待ち) とブロック解除 (ブロック)。理由を入力する。</summary>
    [RelayCommand]
    private async Task Return()
    {
        if (!(CanReturn || CanUnblock) || IsBusy || !LeaveEdit()) return;
        var entry = Selected!;
        var unblock = entry.Status == TaskBriefStatus.Blocked;
        var reason = await AppUi.PromptAsync(
            Loc.Get(unblock ? "Str_Tasks_UnblockTitle" : "Str_Tasks_ReturnTitle"),
            Loc.Get(unblock ? "Str_Tasks_UnblockMessage" : "Str_Tasks_ReturnMessage"),
            Loc.Get("Str_Tasks_ReasonPlaceholder"));
        if (reason == null) return;
        if (string.IsNullOrWhiteSpace(reason))
        {
            Show(Loc.Get("Str_Tasks_ReasonRequired"), error: true);
            return;
        }
        await RunAsync(entry, () => Task.Run(() => _memory.ReturnTask(entry.Project, entry.Workstream,
                entry.BriefId, reason, entry.Board!.Document.SourceHash)),
            Loc.Get(unblock ? "Str_Tasks_Unblocked" : "Str_Tasks_Returned"));
    }

    [RelayCommand]
    private async Task Release()
    {
        if (!CanRelease || IsBusy || !LeaveEdit()) return;
        var entry = Selected!;
        if (!AppUi.Confirm(Loc.Get("Str_Tasks_ReleaseTitle"), Loc.Get("Str_Tasks_ReleaseMessage"),
                Loc.Get("Str_Tasks_ReleaseAction"), isDelete: false))
            return;
        await RunAsync(entry, () => Task.Run(() => _memory.ReleaseTaskClaim(entry.Project, entry.Workstream,
            entry.BriefId)), Loc.Get("Str_Tasks_Released"));
    }

    /// <summary>状態メニュー。承認・差し戻し・解放にあたる遷移はそれぞれの操作へ回す。</summary>
    public async Task ChangeStatusAsync(string status)
    {
        if (!CanChangeStatus || IsBusy || !StatusTargets.Any(t => t.Value == status)) return;
        var entry = Selected!;
        if (status == TaskBriefStatus.Done) { await Approve(); return; }
        if (status == TaskBriefStatus.Todo && entry.Status is TaskBriefStatus.Review or TaskBriefStatus.Blocked) { await Return(); return; }
        if (status == TaskBriefStatus.Todo && entry.Status == TaskBriefStatus.Doing) { await Release(); return; }
        if (status == TaskBriefStatus.Todo && entry.Row is { IsCompleted: true }
            && entry.Brief!.Ref.StartsWith("asana:", StringComparison.Ordinal))
        {
            Show(Loc.Get("Str_Tasks_ReopenInAsana"), error: true);
            return;
        }
        if (!LeaveEdit()) return;
        if (status == TaskBriefStatus.Cancelled && !AppUi.Confirm(Loc.Get("Str_Tasks_CancelTaskTitle"),
                Loc.Get("Str_Tasks_CancelTaskMessage"), Loc.Get("Str_Tasks_CancelTaskAction"), isDelete: false))
            return;
        await RunAsync(entry, () => Task.Run(() => _memory.SetTaskStatusAsync(entry.Project, entry.Workstream,
            entry.BriefId, status, entry.Board!.Document.SourceHash)), Loc.Get("Str_Tasks_Saved"));
    }

    // ほかの操作の前に、編集中の本文を片付ける。書きかけがあれば先に保存か取り消しをしてもらう
    private bool LeaveEdit()
    {
        if (HasUnsavedEdit)
        {
            Show(Loc.Get("Str_Tasks_SaveFirst"), error: true);
            return false;
        }
        EndEdit();
        return true;
    }

    private async Task<TaskActionResult> AttachAsync(TaskEntry entry, string body, string assignee)
    {
        var result = await _capture.AttachBriefToTaskAsync(entry.Row!, body, assignee);
        // 読んだ後に別の場所で作業票が作られていた場合は、上書きせず競合にする
        return new(result.Success, result.Message, !result.Success && result.TaskBriefId != null);
    }

    private Task<bool> RunAsync(TaskEntry entry, Func<Task<TaskActionResult>> action, string success,
        bool keepEditOnFailure = false) => RunAsync(entry, action, _ => success, keepEditOnFailure);

    // 操作を実行して読み直す。失敗の理由は詳細の上に出す
    private async Task<bool> RunAsync(TaskEntry entry, Func<Task<TaskActionResult>> action,
        Func<TaskActionResult, string> success, bool keepEditOnFailure = false)
    {
        IsBusy = true;
        Notice = "";
        try
        {
            TaskActionResult result;
            try { result = await action(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            {
                result = new(false, ex.Message);
            }
            if (result.Success && keepEditOnFailure) EndEdit();
            await RefreshAsync();
            // 旧ローカル行は作業票を作ると ID が変わるので、行の位置でも探す
            if (Selected == null && !IsEditingBody)
                Show(_all.FirstOrDefault(e => e.Project.HiddenKey == entry.Project.HiddenKey
                    && e.Workstream == entry.Workstream && e.LineIndex == entry.LineIndex && e.Title == entry.Title));
            if (result.Success) Show(success(result), error: false);
            else Show(result.Conflict ? Loc.Get("Str_Tasks_Conflict")
                : Loc.Format("Str_Tasks_ActionErrorFormat", result.Message), error: true);
            return result.Success;
        }
        finally { IsBusy = false; }
    }
}
