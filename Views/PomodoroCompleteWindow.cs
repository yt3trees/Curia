using System.Windows;
using Curia.Services;
using Curia.Views.Controls;

namespace Curia.Views;

/// <summary>ポモドーロセッション完了ポップアップ。右下に表示し、メモを受け付ける。</summary>
public class PomodoroCompleteWindow : AppDialog
{
    private readonly PomodoroService _pomodoroService;
    private readonly PomodoroSession _session;
    private bool _saved;

    /// <summary>休憩開始ボタン押下時に呼ばれるコールバック。</summary>
    public Action? OnBreakRequested { get; set; }

    public PomodoroCompleteWindow(PomodoroService pomodoroService, PomodoroSession session, Window owner)
        : base("Session finished", owner)
    {
        _pomodoroService = pomodoroService;
        _session = session;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Subtitle = $"{session.TaskTitle ?? session.ProjectName} · {session.DurationMinutes} min";

        var noteBox = DialogParts.TextArea(56);
        Add(new DialogField("What did you finish?", noteBox));

        var saveButton = AddAction("Save note", DialogAction.Primary);
        saveButton.Click += (_, _) => Save(noteBox.Text.Trim());
        AddAction("Take a break", DialogAction.Secondary).Click += (_, _) =>
        {
            Save(noteBox.Text.Trim(), () => OnBreakRequested?.Invoke());
        };
        AddCancel("Skip");
        DialogParts.PressOnCtrlEnter(this, saveButton);

        Loaded += (_, _) =>
        {
            PositionBottomRight();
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
        var screen = System.Windows.Forms.Screen.PrimaryScreen;
        if (screen == null) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var workArea = screen.WorkingArea;
        Left = workArea.Right / dpi.DpiScaleX - Width - 16;
        Top = workArea.Bottom / dpi.DpiScaleY - ActualHeight - 16;
    }
}
