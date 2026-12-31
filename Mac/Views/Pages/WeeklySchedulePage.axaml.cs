using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curia.Helpers;
using Curia.Models;
using Curia.Platform;
using Curia.Services;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

public partial class WeeklySchedulePage : UserControl
{
    // ドラッグが始まるまでの距離
    private const double DragThreshold = 4;

    public WeeklyScheduleViewModel ViewModel { get; }

    private readonly MeetingNotesService _meetingNotesService;
    private readonly CaptureService _captureService;
    private readonly ConfigService _configService;
    private readonly MeetingFollowupService _meetingFollowupService;
    private readonly ToastService _toastService;

    private bool _followupConnected;

    private TodayQueueTask? _dragTask;
    private Point _taskDragStart;
    private bool _taskDragging;

    public WeeklySchedulePage(
        WeeklyScheduleViewModel viewModel,
        MeetingNotesService meetingNotesService,
        CaptureService captureService,
        ConfigService configService,
        MeetingFollowupService meetingFollowupService,
        ToastService toastService)
    {
        ViewModel = viewModel;
        _meetingNotesService = meetingNotesService;
        _captureService = captureService;
        _configService = configService;
        _meetingFollowupService = meetingFollowupService;
        _toastService = toastService;
        DataContext = ViewModel;
        InitializeComponent();
        Loaded += OnLoaded;

        // 左ペインのタスクは、ポインターをつかんだまま予定表へ運ぶ
        AddHandler(PointerMovedEvent, OnTaskDragMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnTaskDragReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        PointerCaptureLost += (_, e) => { if (_taskDragging && e.Source == this) EndTaskDrag(); };
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        // WeekGridControl に ViewModel を接続
        WeekGrid.ViewModel = ViewModel;

        // ナビゲーションコールバック
        ViewModel.OnOpenInEditor = OpenInEditor;

        // WeekGrid からのコールバック
        WeekGrid.OnLogMeetingNotes = ShowMeetingNotesDialog;
        WeekGrid.OnOpenAsanaUrl = url =>
        {
            try { OsShell.OpenUrl(url); }
            catch (Exception ex) { Debug.WriteLine($"[WeeklySchedulePage] Failed to open URL: {ex.Message}"); }
        };
        WeekGrid.OnOpenInEditorCallback = OpenInEditor;

        // MeetingFollowupService のトースト → ダイアログ起動を一度だけ接続
        if (!_followupConnected)
        {
            _followupConnected = true;
            _meetingFollowupService.OnMeetingEnded = ev =>
                Dispatcher.UIThread.Invoke(() => ShowMeetingNotesDialog(ev));
        }

        try
        {
            await ViewModel.EnsureInitializedAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[WeeklySchedulePage] Initialization failed: {ex}");
        }
    }

    private void OpenInEditor(ProjectInfo project, string filePath)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow mw)
            mw.NavigateToEditorAndOpenFile(project, filePath);
    }

    // ─── Meeting Notes ダイアログ ──────────────────────────────────────

    private async void ShowMeetingNotesDialog(OutlookEvent ev)
    {
        var settings = _configService.LoadSettings();
        if (!settings.AiEnabled)
        {
            _toastService.ShowError(Loc.Get("Str_Schedule_AiOffError"));
            return;
        }

        if (ev.LinkedProject == null)
        {
            _toastService.ShowError(Loc.Get("Str_Schedule_LinkedProjectNotFound"));
            return;
        }

        var dialog = new MeetingNotesFollowupDialog(
            ev,
            _meetingNotesService,
            _captureService,
            TopLevel.GetTopLevel(this) as Window);
        await dialog.ShowModalAsync();
    }

    // ─── 左ペインのタスク項目のドラッグ ─────────────────────────────

    private void OnTaskPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: TaskViewItem item } row) return;
        if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
        _dragTask = item.Task;
        _taskDragStart = e.GetPosition(this);
        _taskDragging = false;
    }

    private void OnTaskDragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTask == null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            EndTaskDrag();
            return;
        }
        if (!_taskDragging)
        {
            var delta = e.GetPosition(this) - _taskDragStart;
            if (Math.Abs(delta.X) < DragThreshold && Math.Abs(delta.Y) < DragThreshold) return;
            _taskDragging = true;
            e.Pointer.Capture(this);
        }
        Cursor = new Cursor(WeekGrid.DropTask(_dragTask, e, commit: false)
            ? StandardCursorType.DragCopy
            : StandardCursorType.No);
    }

    private void OnTaskDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        var task = _dragTask;
        var dragging = _taskDragging;
        if (task == null) return;
        EndTaskDrag();
        if (!dragging) return;
        e.Pointer.Capture(null);
        WeekGrid.DropTask(task, e, commit: true);
    }

    private void EndTaskDrag()
    {
        _dragTask = null;
        _taskDragging = false;
        ClearValue(CursorProperty);
    }
}
