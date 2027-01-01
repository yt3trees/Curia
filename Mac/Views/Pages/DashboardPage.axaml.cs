using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curia.Helpers;
using Curia.Mac.Views;
using Curia.Mac.Views.Controls;
using Curia.Models;
using Curia.Platform;
using Curia.Services;
using Curia.ViewModels;
using FluentIcons.Common;

namespace Curia.Mac.Views.Pages;

/// <summary>Today の一覧に挟む、期限のまとまりの見出し。</summary>
public sealed record TodayGroupHeader(string Name)
{
    public bool IsOverdue => Name == "Overdue";
}

public partial class DashboardPage : UserControl
{
    public DashboardViewModel ViewModel { get; }

    private readonly LlmClientService _llmClientService;
    private readonly FileEncodingService _fileEncodingService;
    private readonly ConfigService _configService;
    private readonly DecisionLogService _decisionLogService;
    private readonly AsanaSyncService _asanaSyncService;
    private readonly TeamTaskParser _teamTaskParser;
    private readonly AsanaTaskParser _asanaTaskParser;
    private readonly CaptureService _captureService;
    private readonly ProjectDiscoveryService _discoveryService;
    private readonly ITrayService _trayService;
    private readonly ScheduleService _scheduleService;
    private readonly PomodoroViewModel _pomodoroViewModel;
    private readonly ProposalSchedulerService _proposalSchedulerService;
    private readonly ToastService _toastService;

    public DashboardPage(
        DashboardViewModel viewModel,
        LlmClientService llmClientService,
        FileEncodingService fileEncodingService,
        ConfigService configService,
        DecisionLogService decisionLogService,
        AsanaSyncService asanaSyncService,
        TeamTaskParser teamTaskParser,
        AsanaTaskParser asanaTaskParser,
        CaptureService captureService,
        ProjectDiscoveryService discoveryService,
        ITrayService trayService,
        ScheduleService scheduleService,
        PomodoroViewModel pomodoroViewModel,
        ProposalSchedulerService proposalSchedulerService,
        ToastService toastService)
    {
        ViewModel = viewModel;
        _llmClientService = llmClientService;
        _fileEncodingService = fileEncodingService;
        _configService = configService;
        _decisionLogService = decisionLogService;
        _asanaSyncService = asanaSyncService;
        _teamTaskParser = teamTaskParser;
        _asanaTaskParser = asanaTaskParser;
        _captureService = captureService;
        _discoveryService = discoveryService;
        _trayService = trayService;
        _scheduleService = scheduleService;
        _pomodoroViewModel = pomodoroViewModel;
        _proposalSchedulerService = proposalSchedulerService;
        _toastService = toastService;
        DataContext = ViewModel;

        ViewModel.OnOpenInEditor = project =>
        {
            if (TopLevel.GetTopLevel(this) is MainWindow mw)
                mw.NavigateToEditor(project);
        };

        ViewModel.OnOpenInTimeline = project =>
        {
            if (TopLevel.GetTopLevel(this) is MainWindow mw)
                mw.NavigateToTimeline(project);
        };

        InitializeComponent();
        InitTodayList();
        InitDragAndDrop();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        RootGrid.SizeChanged += (_, _) => UpdateLayoutMode();
        InitPomodoro();
    }

    // ===== ポモドーロ =====

    private PomodoroFloatWindow? _floatWindow;

    private void InitPomodoro()
    {
        _pomodoroViewModel.PomodoroService.Tick += OnPomodoroTick;
        _pomodoroViewModel.OnSessionCompleted = OnPomodoroSessionCompleted;
        _ = _pomodoroViewModel.InitAsync();
    }

    private void OnPomodoroTick(TimeSpan remaining)
    {
        var state = _pomodoroViewModel.PomodoroService.State;
        PomodoroIcon.Symbol = state switch
        {
            PomodoroState.Break => Symbol.DrinkCoffee,
            PomodoroState.Paused => Symbol.Pause,
            _ => Symbol.Play,
        };
        PomodoroTimerText.Text = $"{(int)remaining.TotalMinutes:D2}:{remaining.Seconds:D2}";
        _floatWindow?.UpdateDisplay(remaining, state);
    }

    private void OnPomodoroSessionCompleted(PomodoroSession session)
    {
        ResetPomodoro();
        var completeWin = new PomodoroCompleteWindow(_pomodoroViewModel.PomodoroService, session, OwnerWindow);
        completeWin.OnBreakRequested = () => _ = _pomodoroViewModel.StartBreakAsync();
        completeWin.Show();
    }

    private void ResetPomodoro()
    {
        PomodoroIcon.Symbol = Symbol.Timer;
        PomodoroTimerText.Text = $"{_pomodoroViewModel.SelectedDurationMinutes:D2}:00";
        PomodoroInterruptBtn.IsVisible = false;
        _floatWindow?.Close();
        _floatWindow = null;
    }

    // ページを表示していないときは、メインウィンドウを持ち主にする
    private Window? OwnerWindow
        => TopLevel.GetTopLevel(this) as Window
           ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    private async void OnPomodoroClick(object? sender, RoutedEventArgs e)
    {
        var state = _pomodoroViewModel.PomodoroService.State;

        if (state == PomodoroState.Idle)
        {
            var dialog = new PomodoroStartDialog(_pomodoroViewModel, OwnerWindow);
            if (await dialog.ShowModalAsync() && dialog.Result != null)
            {
                _pomodoroViewModel.StartSession(dialog.Result);
                PomodoroIcon.Symbol = Symbol.Play;
                PomodoroInterruptBtn.IsVisible = true;

                _floatWindow?.Close();
                _floatWindow = new PomodoroFloatWindow(_pomodoroViewModel.PomodoroService);
                _floatWindow.OnStopRequested = () => OnPomodoroInterruptClick(this, new RoutedEventArgs());
                _floatWindow.Show();
            }
        }
        else if (state == PomodoroState.Running)
        {
            _pomodoroViewModel.Pause();
            PomodoroIcon.Symbol = Symbol.Pause;
            // 非表示になっていたら再表示
            if (_floatWindow?.IsVisible == false) _floatWindow.Show();
        }
        else if (state == PomodoroState.Paused)
        {
            _pomodoroViewModel.PomodoroService.Resume();
            PomodoroIcon.Symbol = Symbol.Play;
            if (_floatWindow?.IsVisible == false) _floatWindow.Show();
        }
        else if (state == PomodoroState.Break)
        {
            _pomodoroViewModel.Interrupt();
            ResetPomodoro();
        }
    }

    private async void OnPomodoroInterruptClick(object? sender, RoutedEventArgs e)
    {
        if (OwnerWindow is not { } owner) return;
        var choice = await ShowPomodoroEndChoiceDialogAsync(owner);
        if (choice == null) return;

        if (choice == "early")
        {
            // FinishEarly → SessionCompleted が発火 → OnPomodoroSessionCompleted がフロートも閉じる
            _pomodoroViewModel.FinishEarly();
        }
        else
        {
            _pomodoroViewModel.Interrupt();
            ResetPomodoro();
        }
    }

    // ===== 読み込み =====

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        try
        {
            UpdateLayoutMode();
            await ViewModel.EnsureInitializedAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] Initialization failed: {ex}");
        }

        // Morning autopilot は Windows 版と同じく止めてある
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
        => _toastService.RightInset = 0;

    // ===== 幅による並べ替え =====

    private const double TodayWidth = 360;
    private const double PaneGap = 24;
    private const double NarrowBodyWidth = 840;

    /// <summary>広いときは左右 (Projects | Today)。狭いときは上下に積み、Today を上 (最大で半分の高さ) にする。</summary>
    private void UpdateLayoutMode()
    {
        var width = RootGrid.Bounds.Width - BodyGrid.Margin.Left - BodyGrid.Margin.Right;
        var height = RootGrid.Bounds.Height - RootGrid.RowDefinitions[0].ActualHeight - BodyGrid.Margin.Bottom;
        if (width <= 0 || height <= 0) return;
        var narrow = width < NarrowBodyWidth;

        BodyGrid.ColumnDefinitions[1].Width = new GridLength(narrow ? 0 : PaneGap);
        BodyGrid.ColumnDefinitions[2].Width = new GridLength(narrow ? 0 : TodayWidth);
        BodyGrid.RowDefinitions[0].Height = narrow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        BodyGrid.RowDefinitions[1].Height = new GridLength(narrow ? PaneGap : 0);
        BodyGrid.RowDefinitions[2].Height = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

        Grid.SetColumn(TodayPane, narrow ? 0 : 2);
        Grid.SetRow(ProjectsPane, narrow ? 2 : 0);
        TodayPane.MaxHeight = narrow ? Math.Floor((height - PaneGap) / 2) : double.PositiveInfinity;

        // Tab の順を見た目の順に合わせる
        KeyboardNavigation.SetTabIndex(TodayPane, narrow ? 0 : 1);
        KeyboardNavigation.SetTabIndex(ProjectsPane, narrow ? 1 : 0);

        // 知らせが Today の行に重なると続けて完了できないので、左右に並ぶときは Today の左に出す
        if (IsLoaded) _toastService.RightInset = narrow ? 0 : TodayWidth + PaneGap;
    }

    // ===== 「…」メニュー =====

    private void OnMoreClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { ContextMenu: { } menu } button) return;
        menu.Placement = PlacementMode.Bottom;
        // 右クリックではポインターの位置に出すので、閉じたら戻す
        void Restore(object? s, RoutedEventArgs args)
        {
            menu.Placement = PlacementMode.Pointer;
            menu.Closed -= Restore;
        }
        menu.Closed += Restore;
        menu.Open(button);
    }

    private void OnAutoRefreshMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem parent) return;
        foreach (var item in parent.Items.OfType<MenuItem>())
            item.IsChecked = item.Tag as string == ViewModel.AutoRefreshMinutes.ToString();
    }

    private void OnAutoRefreshMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string s } && int.TryParse(s, out int minutes))
            ViewModel.SetAutoRefreshMinutes(minutes);
    }

    private void OnWorkstreamMenuOpened(object? sender, RoutedEventArgs e)
    {
        // 子の SubmenuOpened も上がってくるので、自分のものだけを扱う
        if (sender is not MenuItem parent || !ReferenceEquals(e.Source, parent)) return;
        parent.Items.Clear();
        foreach (var name in ViewModel.WorkstreamFilterItems)
        {
            var item = new MenuItem
            {
                // 文字列のままだと _ がアクセスキーとして消える
                Header = new TextBlock { Text = name },
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = name == ViewModel.SelectedWorkstreamFilter,
            };
            item.Click += (_, _) => ViewModel.SelectedWorkstreamFilter = name;
            parent.Items.Add(item);
        }
    }

    private void OnClearWorkstreamFilterClick(object? sender, RoutedEventArgs e)
        => ViewModel.SelectedWorkstreamFilter = ViewModel.AllWorkstreamsFilterLabel;

    // ボタン (Tag) とメニュー (DataContext) のどちらから呼ばれても、行の中身を取り出す
    private static ProjectCardViewModel? GetCard(object? sender)
        => sender is StyledElement fe
            ? (fe as Control)?.Tag as ProjectCardViewModel ?? fe.DataContext as ProjectCardViewModel
            : null;

    private static TodayQueueTask? GetTask(object? sender)
        => sender is StyledElement fe
            ? (fe as Control)?.Tag as TodayQueueTask ?? fe.DataContext as TodayQueueTask
            : null;

    private ProjectCardViewModel? FindCard(WorkstreamCardItem ws)
        => ViewModel.Projects.FirstOrDefault(p => p.Workstreams.Contains(ws));

    private void OnRefreshClick(object? sender, RoutedEventArgs e)
        => _ = ViewModel.RefreshAsync(force: true);

    // 開いたあとは DataContext が開いた行になっている
    private void OnProjectMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu { DataContext: ProjectCardViewModel card } menu) return;
        foreach (var item in menu.Items.OfType<Control>())
        {
            if (item.Tag is "ai")
                item.IsVisible = ViewModel.IsAiEnabled;
            else if (item.Tag is "focus")
                item.IsVisible = card.IsFocusStale && ViewModel.IsAiEnabled && ViewModel.FocusAutoUpdateBadgeEnabled;
            else if (item.Tag is "up")
                item.IsEnabled = ViewModel.CanMoveProject(card, -1);
            else if (item.Tag is "down")
                item.IsEnabled = ViewModel.CanMoveProject(card, 1);
        }
    }

    private void OnMoveProjectUpClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.MoveProjectByOffset(card, -1);
    }

    private void OnMoveProjectDownClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.MoveProjectByOffset(card, 1);
    }

    private void OnHideProject(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card || card.IsHidden) return;
        ViewModel.HideProject(card);
        _toastService.ShowSuccess(Loc.Format("Str_Dashboard_ProjectHiddenToast", card.Info.Name), Loc.Get("Str_Dashboard_Undo"), toast =>
        {
            ViewModel.UnhideProject(card);
            _toastService.Close(toast);
            return Task.CompletedTask;
        });
    }

    private void OnUnhideProject(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.UnhideProject(card);
    }

    private void OnToggleShowHidden(object? sender, RoutedEventArgs e)
        => ViewModel.ShowHidden = !ViewModel.ShowHidden;

    private void OnOpenDirClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.OpenDirectory(card);
    }

    private void OnMemoryHighlightClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: MemoryHighlight item } && TopLevel.GetTopLevel(this) is MainWindow window)
            window.NavigateToMemory(item.Project, item.Stream, item.Review ? "Review" : "Sharing");
    }

    private void OnMemoryClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card && TopLevel.GetTopLevel(this) is MainWindow window)
            window.NavigateToMemory(card.Info);
    }

    private void OnDirMenuVSCode(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.OpenVSCode(card);
    }

    private void OnDirMenuWorkRoot(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.OpenWorkRoot(card);
    }

    private async void OnDirMenuCreateTodayGeneralWork(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        var featureName = await ShowWorkFolderFeatureDialogAsync(card.Info.Name);
        if (string.IsNullOrWhiteSpace(featureName)) return;

        OpenCreatedFolder(ViewModel.CreateTodayGeneralWorkFolder(card, featureName));
    }

    private static void OpenCreatedFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;
        try { OsShell.OpenFolder(folder); }
        catch (Exception ex) { Debug.WriteLine($"[Dashboard] Failed to open folder: {ex}"); }
    }

    private void OnTermClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.OpenTerminal(card);
    }

    private void OnTermMenuAgent(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi) return;
        var agent = mi.Tag as string ?? "";
        if (GetCard(sender) is { } card)
            ViewModel.OpenAgentTerminal(card, agent);
    }

    private void OnOpenFocusClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        if (string.IsNullOrWhiteSpace(card.FocusFile) || !File.Exists(card.FocusFile)) return;
        if (TopLevel.GetTopLevel(this) is MainWindow mw)
            mw.NavigateToEditorAndOpenFile(card.Info, card.FocusFile);
    }

    private void OnOpenSummaryClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        if (string.IsNullOrWhiteSpace(card.SummaryFile) || !File.Exists(card.SummaryFile)) return;
        if (TopLevel.GetTopLevel(this) is MainWindow mw)
            mw.NavigateToEditorAndOpenFile(card.Info, card.SummaryFile);
    }

    private async void OnAutoUpdateFocusClickAsync(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (GetCard(sender) is not { } card) return;
        if (card.IsAutoUpdatingFocus) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        card.IsAutoUpdatingFocus = true;
        using var cts = new CancellationTokenSource();
        try
        {
            var result = await ViewModel.GenerateAutoUpdateFocusProposalAsync(card, cts.Token);
            var refineHistory = new List<(string instruction, string result)>();

            var (apply, content) = await ProposalReviewDialog.ShowAsync(
                owner, result, Loc.Format("Str_Dashboard_FocusUpdateDialogTitle", card.DisplayName),
                refineFunc: async (_, instructions) =>
                    await ViewModel.RefineAutoUpdateFocusProposalAsync(result, instructions, refineHistory, cts.Token));

            if (!apply) return;

            var finalContent = content ?? result.ProposedContent;
            await ViewModel.ApplyAutoUpdateFocusProposalAsync(result, finalContent, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _toastService.ShowError(Loc.Format("Str_Dashboard_FocusUpdateErrorFormat", card.DisplayName, ex.Message));
        }
        finally
        {
            card.IsAutoUpdatingFocus = false;
        }
    }

    // ---------- Proposal Inbox ----------

    private async void OnProposalRowClickAsync(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || sender is not Control { Tag: ProposalItem item }) return;
        e.Handled = true;
        await ReviewProposalAsync(item);
    }

    private async void OnProposalReviewClickAsync(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Control { Tag: ProposalItem item }) return;
        await ReviewProposalAsync(item);
    }

    private async void OnProposalRejectClickAsync(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Control { Tag: ProposalItem item }) return;
        try
        {
            await RejectProposalWithUndoAsync(item);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] Reject proposal failed: {ex}");
            _toastService.ShowError(Loc.Get("Str_Dashboard_RejectProposalError"));
        }
    }

    private async Task RejectProposalWithUndoAsync(ProposalItem item)
    {
        await ViewModel.RejectProposalAsync(item);
        _toastService.ShowSuccess(Loc.Format("Str_Dashboard_ProposalRejectedToastFormat", item.ProjectName), Loc.Get("Str_Dashboard_Undo"), async toast =>
        {
            if (await ViewModel.RestoreProposalAsync(item))
                _toastService.Close(toast);
            else
                _toastService.Update(toast, ToastKind.Error, Loc.Get("Str_Dashboard_ProposalRestoreFailed"));
        });
    }

    private async Task ReviewProposalAsync(ProposalItem item)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            // 表示前の陳腐化チェック: 手動更新されていたら Accept させない
            if (ProposalInboxService.IsStale(item))
            {
                await ViewModel.ExpireProposalAsync(item);
                _toastService.ShowError(Loc.Format("Str_Dashboard_ProposalExpiredToastFormat", item.ProjectName));
                return;
            }

            var result = item.ToFocusUpdateResult();
            bool rejected = false;
            var (apply, content) = await ProposalReviewDialog.ShowAsync(
                owner, result, item.Title,
                extraInfo: Loc.Format("Str_Dashboard_CreatedFormat", item.CreatedAgoText),
                onReject: () => rejected = true);

            if (rejected)
            {
                await RejectProposalWithUndoAsync(item);
                return;
            }
            if (!apply) return;

            var (ok, message) = await ViewModel.AcceptProposalAsync(item, content ?? result.ProposedContent);
            if (!ok)
                _toastService.ShowError(message);
        }
        catch (Exception ex)
        {
            _toastService.ShowError(Loc.Format("Str_Dashboard_ProposalApplyErrorFormat", item.ProjectName, ex.Message));
        }
    }

    private void OnActivityBarClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.OpenInTimeline(card);
    }

    // 名前の下の行。出しているものに合わせて開く。リンク切れは開く先がないので、内容は ToolTip で示す
    private void OnProjectSubLineClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        if (card.IssueKind == "uncommitted") OnUncommittedBadgeClick(sender, e);
        else if (card.IssueKind == "none") OnProjectDecisionLogClick(sender, e);
    }

    private async void OnUncommittedBadgeClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (GetCard(sender) is not { } card) return;
            await ShowUncommittedDetailsDialogAsync(card);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] OnUncommittedBadgeClick failed: {ex}");
            _toastService.ShowError($"Failed to load repository status: {ex.Message}");
        }
    }

    private async void OnProjectDecisionLogClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (GetCard(sender) is not { } card) return;
            var entries = await _decisionLogService.GetDecisionLogsAsync(card.Info.AiContextContentPath);
            await DecisionLogViewerDialog.ShowDialogAsync(TopLevel.GetTopLevel(this) as Window, card.Info.Name, entries, file =>
            {
                if (TopLevel.GetTopLevel(this) is MainWindow mw)
                    mw.NavigateToEditorAndOpenFile(card.Info, file);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] OnProjectDecisionLogClick failed: {ex}");
            _toastService.ShowError($"Failed to load decision logs: {ex.Message}");
        }
    }

    private async void OnTeamViewClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card || !card.HasTeamView) return;

        var asanaConfig = _configService.LoadAsanaProjectConfig(card.Info);
        var teamView = asanaConfig?.TeamView;
        if (teamView == null) return;

        await ShowTeamViewAsync(card.Info.Name, card.Info, teamView);
    }

    private async void OnWorkstreamTeamViewClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: WorkstreamCardItem ws }) return;
        if (!ws.HasTeamView || ws.WorkstreamTeamView == null) return;
        if (FindCard(ws) is not { } card) return;

        await ShowTeamViewAsync($"{card.Info.Name} / {ws.Label}", card.Info, ws.WorkstreamTeamView);
    }

    private async Task ShowTeamViewAsync(string name, ProjectInfo project, TeamViewConfig teamView)
    {
        try
        {
            await TeamViewDialog.ShowDialogAsync(
                owner: TopLevel.GetTopLevel(this) as Window,
                projectName: name,
                obsidianProjectPath: _configService.GetObsidianProjectPath(project),
                teamView: teamView,
                asanaSyncService: _asanaSyncService,
                teamTaskParser: _teamTaskParser);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] Team view failed: {ex}");
            _toastService.ShowError(ex.Message);
        }
    }

    private async void OnWorkstreamDecisionLogClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not Control { DataContext: WorkstreamCardItem ws }) return;
            if (FindCard(ws) is not { } card) return;

            var entries = await _decisionLogService.GetDecisionLogsAsync(card.Info.AiContextContentPath, ws.Id);
            await DecisionLogViewerDialog.ShowDialogAsync(TopLevel.GetTopLevel(this) as Window, $"{card.Info.Name} / {ws.Label}", entries, file =>
            {
                if (TopLevel.GetTopLevel(this) is MainWindow mw)
                    mw.NavigateToEditorAndOpenFile(card.Info, file);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] OnWorkstreamDecisionLogClick failed: {ex}");
            _toastService.ShowError($"Failed to load decision logs: {ex.Message}");
        }
    }

    // ===== Today と知らせ =====

    private void OnTodayQueueRefreshClick(object? sender, RoutedEventArgs e)
        => _ = ViewModel.LoadTodayQueueAsync();

    private void OnSilenceAlertOpenClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: SilenceAlert alert })
            ViewModel.OpenSilenceAlertProject(alert);
    }

    private void OnSilenceAlertSnoozeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: SilenceAlert alert })
            ViewModel.SnoozeSilenceAlert(alert);
    }

    private void OnSilenceAlertDismissClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: SilenceAlert alert })
            ViewModel.DismissSilenceAlert(alert);
    }

    private void OnSilenceAlertForceRefreshClick(object? sender, RoutedEventArgs e)
        => _ = ViewModel.ForceRefreshSilenceAlertsAsync();

    private void OnProposalScanForceClick(object? sender, RoutedEventArgs e)
        => _ = _proposalSchedulerService.ScanAndGenerateAsync();

    private async void OnOpenProposalScanLogClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var logPath = Path.Combine(_configService.ConfigDir, "proposals", "scan_log.txt");
        string content;
        try
        {
            content = File.Exists(logPath)
                ? File.ReadAllText(logPath)
                : Loc.Get("Str_Dashboard_NoScanLog");
        }
        catch (Exception ex)
        {
            content = Loc.Format("Str_Dashboard_ReadScanLogErrorFormat", ex.Message);
        }
        await AppDialog.ForText(owner, Loc.Get("Str_Dashboard_ProposalScanLog"), content, wrap: false, scrollToEnd: true).ShowModalAsync();
    }

    private void OnTodayQueueOpenAsana(object? sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is { } task && !string.IsNullOrWhiteSpace(task.AsanaUrl))
        {
            try { OsShell.OpenUrl(task.AsanaUrl); }
            catch (Exception ex) { Debug.WriteLine($"[Dashboard] Failed to open Asana: {ex}"); }
        }
    }

    // Avalonia の一覧にはグループ表示がないので、見出しの行を挟んだ一覧を作る
    private readonly ObservableCollection<object> _todayRows = [];
    private readonly Dictionary<string, TodayGroupHeader> _todayHeaders = [];
    private ObservableCollection<TodayQueueTask>? _todaySource;

    private void InitTodayList()
    {
        Resources.TryGetResource("TodayRow", null, out var row);
        Resources.TryGetResource("TodayHeaderRow", null, out var header);
        TodayList.ContainerPrepared += (_, e) =>
            e.Container.Theme = (ControlTheme?)(_todayRows[e.Index] is TodayGroupHeader ? header : row);
        TodayList.ItemsSource = _todayRows;

        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DashboardViewModel.TodayQueueTasks)) WatchTodayTasks();
        };
        WatchTodayTasks();
    }

    private void WatchTodayTasks()
    {
        if (_todaySource != null) _todaySource.CollectionChanged -= OnTodayTasksChanged;
        _todaySource = ViewModel.TodayQueueTasks;
        _todaySource.CollectionChanged += OnTodayTasksChanged;
        SyncTodayRows();
    }

    private void OnTodayTasksChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncTodayRows();

    // 変わらない行は残し、選択とフォーカスを保つ
    private void SyncTodayRows()
    {
        var target = new List<object>();
        foreach (var group in ViewModel.TodayQueueTasks.GroupBy(t => t.DueGroup))
        {
            if (!_todayHeaders.TryGetValue(group.Key, out var header))
                _todayHeaders[group.Key] = header = new TodayGroupHeader(group.Key);
            target.Add(header);
            target.AddRange(group);
        }

        var keep = new HashSet<object>(target, ReferenceEqualityComparer.Instance);
        for (var i = _todayRows.Count - 1; i >= 0; i--)
            if (!keep.Contains(_todayRows[i])) _todayRows.RemoveAt(i);
        for (var i = 0; i < target.Count; i++)
        {
            if (i < _todayRows.Count && ReferenceEquals(_todayRows[i], target[i])) continue;
            var current = _todayRows.IndexOf(target[i]);
            if (current >= 0) _todayRows.RemoveAt(current);
            _todayRows.Insert(i, target[i]);
        }
    }

    // ===== 完了と Undo =====

    private async void OnTodayQueueDoneClick(object? sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is not { } task) return;

        // 行が消えたあと、キーボードの位置を次の行に移すために覚えておく
        var row = TodayList.ContainerFromItem(task);
        var focusIndex = row?.IsKeyboardFocusWithin == true ? _todayRows.OfType<TodayQueueTask>().ToList().IndexOf(task) : -1;

        await CompleteTaskWithToastAsync(task, null);
        if (focusIndex >= 0) FocusTodayRow(focusIndex);
    }

    private async Task CompleteTaskWithToastAsync(TodayQueueTask task, ToastItem? toast)
    {
        CompletionResult? result;
        try
        {
            result = await ViewModel.CompleteTaskAsync(task);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] Complete task failed: {ex}");
            result = new CompletionResult(false, Loc.Get("Str_Dashboard_SomethingWentWrong"), null);
        }
        if (result == null) return; // 同じタスクを処理中

        var title = task.DisplayMainTitle;
        if (result is { Success: true, Completion: { } completion })
        {
            var message = result.Message.Length == 0
                ? Loc.Format("Str_Dashboard_TaskDoneToastFormat", title)
                : Loc.Format("Str_Dashboard_TaskDoneInAsanaButFormat", title, $"{char.ToLowerInvariant(result.Message[0])}{result.Message[1..]}");
            Notify(toast, ToastKind.Success, message, Loc.Get("Str_Dashboard_Undo"), t => UndoCompletionAsync(completion, t));
        }
        else
        {
            Notify(toast, ToastKind.Error, Loc.Format("Str_Dashboard_TaskCompleteErrorFormat", title, result.Message), Loc.Get("Str_Dashboard_TryAgain"),
                t => CompleteTaskWithToastAsync(task, t));
        }
    }

    private async Task UndoCompletionAsync(TaskCompletion completion, ToastItem toast)
    {
        var result = await ViewModel.UndoCompletionAsync(completion);
        var title = completion.Task.DisplayMainTitle;
        if (result.Success)
            _toastService.Update(toast, ToastKind.Success, Loc.Format("Str_Dashboard_TaskReopenedToastFormat", title));
        else if (result.CanRetry)
            _toastService.Update(toast, ToastKind.Error, Loc.Format("Str_Dashboard_TaskRestoreErrorFormat", title, result.Message), Loc.Get("Str_Dashboard_TryAgain"),
                t => UndoCompletionAsync(completion, t));
        else
            _toastService.Update(toast, ToastKind.Error, Loc.Format("Str_Dashboard_TaskUndoErrorFormat", title, result.Message));
    }

    // 「Try again」から来たときは、出ている知らせをそのまま差し替える
    private void Notify(ToastItem? toast, ToastKind kind, string message, string actionLabel, Func<ToastItem, Task> action)
    {
        if (toast != null) _toastService.Update(toast, kind, message, actionLabel, action);
        else if (kind == ToastKind.Success) _toastService.ShowSuccess(message, actionLabel, action);
        else _toastService.ShowError(message, actionLabel, action);
    }

    private void FocusTodayRow(int index)
        => Dispatcher.UIThread.Post(() =>
        {
            // 待つ間に利用者が別の場所へ移っていたら動かさない
            var tasks = _todayRows.OfType<TodayQueueTask>().ToList();
            if (!IsEffectivelyVisible || tasks.Count == 0) return;
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual current and not Window
                && !TodayList.IsKeyboardFocusWithin && this.IsVisualAncestorOf(current)) return;

            TodayList.ContainerFromItem(tasks[Math.Min(index, tasks.Count - 1)])?.Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Input);

    private void OnTodayQueueSnoozeClick(object? sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is not { } task) return;
        _ = ViewModel.SnoozeTaskAsync(task);
    }

    private async void OnCheckAgainClick(object? sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is not { } task) return;
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_PrivateCheckIn"), TopLevel.GetTopLevel(this) as Window) { Subtitle = task.DisplayMainTitle };
        var picker = DialogParts.Styled(new CalendarDatePicker
        {
            DisplayDateStart = DateTime.Today.AddDays(1),
            SelectedDate = DateTime.Today.AddDays(1),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        }, "InputDatePicker");
        var reason = DialogParts.Input();
        reason.MaxLength = 300;
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_ShowAgainOn"), picker));
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_WaitingFor"), reason));
        dialog.Add(DialogParts.Text(Loc.Get("Str_Dashboard_CheckAgainHint")));
        var save = dialog.AddAction(Loc.Get("Str_Dashboard_SaveCheckIn"), DialogAction.Primary, isDefault: true);
        dialog.AddCancel();
        save.Click += async (_, _) =>
        {
            if (picker.SelectedDate is not { } day || day.Date <= DateTime.Today)
            { dialog.ShowError(Loc.Get("Str_Dashboard_ChooseFutureDate")); return; }
            save.IsEnabled = false;
            try
            {
                await ViewModel.SnoozeTaskAsync(task, day.Date, (reason.Text ?? "").Trim());
                if (dialog.IsVisible) dialog.Accept();
            }
            catch (Exception ex) { dialog.ShowError(ex.Message); save.IsEnabled = true; }
        };
        await dialog.ShowModalAsync();
    }

    private async void OnRenameTaskClick(object? sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is not { } task) return;
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_RenameTaskTitle"), TopLevel.GetTopLevel(this) as Window) { Subtitle = task.ProjectDisplayName };
        var title = DialogParts.Input(task.Title);
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_TaskName"), title));
        var save = dialog.AddAction(Loc.Get("Str_Dashboard_Rename"), DialogAction.Primary, isDefault: true);
        dialog.AddCancel();
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            var result = await ViewModel.RenameTaskAsync(task, (title.Text ?? "").Trim());
            if (result.Success && dialog.IsVisible) dialog.Accept();
            else if (!result.Success) dialog.ShowError(result.Message);
            save.IsEnabled = true;
        };
        dialog.Opened += (_, _) => title.Focus();
        await dialog.ShowModalAsync();
    }

    private async void OnTodayQueueChangeDueDateClick(object? sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is not { } task) return;
        if (!task.CanComplete) { _toastService.ShowError(Loc.Get("Str_Dashboard_AmbiguousTaskId")); return; }
        await ShowChangeDueDateDialogAsync(task);
    }

    private void OnUnsnoozeAllClick(object? sender, RoutedEventArgs e)
        => _ = ViewModel.UnsnoozeAllAsync();

    // ===== Workstream =====

    private void OnToggleWorkstream(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            card.IsWorkstreamExpanded = !card.IsWorkstreamExpanded;
    }

    private void OnToggleShowClosedWorkstreams(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            card.ShowClosedWorkstreams = !card.ShowClosedWorkstreams;
    }

    private void OnOpenWorkstreamFocusClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: WorkstreamCardItem ws }) return;
        if (string.IsNullOrWhiteSpace(ws.FocusFile) || !File.Exists(ws.FocusFile)) return;
        if (FindCard(ws) is { } card && TopLevel.GetTopLevel(this) is MainWindow mw)
            mw.NavigateToEditorAndOpenFile(card.Info, ws.FocusFile);
    }

    private void OnOpenWorkstreamWorkRootClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: WorkstreamCardItem ws } && FindCard(ws) is { } card)
            ViewModel.OpenWorkstreamWorkRoot(card, ws);
    }

    private async void OnCreateWorkstreamTodayFolderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: WorkstreamCardItem ws } || FindCard(ws) is not { } card) return;

        var featureName = await ShowWorkFolderFeatureDialogAsync($"{card.Info.Name} · {ws.Label}");
        if (string.IsNullOrWhiteSpace(featureName)) return;

        OpenCreatedFolder(ViewModel.CreateTodayWorkstreamWorkFolder(card, ws, featureName));
    }

    // ===== Projects と Pinned Folders のドラッグ&ドロップ =====

    // InProcess 形式は macOS のネイティブ D&D に渡せずドラッグ開始時に例外で落ちるため、
    // 文字列のアプリ形式にして識別キーを渡す。
    private static readonly DataFormat<string> ProjectDragFormat =
        DataFormat.CreateStringApplicationFormat("curia-project");
    private static readonly DataFormat<string> PinDragFormat =
        DataFormat.CreateStringApplicationFormat("curia-pin");
    private const double DragDistance = 4;

    private static string PinKey(PinnedFolder pf)
        => $"{pf.Project}\u001f{pf.Workstream}\u001f{pf.Folder}";

    private PointerPressedEventArgs? _dragPress;
    private Point _projectDragStart;
    private ProjectCardViewModel? _projectDragCandidate;
    private Border? _projectDropHighlight;
    private Point _pinDragStart;
    private PinnedFolder? _pinDragCandidate;
    private Border? _pinDropHighlight;

    private void InitDragAndDrop()
    {
        // 行の中のボタンは押下を処理済みにするので、行を掴んだことにはならない
        AddHandler(PointerPressedEvent, OnProjectRowMouseDown);
        // チップはボタンそのものなので、ボタンより先に受ける
        AddHandler(PointerPressedEvent, OnPinnedChipMouseDown, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnDragPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnDragPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(DragDrop.DragEnterEvent, OnRowDragOver);
        AddHandler(DragDrop.DragOverEvent, OnRowDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => ClearDropVisuals());
        AddHandler(DragDrop.DropEvent, OnRowDrop);
    }

    private static Border? FindRow(object? source, string className)
        => (source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains(className));

    private void OnProjectRowMouseDown(object? sender, PointerPressedEventArgs e)
    {
        _projectDragCandidate = null;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (FindRow(e.Source, "projectRow") is not { DataContext: ProjectCardViewModel card }) return;
        _projectDragCandidate = card;
        _projectDragStart = e.GetPosition(this);
        _dragPress = e;
    }

    private void OnPinnedChipMouseDown(object? sender, PointerPressedEventArgs e)
    {
        _pinDragCandidate = null;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (FindRow(e.Source, "pinChip") is not { DataContext: PinnedFolder pf }) return;
        _pinDragCandidate = pf;
        _pinDragStart = e.GetPosition(this);
        _dragPress = e;
    }

    private void OnDragPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _projectDragCandidate = null;
        _pinDragCandidate = null;
        _dragPress = null;
    }

    private async void OnDragPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragPress is not { } press || (_projectDragCandidate == null && _pinDragCandidate == null)) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _projectDragCandidate = null;
            _pinDragCandidate = null;
            return;
        }
        var start = _pinDragCandidate != null ? _pinDragStart : _projectDragStart;
        var diff = e.GetPosition(this) - start;
        if (Math.Abs(diff.X) < DragDistance && Math.Abs(diff.Y) < DragDistance) return;

        var data = new DataTransfer();
        if (_pinDragCandidate is { } pin) data.Add(DataTransferItem.Create(PinDragFormat, PinKey(pin)));
        else if (_projectDragCandidate is { } project)
            data.Add(DataTransferItem.Create(ProjectDragFormat, project.Info.HiddenKey));
        else return;
        _projectDragCandidate = null;
        _pinDragCandidate = null;
        _dragPress = null;
        e.Pointer.Capture(null); // 押したままのボタンを離し、ドラッグの後に開かないようにする
        try
        {
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] Drag failed: {ex}");
        }
        finally
        {
            ClearDropVisuals();
        }
    }

    private void OnRowDragOver(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        e.DragEffects = DragDropEffects.None;
        if (e.DataTransfer.TryGetValue(ProjectDragFormat) is { } sourceKey
            && FindRow(e.Source, "projectRow") is { DataContext: ProjectCardViewModel target } row)
        {
            e.DragEffects = DragDropEffects.Move;
            var source = ViewModel.Projects.FirstOrDefault(c => c.Info.HiddenKey == sourceKey);
            var from = source is null ? -1 : ViewModel.Projects.IndexOf(source);
            var to = ViewModel.Projects.IndexOf(target);
            if (source is null || ReferenceEquals(source, target) || from < 0 || to < 0) ClearDropVisuals();
            // MoveProject は下へ動かすと相手の後ろ、上へ動かすと前に入れる
            else SetProjectRowDropVisual(row, insertAfter: from < to);
        }
        else if (e.DataTransfer.Contains(PinDragFormat) && FindRow(e.Source, "pinChip") is { } chip)
        {
            e.DragEffects = DragDropEffects.Move;
            if (!ReferenceEquals(_pinDropHighlight, chip)) ClearDropVisuals();
            chip.Classes.Set("drop", true);
            _pinDropHighlight = chip;
        }
        else ClearDropVisuals();
    }

    private void OnRowDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        ClearDropVisuals();
        if (e.DataTransfer.TryGetValue(ProjectDragFormat) is { } projectKey)
        {
            var project = ViewModel.Projects.FirstOrDefault(c => c.Info.HiddenKey == projectKey);
            if (project is not null
                && FindRow(e.Source, "projectRow") is { DataContext: ProjectCardViewModel target }
                && !ReferenceEquals(project, target))
            {
                ViewModel.MoveProject(project, target);
            }
        }
        else if (e.DataTransfer.TryGetValue(PinDragFormat) is { } pinKey
                 && FindRow(e.Source, "pinChip") is { DataContext: PinnedFolder pinTarget }
                 && PinKey(pinTarget) != pinKey
                 && ViewModel.PinnedFolders.FirstOrDefault(p => PinKey(p) == pinKey) is { } pin)
        {
            ViewModel.MovePinnedFolder(pin, pinTarget);
        }
    }

    private void SetProjectRowDropVisual(Border row, bool insertAfter)
    {
        if (!ReferenceEquals(_projectDropHighlight, row)) ClearDropVisuals();
        row.Classes.Set("dropBefore", !insertAfter);
        row.Classes.Set("dropAfter", insertAfter);
        _projectDropHighlight = row;
    }

    private void ClearDropVisuals()
    {
        _projectDropHighlight?.Classes.Remove("dropBefore");
        _projectDropHighlight?.Classes.Remove("dropAfter");
        _projectDropHighlight = null;
        _pinDropHighlight?.Classes.Remove("drop");
        _pinDropHighlight = null;
    }

    // ===== Pinned Folders =====

    private void OnOpenPinnedFolderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is StyledElement { DataContext: PinnedFolder pf })
            ViewModel.OpenPinnedFolder(pf);
    }

    private void OnClearPinnedFolders(object? sender, RoutedEventArgs e)
    {
        var before = ViewModel.SnapshotPinnedFolders();
        if (before.Count == 0) return;
        ViewModel.ClearPinnedFolders();
        ShowPinUndo(before.Count == 1
            ? Loc.Get("Str_Dashboard_PinnedFolderClearedOne")
            : Loc.Format("Str_Dashboard_PinnedFoldersClearedFormat", before.Count), before, before);
    }

    private void OnUnpinFromMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not StyledElement { DataContext: PinnedFolder pf }) return;
        var before = ViewModel.SnapshotPinnedFolders();
        if (!before.Contains(pf)) return;
        ViewModel.UnpinFolder(pf);
        ShowPinUndo(Loc.Format("Str_Dashboard_PinnedFolderUnpinnedFormat", pf.Folder), before, [pf]);
    }

    private void ShowPinUndo(string message, IReadOnlyList<PinnedFolder> before, IReadOnlyList<PinnedFolder> removed)
        => _toastService.ShowSuccess(message, Loc.Get("Str_Dashboard_Undo"), toast =>
        {
            ViewModel.RestorePinnedFolders(before, removed);
            _toastService.Close(toast);
            return Task.CompletedTask;
        });

    private void OnSharePinClick(object? sender, RoutedEventArgs e)
    {
        if (sender is StyledElement { DataContext: PinnedFolder pf })
            ViewModel.SharePinnedFolder(pf);
    }

    private void OnUnsharePinClick(object? sender, RoutedEventArgs e)
    {
        if (sender is StyledElement { DataContext: PinnedFolder pf })
            ViewModel.UnsharePinnedFolder(pf);
    }

    private async void OnImportRemotePinsClick(object? sender, RoutedEventArgs e)
    {
        var candidates = ViewModel.GetRemotePinCandidates();
        if (candidates.Count == 0) return;
        await ShowRemotePinImportDialog(candidates);
    }

    private async void OnPinWorkstreamFolderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: WorkstreamCardItem ws } || FindCard(ws) is not { } card) return;

        var folders = await ViewModel.GetRecentWorkFoldersAsync(card.Info.Path, ws.Id);
        if (folders.Count == 0)
        {
            _toastService.ShowError(Loc.Format("Str_Dashboard_NoRecentWorkFoldersFormat", ws.Label));
            return;
        }

        var picked = await ShowPinFolderPickerDialogAsync(
            $"{card.Info.Name} · {ws.Label}",
            folders,
            limit => ViewModel.GetRecentWorkFoldersAsync(card.Info.Path, ws.Id, limit));
        if (picked is null) return;

        ViewModel.PinFolder(card, ws, picked.Value.FolderName, picked.Value.FullPath);
    }

    private async void OnPinWorkstreamFolderByPathClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: WorkstreamCardItem ws } || FindCard(ws) is not { } card) return;

        var picked = await ShowPinByFullPathDialogAsync($"{card.Info.Name} · {ws.Label}");
        if (picked is null) return;
        ViewModel.PinFolder(card, ws, picked.Value.FolderName, picked.Value.FullPath);
    }

    private async void OnDirMenuPinGeneralWorkFolder(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            await PinGeneralWorkFolderAsync(card);
    }

    private async void OnPinGeneralWorkFolderByPathClick(object? sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        var picked = await ShowPinByFullPathDialogAsync(card.Info.Name);
        if (picked is null) return;
        ViewModel.PinFolder(card, workstream: null, picked.Value.FolderName, picked.Value.FullPath);
    }

    private async Task PinGeneralWorkFolderAsync(ProjectCardViewModel card)
    {
        var folders = await ViewModel.GetRecentWorkFoldersAsync(card.Info.Path, workstreamId: null);
        if (folders.Count == 0)
        {
            _toastService.ShowError(Loc.Format("Str_Dashboard_NoRecentWorkFoldersFormat", card.Info.Name));
            return;
        }

        var picked = await ShowPinFolderPickerDialogAsync(
            card.Info.Name,
            folders,
            limit => ViewModel.GetRecentWorkFoldersAsync(card.Info.Path, null, limit));
        if (picked is null) return;

        ViewModel.PinFolder(card, workstream: null, picked.Value.FolderName, picked.Value.FullPath);
    }
}
