using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Wpf.Ui.Controls;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.ViewModels;
using Curia.Views.Controls;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace Curia.Views.Pages;

public partial class DashboardPage : WpfUserControl, INavigableView<DashboardViewModel>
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
    private readonly TrayService _trayService;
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
        TrayService trayService,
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
            if (Window.GetWindow(this) is MainWindow mw)
                mw.NavigateToEditor(project);
        };

        ViewModel.OnOpenInTimeline = project =>
        {
            if (Window.GetWindow(this) is MainWindow mw)
                mw.NavigateToTimeline(project);
        };

        ViewModel.OnOpenTaskDetail = task =>
        {
            if (Window.GetWindow(this) is MainWindow mw)
                mw.NavigateToTasks(TaskTarget.From(task));
        };

        ViewModel.OnOpenReviewTasks = () =>
        {
            if (Window.GetWindow(this) is MainWindow mw)
                mw.NavigateToTasks(null, TaskBriefStatus.Review);
        };

        InitializeComponent();
        InitPomodoro();
    }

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
            PomodoroState.Break  => SymbolRegular.DrinkCoffee20,
            PomodoroState.Paused => SymbolRegular.Pause20,
            _                    => SymbolRegular.Play20,
        };
        PomodoroTimerText.Text = $"{(int)remaining.TotalMinutes:D2}:{remaining.Seconds:D2}";
        _floatWindow?.UpdateDisplay(remaining, state);
    }

    private void OnPomodoroSessionCompleted(PomodoroSession session)
    {
        _floatWindow?.Close();
        _floatWindow = null;

        PomodoroIcon.Symbol = SymbolRegular.Timer20;
        PomodoroTimerText.Text = $"{_pomodoroViewModel.SelectedDurationMinutes:D2}:00";
        PomodoroInterruptBtn.Visibility = System.Windows.Visibility.Collapsed;

        var owner = Window.GetWindow(this) ?? Application.Current.MainWindow;
        var completeWin = new PomodoroCompleteWindow(_pomodoroViewModel.PomodoroService, session, owner);
        completeWin.OnBreakRequested = () => _ = _pomodoroViewModel.StartBreakAsync();
        completeWin.Show();
    }

    private void OnPomodoroClick(object sender, RoutedEventArgs e)
    {
        var state = _pomodoroViewModel.PomodoroService.State;

        if (state == PomodoroState.Idle)
        {
            var owner = Window.GetWindow(this) ?? Application.Current.MainWindow;
            var dialog = new PomodoroStartDialog(_pomodoroViewModel, owner);
            if (dialog.ShowDialog() == true && dialog.Result != null)
            {
                _pomodoroViewModel.StartSession(dialog.Result);
                PomodoroIcon.Symbol = SymbolRegular.Play20;
                PomodoroInterruptBtn.Visibility = System.Windows.Visibility.Visible;

                _floatWindow?.Close();
                _floatWindow = new PomodoroFloatWindow(_pomodoroViewModel.PomodoroService);
                _floatWindow.OnStopRequested = () => OnPomodoroInterruptClick(this, new RoutedEventArgs());
                _floatWindow.Show();
            }
        }
        else if (state == PomodoroState.Running)
        {
            _pomodoroViewModel.Pause();
            PomodoroIcon.Symbol = SymbolRegular.Pause20;
            // 非表示になっていたら再表示
            if (_floatWindow?.IsVisible == false) _floatWindow.Show();
        }
        else if (state == PomodoroState.Paused)
        {
            _pomodoroViewModel.PomodoroService.Resume();
            PomodoroIcon.Symbol = SymbolRegular.Play20;
            if (_floatWindow?.IsVisible == false) _floatWindow.Show();
        }
        else if (state == PomodoroState.Break)
        {
            _pomodoroViewModel.Interrupt();
            PomodoroIcon.Symbol = SymbolRegular.Timer20;
            PomodoroTimerText.Text = $"{_pomodoroViewModel.SelectedDurationMinutes:D2}:00";
            PomodoroInterruptBtn.Visibility = System.Windows.Visibility.Collapsed;
            _floatWindow?.Close();
            _floatWindow = null;
        }
    }

    private void OnPomodoroInterruptClick(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this) ?? Application.Current.MainWindow;
        var choice = ShowPomodoroEndChoiceDialog(owner);
        if (choice == null) return;

        if (choice == "early")
        {
            // FinishEarly → SessionCompleted が発火 → OnPomodoroSessionCompleted がフロートも閉じる
            _pomodoroViewModel.FinishEarly();
        }
        else
        {
            _pomodoroViewModel.Interrupt();
            PomodoroIcon.Symbol = SymbolRegular.Timer20;
            PomodoroTimerText.Text = $"{_pomodoroViewModel.SelectedDurationMinutes:D2}:00";
            PomodoroInterruptBtn.Visibility = System.Windows.Visibility.Collapsed;
            _floatWindow?.Close();
            _floatWindow = null;
        }
    }

    private static string? ShowPomodoroEndChoiceDialog(Window owner)
    {
        string? result = null;
        // メインウィンドウがオフスクリーン (トレイ収納中) のときは画面の中央に出す
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_PomodoroEndTitle"), owner.Left > -10000 ? owner : null)
        {
            ShowsCloseButton = false,
        };
        dialog.Add(DialogParts.Text(Loc.Get("Str_Dashboard_PomodoroEndMessage")));

        void AddChoice(string label, DialogAction kind, string value)
            => dialog.AddAction(label, kind).Click += (_, _) => { result = value; dialog.Accept(); };
        AddChoice(Loc.Get("Str_Dashboard_FinishedEarly"), DialogAction.Primary, "early");
        AddChoice(Loc.Get("Str_Dashboard_Interrupted"), DialogAction.Secondary, "interrupt");
        var cancel = dialog.AddCancel(Loc.Get("Str_Dashboard_KeepGoing"));
        dialog.Loaded += (_, _) => cancel.Focus();
        dialog.ShowDialog();
        return result;
    }

    private static DateTime? _planMyDayShownToday = null;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateLayoutMode();
        await ViewModel.EnsureInitializedAsync();
        // Tasks 画面で承認した後などに、確認待ちの件数を合わせる
        _ = ViewModel.RefreshReviewTaskCountAsync();

        // Morning autopilot (temporarily disabled — re-enable when dialog sizing is fixed)
        // if (ViewModel.IsAiEnabled && ShouldShowMorningAutopilot())
        // {
        //     _planMyDayShownToday = DateTime.Today;
        //     if (await ShowMorningConfirmDialogAsync())
        //         await RunPlanMyDayAsync();
        // }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
        => _toastService.RightInset = 0;

    // ===== 幅による並べ替え =====

    private const double TodayWidth = 360;
    private const double PaneGap = 24;
    private const double NarrowBodyWidth = 840;

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e) => UpdateLayoutMode();

    /// <summary>広いときは左右 (Projects | Today)。狭いときは上下に積み、Today を上 (最大で半分の高さ) にする。</summary>
    private void UpdateLayoutMode()
    {
        var width = RootGrid.ActualWidth - BodyGrid.Margin.Left - BodyGrid.Margin.Right;
        var height = RootGrid.ActualHeight - RootGrid.RowDefinitions[0].ActualHeight - BodyGrid.Margin.Bottom;
        if (width <= 0 || height <= 0) return;
        var narrow = width < NarrowBodyWidth;

        GapColumn.Width   = new GridLength(narrow ? 0 : PaneGap);
        TodayColumn.Width = new GridLength(narrow ? 0 : TodayWidth);
        TopRow.Height     = narrow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        GapRow.Height     = new GridLength(narrow ? PaneGap : 0);
        BottomRow.Height  = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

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

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnAutoRefreshMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem parent) return;
        foreach (var item in parent.Items.OfType<System.Windows.Controls.MenuItem>())
            item.IsChecked = item.Tag as string == ViewModel.AutoRefreshMinutes.ToString();
    }

    private void OnAutoRefreshMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string s } && int.TryParse(s, out int minutes))
            ViewModel.SetAutoRefreshMinutes(minutes);
    }

    private void OnWorkstreamMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem parent) return;
        parent.Items.Clear();
        foreach (var name in ViewModel.WorkstreamFilterItems)
        {
            var item = new System.Windows.Controls.MenuItem
            {
                // 文字列のままだと _ がアクセスキーとして消える
                Header = new System.Windows.Controls.TextBlock { Text = name },
                IsChecked = name == ViewModel.SelectedWorkstreamFilter,
            };
            item.Click += (_, _) => ViewModel.SelectedWorkstreamFilter = name;
            parent.Items.Add(item);
        }
    }

    private void OnClearWorkstreamFilterClick(object sender, RoutedEventArgs e)
        => ViewModel.SelectedWorkstreamFilter = ViewModel.AllWorkstreamsFilterLabel;

    // ボタン (Tag) とメニュー (DataContext) のどちらから呼ばれても、行の中身を取り出す
    private static ProjectCardViewModel? GetCard(object sender)
        => sender is FrameworkElement fe
            ? fe.Tag as ProjectCardViewModel ?? fe.DataContext as ProjectCardViewModel
            : null;

    private static TodayQueueTask? GetTask(object sender)
        => sender is FrameworkElement fe
            ? fe.Tag as TodayQueueTask ?? fe.DataContext as TodayQueueTask
            : null;

    private void OnRefreshClick(object sender, RoutedEventArgs e)
        => _ = ViewModel.RefreshAsync(force: true);

    private void OnProjectMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        var card = menu.DataContext as ProjectCardViewModel
            ?? ((menu.PlacementTarget as FrameworkElement)?.DataContext as ProjectCardViewModel);
        if (card is null) return;
        foreach (var item in menu.Items.OfType<System.Windows.Controls.MenuItem>())
        {
            if (item.Tag is "up")
                item.IsEnabled = ViewModel.CanMoveProject(card, -1);
            else if (item.Tag is "down")
                item.IsEnabled = ViewModel.CanMoveProject(card, 1);
        }
    }

    private void OnMoveProjectUpClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.MoveProjectByOffset(card, -1);
    }

    private void OnMoveProjectDownClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.MoveProjectByOffset(card, 1);
    }

    private void OnHideProject(object sender, RoutedEventArgs e)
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

    private void OnUnhideProject(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.UnhideProject(card);
    }

    private void OnToggleShowHidden(object sender, RoutedEventArgs e)
        => ViewModel.ShowHidden = !ViewModel.ShowHidden;

    private void OnOpenDirClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.OpenDirectory(card);
    }

    private void OnMemoryHighlightClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: Curia.Services.MemoryHighlight item } && Window.GetWindow(this) is MainWindow window)
            window.NavigateToMemory(item.Project, item.Stream, item.Review ? "Review" : "Sharing");
    }

    private void OnMemoryClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card && Window.GetWindow(this) is MainWindow window)
            window.NavigateToMemory(card.Info);
    }

    private void OnDirMenuVSCode(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.OpenVSCode(card);
    }

    private void OnDirMenuWorkRoot(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.OpenWorkRoot(card);
    }

    private async void OnDirMenuCreateTodayGeneralWork(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        var featureName = await ShowWorkFolderFeatureDialogAsync(card.Info.Name);
        if (string.IsNullOrWhiteSpace(featureName)) return;

        var folder = ViewModel.CreateTodayGeneralWorkFolder(card, featureName);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Dashboard] Failed to open folder: {ex}");
            }
        }
    }

    private void OnTermClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.OpenTerminal(card);
    }

    private void OnTermMenuAgent(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem mi) return;
        var agent = mi.Tag as string ?? "";
        if (GetCard(sender) is { } card)
            ViewModel.OpenAgentTerminal(card, agent);
    }

    private void OnOpenFocusClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        if (string.IsNullOrWhiteSpace(card.FocusFile) || !File.Exists(card.FocusFile)) return;
        if (Window.GetWindow(this) is MainWindow mw)
            mw.NavigateToEditorAndOpenFile(card.Info, card.FocusFile);
    }

    private void OnOpenSummaryClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        if (string.IsNullOrWhiteSpace(card.SummaryFile) || !File.Exists(card.SummaryFile)) return;
        if (Window.GetWindow(this) is MainWindow mw)
            mw.NavigateToEditorAndOpenFile(card.Info, card.SummaryFile);
    }

    private async void OnAutoUpdateFocusClickAsync(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (GetCard(sender) is not { } card) return;
        if (card.IsAutoUpdatingFocus) return;
        if (Window.GetWindow(this) is not Window owner) return;

        card.IsAutoUpdatingFocus = true;
        using var cts = new System.Threading.CancellationTokenSource();
        try
        {
            var result = await ViewModel.GenerateAutoUpdateFocusProposalAsync(card, cts.Token);
            var refineHistory = new List<(string instruction, string result)>();

            var (apply, content) = await Views.ProposalReviewDialog.ShowAsync(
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

    private async void OnProposalRowClickAsync(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ProposalItem item }) return;
        e.Handled = true;
        await ReviewProposalAsync(item);
    }

    private async void OnProposalReviewClickAsync(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: ProposalItem item }) return;
        await ReviewProposalAsync(item);
    }

    private async void OnProposalRejectClickAsync(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: ProposalItem item }) return;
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
        if (Window.GetWindow(this) is not Window owner) return;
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
            var (apply, content) = await Views.ProposalReviewDialog.ShowAsync(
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

    private void OnActivityBarClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            ViewModel.OpenInTimeline(card);
    }

    // 名前の下の行。出しているものに合わせて開く。リンク切れは開く先がないので、内容は ToolTip で示す
    private void OnProjectSubLineClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        if (card.IssueKind == "uncommitted") OnUncommittedBadgeClick(sender, e);
        else if (card.IssueKind == "none") OnProjectDecisionLogClick(sender, e);
    }

    private async void OnUncommittedBadgeClick(object sender, RoutedEventArgs e)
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

    private async void OnProjectDecisionLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (GetCard(sender) is not { } card) return;
            var entries = await _decisionLogService.GetDecisionLogsAsync(card.Info.AiContextContentPath);
            DecisionLogViewerDialog.ShowDialog(Window.GetWindow(this), card.Info.Name, entries, file =>
            {
                if (Window.GetWindow(this) is MainWindow mw)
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

    private void OnTeamViewClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        if (!card.HasTeamView) return;

        var asanaConfig = _configService.LoadAsanaProjectConfig(card.Info);
        var teamView = asanaConfig?.TeamView;
        if (teamView == null) return;

        var obsPath = _configService.GetObsidianProjectPath(card.Info);
        TeamViewDialog.ShowDialog(
            owner: Window.GetWindow(this),
            projectName: card.Info.Name,
            obsidianProjectPath: obsPath,
            teamView: teamView,
            asanaSyncService: _asanaSyncService,
            teamTaskParser: _teamTaskParser);
    }

    private void OnWorkstreamTeamViewClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: WorkstreamCardItem ws } element) return;
        if (!ws.HasTeamView || ws.WorkstreamTeamView == null) return;

        // 親 ProjectCardViewModel を VisualTree から取得
        var card = FindVisualParent<ItemsControl>(element)?
            .DataContext as ProjectCardViewModel
            ?? (FindVisualParent<Border>(element)?
                .DataContext as ProjectCardViewModel);
        if (card == null) return;

        var obsPath = _configService.GetObsidianProjectPath(card.Info);
        TeamViewDialog.ShowDialog(
            owner: Window.GetWindow(this),
            projectName: $"{card.Info.Name} / {ws.Label}",
            obsidianProjectPath: obsPath,
            teamView: ws.WorkstreamTeamView,
            asanaSyncService: _asanaSyncService,
            teamTaskParser: _teamTaskParser);
    }

    private async void OnWorkstreamDecisionLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not FrameworkElement fe || fe.Tag is not WorkstreamCardItem ws) return;

            var itemsControl = FindVisualParent<ItemsControl>(fe);
            if (itemsControl?.DataContext is not ProjectCardViewModel card) return;

            var entries = await _decisionLogService.GetDecisionLogsAsync(card.Info.AiContextContentPath, ws.Id);
            DecisionLogViewerDialog.ShowDialog(Window.GetWindow(this), $"{card.Info.Name} / {ws.Label}", entries, file =>
            {
                if (Window.GetWindow(this) is MainWindow mw)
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

    private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
    {
        DependencyObject parentObject = VisualTreeHelper.GetParent(child);
        if (parentObject == null) return null;
        if (parentObject is T parent) return parent;
        return FindVisualParent<T>(parentObject);
    }

    private sealed class RepoStatusDialogItem
    {
        public string RelativePath { get; init; } = ".";
        public string FullPath { get; init; } = "";
        public int TotalCount { get; init; }
        public int StagedCount { get; init; }
        public int ModifiedCount { get; init; }
        public int UntrackedCount { get; init; }
        public int ConflictCount { get; init; }
        public string Details { get; init; } = "";

        public string SummaryText
        {
            get
            {
                var parts = new List<string> { Loc.Format("Str_Dashboard_RepoChangesFormat", TotalCount) };
                if (StagedCount > 0) parts.Add(Loc.Format("Str_Dashboard_RepoSuffixStagedFormat", StagedCount));
                if (ModifiedCount > 0) parts.Add(Loc.Format("Str_Dashboard_RepoSuffixModifiedFormat", ModifiedCount));
                if (UntrackedCount > 0) parts.Add(Loc.Format("Str_Dashboard_RepoSuffixUntrackedFormat", UntrackedCount));
                if (ConflictCount > 0) parts.Add(Loc.Format("Str_Dashboard_RepoSuffixConflictsFormat", ConflictCount));
                return string.Join(" · ", parts);
            }
        }
    }

    private sealed class RepoStatusLocalization
    {
        public string CleanNow { get; init; } = "";
        public string GitStatusErrorFormat { get; init; } = "";
        public string GitStatusExceptionFormat { get; init; } = "";

        public static RepoStatusLocalization Capture() => new()
        {
            CleanNow = Loc.Get("Str_Dashboard_CleanNow"),
            GitStatusErrorFormat = Loc.Get("Str_Dashboard_GitStatusErrorFormat"),
            GitStatusExceptionFormat = Loc.Get("Str_Dashboard_GitStatusExceptionFormat"),
        };
    }

    private async void OnShowCaptureLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShowCaptureLogDialogAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] OnShowCaptureLogClick failed: {ex}");
            _toastService.ShowError($"Failed to load capture log: {ex.Message}");
        }
    }

    private async Task ShowCaptureLogDialogAsync()
    {
        var logPath = Path.Combine(_configService.ConfigDir, "capture_log.md");

        List<CaptureLogEntry> entries;
        if (!File.Exists(logPath))
        {
            entries = [];
        }
        else
        {
            var (content, _) = await _fileEncodingService.ReadFileAsync(logPath);
            entries = ParseCaptureLog(content);
        }

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_CaptureLog"), Window.GetWindow(this), AppDialog.ReadWidth);
        var openButton = dialog.AddAction(Loc.Get("Str_Dashboard_OpenInEditor"), DialogAction.Secondary);
        openButton.IsEnabled = File.Exists(logPath);
        openButton.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true }); }
            catch (Exception ex) { Debug.WriteLine($"[Dashboard] Failed to open capture log: {ex.Message}"); }
            dialog.Close();
        };
        dialog.AddCancel(Loc.Get("Str_Common_Close"));

        if (entries.Count == 0)
        {
            dialog.Add(DialogParts.Text(Loc.Get("Str_Dashboard_CaptureLogEmpty")));
            dialog.ShowDialog();
            return;
        }

        dialog.Subtitle = entries.Count == 1
            ? Loc.Get("Str_Dashboard_CaptureCountOne")
            : Loc.Format("Str_Dashboard_CaptureCountFormat", entries.Count);
        var list = dialog.Add(DialogParts.PickList(Loc.Get("Str_Dashboard_CapturesListHeader")));
        foreach (var entry in entries)
        {
            var preview = DialogParts.Text(entry.Preview);
            preview.TextWrapping = TextWrapping.NoWrap;
            preview.TextTrimming = TextTrimming.CharacterEllipsis;
            var row = new ListBoxItem
            {
                Content = DialogParts.WithTrailing(preview, DialogParts.Caption(entry.DisplayTime)),
                Tag = entry,
            };
            list.Items.Add(DialogParts.Named(row, $"{entry.DisplayTime} {entry.Preview}"));
        }

        var detail = dialog.Add(DialogParts.ReadOnlyText("", wrap: true));
        detail.Height = 200;
        list.SelectionChanged += (_, _) => detail.Text = ((list.SelectedItem as ListBoxItem)?.Tag as CaptureLogEntry)?.Content ?? "";
        list.SelectedIndex = 0;
        dialog.Loaded += (_, _) => DialogParts.FocusSelected(list);
        dialog.ShowDialog();
    }

    private sealed class CaptureLogEntry
    {
        public string Timestamp { get; init; } = "";
        public string Content { get; init; } = "";
        public string Preview
            => Content.Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? Loc.Get("Str_Dashboard_EmptyPreview");
        public string DisplayTime
            => DateTime.TryParse(Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                ? time.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture)
                : Timestamp;
    }

    private static List<CaptureLogEntry> ParseCaptureLog(string content)
    {
        var entries = new List<CaptureLogEntry>();
        string? ts = null;
        var body = new StringBuilder();

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("## "))
            {
                if (ts != null)
                    entries.Add(new CaptureLogEntry { Timestamp = ts, Content = body.ToString().Trim() });
                ts = line[3..].Trim();
                body.Clear();
            }
            else
            {
                body.AppendLine(line);
            }
        }
        if (ts != null)
            entries.Add(new CaptureLogEntry { Timestamp = ts, Content = body.ToString().Trim() });

        entries.Reverse(); // 新しい順
        return entries;
    }

    private async Task ShowUncommittedDetailsDialogAsync(ProjectCardViewModel card)
    {
        var localization = RepoStatusLocalization.Capture();
        var items = await Task.Run(() => BuildUncommittedRepoStatusItems(card, localization));

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_UncommittedChanges"), Window.GetWindow(this), AppDialog.WideWidth)
        {
            Subtitle = card.Info.Name,
        };
        if (items.Count == 0)
        {
            dialog.Add(DialogParts.Text(Loc.Get("Str_Dashboard_NoUncommittedChanges")));
            dialog.AddCancel(Loc.Get("Str_Common_Close"));
            dialog.ShowDialog();
            return;
        }

        var list = dialog.Add(DialogParts.PickList(Loc.Get("Str_Dashboard_Repositories"), maxHeight: 168));
        foreach (var item in items)
        {
            var name = DialogParts.Text(item.RelativePath == "." ? "development/source" : item.RelativePath);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var row = new ListBoxItem
            {
                Content = DialogParts.WithTrailing(name, DialogParts.Caption(item.SummaryText)),
                Tag = item,
            };
            list.Items.Add(DialogParts.Named(row, $"{name.Text}, {item.SummaryText}"));
        }

        var details = dialog.Add(DialogParts.ReadOnlyText("", wrap: false));
        details.Height = 280;
        var folderPath = dialog.Add(DialogParts.Caption(""), gap: 8);

        RepoStatusDialogItem? Selected() => (list.SelectedItem as ListBoxItem)?.Tag as RepoStatusDialogItem;

        var openButton = dialog.AddAction(Loc.Get("Str_Dashboard_OpenFolder"), DialogAction.Secondary);
        openButton.Click += (_, _) =>
        {
            if (Selected() is not { } item || !Directory.Exists(item.FullPath)) return;
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.FullPath}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Dashboard] Failed to open repo folder: {ex.Message}");
            }
        };
        dialog.AddCancel(Loc.Get("Str_Common_Close"));

        list.SelectionChanged += (_, _) =>
        {
            var item = Selected();
            details.Text = item?.Details ?? "";
            folderPath.Text = item?.FullPath ?? "";
            openButton.IsEnabled = item != null && Directory.Exists(item.FullPath);
        };
        list.SelectedIndex = 0;
        dialog.Loaded += (_, _) => DialogParts.FocusSelected(list);
        dialog.ShowDialog();
    }

    private static List<RepoStatusDialogItem> BuildUncommittedRepoStatusItems(
        ProjectCardViewModel card, RepoStatusLocalization localization)
    {
        var devSource = Path.Combine(card.Info.Path, "development", "source");
        var relativePaths = card.Info.UncommittedRepoPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p)
            .ToList();

        var results = new List<RepoStatusDialogItem>();
        foreach (var relative in relativePaths)
        {
            var fullPath = relative == "."
                ? devSource
                : Path.Combine(devSource, relative.Replace('/', '\\'));

            var porcelainLines = RunGitStatusPorcelain(fullPath, localization);
            var staged = 0;
            var modified = 0;
            var untracked = 0;
            var conflicts = 0;

            foreach (var line in porcelainLines)
            {
                if (line.Length < 2) continue;
                var x = line[0];
                var y = line[1];

                if (x == '?' && y == '?')
                {
                    untracked++;
                    continue;
                }

                if (x == 'U' || y == 'U')
                    conflicts++;

                if (x != ' ' && x != '?')
                    staged++;

                if (y != ' ' && y != '?')
                    modified++;
            }

            var details = porcelainLines.Count > 0
                ? string.Join(Environment.NewLine, porcelainLines)
                : localization.CleanNow;

            results.Add(new RepoStatusDialogItem
            {
                RelativePath = relative,
                FullPath = fullPath,
                TotalCount = porcelainLines.Count,
                StagedCount = staged,
                ModifiedCount = modified,
                UntrackedCount = untracked,
                ConflictCount = conflicts,
                Details = details
            });
        }

        return results;
    }

    private static List<string> RunGitStatusPorcelain(string repoPath, RepoStatusLocalization localization)
    {
        if (!Directory.Exists(repoPath)) return [];

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = $"-c core.quotepath=false -C \"{repoPath}\" status --porcelain=1 --untracked-files=normal",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                }
            };

            process.Start();
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                return [string.Format(localization.GitStatusErrorFormat, stderr.Trim())];
            }

            return stdout
                .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
                .ToList();
        }
        catch (Exception ex)
        {
            return [string.Format(localization.GitStatusExceptionFormat, ex.Message)];
        }
    }

    private void OnTodayQueueDetailClick(object sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is { } task) ViewModel.OpenTaskDetail(task);
    }

    private void OnReviewTasksClick(object sender, RoutedEventArgs e)
        => ViewModel.OpenReviewTasks();

    private void OnTodayQueueRefreshClick(object sender, RoutedEventArgs e)
        => _ = ViewModel.LoadTodayQueueAsync();

    private void OnSilenceAlertOpenClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SilenceAlert alert })
            ViewModel.OpenSilenceAlertProject(alert);
    }

    private void OnSilenceAlertSnoozeClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SilenceAlert alert })
            ViewModel.SnoozeSilenceAlert(alert);
    }

    private void OnSilenceAlertDismissClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SilenceAlert alert })
            ViewModel.DismissSilenceAlert(alert);
    }

    private void OnSilenceAlertForceRefreshClick(object sender, RoutedEventArgs e)
        => _ = ViewModel.ForceRefreshSilenceAlertsAsync();

    private void OnProposalScanForceClick(object sender, RoutedEventArgs e)
        => _ = _proposalSchedulerService.ScanAndGenerateAsync();

    private void OnOpenProposalScanLogClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not Window owner) return;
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
        AppDialog.ForText(owner, Loc.Get("Str_Dashboard_ProposalScanLog"), content, wrap: false, scrollToEnd: true).ShowDialog();
    }

    private void OnTodayQueueOpenAsana(object sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is { } task &&
            !string.IsNullOrWhiteSpace(task.AsanaUrl))
        {
            try { Process.Start(new ProcessStartInfo(task.AsanaUrl) { UseShellExecute = true }); }
            catch { }
        }
    }

    private async void OnAddTaskClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShowAddTaskDialogAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] OnAddTaskClick failed: {ex}");
            _toastService.ShowError($"Failed to open Add Task dialog: {ex.Message}");
        }
    }

    internal async Task ShowAddTaskDialogAsync(string? initialProjectName = null)
    {
        var asanaGlobal = _configService.LoadAsanaGlobalConfig();
        bool asanaEnabled = !string.IsNullOrWhiteSpace(asanaGlobal.AsanaToken);

        var taskNameBox = DialogParts.Input();
        var notesBox = DialogParts.TextArea(80);
        // 担当: 選択肢の順番は TaskBriefAssignee.Options と同じ。値は番号で引く
        var assigneeCombo = DialogParts.Combo(TaskBriefAssignee.Options.Select(o => (object)Loc.Get(o.LabelKey)).ToArray());
        var projectCombo      = DialogParts.Combo();
        var streamCombo = DialogParts.Combo();
        var asanaProjectCombo = DialogParts.Combo();
        var sectionCombo      = DialogParts.Combo();
        projectCombo.IsEnabled = asanaProjectCombo.IsEnabled = sectionCombo.IsEnabled = false;
        var due = new DueDateInput();

        // ── Dialog ────────────────────────────────────────────────────────
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_AddTaskTitle"), Window.GetWindow(this));
        var nameField = dialog.Add(new DialogField(Loc.Get("Str_Dashboard_TaskNameRequired"), taskNameBox));
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_Details"), notesBox));
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_Assignee"), assigneeCombo));
        var projectField = dialog.Add(new DialogField(Loc.Get("Str_Dashboard_ColumnProject"), projectCombo));
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_LocalWorkstream"), streamCombo));
        if (asanaEnabled)
        {
            dialog.Add(new DialogField(Loc.Get("Str_Dashboard_AsanaProject"), asanaProjectCombo));
            dialog.Add(new DialogField(Loc.Get("Str_Dashboard_Section"), sectionCombo));
        }
        dialog.Add(due.Field);

        var createBtn = dialog.AddAction(Loc.Get("Str_Dashboard_CreateTask"), DialogAction.Primary, isDefault: true);
        var cancelBtn = dialog.AddCancel();

        taskNameBox.TextChanged += (_, _) => nameField.ClearError();
        projectCombo.SelectionChanged += (_, _) =>
        {
            projectField.ClearError();
            streamCombo.Items.Clear();
            streamCombo.Items.Add(Loc.Get("Str_Dashboard_ProjectOption"));
            if (projectCombo.SelectedItem is ProjectInfo info)
                foreach (var stream in info.Workstreams.Where(w => !w.IsClosed)) streamCombo.Items.Add(stream.Id);
            streamCombo.SelectedIndex = 0;
        };

        // ── Project loading ───────────────────────────────────────────────
        List<AsanaProjectMeta> allAsanaProjects = [];

        _ = Task.Run(async () =>
        {
            var projects = await _discoveryService.GetProjectInfoListAsync();
            Application.Current.Dispatcher.Invoke(() =>
            {
                projectCombo.Items.Clear();
                foreach (var p in projects)
                    projectCombo.Items.Add(p);
                projectCombo.DisplayMemberPath = "DisplayName";
                if (!string.IsNullOrEmpty(initialProjectName))
                {
                    var match = projects.FirstOrDefault(p =>
                        p.Name.Equals(initialProjectName, StringComparison.OrdinalIgnoreCase));
                    projectCombo.SelectedItem = match ?? (projectCombo.Items.Count > 0 ? projects[0] : null);
                }
                else if (projectCombo.Items.Count > 0)
                    projectCombo.SelectedIndex = 0;
                projectCombo.IsEnabled = true;
            });
        });

        // On Curia project change → load Asana projects
        projectCombo.SelectionChanged += async (_, _) =>
        {
            if (!asanaEnabled) return;
            if (projectCombo.SelectedItem is not ProjectInfo selectedProject) return;

            asanaProjectCombo.IsEnabled = false;
            asanaProjectCombo.Items.Clear();
            sectionCombo.IsEnabled = false;
            sectionCombo.Items.Clear();

            var (gids, _) = _captureService.LoadAsanaProjectGids(selectedProject);
            if (gids.Count == 0)
            {
                asanaProjectCombo.Items.Add(Loc.Get("Str_Dashboard_NoAsanaProjectConfigured"));
                asanaProjectCombo.SelectedIndex = 0;
                return;
            }

            asanaProjectCombo.Items.Add(Loc.Get("Str_Dashboard_Loading"));
            asanaProjectCombo.SelectedIndex = 0;

            var metas = new List<AsanaProjectMeta>();
            foreach (var gid in gids)
            {
                var meta = await _captureService.FetchProjectMetaAsync(gid);
                if (meta != null) metas.Add(meta);
            }

            if (projectCombo.SelectedItem != selectedProject) return;
            asanaProjectCombo.Items.Clear();
            allAsanaProjects = metas;
            foreach (var m in metas)
                asanaProjectCombo.Items.Add(m);
            asanaProjectCombo.Items.Add(new AsanaProjectMeta { Name = Loc.Get("Str_Dashboard_LocalOnly"), Gid = "" });
            asanaProjectCombo.DisplayMemberPath = "Name";
            if (asanaProjectCombo.Items.Count > 0)
                asanaProjectCombo.SelectedIndex = 0;
            asanaProjectCombo.IsEnabled = metas.Count > 0;
        };

        // On Asana project change → load sections
        asanaProjectCombo.SelectionChanged += async (_, _) =>
        {
            if (asanaProjectCombo.SelectedItem is not AsanaProjectMeta selectedAsanaProject) return;
            streamCombo.IsEnabled = string.IsNullOrEmpty(selectedAsanaProject.Gid);
            if (streamCombo.IsEnabled) { sectionCombo.Items.Clear(); sectionCombo.IsEnabled = false; return; }

            sectionCombo.IsEnabled = false;
            sectionCombo.Items.Clear();

            var sections = await _captureService.FetchSectionsAsync(selectedAsanaProject.Gid);

            if (asanaProjectCombo.SelectedItem != selectedAsanaProject) return;
            sectionCombo.Items.Add(new AsanaSectionMeta { Gid = "", Name = Loc.Get("Str_Dashboard_NoneOption") });
            foreach (var s in sections)
                sectionCombo.Items.Add(s);
            sectionCombo.DisplayMemberPath = "Name";
            sectionCombo.SelectedIndex = 0;
            sectionCombo.IsEnabled = true;
        };

        // ── Create handler ────────────────────────────────────────────────
        void SetBusy(bool busy)
        {
            createBtn.Content = busy ? Loc.Get("Str_Dashboard_CreatingTask") : Loc.Get("Str_Dashboard_CreateTask");
            createBtn.IsEnabled = !busy;
            cancelBtn.IsEnabled = !busy;
        }

        createBtn.Click += async (_, _) =>
        {
            var taskName = taskNameBox.Text.Trim();
            // Asana 未設定またはプロジェクト未選択 → ローカルタスク
            var asanaProject = asanaEnabled && asanaProjectCombo.SelectedItem is AsanaProjectMeta meta
                && !string.IsNullOrWhiteSpace(meta.Gid) ? meta : null;
            var localProject = projectCombo.SelectedItem as ProjectInfo;

            // 足りない所を全部一度に示し、最初の欄へ移る
            dialog.ShowError("");
            if (taskName.Length == 0) nameField.ShowError(Loc.Get("Str_Dashboard_EnterTaskName"));
            if (asanaProject == null && localProject == null) projectField.ShowError(Loc.Get("Str_Dashboard_SelectProject"));
            due.Validate();
            if (new[] { nameField, projectField, due.Field }.FirstOrDefault(f => f.HasError) is { } first)
            {
                first.FocusInput();
                return;
            }

            var assignee = assigneeCombo.SelectedIndex >= 0 && assigneeCombo.SelectedIndex < TaskBriefAssignee.Options.Count
                ? TaskBriefAssignee.Options[assigneeCombo.SelectedIndex].Value : "";

            SetBusy(true);
            string error;
            try
            {
                CaptureRouteResult result;

                if (asanaProject != null)
                {
                    var selectedSection = sectionCombo.SelectedItem as AsanaSectionMeta;
                    var sectionGid  = selectedSection?.Gid ?? "";
                    var sectionName = string.IsNullOrEmpty(sectionGid) ? "" : (selectedSection?.Name ?? "");

                    var (dueOn, dueAt) = due.ToAsana();

                    var preview = new AsanaTaskCreatePreview
                    {
                        ProjectName = asanaProject.Name,
                        ProjectGid  = asanaProject.Gid,
                        SectionName = sectionName,
                        SectionGid  = sectionGid,
                        TaskName    = taskName,
                        Notes       = notesBox.Text.Trim(),
                        DueOn       = dueOn,
                        DueAt       = dueAt
                    };

                    result = await _captureService.CreateAsanaTaskAsync(
                        preview, $"addtask:{taskName}:{DateTime.Now:yyyyMMddHHmmss}");
                }
                else
                {
                    var classification = new CaptureClassification
                    {
                        Category    = "task",
                        ProjectName = localProject!.DisplayName,
                        Summary     = taskName,
                        WorkstreamHint = streamCombo.SelectedIndex > 0 ? (string)streamCombo.SelectedItem : "",
                        LocalDueAt = due.ToAsana().DueAt,
                        DueOn       = due.Date?.ToString("yyyy-MM-dd") ?? "",
                        // 詳細と担当は tasks.md の行に書けないので、作業票として保存される
                        Body        = notesBox.Text.Trim(),
                        Assignee    = assignee
                    };
                    result = await _captureService.CreateLocalTaskAsync(classification, taskName);
                }

                string? briefWarning = null;
                // Asana タスクの担当は作業票 (ref: asana:<gid>) に置く。Asana 側は変えない。詳細は Asana のメモに渡し済み
                if (result.Success && asanaProject != null && assignee.Length > 0 && localProject != null
                    && !string.IsNullOrEmpty(result.AsanaTaskGid))
                {
                    var brief = await _captureService.CreateBriefAsync(
                        localProject.DisplayName, "", "asana:" + result.AsanaTaskGid, "", assignee);
                    if (!brief.Success) briefWarning = brief.Message;
                }

                if (result.Success)
                {
                    dialog.Accept();
                    await ViewModel.LoadTodayQueueAsync();
                    var tipBody = string.IsNullOrWhiteSpace(result.AsanaTaskUrl)
                        ? taskName
                        : $"{taskName}\n{result.AsanaTaskUrl}";
                    _trayService.ShowBalloonTip(Loc.Get("Str_Dashboard_TaskCreatedTitle"), tipBody);
                    if (briefWarning != null)
                        _toastService.ShowError(Loc.Format("Str_Dashboard_TaskBriefErrorFormat", taskName, briefWarning));
                    return;
                }
                error = result.Message;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            SetBusy(false);
            if (dialog.IsVisible) dialog.ShowError(error);
            // 待つ間に窓を閉じていたら、失敗が伝わるように知らせで出す
            else _toastService.ShowError(Loc.Format("Str_Dashboard_TaskCreateErrorFormat", taskName, error));
        };

        dialog.Loaded += (_, _) => taskNameBox.Focus();
        dialog.ShowDialog();
    }

    // ===== 完了と Undo =====

    private async void OnTodayQueueDoneClick(object sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is not { } task) return;

        // 行が消えたあと、キーボードの位置を次の行に移すために覚えておく
        var row = TodayList.ItemContainerGenerator.ContainerFromItem(task) as ListBoxItem;
        var focusIndex = row?.IsKeyboardFocusWithin == true ? TodayList.Items.IndexOf(task) : -1;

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
        => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            // 待つ間に利用者が別の場所へ移っていたら動かさない
            if (!IsVisible || TodayList.Items.Count == 0) return;
            if (Keyboard.FocusedElement is DependencyObject current && current is not Window
                && !TodayList.IsKeyboardFocusWithin && IsAncestorOf(current)) return;

            var container = TodayList.ItemContainerGenerator.ContainerFromIndex(
                Math.Min(index, TodayList.Items.Count - 1)) as ListBoxItem;
            container?.Focus();
        });

    private void OnTodayQueueSnoozeClick(object sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is not { } task) return;
        _ = ViewModel.SnoozeTaskAsync(task);
    }

    private void OnCheckAgainClick(object sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is not { } task) return;
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_PrivateCheckIn"), Window.GetWindow(this)) { Subtitle = task.DisplayMainTitle };
        var picker = new System.Windows.Controls.DatePicker { DisplayDateStart = DateTime.Today.AddDays(1), SelectedDate = DateTime.Today.AddDays(1) };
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
                await ViewModel.SnoozeTaskAsync(task, day.Date, reason.Text.Trim());
                if (dialog.IsVisible) dialog.Accept();
            }
            catch (Exception ex) { dialog.ShowError(ex.Message); save.IsEnabled = true; }
        };
        dialog.ShowDialog();
    }

    private void OnRenameTaskClick(object sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is not { } task) return;
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_RenameTaskTitle"), Window.GetWindow(this)) { Subtitle = task.ProjectDisplayName };
        var title = DialogParts.Input();
        title.Text = task.Title;
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_TaskName"), title));
        var save = dialog.AddAction(Loc.Get("Str_Dashboard_Rename"), DialogAction.Primary, isDefault: true);
        dialog.AddCancel();
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            var result = await ViewModel.RenameTaskAsync(task, title.Text.Trim());
            if (result.Success && dialog.IsVisible) dialog.Accept();
            else if (!result.Success) dialog.ShowError(result.Message);
            save.IsEnabled = true;
        };
        dialog.ShowDialog();
    }

    private async void OnTodayQueueChangeDueDateClick(object sender, RoutedEventArgs e)
    {
        if (GetTask(sender) is not { } task) return;
        if (!task.CanComplete) { _toastService.ShowError(Loc.Get("Str_Dashboard_AmbiguousTaskId")); return; }
        await ShowChangeDueDateDialogAsync(task);
    }

    private async Task ShowChangeDueDateDialogAsync(TodayQueueTask task)
    {
        var due = new DueDateInput(initial: task.DueDate,
            initialHasTime: task.Row.DueAt.Length > 0);
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_ChangeDueDateTitle"), Window.GetWindow(this)) { Subtitle = task.DisplayMainTitle };
        dialog.Add(due.Field);

        var saveBtn = dialog.AddAction(Loc.Get("Str_Dashboard_SaveDueDate"), DialogAction.Primary, isDefault: true);
        var cancelBtn = dialog.AddCancel();

        void SetBusy(bool busy)
        {
            saveBtn.Content = busy ? Loc.Get("Str_Dashboard_Saving") : Loc.Get("Str_Dashboard_SaveDueDate");
            saveBtn.IsEnabled = cancelBtn.IsEnabled = !busy;
        }

        saveBtn.Click += async (_, _) =>
        {
            dialog.ShowError("");
            if (!due.Validate())
            {
                due.Field.FocusInput();
                return;
            }

            SetBusy(true);
            var (dueOn, dueAt) = due.ToAsana();
            var (ok, message) = await ViewModel.ChangeDueDateAsync(task, dueOn, dueAt);
            if (ok)
            {
                dialog.Accept();
                return;
            }
            SetBusy(false);
            if (dialog.IsVisible) dialog.ShowError(message);
            else _toastService.ShowError(Loc.Format("Str_Dashboard_ChangeDueDateErrorFormat", task.DisplayMainTitle, message));
        };

        dialog.Loaded += (_, _) => due.Field.FocusInput();
        dialog.ShowDialog();
        await Task.CompletedTask;
    }

    private void OnUnsnoozeAllClick(object sender, RoutedEventArgs e)
        => _ = ViewModel.UnsnoozeAllAsync();

    private void OnToggleWorkstream(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            card.IsWorkstreamExpanded = !card.IsWorkstreamExpanded;
    }

    private void OnToggleShowClosedWorkstreams(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            card.ShowClosedWorkstreams = !card.ShowClosedWorkstreams;
    }

    private void OnOpenWorkstreamFocusClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        if (fe.DataContext is not WorkstreamCardItem ws) return;
        if (string.IsNullOrWhiteSpace(ws.FocusFile) || !File.Exists(ws.FocusFile)) return;

        var card = FindAncestorDataContext<ProjectCardViewModel>(fe);
        if (card == null) return;

        if (Window.GetWindow(this) is MainWindow mw)
            mw.NavigateToEditorAndOpenFile(card.Info, ws.FocusFile);
    }

    private void OnOpenWorkstreamWorkRootClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        if (fe.DataContext is not WorkstreamCardItem ws) return;
        var card = FindAncestorDataContext<ProjectCardViewModel>(fe);
        if (card == null) return;
        ViewModel.OpenWorkstreamWorkRoot(card, ws);
    }

    private async void OnCreateWorkstreamTodayFolderClick(object sender, RoutedEventArgs e)
    {
        FrameworkElement? fe = sender as FrameworkElement;
        if (sender is System.Windows.Controls.MenuItem mi
            && mi.Parent is System.Windows.Controls.ContextMenu cm
            && cm.PlacementTarget is FrameworkElement pt)
            fe = pt;
        if (fe is null) return;
        if (fe.DataContext is not WorkstreamCardItem ws) return;
        var card = FindAncestorDataContext<ProjectCardViewModel>(fe);
        if (card == null) return;

        var featureName = await ShowWorkFolderFeatureDialogAsync($"{card.Info.Name} · {ws.Label}");
        if (string.IsNullOrWhiteSpace(featureName)) return;

        var folder = ViewModel.CreateTodayWorkstreamWorkFolder(card, ws, featureName);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Dashboard] Failed to open folder: {ex}");
            }
        }
    }

    private Task<string?> ShowWorkFolderFeatureDialogAsync(string target)
    {
        var input = DialogParts.Input();
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_CreateWorkFolderTitle"), Window.GetWindow(this)) { Subtitle = target };
        var prefix = DialogParts.Text($"{DateTime.Today:yyyyMMdd}_", "AppSubtext0");
        prefix.Margin = new Thickness(0, 0, 4, 0);
        DockPanel.SetDock(prefix, Dock.Left);
        var field = dialog.Add(new DialogField(Loc.Get("Str_Dashboard_FolderName"), input, new DockPanel { Children = { prefix, input } }));

        string? result = null;
        dialog.AddAction(Loc.Get("Str_Dashboard_CreateFolder"), DialogAction.Primary, isDefault: true).Click += (_, _) =>
        {
            var name = input.Text.Trim();
            if (name.Length == 0)
            {
                field.ShowError(Loc.Get("Str_Dashboard_EnterFolderNameError"));
                field.FocusInput();
                return;
            }
            result = name;
            dialog.Accept();
        };
        dialog.AddCancel();
        input.TextChanged += (_, _) => field.ClearError();
        dialog.Loaded += (_, _) => input.Focus();
        dialog.ShowDialog();
        return Task.FromResult(result);
    }

    // ===== Projects ドラッグ&ドロップ =====

    private System.Windows.Point _projectDragStart;
    private ProjectCardViewModel? _projectDragCandidate;
    private Border? _projectDropHighlight;

    private static bool IsInsideButton(DependencyObject? source)
    {
        var current = source;
        while (current != null)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase)
                return true;

            if (current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D)
                current = System.Windows.Media.VisualTreeHelper.GetParent(current);
            else if (current is ContentElement contentElement)
                current = LogicalTreeHelper.GetParent(contentElement)
                          ?? ContentOperations.GetParent(contentElement);
            else
                current = LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void OnProjectRowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProjectCardViewModel card } &&
            !IsInsideButton(e.OriginalSource as DependencyObject))
        {
            _projectDragCandidate = card;
            _projectDragStart = e.GetPosition(null);
        }
        else
        {
            _projectDragCandidate = null;
        }
    }

    private void OnProjectRowMouseUp(object sender, MouseButtonEventArgs e)
    {
        _projectDragCandidate = null;
    }

    private void OnProjectRowMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _projectDragCandidate = null;
            return;
        }
        if (sender is not FrameworkElement { DataContext: ProjectCardViewModel card }) return;
        if (!ReferenceEquals(_projectDragCandidate, card)) return;
        var diff = e.GetPosition(null) - _projectDragStart;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _projectDragCandidate = null;
        Mouse.Capture(null);
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, card, System.Windows.DragDropEffects.Move);
        }
        finally
        {
            _projectDragCandidate = null;
            ClearProjectRowDropVisual();
        }
    }

    private void OnProjectRowDragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(ProjectCardViewModel)))
        {
            e.Effects = System.Windows.DragDropEffects.None;
            e.Handled = true;
            ClearProjectRowDropVisual();
            return;
        }

        e.Effects = System.Windows.DragDropEffects.Move;
        e.Handled = true;

        if (sender is Border b
            && b.DataContext is ProjectCardViewModel target
            && e.Data.GetData(typeof(ProjectCardViewModel)) is ProjectCardViewModel source
            && !ReferenceEquals(source, target))
        {
            var fromIdx = ViewModel.Projects.IndexOf(source);
            var toIdx = ViewModel.Projects.IndexOf(target);
            if (fromIdx >= 0 && toIdx >= 0)
            {
                // MoveProject inserts after the target when dragging down and before it when dragging up.
                SetProjectRowDropVisual(b, insertAfter: fromIdx < toIdx);
                return;
            }
        }

        ClearProjectRowDropVisual();
    }

    private void OnProjectRowDragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(ProjectCardViewModel))
            ? System.Windows.DragDropEffects.Move
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void OnProjectRowDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is not Border b) return;
        if (ReferenceEquals(_projectDropHighlight, b))
            _projectDropHighlight = null;
        ResetProjectRowDropVisual(b);
    }

    private void OnProjectRowDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is not Border b) return;
        if (ReferenceEquals(_projectDropHighlight, b))
            _projectDropHighlight = null;
        ResetProjectRowDropVisual(b);
        ClearProjectRowDropVisual();

        if (b.DataContext is ProjectCardViewModel target
            && e.Data.GetData(typeof(ProjectCardViewModel)) is ProjectCardViewModel source
            && !ReferenceEquals(source, target))
        {
            ViewModel.MoveProject(source, target);
        }
        e.Handled = true;
    }

    private void SetProjectRowDropVisual(Border row, bool insertAfter)
    {
        if (!ReferenceEquals(_projectDropHighlight, row))
            ClearProjectRowDropVisual();

        row.BorderBrush = GetProjectDropAccent(row);
        row.BorderThickness = insertAfter
            ? new Thickness(0, 0, 0, 2)
            : new Thickness(0, 2, 0, 0);
        _projectDropHighlight = row;
    }

    private static System.Windows.Media.Brush GetProjectDropAccent(Border row)
    {
        return (row.TryFindResource("color.accent") as System.Windows.Media.Brush)
            ?? (row.TryFindResource("AppBlue") as System.Windows.Media.Brush)
            ?? (Application.Current?.TryFindResource("color.accent") as System.Windows.Media.Brush)
            ?? (Application.Current?.TryFindResource("AppBlue") as System.Windows.Media.Brush)
            ?? System.Windows.Media.Brushes.DodgerBlue;
    }

    private void ClearProjectRowDropVisual()
    {
        if (_projectDropHighlight is not { } row) return;
        _projectDropHighlight = null;
        ResetProjectRowDropVisual(row);
    }

    private static void ResetProjectRowDropVisual(Border b)
    {
        b.SetResourceReference(Border.BorderBrushProperty, "AppBorderSubtle");
        b.BorderThickness = new Thickness(0, 1, 0, 0);
    }

    // ===== Pinned Folders ドラッグ&ドロップ =====

    private System.Windows.Point _pinDragStart;
    private PinnedFolder? _pinDragCandidate;

    private void OnPinnedChipMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PinnedFolder pf })
        {
            _pinDragCandidate = pf;
            _pinDragStart = e.GetPosition(null);
        }
        else
        {
            _pinDragCandidate = null;
        }
    }

    private void OnPinnedChipMouseUp(object sender, MouseButtonEventArgs e)
    {
        _pinDragCandidate = null;
    }

    private void OnPinnedChipMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pinDragCandidate = null;
            return;
        }
        if (sender is not FrameworkElement { DataContext: PinnedFolder pf }) return;
        if (!ReferenceEquals(_pinDragCandidate, pf)) return;
        var diff = e.GetPosition(null) - _pinDragStart;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pinDragCandidate = null;
        Mouse.Capture(null); // 押したままのボタンを離し、ドラッグの後に開かないようにする
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, pf, System.Windows.DragDropEffects.Move);
        }
        finally
        {
            _pinDragCandidate = null;
        }
    }

    private void OnPinnedChipDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is Border b) b.ClearValue(Border.BorderBrushProperty);
        if (sender is not FrameworkElement { DataContext: PinnedFolder target }) return;
        if (e.Data.GetData(typeof(PinnedFolder)) is not PinnedFolder source) return;
        if (ReferenceEquals(source, target)) return;
        ViewModel.MovePinnedFolder(source, target);
    }

    private void OnPinnedChipDragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is Border b && e.Data.GetDataPresent(typeof(PinnedFolder)))
            b.BorderBrush = (System.Windows.Media.Brush)Application.Current.Resources["AppBlue"];
    }

    private void OnPinnedChipDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is Border b)
            b.ClearValue(Border.BorderBrushProperty);
    }

    // ===== Pinned Folders イベントハンドラ =====

    private void OnOpenPinnedFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PinnedFolder pf })
            ViewModel.OpenPinnedFolder(pf);
    }

    private void OnClearPinnedFolders(object sender, RoutedEventArgs e)
    {
        var before = ViewModel.SnapshotPinnedFolders();
        if (before.Count == 0) return;
        ViewModel.ClearPinnedFolders();
        ShowPinUndo(before.Count == 1
            ? Loc.Get("Str_Dashboard_PinnedFolderClearedOne")
            : Loc.Format("Str_Dashboard_PinnedFoldersClearedFormat", before.Count), before, before);
    }

    private void OnUnpinFromMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PinnedFolder pf }) return;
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

    // ===== Pinned Folders リモート共有 (PC 間同期) =====

    private void OnSharePinClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PinnedFolder pf })
            ViewModel.SharePinnedFolder(pf);
    }

    private void OnUnsharePinClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PinnedFolder pf })
            ViewModel.UnsharePinnedFolder(pf);
    }

    private void OnImportRemotePinsClick(object sender, RoutedEventArgs e)
    {
        var candidates = ViewModel.GetRemotePinCandidates();
        if (candidates.Count == 0) return;
        ShowRemotePinImportDialog(candidates);
    }

    private void ShowRemotePinImportDialog(List<RemotePinCandidate> candidates)
    {
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_ImportPinsTitle"), Window.GetWindow(this));
        dialog.Add(DialogParts.Text(Loc.Get("Str_Dashboard_ImportPinsMessage")));

        // 複数選べるので、左のチェックで選ぶ
        var checks = candidates.Select(candidate =>
        {
            var check = DialogParts.Check(candidate.DisplayLabel, isChecked: true);
            check.Tag = candidate;
            check.Height = 40;
            check.Margin = new Thickness(8, 0, 8, 0);
            check.ToolTip = candidate.Pin.FullPath;
            return check;
        }).ToList();
        var rows = new StackPanel();
        foreach (var check in checks) rows.Children.Add(check);
        var panel = dialog.Add(DialogParts.Panel(DialogParts.Scroll(rows), padding: 4));
        panel.MaxHeight = 248;

        var importButton = dialog.AddAction("", DialogAction.Primary, isDefault: true);
        void UpdateCount()
        {
            var count = checks.Count(c => c.IsChecked == true);
            importButton.Content = count == 1
                ? Loc.Get("Str_Dashboard_ImportPinOne")
                : Loc.Format("Str_Dashboard_ImportPinsFormat", count);
            if (count > 0) dialog.ShowError("");
        }
        UpdateCount();
        foreach (var check in checks) check.Click += (_, _) => UpdateCount();

        importButton.Click += (_, _) =>
        {
            var selected = checks.Where(c => c.IsChecked == true).Select(c => (RemotePinCandidate)c.Tag).ToList();
            if (selected.Count == 0)
            {
                dialog.ShowError(Loc.Get("Str_Dashboard_SelectAtLeastOneFolder"));
                return;
            }
            ViewModel.ImportRemotePins(selected);
            dialog.Accept();
        };
        dialog.AddCancel();
        dialog.Loaded += (_, _) => checks[0].Focus();
        dialog.ShowDialog();
    }

    private async void OnPinWorkstreamFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe) return;
        if (fe.DataContext is not WorkstreamCardItem ws) return;
        var card = FindAncestorDataContext<ProjectCardViewModel>(fe);
        if (card == null) return;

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

    private void OnPinWorkstreamFolderByPathClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem mi) return;
        if (mi.Parent is not System.Windows.Controls.ContextMenu cm) return;
        if (cm.PlacementTarget is not FrameworkElement fe) return;
        if (fe.DataContext is not WorkstreamCardItem ws) return;
        var card = FindAncestorDataContext<ProjectCardViewModel>(fe);
        if (card is null) return;

        var picked = ShowPinByFullPathDialog($"{card.Info.Name} · {ws.Label}");
        if (picked is null) return;
        ViewModel.PinFolder(card, ws, picked.Value.FolderName, picked.Value.FullPath);
    }

    private async void OnDirMenuPinGeneralWorkFolder(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is { } card)
            await PinGeneralWorkFolderAsync(card);
    }

    private void OnPinGeneralWorkFolderByPathClick(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card) return;
        var picked = ShowPinByFullPathDialog(card.Info.Name);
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

    /// <summary>名前の先頭の日付 (yyyyMMdd) を、近い日は経過、遠い日は日付で表す。</summary>
    private static string DescribeFolderDate(string folderName)
    {
        if (folderName.Length < 8 || !DateTime.TryParseExact(folderName[..8], "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return "";
        return (DateTime.Today - date).Days switch
        {
            0 => Loc.Get("Str_Common_Today"),
            1 => Loc.Get("Str_Dashboard_Yesterday"),
            > 1 and < 7 and var days => Loc.Format("Str_Dashboard_DaysAgoFormat", days),
            _ => date.ToString(date.Year == DateTime.Today.Year ? "MMM d" : "MMM d, yyyy", CultureInfo.InvariantCulture),
        };
    }

    private Task<(string FolderName, string FullPath)?> ShowPinFolderPickerDialogAsync(
        string target,
        List<(string FolderName, string FullPath)> initialFolders,
        Func<int, Task<List<(string FolderName, string FullPath)>>>? loader = null)
    {
        // 現在のフォルダリスト (Show more で上書きされる)
        var currentFolders = initialFolders;
        const int step = 10;

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_PinWorkFolderTitle"), Window.GetWindow(this)) { Subtitle = target };

        var listBox = dialog.Add(DialogParts.PickList(Loc.Get("Str_Dashboard_WorkFolders")));

        void FillList(int selectedIndex)
        {
            listBox.Items.Clear();
            foreach (var (name, _) in currentFolders)
            {
                var label = new System.Windows.Controls.TextBlock
                {
                    Text = name, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                listBox.Items.Add(DialogParts.Named(new ListBoxItem
                {
                    Content = DialogParts.WithTrailing(label, DialogParts.Caption(DescribeFolderDate(name))),
                    ToolTip = name,
                }, name));
            }
            listBox.SelectedIndex = Math.Min(selectedIndex, listBox.Items.Count - 1);
        }
        FillList(0);

        var showMoreBtn = dialog.Add(new Wpf.Ui.Controls.Button
        {
            Style = (Style)Application.Current.FindResource("TextButton"),
            Content = Loc.Get("Str_Dashboard_ShowMore"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Visibility = loader != null && initialFolders.Count >= step ? Visibility.Visible : Visibility.Collapsed,
        }, gap: 8);

        (string FolderName, string FullPath)? result = null;
        var wantsPath = false;

        void Pick()
        {
            if (listBox.SelectedIndex < 0) return;
            result = currentFolders[listBox.SelectedIndex];
            dialog.Accept();
        }

        dialog.AddHelper(Loc.Get("Str_Dashboard_EnterPathHelper")).Click += (_, _) => { wantsPath = true; dialog.Close(); };
        dialog.AddAction(Loc.Get("Str_Dashboard_PinFolder"), DialogAction.Primary).Click += (_, _) => Pick();
        dialog.AddCancel();

        DialogParts.PickOnDoubleClick(listBox, Pick);
        listBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Pick();
        };

        showMoreBtn.Click += async (_, _) =>
        {
            if (loader is null) return;
            showMoreBtn.IsEnabled = false;
            var nextLimit = currentFolders.Count + step;
            var more = await loader(nextLimit);
            var prevIndex = listBox.SelectedIndex;
            currentFolders = more;
            FillList(Math.Max(prevIndex, 0));
            showMoreBtn.IsEnabled = true;
            // もう取れるものがなければ消す
            if (more.Count < nextLimit) showMoreBtn.Visibility = Visibility.Collapsed;
        };

        dialog.Loaded += (_, _) => DialogParts.FocusSelected(listBox);
        dialog.ShowDialog();

        return Task.FromResult(wantsPath ? ShowPinByFullPathDialog(target) : result);
    }

    private (string FolderName, string FullPath)? ShowPinByFullPathDialog(string target)
    {
        static string NameOf(string path)
        {
            var name = Path.GetFileName(path.TrimEnd('\\', '/'));
            return string.IsNullOrWhiteSpace(name) ? path : name;
        }

        var pathBox = DialogParts.Input();
        var browseButton = DialogParts.Button(Loc.Get("Str_Dashboard_Browse"));
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_PinByPathTitle"), Window.GetWindow(this)) { Subtitle = target };
        var field = dialog.Add(new DialogField(Loc.Get("Str_Dashboard_FolderPath"), pathBox, DialogParts.WithTrailing(pathBox, browseButton)));
        var nameText = dialog.Add(DialogParts.Caption(""), gap: 4);
        nameText.MinHeight = 16;

        pathBox.TextChanged += (_, _) =>
        {
            field.ClearError();
            var path = pathBox.Text.Trim();
            nameText.Text = path.Length == 0 ? "" : Loc.Format("Str_Dashboard_ShownAsFormat", NameOf(path));
        };
        browseButton.Click += (_, _) =>
        {
            using var picker = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = Loc.Get("Str_Dashboard_SelectFolderToPin"),
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(pathBox.Text) ? pathBox.Text : ""
            };
            if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                pathBox.Text = picker.SelectedPath;
        };

        (string FolderName, string FullPath)? result = null;
        dialog.AddAction(Loc.Get("Str_Dashboard_PinFolder"), DialogAction.Primary, isDefault: true).Click += (_, _) =>
        {
            var fullPath = pathBox.Text.Trim();
            if (!Directory.Exists(fullPath))
            {
                field.ShowError(fullPath.Length == 0
                    ? Loc.Get("Str_Dashboard_EnterFolderPath")
                    : Loc.Get("Str_Dashboard_FolderNotFound"));
                field.FocusInput();
                return;
            }
            result = (NameOf(fullPath), fullPath);
            dialog.Accept();
        };
        dialog.AddCancel();
        dialog.Loaded += (_, _) => pathBox.Focus();
        dialog.ShowDialog();
        return result;
    }

    private static T? FindAncestorDataContext<T>(DependencyObject start)
        where T : class
    {
        DependencyObject? cur = start;
        while (cur != null)
        {
            if (cur is FrameworkElement f && f.DataContext is T found)
                return found;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    // ===== Context Briefing =====

    private const string BriefingSystemPrompt = """
        You are a context-switching assistant for a professional managing multiple projects.
        The user is about to resume work on a specific project. Your job is to give them a quick briefing so they can get productive immediately.

        ## Output format
        Write exactly 3 sections in Markdown:

        ## Where you left off
        A 2-4 sentence narrative summary of the current state of the project. Connect the dots between focus, recent decisions, and open tensions. Do not just list facts.

        ## Suggested next steps
        3-5 numbered action items, ordered by priority. Each item should be specific and actionable. Include due labels if tasks are overdue or due today.

        ## Key context
        Bullet points of factual metadata that are relevant now.

        ## Rules
        - Be concise. The user wants to scan this quickly.
        - Prioritize what needs attention now: overdue tasks, stale focus, unresolved tensions, uncommitted changes.
        - If there is a conflict between focus plan and task progress, flag it.
        - If tensions relate to recent decisions, connect them explicitly.
        - Write in the same language as the project's context content when possible.
        - Output ONLY the 3 sections. No preamble, no closing.
        """;

    private static readonly Regex DecisionFileNameRx =
        new(@"^(?<date>\d{4}-\d{2}-\d{2})_(?<topic>.+)$", RegexOptions.Compiled);

    private static readonly Regex InProgressHeadingRx =
        new(@"^\s*#{2,3}\s*In\s+Progress\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DoneHeadingRx =
        new(@"^\s*#{2,3}\s*Completed\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex AnyHeadingRx =
        new(@"^\s*#{2,3}\s+\S", RegexOptions.Compiled);

    private static readonly Regex UncheckedTaskRx =
        new(@"^\s*-\s+\[ \]\s+(.+)$", RegexOptions.Compiled);

    private static readonly Regex CompletedTaskRx =
        new(@"^\s*-\s+\[x\]\s+(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DueRx =
        new(@"\((?:Due|期限)\s*:\s*([^)]+)\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CompletedMarkerRx =
        new(@"<!--\s*completed:\s*(\d{4}-\d{2}-\d{2})\s*-->", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex MarkdownNumberedRx =
        new(@"^\d+\.\s+.+$", RegexOptions.Compiled);

    private sealed class BriefingDecisionItem
    {
        public DateTime Date { get; init; }
        public string Topic { get; init; } = "";
        public string Preview { get; init; } = "";
    }

    private sealed class BriefingTaskItem
    {
        public string Name { get; init; } = "";
        public string DueLabel { get; init; } = "";
        public bool IsOverdue { get; init; }
    }

    private sealed class BriefingCompletedTaskItem
    {
        public string Name { get; init; } = "";
        public DateTime CompletedDate { get; init; }
    }

    private sealed class BriefingWorkstreamItem
    {
        public string Label { get; init; } = "";
        public int? FocusAge { get; init; }
        public int DecisionLogCount { get; init; }
        public bool IsClosed { get; init; }
    }

    private sealed class BriefingData
    {
        public required ProjectInfo Project { get; init; }
        public string FocusContent { get; set; } = "(no focus file)";
        public string OpenIssuesContent { get; set; } = "(no open issues file)";
        public List<string> WorkstreamFocusSnippets { get; } = [];
        public List<BriefingDecisionItem> Decisions { get; } = [];
        public List<BriefingTaskItem> ActiveTasks { get; } = [];
        public List<BriefingCompletedTaskItem> CompletedTasks { get; } = [];
        public List<BriefingWorkstreamItem> Workstreams { get; } = [];
        public int FocusAgeDays { get; set; } = -1;
        public int SummaryAgeDays { get; set; } = -1;
        public int UncommittedRepoCount { get; set; }
        public int DecisionLogThisMonth { get; set; }
        public int OpenIssuesCount { get; set; }
        public int OverdueTaskCount { get; set; }
        public bool HasCoreContext { get; set; }
    }

    public async Task ShowBriefingForProjectAsync(ProjectInfo project)
        => await ShowBriefingForProjectCoreAsync(project);

    private async void OnBriefingClickAsync(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card)
            return;
        await ShowBriefingForProjectCoreAsync(card.Info);
    }

    private async Task ShowBriefingForProjectCoreAsync(ProjectInfo project)
    {
        if (!ViewModel.IsAiEnabled)
            return;

        using var cts = new System.Threading.CancellationTokenSource();
        var loadingWindow = AppDialog.Loading(Window.GetWindow(this), Loc.Format("Str_Dashboard_BriefingTitleFormat", project.Name), Loc.Get("Str_Dashboard_ReadingProjectFiles"), cts.Cancel);
        loadingWindow.Show();

        try
        {
            var data = await CollectBriefingDataAsync(project, cts.Token);
            if (!data.HasCoreContext)
            {
                if (loadingWindow.IsVisible) loadingWindow.Close();
                _toastService.ShowError(Loc.Format("Str_Dashboard_BriefingNoContextFormat", project.Name));
                return;
            }

            var userPrompt = BuildBriefingUserPrompt(data);
            var language = _configService.LoadSettings().LlmLanguage;
            var systemPrompt = language.Equals("English", StringComparison.OrdinalIgnoreCase)
                ? BriefingSystemPrompt
                : BriefingSystemPrompt + $"\n\nRespond in {language}.";

            var response = await _llmClientService.ChatCompletionAsync(systemPrompt, userPrompt, cts.Token);
            if (string.IsNullOrWhiteSpace(response))
            {
                if (loadingWindow.IsVisible) loadingWindow.Close();
                _toastService.ShowError(Loc.Format("Str_Dashboard_BriefingEmptyFormat", project.Name));
                return;
            }

            if (loadingWindow.IsVisible) loadingWindow.Close();
            ShowBriefingDialog(project, response.Trim());
        }
        catch (OperationCanceledException)
        {
            // cancelled
        }
        catch (InvalidOperationException ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            if (AppDialog.Confirm(Window.GetWindow(this), Loc.Get("Str_Dashboard_OpenSettingsAiTitle"),
                    Loc.Format("Str_Dashboard_BriefingErrorFormat", ex.Message), Loc.Get("Str_Dashboard_OpenSettings"), isDelete: false)
                && Window.GetWindow(this) is MainWindow mw)
                mw.NavigateToSettings("AI");
        }
        catch (Exception ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            _toastService.ShowError(Loc.Format("Str_Dashboard_BriefingFailedFormat", project.Name, ex.Message));
        }
    }

    private async Task<BriefingData> CollectBriefingDataAsync(ProjectInfo project, System.Threading.CancellationToken ct)
    {
        var data = new BriefingData { Project = project };
        data.FocusAgeDays = project.FocusAge ?? -1;
        data.SummaryAgeDays = project.SummaryAge ?? -1;
        data.UncommittedRepoCount = project.UncommittedRepoStatuses.Count;
        data.DecisionLogThisMonth = project.DecisionLogDates.Count(d => d.Year == DateTime.Today.Year && d.Month == DateTime.Today.Month);

        ct.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(project.FocusFile) && File.Exists(project.FocusFile))
        {
            var (focusContent, _) = await _fileEncodingService.ReadFileAsync(project.FocusFile, ct);
            data.FocusContent = TrimForPrompt(focusContent, 3000);
            data.HasCoreContext = true;
        }

        ct.ThrowIfCancellationRequested();
        var openIssuesPath = Path.Combine(project.AiContextContentPath, "open_issues.md");
        if (File.Exists(openIssuesPath))
        {
            var (openIssuesContent, _) = await _fileEncodingService.ReadFileAsync(openIssuesPath, ct);
            data.OpenIssuesContent = TrimForPrompt(openIssuesContent, 2000);
            data.OpenIssuesCount = openIssuesContent
                .Split('\n')
                .Count(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal) || l.TrimStart().StartsWith("* ", StringComparison.Ordinal));
            data.HasCoreContext = true;
        }

        foreach (var ws in project.Workstreams)
        {
            data.Workstreams.Add(new BriefingWorkstreamItem
            {
                Label = string.IsNullOrWhiteSpace(ws.Label) ? ws.Id : ws.Label,
                FocusAge = ws.FocusAge,
                DecisionLogCount = ws.DecisionLogCount,
                IsClosed = ws.IsClosed,
            });

            if (string.IsNullOrWhiteSpace(ws.FocusFile) || !File.Exists(ws.FocusFile))
                continue;

            try
            {
                var (wsFocusContent, _) = await _fileEncodingService.ReadFileAsync(ws.FocusFile, ct);
                var snippet = TrimForPrompt(wsFocusContent, 500);
                if (!string.IsNullOrWhiteSpace(snippet))
                    data.WorkstreamFocusSnippets.Add($"{(string.IsNullOrWhiteSpace(ws.Label) ? ws.Id : ws.Label)}: {snippet}");
            }
            catch
            {
                // best effort
            }
        }

        var decisionFiles = new List<string>();
        var rootDecisionDir = Path.Combine(project.AiContextContentPath, "decision_log");
        if (Directory.Exists(rootDecisionDir))
            decisionFiles.AddRange(Directory.EnumerateFiles(rootDecisionDir, "*.md", SearchOption.TopDirectoryOnly));

        foreach (var ws in project.Workstreams)
        {
            var wsDecisionDir = Path.Combine(ws.Path, "decision_log");
            if (Directory.Exists(wsDecisionDir))
                decisionFiles.AddRange(Directory.EnumerateFiles(wsDecisionDir, "*.md", SearchOption.TopDirectoryOnly));
        }

        var decisionItems = new List<(DateTime date, string topic, string path)>();
        foreach (var file in decisionFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileNameWithoutExtension(file);
            var match = DecisionFileNameRx.Match(fileName);
            var date = match.Success && DateTime.TryParse(match.Groups["date"].Value, out var parsed)
                ? parsed
                : File.GetLastWriteTime(file).Date;
            var topic = match.Success ? match.Groups["topic"].Value : fileName;
            decisionItems.Add((date, topic, file));
        }

        foreach (var item in decisionItems
            .OrderByDescending(x => x.date)
            .ThenByDescending(x => File.GetLastWriteTime(x.path))
            .Take(3))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var (content, _) = await _fileEncodingService.ReadFileAsync(item.path, ct);
                data.Decisions.Add(new BriefingDecisionItem
                {
                    Date = item.date,
                    Topic = item.topic,
                    Preview = TrimForPrompt(content, 300),
                });
                data.HasCoreContext = true;
            }
            catch
            {
                // best effort
            }
        }

        var asanaRootPath = Path.Combine(project.AiContextPath, "obsidian_notes", "tasks.md");
        if (File.Exists(asanaRootPath))
            await CollectAsanaTaskContextAsync(asanaRootPath, data, ct);

        var workstreamsAsanaRoot = Path.Combine(project.AiContextPath, "obsidian_notes", "workstreams");
        if (Directory.Exists(workstreamsAsanaRoot))
        {
            foreach (var ws in project.Workstreams.Where(w => !w.IsClosed))
            {
                ct.ThrowIfCancellationRequested();
                var wsAsana = Path.Combine(workstreamsAsanaRoot, ws.Id, "tasks.md");
                if (File.Exists(wsAsana))
                    await CollectAsanaTaskContextAsync(wsAsana, data, ct);
            }
        }

        data.ActiveTasks.Sort((a, b) =>
        {
            if (a.IsOverdue && !b.IsOverdue) return -1;
            if (!a.IsOverdue && b.IsOverdue) return 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        data.CompletedTasks.Sort((a, b) => b.CompletedDate.CompareTo(a.CompletedDate));

        data.OverdueTaskCount = data.ActiveTasks.Count(t => t.IsOverdue);
        if (data.ActiveTasks.Count > 20)
            data.ActiveTasks.RemoveRange(20, data.ActiveTasks.Count - 20);
        if (data.CompletedTasks.Count > 5)
            data.CompletedTasks.RemoveRange(5, data.CompletedTasks.Count - 5);

        return data;
    }

    private async Task CollectAsanaTaskContextAsync(string asanaPath, BriefingData data, System.Threading.CancellationToken ct)
    {
        var (content, _) = await _fileEncodingService.ReadFileAsync(asanaPath, ct);
        data.ActiveTasks.AddRange(ParseInProgressTasks(content));
        data.CompletedTasks.AddRange(ParseCompletedTasks(content, DateTime.Today.AddDays(-7)));
    }

    private static List<BriefingTaskItem> ParseInProgressTasks(string markdown)
    {
        var result = new List<BriefingTaskItem>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inProgress = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (InProgressHeadingRx.IsMatch(line))
            {
                inProgress = true;
                continue;
            }
            if (inProgress && AnyHeadingRx.IsMatch(line) && !InProgressHeadingRx.IsMatch(line))
            {
                inProgress = false;
                continue;
            }
            if (!inProgress) continue;

            var m = UncheckedTaskRx.Match(line);
            if (!m.Success) continue;

            var body = m.Groups[1].Value.Trim();
            if (string.IsNullOrWhiteSpace(body) || body.StartsWith("<!--", StringComparison.Ordinal))
                continue;

            var dueLabel = BuildDueLabel(body, out var isOverdue);
            var name = NormalizeTaskName(body);
            if (string.IsNullOrWhiteSpace(name)) continue;

            result.Add(new BriefingTaskItem { Name = name, DueLabel = dueLabel, IsOverdue = isOverdue });
        }

        return result;
    }

    private static List<BriefingCompletedTaskItem> ParseCompletedTasks(string markdown, DateTime sinceDate)
    {
        var result = new List<BriefingCompletedTaskItem>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inDone = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (DoneHeadingRx.IsMatch(line))
            {
                inDone = true;
                continue;
            }
            if (inDone && AnyHeadingRx.IsMatch(line) && !DoneHeadingRx.IsMatch(line))
            {
                inDone = false;
                continue;
            }
            if (!inDone || !CompletedTaskRx.IsMatch(line)) continue;

            var completedMarker = CompletedMarkerRx.Match(line);
            if (!completedMarker.Success) continue;
            if (!DateTime.TryParse(completedMarker.Groups[1].Value, out var completedDate)) continue;
            if (completedDate.Date < sinceDate.Date) continue;

            var name = NormalizeTaskName(line);
            if (string.IsNullOrWhiteSpace(name)) continue;

            result.Add(new BriefingCompletedTaskItem { Name = name, CompletedDate = completedDate.Date });
        }

        return result;
    }

    private static string BuildDueLabel(string line, out bool isOverdue)
    {
        isOverdue = false;
        var m = DueRx.Match(line);
        if (!m.Success) return Loc.Get("Str_Dashboard_NoDue");

        var rawDue = m.Groups[1].Value.Trim();
        if (!DateTime.TryParse(rawDue, out var dueDate))
            return rawDue;

        var delta = (dueDate.Date - DateTime.Today).Days;
        if (delta < 0)
        {
            isOverdue = true;
            return Loc.Format("Str_Dashboard_OverdueDaysFormat", Math.Abs(delta));
        }
        if (delta == 0) return Loc.Get("Str_Dashboard_TodayLower");
        return Loc.Format("Str_Dashboard_InDaysFormat", delta);
    }

    private static string NormalizeTaskName(string raw)
    {
        var normalized = raw;
        normalized = Regex.Replace(normalized, @"<!--.*?-->", "", RegexOptions.Singleline);
        normalized = Regex.Replace(normalized, @"\[\[Asana\]\([^)]+\)\]", "", RegexOptions.IgnoreCase);
        normalized = DueRx.Replace(normalized, "");
        normalized = Regex.Replace(normalized, @"^\s*-\s+\[[ xX]\]\s+", "");
        normalized = Regex.Replace(normalized, @"^\s*\[(Owner|Collab|Other)\]\s*", "");
        return normalized.Trim();
    }

    private static string TrimForPrompt(string s, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var normalized = s.Replace("\r\n", "\n").Trim();
        if (normalized.Length <= maxChars) return normalized;
        return normalized[..maxChars] + "\n...(truncated)";
    }

    private static string BuildBriefingUserPrompt(BriefingData data)
    {
        var sb = new StringBuilder();
        var p = data.Project;

        sb.AppendLine($"## Project: {p.Name}");
        sb.AppendLine($"Date: {DateTime.Today:yyyy-MM-dd}");
        sb.AppendLine();

        sb.AppendLine("## Current Focus");
        sb.AppendLine(string.IsNullOrWhiteSpace(data.FocusContent) ? "(no focus file)" : data.FocusContent);
        if (data.WorkstreamFocusSnippets.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Workstream Focus Snippets");
            foreach (var wsFocus in data.WorkstreamFocusSnippets.Take(8))
                sb.AppendLine($"- {wsFocus}");
        }
        sb.AppendLine();

        sb.AppendLine("## Open Issues");
        sb.AppendLine(string.IsNullOrWhiteSpace(data.OpenIssuesContent) ? "(no open issues file)" : data.OpenIssuesContent);
        sb.AppendLine();

        sb.AppendLine("## Recent Decisions (latest 3)");
        if (data.Decisions.Count == 0)
        {
            sb.AppendLine("(no recent decisions)");
        }
        else
        {
            foreach (var d in data.Decisions)
            {
                sb.AppendLine($"### {d.Date:yyyy-MM-dd}: {d.Topic}");
                sb.AppendLine(string.IsNullOrWhiteSpace(d.Preview) ? "(no preview)" : d.Preview);
                sb.AppendLine();
            }
        }

        sb.AppendLine("## Active Tasks (in progress)");
        if (data.ActiveTasks.Count == 0)
            sb.AppendLine("(no active tasks)");
        else
            foreach (var t in data.ActiveTasks.Take(20))
                sb.AppendLine($"- {t.Name} (Due: {t.DueLabel})");
        sb.AppendLine();

        sb.AppendLine("## Recently Completed Tasks");
        if (data.CompletedTasks.Count == 0)
            sb.AppendLine("(none)");
        else
            foreach (var c in data.CompletedTasks.Take(5))
                sb.AppendLine($"- {c.Name} (completed: {c.CompletedDate:yyyy-MM-dd})");
        sb.AppendLine();

        var repoNames = data.Project.UncommittedRepoStatuses.Count == 0
            ? "none"
            : string.Join(", ", data.Project.UncommittedRepoStatuses.Select(r => r.RelativePath));

        sb.AppendLine("## Project Metrics");
        sb.AppendLine($"- Focus age: {(data.FocusAgeDays >= 0 ? $"{data.FocusAgeDays} days" : "missing")}");
        sb.AppendLine($"- Summary age: {(data.SummaryAgeDays >= 0 ? $"{data.SummaryAgeDays} days" : "missing")}");
        sb.AppendLine($"- Open issues: {data.OpenIssuesCount}");
        sb.AppendLine($"- Uncommitted repos: {data.UncommittedRepoCount} ({repoNames})");
        sb.AppendLine($"- Decision log entries this month: {data.DecisionLogThisMonth}");
        sb.AppendLine($"- Overdue tasks: {data.OverdueTaskCount}");
        sb.AppendLine();

        sb.AppendLine("## Workstreams");
        if (data.Workstreams.Count == 0)
            sb.AppendLine("(no workstreams)");
        else
            foreach (var ws in data.Workstreams.OrderBy(w => w.IsClosed).ThenBy(w => w.Label, StringComparer.OrdinalIgnoreCase))
            {
                var closedText = ws.IsClosed ? " (closed)" : "";
                var focusAge = ws.FocusAge.HasValue ? $"{ws.FocusAge}d" : "missing";
                sb.AppendLine($"{ws.Label}: Focus age {focusAge}, {ws.DecisionLogCount} decisions{closedText}");
            }

        return sb.ToString().TrimEnd();
    }

    private void ShowBriefingDialog(ProjectInfo project, string markdown)
    {
        var mw = Window.GetWindow(this) as MainWindow;

        FrameworkElement content;
        try
        {
            content = DialogParts.Scroll(BuildBriefingMarkdownPanel(markdown));
        }
        catch
        {
            content = DialogParts.ReadOnlyText(markdown, wrap: true);
        }

        var dialog = new AppDialog(Loc.Format("Str_Dashboard_BriefingTitleFormat", project.Name), Window.GetWindow(this), AppDialog.ReadWidth);
        dialog.Add(DialogParts.AiLabel());
        dialog.Fill(content, 640);
        dialog.AllowResize(480, 460);

        dialog.AddHelper(Loc.Get("Str_Dashboard_ViewDebug")).Click += (_, _) => ShowWhatsNextLogDialog(Loc.Get("Str_Dashboard_BriefingDebugLog"), LastLlmLog());
        DialogParts.CopyOnClick(dialog.AddAction(Loc.Get("Str_Dashboard_Copy"), DialogAction.Secondary), () => markdown);
        dialog.AddAction(Loc.Get("Str_Dashboard_OpenInEditor"), DialogAction.Secondary).Click += (_, _) =>
        {
            dialog.Close();
            mw?.NavigateToEditor(project);
            mw?.Activate();
        };
        dialog.AddCancel(Loc.Get("Str_Common_Close"));
        dialog.ShowDialog();
    }

    private string LastLlmLog() => DialogParts.JoinDebugLog(
        ("SYSTEM PROMPT", _llmClientService.LastSystemPrompt),
        ("USER PROMPT", _llmClientService.LastUserPrompt),
        ("RESPONSE", _llmClientService.LastResponse));

    private FrameworkElement BuildBriefingMarkdownPanel(string markdown)
    {
        var appResources = Application.Current.Resources;
        var sectionBg = (System.Windows.Media.Brush)appResources["AppSurface0"];
        var itemBg = (System.Windows.Media.Brush)appResources["AppSurface1"];
        var (text, subtext) = ResolveDashboardMarkdownTextBrushes(sectionBg, appResources);
        var red = appResources.Contains("AppRed")
            ? (System.Windows.Media.Brush)appResources["AppRed"]
            : text;
        var yellow = appResources.Contains("AppYellow")
            ? (System.Windows.Media.Brush)appResources["AppYellow"]
            : text;

        var panel = new StackPanel();
        var sectionStack = new StackPanel();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var hasSection = false;
        var currentSectionTitle = "";
        StackPanel? currentStepPanel = null;

        void FlushSection()
        {
            if (sectionStack.Children.Count == 0) return;
            var section = DialogParts.Panel(sectionStack, padding: 16);
            if (panel.Children.Count > 0) section.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(section);
            sectionStack = new StackPanel();
        }

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            var cleanLine = CleanMarkdownLine(line);

            if (cleanLine.StartsWith("## ", StringComparison.Ordinal) || cleanLine.StartsWith("### ", StringComparison.Ordinal))
            {
                if (hasSection) FlushSection();
                hasSection = true;
                currentSectionTitle = cleanLine.TrimStart('#', ' ').Trim();
                currentStepPanel = null;
            }

            var isSuggestedStepsSection = currentSectionTitle.Contains("Suggested next steps", StringComparison.OrdinalIgnoreCase)
                || currentSectionTitle.Contains("次にやること", StringComparison.Ordinal)
                || currentSectionTitle.Contains("次のステップ", StringComparison.Ordinal);

            if (isSuggestedStepsSection && MarkdownNumberedRx.IsMatch(cleanLine))
            {
                var stepText = FormatSuggestedStepLine(cleanLine);
                var stepPriority = GetDuePriority(stepText);
                var stepBlock = new System.Windows.Controls.TextBlock
                {
                    Text = stepText,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 15,
                    LineHeight = 24,
                    Foreground = ResolveDueBrush(stepText, text, yellow, red),
                };
                var stepRow = new DockPanel();
                if (stepPriority == 2)
                {
                    var warning = DialogParts.Icon(SymbolRegular.Warning20, 20, "AppYellow");
                    warning.VerticalAlignment = VerticalAlignment.Top;
                    warning.Margin = new Thickness(0, 2, 4, 0);
                    DockPanel.SetDock(warning, Dock.Left);
                    stepRow.Children.Add(warning);
                }
                stepRow.Children.Add(stepBlock);

                currentStepPanel = new StackPanel();
                currentStepPanel.Children.Add(stepRow);

                sectionStack.Children.Add(new Border
                {
                    Background = itemBg,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = currentStepPanel
                });
                continue;
            }

            if (isSuggestedStepsSection && currentStepPanel != null && cleanLine.StartsWith("- ", StringComparison.Ordinal))
            {
                currentStepPanel.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = $"• {cleanLine[2..]}",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 15,
                    LineHeight = 24,
                    Margin = new Thickness(0, 4, 0, 0),
                    Foreground = ResolveDueBrush(cleanLine, subtext, yellow, red)
                });
                continue;
            }

            var block = new System.Windows.Controls.TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 15,
                LineHeight = 24,
            };

            if (string.IsNullOrWhiteSpace(cleanLine))
            {
                currentStepPanel = null;
                block.Text = "";
                block.LineHeight = 8;
                block.Margin = new Thickness(0, 0, 0, 0);
                block.Foreground = text;
            }
            else if (cleanLine.StartsWith("## ", StringComparison.Ordinal) || cleanLine.StartsWith("### ", StringComparison.Ordinal))
            {
                block.Text = cleanLine.TrimStart('#', ' ');
                block.FontWeight = FontWeights.SemiBold;
                block.FontSize = 17;
                block.LineHeight = 24;
                block.Margin = new Thickness(0, 0, 0, 8);
                block.Foreground = text;
            }
            else if (cleanLine.StartsWith("- ", StringComparison.Ordinal))
            {
                block.Text = $"• {cleanLine[2..]}";
                block.Margin = new Thickness(8, 0, 0, 4);
                block.Foreground = ResolveDueBrush(cleanLine, text, yellow, red);
            }
            else if (MarkdownNumberedRx.IsMatch(cleanLine))
            {
                currentStepPanel = null;
                block.Text = cleanLine;
                block.Margin = new Thickness(8, 0, 0, 4);
                block.Foreground = ResolveDueBrush(cleanLine, text, yellow, red);
            }
            else
            {
                block.Text = cleanLine;
                block.Margin = new Thickness(0, 0, 0, 4);
                block.Foreground = text;
            }

            sectionStack.Children.Add(block);
        }

        FlushSection();
        if (panel.Children.Count == 0)
        {
            panel.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = markdown,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 15,
                LineHeight = 24,
                Foreground = text
            });
        }

        return panel;
    }

    private static string FormatSuggestedStepLine(string line)
    {
        var formatted = line.Trim();
        formatted = formatted.Replace("（Active:", "\n（Active:", StringComparison.Ordinal);
        formatted = formatted.Replace(" (Active:", "\n(Active:", StringComparison.Ordinal);
        formatted = formatted.Replace("）で、", "）\n- ", StringComparison.Ordinal);
        formatted = formatted.Replace(")で、", ")\n- ", StringComparison.Ordinal);
        return formatted;
    }

    private static string CleanMarkdownLine(string line)
    {
        var cleaned = line.Replace("**", "", StringComparison.Ordinal);
        cleaned = cleaned.Replace("__", "", StringComparison.Ordinal);
        cleaned = cleaned.Replace("`", "", StringComparison.Ordinal);
        return cleaned;
    }

    private static int GetDuePriority(string line)
    {
        var lower = line.ToLowerInvariant();
        if (lower.Contains("due: today") || lower.Contains("overdue"))
            return 2;
        if (lower.Contains("due: in ") || lower.Contains("due: tomorrow"))
            return 1;
        return 0;
    }

    private static System.Windows.Media.Brush ResolveDueBrush(
        string line,
        System.Windows.Media.Brush normal,
        System.Windows.Media.Brush yellow,
        System.Windows.Media.Brush _red)
    {
        return GetDuePriority(line) >= 1 ? yellow : normal;
    }

    // ===== What's Next =====

    private const string WhatsNextSystemPrompt = """
        You are a productivity assistant for a professional managing multiple parallel projects.
        Your job is to suggest the 3-5 most impactful actions they should take right now.

        ## Output rules
        - Return a JSON array of 3-5 suggestions, ordered by priority (highest first).
        - Each suggestion object:
          {
            "project": "exact project name",
            "action": "concise action (imperative, max 10 words)",
            "reason": "why this matters now (1-2 sentences)",
            "target_file": "relative file path if applicable, or null",
            "category": "task|focus|decision|commit|tension|review"
          }
        - Output ONLY the JSON array. No explanation, no markdown fences.

        ## Priority rules (in order)
        1. Overdue tasks - any task past its due date is highest priority
        2. Today-due tasks - tasks due today
        3. Stale focus - current_focus.md not updated in 7+ days with recent task activity
        4. Uncommitted changes - repos with changes that should be committed
        5. Unrecorded decisions - focus file mentions conclusions/choices without matching decision log
        6. Unresolved tensions - open items in open_issues.md
        7. Upcoming tasks (1-2 days) - tasks due soon

        ## Category mapping
        - "task": Complete an overdue or due-today Asana task
        - "focus": Update current_focus.md (stale or missing)
        - "decision": Record a decision in decision_log
        - "commit": Commit or review uncommitted changes
        - "tension": Address an item in open_issues.md
        - "review": Review or update project_summary.md

        ## Tone
        - Action-oriented, concise
        - Focus on outcomes ("Ship the migration script") not process ("Review the task list")
        - Include specific task/file names when available
        """;

    private sealed class WhatsNextSuggestion
    {
        public string Project { get; set; } = "";
        public string Action { get; set; } = "";
        public string Reason { get; set; } = "";
        public string? TargetFile { get; set; }
        public string Category { get; set; } = "";
    }

    private async void OnWhatsNextClickAsync(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.IsAiEnabled) return;

        var projects = ViewModel.Projects.Select(c => c.Info).ToList();
        if (projects.Count == 0)
        {
            _toastService.ShowError(Loc.Get("Str_Dashboard_NoProjectsForAi"));
            return;
        }

        using var cts = new System.Threading.CancellationTokenSource();
        var loadingWindow = AppDialog.Loading(Window.GetWindow(this), Loc.Get("Str_Dashboard_WhatsNext"), Loc.Get("Str_Dashboard_ReadingTasksAndFocus"), cts.Cancel);
        loadingWindow.Show();

        try
        {
            var focusPreviews = await CollectFocusPreviewsAsync(projects, cts.Token);
            var tasks = ViewModel.GetTopTasksForAi(30);
            var tasksDetail = await CollectAsanaTasksDetailAsync(projects, cts.Token);
            var userPrompt = BuildWhatsNextUserPrompt(projects, tasks, focusPreviews, tasksDetail);

            var language = _configService.LoadSettings().LlmLanguage;
            var systemPrompt = language.Equals("English", StringComparison.OrdinalIgnoreCase)
                ? WhatsNextSystemPrompt
                : WhatsNextSystemPrompt + $"\n\nRespond entirely in {language}.";

            var response = await _llmClientService.ChatCompletionAsync(
                systemPrompt, userPrompt, cts.Token);

            var suggestions = ParseWhatsNextResponse(response);

            if (loadingWindow.IsVisible) loadingWindow.Close();
            ShowWhatsNextResultsDialog(suggestions, response);
        }
        catch (OperationCanceledException)
        {
            // ユーザーキャンセル
        }
        catch (InvalidOperationException ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            _toastService.ShowError(Loc.Format("Str_Dashboard_SuggestionsErrorSettingsFormat", ex.Message));
        }
        catch (Exception ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            _toastService.ShowError(Loc.Format("Str_Dashboard_SuggestionsErrorFormat", ex.Message));
        }
    }

    private async Task<Dictionary<string, string>> CollectFocusPreviewsAsync(
        List<ProjectInfo> projects, System.Threading.CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        foreach (var proj in projects)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(proj.FocusFile) || !File.Exists(proj.FocusFile))
            {
                result[proj.Name] = "(no focus file)";
                continue;
            }
            try
            {
                var (content, _) = await _fileEncodingService.ReadFileAsync(proj.FocusFile, ct);
                var preview = content.Length > 500 ? content[..500] : content;
                result[proj.Name] = preview.Replace("\r\n", "\n").Trim();
            }
            catch
            {
                result[proj.Name] = "(error reading focus file)";
            }
        }
        return result;
    }

    /// <summary>
    /// プロジェクトごとに tasks.md を解析し、InProgress タスク (+ description) を返す。
    /// key = project.Name, value = 整形済みテキスト
    /// </summary>
    private async Task<Dictionary<string, string>> CollectAsanaTasksDetailAsync(
        List<ProjectInfo> projects, System.Threading.CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        foreach (var proj in projects)
        {
            ct.ThrowIfCancellationRequested();
            var obsidianNotes = Path.Combine(proj.AiContextPath, "obsidian_notes");
            var sb = new StringBuilder();

            // root tasks.md
            var rootTasksPath = Path.Combine(obsidianNotes, "tasks.md");
            if (File.Exists(rootTasksPath))
                AppendParsedInProgress(rootTasksPath, null, sb);

            // workstream tasks.md
            foreach (var ws in proj.Workstreams.Where(w => !w.IsClosed))
            {
                var wsTasksPath = Path.Combine(obsidianNotes, "workstreams", ws.Id, "tasks.md");
                if (File.Exists(wsTasksPath))
                    AppendParsedInProgress(wsTasksPath, string.IsNullOrWhiteSpace(ws.Label) ? ws.Id : ws.Label, sb);
            }

            var text = sb.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(text))
                result[proj.Name] = text;
        }
        return await Task.FromResult(result);
    }

    private void AppendParsedInProgress(string tasksPath, string? workstreamLabel, StringBuilder sb)
    {
        try
        {
            var parsed = _asanaTaskParser.ParseFile(tasksPath);
            if (parsed.InProgress.Count == 0) return;

            var header = workstreamLabel != null ? $"In Progress [{workstreamLabel}]:" : "In Progress:";
            sb.AppendLine(header);
            foreach (var t in parsed.InProgress)
            {
                var due = t.DueDate != null ? $"  [due: {t.DueDate}]" : "";
                sb.AppendLine($"  - {t.Title}{due}");
                if (!string.IsNullOrWhiteSpace(t.Description))
                    sb.AppendLine($"    (notes: {t.Description})");
            }
        }
        catch
        {
            // best effort
        }
    }

    private static string BuildWhatsNextUserPrompt(
        List<ProjectInfo> projects,
        List<TodayQueueTask> tasks,
        Dictionary<string, string> focusPreviews,
        Dictionary<string, string> tasksDetail)
    {
        var sb = new StringBuilder();
        var today = DateTime.Today;
        sb.AppendLine("## Date");
        sb.AppendLine($"{today:yyyy-MM-dd} ({today:dddd})");
        sb.AppendLine();

        sb.AppendLine("## Today Queue (sorted by priority)");
        if (tasks.Count == 0)
            sb.AppendLine("(no tasks)");
        else
            foreach (var t in tasks)
                sb.AppendLine($"- [{t.ProjectShortName}] {t.DisplayMainTitle} ({t.DueLabel})");
        sb.AppendLine();

        sb.AppendLine("## Project Signals");
        sb.AppendLine();
        foreach (var proj in projects)
        {
            var openIssuesPath = Path.Combine(proj.AiContextContentPath, "open_issues.md");
            int openIssuesCount = 0;
            bool openIssuesExists = File.Exists(openIssuesPath);
            if (openIssuesExists)
            {
                try
                {
                    openIssuesCount = File.ReadAllLines(openIssuesPath)
                        .Count(l => l.TrimStart().StartsWith("- ") || l.TrimStart().StartsWith("* "));
                }
                catch { }
            }

            var latestDecision = proj.DecisionLogDates.Count > 0
                ? proj.DecisionLogDates.Max().ToString("yyyy-MM-dd")
                : "none";

            var focusStale = proj.FocusAge.HasValue && proj.FocusAge > 7 ? " (stale)" : "";
            var uncommittedCount = proj.UncommittedRepoPaths.Count;

            sb.AppendLine($"### {proj.Name}");
            sb.AppendLine($"- Focus age: {(proj.FocusAge.HasValue ? $"{proj.FocusAge}d{focusStale}" : "missing")}");
            sb.AppendLine($"- Uncommitted repos: {uncommittedCount}");
            if (openIssuesExists)
                sb.AppendLine($"- Open issues: yes ({openIssuesCount} items)");
            else
                sb.AppendLine("- Open issues: no");
            sb.AppendLine($"- Recent decisions: {latestDecision}");
            if (focusPreviews.TryGetValue(proj.Name, out var preview) && !string.IsNullOrWhiteSpace(preview))
                sb.AppendLine($"- Focus preview: {preview}");
            if (tasksDetail.TryGetValue(proj.Name, out var detail) && !string.IsNullOrWhiteSpace(detail))
            {
                sb.AppendLine($"- Active tasks (from tasks.md):");
                foreach (var line in detail.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    sb.AppendLine($"  {line}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Instruction");
        sb.AppendLine("Suggest 3-5 highest-priority actions based on the data above.");
        sb.AppendLine("Return JSON array only.");

        return sb.ToString();
    }

    private static List<WhatsNextSuggestion> ParseWhatsNextResponse(string response)
    {
        var json = response.Trim();
        if (json.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            json = json[7..];
        else if (json.StartsWith("```"))
            json = json[3..];
        if (json.EndsWith("```"))
            json = json[..^3];
        json = json.Trim();

        try
        {
            var doc = JsonDocument.Parse(json);
            var suggestions = new List<WhatsNextSuggestion>();
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                suggestions.Add(new WhatsNextSuggestion
                {
                    Project = elem.TryGetProperty("project", out var p) ? p.GetString() ?? "" : "",
                    Action = elem.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "",
                    Reason = elem.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "",
                    TargetFile = elem.TryGetProperty("target_file", out var tf) && tf.ValueKind != JsonValueKind.Null
                        ? tf.GetString() : null,
                    Category = elem.TryGetProperty("category", out var c) ? c.GetString() ?? "" : "",
                });
            }
            return suggestions;
        }
        catch
        {
            return [];
        }
    }

    private void ShowWhatsNextResultsDialog(List<WhatsNextSuggestion> suggestions, string rawResponse)
    {
        var mw = Window.GetWindow(this) as MainWindow;
        var appResources = Application.Current.Resources;
        var (text, subtext) = ResolveDashboardMarkdownTextBrushes(
            (System.Windows.Media.Brush)appResources["color.float"], appResources);

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_WhatsNext"), Window.GetWindow(this), AppDialog.ReadWidth);
        dialog.MaxHeight = Math.Min(dialog.MaxHeight, 640);
        dialog.Add(DialogParts.AiLabel());

        if (suggestions.Count == 0)
        {
            dialog.Add(DialogParts.ReadOnlyText(
                string.IsNullOrWhiteSpace(rawResponse) ? Loc.Get("Str_Dashboard_NoSuggestions") : rawResponse, wrap: true)).MaxHeight = 400;
        }
        for (var i = 0; i < suggestions.Count; i++)
        {
            var suggestion = suggestions[i];
            if (i > 0) dialog.Add(DialogParts.Divider(), gap: 0);
            var row = DialogParts.ResultRow(DialogParts.Text($"{i + 1}", "AppSubtext0"),
                suggestion.Action, suggestion.Project, suggestion.Reason, text, subtext, () =>
                {
                    NavigateToSuggestionDirect(mw, suggestion);
                    mw?.Activate();
                });
            dialog.Add(new Decorator { Child = row }, gap: 0);
        }

        dialog.AddHelper(Loc.Get("Str_Dashboard_ViewDebug")).Click += (_, _) => ShowWhatsNextLogDialog(Loc.Get("Str_Dashboard_WhatsNextDebugLog"), LastLlmLog());
        DialogParts.CopyOnClick(dialog.AddAction(Loc.Get("Str_Dashboard_Copy"), DialogAction.Secondary),
            () => BuildWhatsNextClipboardText(suggestions, rawResponse));
        dialog.AddCancel(Loc.Get("Str_Common_Close"));
        dialog.Show();
    }

    private void ShowWhatsNextLogDialog(string title, string message)
        => AppDialog.ForText(Window.GetWindow(this), title, message, wrap: true).ShowDialog();

    private void NavigateToSuggestionDirect(MainWindow? mw, WhatsNextSuggestion suggestion)
    {
        if (mw == null) return;

        var card = ViewModel.Projects.FirstOrDefault(c =>
            string.Equals(c.Info.Name, suggestion.Project, StringComparison.OrdinalIgnoreCase));
        if (card == null) return;

        if (!string.IsNullOrWhiteSpace(suggestion.TargetFile))
        {
            var fullPath = ResolveWhatsNextTargetFile(card.Info, suggestion.TargetFile);
            if (!string.IsNullOrWhiteSpace(fullPath) && File.Exists(fullPath))
            {
                mw.NavigateToEditorAndOpenFile(card.Info, fullPath);
                return;
            }
        }

        mw.NavigateToEditor(card.Info);
    }

    private static string? ResolveWhatsNextTargetFile(ProjectInfo project, string targetFile)
    {
        if (Path.IsPathRooted(targetFile))
            return targetFile;

        var candidate1 = Path.Combine(project.AiContextContentPath, targetFile);
        if (File.Exists(candidate1)) return candidate1;

        var candidate2 = Path.Combine(project.Path, targetFile);
        if (File.Exists(candidate2)) return candidate2;

        return null;
    }

    private static string BuildWhatsNextClipboardText(List<WhatsNextSuggestion> suggestions, string rawResponse)
    {
        if (suggestions.Count == 0)
            return rawResponse;

        var sb = new StringBuilder();
        sb.AppendLine(Loc.Get("Str_Dashboard_WhatsNextClipboardHeader"));
        for (int i = 0; i < suggestions.Count; i++)
        {
            var s = suggestions[i];
            sb.AppendLine($"{i + 1}. [{s.Project}] {s.Action}");
            if (!string.IsNullOrWhiteSpace(s.Reason))
                sb.AppendLine($"   {s.Reason}");
        }
        return sb.ToString().TrimEnd();
    }

    // ===== Plan My Day =====

    private const string PlanMyDaySystemPrompt = """
        You are a daily planning assistant for a professional managing multiple parallel projects.
        Your job is to create a time-blocked plan for today that maximizes productivity and prevents things from falling through the cracks.

        ## Output rules
        - Return a JSON object with this structure:
          {
            "blocks": [
              {
                "period": "morning" | "afternoon" | "late_afternoon",
                "items": [
                  {
                    "project": "exact project name",
                    "action": "concise action (imperative, max 10 words)",
                    "reason": "why today AND why this time slot (1-2 sentences)",
                    "target_file": "relative file path if applicable, or null",
                    "category": "task|focus|decision|commit|tension|meeting_prep|review"
                  }
                ]
              }
            ],
            "overall_advice": "one sentence of overall advice for the day, or null"
          }
        - Output ONLY the JSON object. No explanation, no markdown fences.
        - Generate 4-7 items total across all time blocks.
        - Every time block must have at least 1 item.

        ## Time block principles
        - morning: Deep work, critical decisions, creative tasks. Brain is freshest.
        - afternoon: Meetings, collaborative work, reviews. Lower cognitive demand tasks.
        - late_afternoon: Wrap-up tasks — commits, focus updates, quick maintenance. Closing the loop.

        ## Schedule hint handling
        - If the user provides meeting times, plan around them:
          - Place meeting prep BEFORE the meeting time
          - Place meeting follow-up (notes, decisions) AFTER
          - Protect deep work blocks from meeting interruption
        - If no schedule hint, assume a standard workday.

        ## Planning rules (in priority order)
        1. Overdue tasks — must be in morning block
        2. Today-due tasks — morning or early afternoon
        3. Meeting prep/follow-up — anchored to meeting times
        4. Stale focus (7+ days) — afternoon or late_afternoon
        5. Uncommitted changes — late_afternoon (end-of-day cleanup)
        6. Unresolved tensions (5+ days old) — morning (needs thinking)
        7. Upcoming tasks (1-2 days) — afternoon if time permits
        8. Decision recording — late_afternoon

        ## Day-of-week awareness
        - Monday: Include a "review weekly priorities" item if not already planned
        - Friday: Include a "review and close the week" item (commit, update focus, resolve quick tensions)

        ## Anti-patterns to avoid
        - Do not schedule more than 3 projects in morning (focus fragmentation)
        - Do not put deep thinking tasks after 15:00
        - Do not ignore overdue items regardless of other priorities

        ## Category mapping
        - "task": Complete an Asana task
        - "focus": Update current_focus.md
        - "decision": Record a decision in decision_log
        - "commit": Commit or review uncommitted changes
        - "tension": Address an item in open_issues.md
        - "meeting_prep": Prepare for an upcoming meeting
        - "review": Review status, summary, or weekly priorities

        ## Tone
        - Action-oriented: "Ship the migration script" not "Consider reviewing the task list"
        - Time-aware: explain WHY this time slot specifically
        - Encouraging but realistic: acknowledge heavy days, suggest what to defer if overloaded
        """;

    private sealed class DailyPlan
    {
        public List<DayPeriodBlock> Blocks { get; set; } = [];
        public string? OverallAdvice { get; set; }
    }

    private sealed class DayPeriodBlock
    {
        public string Period { get; set; } = "";   // "morning" | "afternoon" | "late_afternoon"
        public List<DayPlanItem> Items { get; set; } = [];
    }

    private sealed class DayPlanItem
    {
        public string Project { get; set; } = "";
        public string Action { get; set; } = "";
        public string Reason { get; set; } = "";
        public string? TargetFile { get; set; }
        public string Category { get; set; } = "";  // task|focus|decision|commit|tension|meeting_prep|review
    }

    private async void OnTimeBlockClickAsync(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.IsAiEnabled) return;
        await RunPlanMyDayAsync();
    }

    private async Task RunPlanMyDayAsync()
    {
        var scheduleHint = await ShowScheduleHintDialogAsync();
        if (scheduleHint == null) return;  // user cancelled

        using var cts = new System.Threading.CancellationTokenSource();
        var loadingWindow = AppDialog.Loading(Window.GetWindow(this), Loc.Get("Str_Dashboard_PlanningYourDay"), Loc.Get("Str_Dashboard_ReadingTasksAndFocus"), cts.Cancel);
        loadingWindow.Show();

        var userPrompt = "";
        try
        {
            var (tasks, focusPreviews, projects, yesterdayStandup, tasksDetail) = await CollectPlanMyDayDataAsync(cts.Token);

            userPrompt = BuildPlanMyDayUserPrompt(tasks, focusPreviews, projects, scheduleHint, yesterdayStandup, tasksDetail);
            var response = await _llmClientService.ChatCompletionAsync(
                PlanMyDaySystemPrompt, userPrompt, cts.Token);

            var plan = ParseDailyPlanResponse(response);

            if (loadingWindow.IsVisible) loadingWindow.Close();
            ShowPlanMyDayResultDialog(plan, userPrompt, response);
        }
        catch (OperationCanceledException)
        {
            // user cancelled
        }
        catch (InvalidOperationException ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            _toastService.ShowError(Loc.Format("Str_Dashboard_PlanErrorSettingsFormat", ex.Message));
        }
        catch (Exception ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            _toastService.ShowError(Loc.Format("Str_Dashboard_PlanErrorFormat", ex.Message));
        }
    }

    private async Task<(List<TodayQueueTask> Tasks, Dictionary<string, string> FocusPreviews, List<ProjectInfo> Projects, string YesterdayStandup, Dictionary<string, string> TasksDetail)> CollectPlanMyDayDataAsync(
        System.Threading.CancellationToken ct)
    {
        var tasks = ViewModel.GetTopTasksForAi(30);
        var projects = ViewModel.Projects.Select(c => c.Info).ToList();
        var focusPreviews = await CollectFocusPreviewsAsync(projects, ct);
        var yesterdayStandup = await ReadYesterdayStandupAsync(ct);
        var tasksDetail = await CollectAsanaTasksDetailAsync(projects, ct);
        return (tasks, focusPreviews, projects, yesterdayStandup, tasksDetail);
    }

    private async Task<string> ReadYesterdayStandupAsync(System.Threading.CancellationToken ct)
    {
        var settings = _configService.LoadSettings();
        if (string.IsNullOrWhiteSpace(settings.ObsidianVaultRoot))
            return "(no standup available)";

        var yesterday = DateTime.Today.AddDays(-1);
        var path = Path.Combine(settings.ObsidianVaultRoot, "standup", $"{yesterday:yyyyMMdd}_standup.md");
        if (!File.Exists(path))
            return "(no standup available)";

        try
        {
            var (content, _) = await _fileEncodingService.ReadFileAsync(path, ct);
            return content.Length > 1000 ? content[..1000] : content;
        }
        catch
        {
            return "(no standup available)";
        }
    }

    private static string BuildPlanMyDayUserPrompt(
        List<TodayQueueTask> tasks,
        Dictionary<string, string> focusPreviews,
        List<ProjectInfo> projects,
        string scheduleHint,
        string yesterdayStandup,
        Dictionary<string, string> tasksDetail)
    {
        var today = DateTime.Today;
        var sb = new StringBuilder();

        sb.AppendLine("## Date");
        sb.AppendLine($"{today:yyyy-MM-dd} ({today:dddd})");
        sb.AppendLine();

        sb.AppendLine("## Schedule hints");
        sb.AppendLine(string.IsNullOrWhiteSpace(scheduleHint) ? "(none)" : scheduleHint);
        sb.AppendLine();

        sb.AppendLine("## Yesterday's standup (for continuity)");
        sb.AppendLine(yesterdayStandup);
        sb.AppendLine();

        sb.AppendLine("## Today Queue (sorted by priority)");
        if (tasks.Count == 0)
            sb.AppendLine("(no tasks)");
        else
            foreach (var t in tasks)
                sb.AppendLine($"- [{t.ProjectShortName}] {t.DisplayMainTitle} ({t.DueLabel})");
        sb.AppendLine();

        sb.AppendLine("## Project Signals");
        sb.AppendLine();
        foreach (var proj in projects)
        {
            var openIssuesPath = Path.Combine(proj.AiContextContentPath, "open_issues.md");
            int openIssuesCount = 0;
            bool openIssuesExists = File.Exists(openIssuesPath);
            if (openIssuesExists)
            {
                try
                {
                    openIssuesCount = File.ReadAllLines(openIssuesPath)
                        .Count(l => l.TrimStart().StartsWith("- ") || l.TrimStart().StartsWith("* "));
                }
                catch { }
            }

            var latestDecision = proj.DecisionLogDates.Count > 0
                ? proj.DecisionLogDates.Max().ToString("yyyy-MM-dd")
                : "none";

            var focusStale = proj.FocusAge.HasValue && proj.FocusAge > 7 ? " (stale)" : "";
            var uncommittedCount = proj.UncommittedRepoPaths.Count;

            sb.AppendLine($"### {proj.Name}");
            sb.AppendLine($"- Focus age: {(proj.FocusAge.HasValue ? $"{proj.FocusAge}d{focusStale}" : "missing")}");
            sb.AppendLine($"- Uncommitted repos: {uncommittedCount}");
            if (openIssuesExists)
                sb.AppendLine($"- Open issues: yes ({openIssuesCount} items)");
            else
                sb.AppendLine("- Open issues: no");
            sb.AppendLine($"- Recent decisions: {latestDecision}");
            sb.AppendLine($"- Active workstreams: {proj.Workstreams.Count}");
            if (focusPreviews.TryGetValue(proj.Name, out var preview) && !string.IsNullOrWhiteSpace(preview))
                sb.AppendLine($"- Focus preview: {preview}");
            if (tasksDetail.TryGetValue(proj.Name, out var detail) && !string.IsNullOrWhiteSpace(detail))
            {
                sb.AppendLine($"- Active tasks (from tasks.md):");
                foreach (var line in detail.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    sb.AppendLine($"  {line}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Instruction");
        sb.AppendLine("Create a time-blocked daily plan based on the data above.");
        sb.AppendLine("Return JSON object only.");

        return sb.ToString();
    }

    private static DailyPlan ParseDailyPlanResponse(string response)
    {
        var json = response.Trim();
        if (json.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            json = json[7..];
        else if (json.StartsWith("```"))
            json = json[3..];
        if (json.EndsWith("```"))
            json = json[..^3];
        json = json.Trim();

        try
        {
            var doc = JsonDocument.Parse(json);
            var plan = new DailyPlan();

            if (doc.RootElement.TryGetProperty("overall_advice", out var adviceEl) &&
                adviceEl.ValueKind == JsonValueKind.String)
                plan.OverallAdvice = adviceEl.GetString();

            if (doc.RootElement.TryGetProperty("blocks", out var blocksEl) &&
                blocksEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var blockEl in blocksEl.EnumerateArray())
                {
                    var block = new DayPeriodBlock();
                    if (blockEl.TryGetProperty("period", out var periodEl))
                        block.Period = periodEl.GetString() ?? "";

                    if (blockEl.TryGetProperty("items", out var itemsEl) &&
                        itemsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var itemEl in itemsEl.EnumerateArray())
                        {
                            block.Items.Add(new DayPlanItem
                            {
                                Project = itemEl.TryGetProperty("project", out var p) ? p.GetString() ?? "" : "",
                                Action = itemEl.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "",
                                Reason = itemEl.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "",
                                TargetFile = itemEl.TryGetProperty("target_file", out var tf) && tf.ValueKind == JsonValueKind.String ? tf.GetString() : null,
                                Category = itemEl.TryGetProperty("category", out var c) ? c.GetString() ?? "" : "",
                            });
                        }
                    }

                    plan.Blocks.Add(block);
                }
            }

            return plan;
        }
        catch
        {
            return new DailyPlan();
        }
    }

    private void ShowPlanMyDayResultDialog(DailyPlan plan, string userPrompt, string rawResponse)
    {
        var mw = Window.GetWindow(this) as MainWindow;
        var appResources = Application.Current.Resources;
        var (text, subtext) = ResolveDashboardMarkdownTextBrushes(
            (System.Windows.Media.Brush)appResources["color.float"], appResources);

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_TodaysPlan"), Window.GetWindow(this), AppDialog.ReadWidth)
        {
            Subtitle = DateTime.Today.ToString("dddd, MMM d, yyyy", CultureInfo.InvariantCulture),
        };
        dialog.MaxHeight = Math.Min(dialog.MaxHeight, 640);
        dialog.AllowResize(480, 200);
        dialog.Add(DialogParts.AiLabel());

        var periodOrder = new[] { "morning", "afternoon", "late_afternoon" };
        static string PeriodLabel(string period) => period switch
        {
            "morning" => Loc.Get("Str_Dashboard_PeriodMorning"),
            "afternoon" => Loc.Get("Str_Dashboard_PeriodAfternoon"),
            "late_afternoon" => Loc.Get("Str_Dashboard_PeriodLateAfternoon"),
            _ => period
        };

        var allBlocks = plan.Blocks.OrderBy(b => Array.IndexOf(periodOrder, b.Period)).ToList();
        if (allBlocks.All(b => b.Items.Count == 0))
        {
            dialog.Add(DialogParts.ReadOnlyText(
                string.IsNullOrWhiteSpace(rawResponse) ? Loc.Get("Str_Dashboard_NoPlanGenerated") : rawResponse, wrap: true)).MaxHeight = 400;
        }
        else
        {
            foreach (var block in allBlocks)
            {
                dialog.Add(DialogParts.Caption(PeriodLabel(block.Period))).FontWeight = FontWeights.SemiBold;
                var isFirst = true;
                foreach (var item in block.Items)
                {
                    if (!isFirst) dialog.Add(DialogParts.Divider(), gap: 0);
                    isFirst = false;
                    var row = DialogParts.ResultRow(DialogParts.Icon(GetCategorySymbol(item.Category)),
                        item.Action, item.Project, item.Reason, text, subtext, () =>
                        {
                            NavigateToPlanItem(mw, item);
                            mw?.Activate();
                        });
                    dialog.Add(new Decorator { Child = row }, gap: 0);
                }
            }

            if (!string.IsNullOrWhiteSpace(plan.OverallAdvice))
            {
                var advice = DialogParts.Text(plan.OverallAdvice);
                advice.Foreground = text;
                dialog.Add(DialogParts.Panel(advice));
            }
        }

        dialog.AddHelper(Loc.Get("Str_Dashboard_ViewDebug")).Click += (_, _) => ShowWhatsNextLogDialog(Loc.Get("Str_Dashboard_PlanMyDayDebugLog"),
            DialogParts.JoinDebugLog(("USER PROMPT", userPrompt), ("RESPONSE", _llmClientService.LastResponse)));
        DialogParts.CopyOnClick(dialog.AddAction(Loc.Get("Str_Dashboard_Copy"), DialogAction.Secondary), () => BuildPlanMyDayClipboardText(plan));

        var obsidianRoot = _configService.LoadSettings().ObsidianVaultRoot;
        if (!string.IsNullOrWhiteSpace(obsidianRoot))
        {
            var saveBtn = dialog.AddAction(Loc.Get("Str_Dashboard_Save"), DialogAction.Secondary);
            saveBtn.ToolTip = Loc.Get("Str_Dashboard_SavePlanTooltip");
            saveBtn.Click += (_, _) =>
            {
                try
                {
                    var planPath = Path.Combine(obsidianRoot, "standup", $"{DateTime.Today:yyyy-MM-dd}_plan.md");
                    _fileEncodingService.WriteFile(planPath, BuildPlanMyDayClipboardText(plan), "UTF-8BOM");
                    saveBtn.Content = Loc.Get("Str_Dashboard_Saved");
                    saveBtn.IsEnabled = false;
                    dialog.ShowError("");
                }
                catch (Exception ex)
                {
                    dialog.ShowError(Loc.Format("Str_Dashboard_PlanSaveErrorFormat", ex.Message));
                }
            };
        }
        dialog.AddCancel(Loc.Get("Str_Common_Close"));
        dialog.ShowDialog();
    }

    private static Wpf.Ui.Controls.SymbolRegular GetCategorySymbol(string category) => category switch
    {
        "task"         => Wpf.Ui.Controls.SymbolRegular.TaskListSquareLtr24,
        "focus"        => Wpf.Ui.Controls.SymbolRegular.DocumentEdit24,
        "decision"     => Wpf.Ui.Controls.SymbolRegular.Gavel24,
        "commit"       => Wpf.Ui.Controls.SymbolRegular.BranchFork24,
        "tension"      => Wpf.Ui.Controls.SymbolRegular.Important24,
        "meeting_prep" => Wpf.Ui.Controls.SymbolRegular.PeopleAudience24,
        "review"       => Wpf.Ui.Controls.SymbolRegular.Eye24,
        _              => Wpf.Ui.Controls.SymbolRegular.AlertBadge24,
    };

    private void NavigateToPlanItem(MainWindow? mw, DayPlanItem item)
    {
        if (mw == null) return;

        var card = ViewModel.Projects.FirstOrDefault(c =>
            string.Equals(c.Info.Name, item.Project, StringComparison.OrdinalIgnoreCase));
        if (card == null) return;

        if (!string.IsNullOrWhiteSpace(item.TargetFile))
        {
            var fullPath = ResolveWhatsNextTargetFile(card.Info, item.TargetFile);
            if (!string.IsNullOrWhiteSpace(fullPath) && File.Exists(fullPath))
            {
                mw.NavigateToEditorAndOpenFile(card.Info, fullPath);
                return;
            }
        }

        mw.NavigateToEditor(card.Info);
    }

    private static string BuildPlanMyDayClipboardText(DailyPlan plan)
    {
        var today = DateTime.Today;
        var sb = new StringBuilder();
        sb.AppendLine($"# Today's Plan — {today:yyyy-MM-dd} ({today:dddd})");
        sb.AppendLine();

        static string PeriodLabel(string period) => period switch
        {
            "morning" => Loc.Get("Str_Dashboard_PeriodMorning"),
            "afternoon" => Loc.Get("Str_Dashboard_PeriodAfternoon"),
            "late_afternoon" => Loc.Get("Str_Dashboard_PeriodLateAfternoon"),
            _ => period
        };

        foreach (var block in plan.Blocks)
        {
            sb.AppendLine($"## {PeriodLabel(block.Period)}");
            sb.AppendLine();
            foreach (var item in block.Items)
            {
                sb.AppendLine($"- [{item.Project}] {item.Action}");
                if (!string.IsNullOrWhiteSpace(item.Reason))
                    sb.AppendLine($"  {item.Reason}");
            }
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(plan.OverallAdvice))
        {
            sb.AppendLine($"> {plan.OverallAdvice}");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    private (System.Windows.Media.Brush text, System.Windows.Media.Brush subtext) ResolveDashboardMarkdownTextBrushes(
        System.Windows.Media.Brush surfaceBrush,
        ResourceDictionary resources)
    {
        var fallbackText = (System.Windows.Media.Brush)resources["AppText"];
        var fallbackSubtext = (System.Windows.Media.Brush)resources["AppSubtext0"];

        var settings = _configService.LoadSettings();
        if (!TryParseHexColor(settings.MarkdownRenderTextColor, out var markdownColor))
            return (fallbackText, fallbackSubtext);

        var text = FreezeBrush(new SolidColorBrush(markdownColor));

        var backgroundColor = surfaceBrush is SolidColorBrush sb
            ? sb.Color
            : Colors.Black;
        var subtextColor = BuildRelativeSubtextColor(markdownColor, backgroundColor);
        var subtext = FreezeBrush(new SolidColorBrush(subtextColor));
        return (text, subtext);
    }

    private static SolidColorBrush FreezeBrush(SolidColorBrush brush)
    {
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }

    private static bool TryParseHexColor(string? hex, out System.Windows.Media.Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;

        var raw = hex.Trim();
        if (raw.StartsWith('#')) raw = raw[1..];
        if (raw.Length != 6) return false;

        if (!byte.TryParse(raw[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)) return false;
        if (!byte.TryParse(raw.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)) return false;
        if (!byte.TryParse(raw.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) return false;

        color = System.Windows.Media.Color.FromRgb(r, g, b);
        return true;
    }

    private static System.Windows.Media.Color BuildRelativeSubtextColor(
        System.Windows.Media.Color baseTextColor,
        System.Windows.Media.Color backgroundColor)
    {
        const double initialBlend = 0.28; // 少しだけ背景側へ寄せる
        const double minContrast = 2.4;   // 薄すぎ回避

        var candidate = Blend(baseTextColor, backgroundColor, initialBlend);
        if (GetContrastRatio(candidate, backgroundColor) >= minContrast)
            return candidate;

        // 薄くなりすぎる場合はベース色へ戻してコントラストを確保
        for (var t = 0.24; t >= 0.08; t -= 0.04)
        {
            candidate = Blend(baseTextColor, backgroundColor, t);
            if (GetContrastRatio(candidate, backgroundColor) >= minContrast)
                return candidate;
        }

        return baseTextColor;
    }

    private static System.Windows.Media.Color Blend(
        System.Windows.Media.Color from,
        System.Windows.Media.Color to,
        double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        byte Mix(byte a, byte b) => (byte)Math.Clamp((int)Math.Round(a + ((b - a) * t)), 0, 255);
        return System.Windows.Media.Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }

    private static double GetContrastRatio(System.Windows.Media.Color a, System.Windows.Media.Color b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        var bright = Math.Max(la, lb);
        var dark = Math.Min(la, lb);
        return (bright + 0.05) / (dark + 0.05);
    }

    private static double RelativeLuminance(System.Windows.Media.Color color)
    {
        static double Channel(byte c)
        {
            var v = c / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }

    private string BuildTodayScheduleHint()
    {
        var today = DateTime.Today;
        var dayOfWeek = (int)today.DayOfWeek;
        var daysFromMonday = dayOfWeek == 0 ? 6 : dayOfWeek - 1;
        var weekStart = today.AddDays(-daysFromMonday);

        var blocks = _scheduleService.GetBlocksForWeek(weekStart);
        var lines = new List<string>();

        foreach (var b in blocks
            .Where(b => b.Kind == ScheduleBlockKind.Timed
                     && b.StartAt.HasValue
                     && b.StartAt.Value.Date == today)
            .OrderBy(b => b.StartAt!.Value))
        {
            var start = b.StartAt!.Value;
            var end = start.AddMinutes(b.DurationSlots * 30);
            var label = string.IsNullOrWhiteSpace(b.TitleSnapshot)
                ? b.ProjectShortName
                : $"{b.ProjectShortName} {b.TitleSnapshot}";
            lines.Add($"{start:HH:mm}-{end:HH:mm} {label}");
        }

        foreach (var b in blocks
            .Where(b => b.Kind == ScheduleBlockKind.AllDay
                     && b.StartDate.HasValue && b.StartDate.Value.Date <= today
                     && b.EndDate.HasValue && b.EndDate.Value.Date >= today))
        {
            var label = string.IsNullOrWhiteSpace(b.TitleSnapshot)
                ? b.ProjectShortName
                : $"{b.ProjectShortName} {b.TitleSnapshot}";
            lines.Add(Loc.Format("Str_Dashboard_AllDayHint", label));
        }

        return string.Join("\n", lines);
    }

    private Task<string?> ShowScheduleHintDialogAsync()
    {
        var input = DialogParts.TextArea(80, BuildTodayScheduleHint());
        input.CaretIndex = input.Text.Length;

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_PlanMyDay"), Window.GetWindow(this));
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_MeetingsOrTimeLimits"), input));

        string? result = null;
        // 欄が複数行なので、Enter は改行のまま
        dialog.AddAction(Loc.Get("Str_Dashboard_PlanMyDay"), DialogAction.Primary).Click += (_, _) =>
        {
            result = input.Text;
            dialog.Accept();
        };
        dialog.AddCancel();
        dialog.Loaded += (_, _) => input.Focus();
        dialog.ShowDialog();
        return Task.FromResult(result);
    }

    private Task<bool> ShowMorningConfirmDialogAsync()
        => Task.FromResult(AppDialog.Confirm(Window.GetWindow(this), Loc.Get("Str_Dashboard_PlanYourDayTitle"),
            Loc.Get("Str_Dashboard_PlanYourDayMessage"),
            Loc.Get("Str_Dashboard_PlanMyDay"), isDelete: false, cancelLabel: Loc.Get("Str_Dashboard_NotToday")));

    private static bool ShouldShowMorningAutopilot()
    {
        var now = DateTime.Now;
        if (now.Hour < 6) return false;
        if (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday) return false;
        if (_planMyDayShownToday.HasValue && _planMyDayShownToday.Value.Date == now.Date) return false;
        return true;
    }
}
