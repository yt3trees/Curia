using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Services;

namespace Curia.Mac.Views;

/// <summary>ポモドーロセッション完了ポップアップ。右下に表示し、メモを受け付ける。</summary>
public class PomodoroCompleteWindow : AppDialog
{
    private readonly PomodoroService _pomodoroService;
    private readonly PomodoroSession _session;
    private bool _saved;

    /// <summary>休憩開始ボタン押下時に呼ばれるコールバック。</summary>
    public Action? OnBreakRequested { get; set; }

    public PomodoroCompleteWindow(PomodoroService pomodoroService, PomodoroSession session, Window? owner)
        : base(Loc.Get("Str_PomodoroDlg_CompleteTitle"), owner)
    {
        _pomodoroService = pomodoroService;
        _session = session;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Subtitle = Loc.Format("Str_PomodoroDlg_CompleteSubtitleFormat",
            session.TaskTitle ?? session.ProjectName, session.DurationMinutes);

        var noteBox = DialogParts.TextArea(56);
        Add(new DialogField(Loc.Get("Str_PomodoroDlg_FinishLabel"), noteBox));

        var saveButton = AddAction(Loc.Get("Str_PomodoroDlg_SaveNote"), DialogAction.Primary);
        saveButton.Click += (_, _) => Save(noteBox.Text?.Trim() ?? "");
        AddAction(Loc.Get("Str_PomodoroDlg_TakeBreak"), DialogAction.Secondary).Click += (_, _) =>
            Save(noteBox.Text?.Trim() ?? "", () => OnBreakRequested?.Invoke());
        AddCancel(Loc.Get("Str_PomodoroDlg_Skip"));
        DialogParts.PressOnCtrlEnter(this, saveButton);

        Opened += (_, _) =>
        {
            // 中身に合わせた高さが決まってから置く
            Dispatcher.UIThread.Post(PositionBottomRight, DispatcherPriority.Background);
            noteBox.Focus();
        };
        // Skip、×、Esc では、メモなしで記録だけを残す
        Closed += (_, _) =>
        {
            if (!_saved) _ = _pomodoroService.SaveSessionAsync(_session);
        };
    }

    private void Save(string note, Action? then = null)
    {
        _saved = true;
        _session.Note = note;
        _ = _pomodoroService.SaveSessionAsync(_session);
        then?.Invoke();
        Accept();
    }

    private void PositionBottomRight()
    {
        if (Screens.Primary is not { } screen) return;
        var area = screen.WorkingArea;
        var scale = DesktopScaling;
        Position = new PixelPoint(
            area.Right - (int)((Bounds.Width + 16) * scale),
            area.Bottom - (int)((Bounds.Height + 16) * scale));
    }
}
