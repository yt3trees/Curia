using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.Views.Controls;

namespace Curia.Views;

/// <summary>
/// カレンダーイベントからトリガされる会議メモ反映ダイアログ。
/// Analyze → preview summary → Apply all (+ Asana comment) の 3 ステップ。
/// </summary>
internal class MeetingNotesFollowupDialog : AppDialog
{
    private readonly OutlookEvent _ev;
    private readonly MeetingNotesService _meetingNotesService;
    private readonly CaptureService _captureService;

    private readonly System.Windows.Controls.TextBox _notesBox = DialogParts.TextArea(160);
    private readonly DialogField _notesField;
    private readonly StackPanel _results = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _busyText = DialogParts.Text("");
    private readonly DockPanel _busy;
    private readonly TextBlock _status = DialogParts.Text("");
    private readonly Wpf.Ui.Controls.Button _analyzeButton;
    private readonly Wpf.Ui.Controls.Button _applyButton;

    private MeetingAnalysisResult? _analysisResult;
    private CancellationTokenSource _cts = new();
    private bool _applied;

    public MeetingNotesFollowupDialog(
        OutlookEvent ev,
        MeetingNotesService meetingNotesService,
        CaptureService captureService,
        Window? owner) : base(Loc.Get("Str_MeetingFollowup_Title"), owner, ReadWidth)
    {
        _ev = ev;
        _meetingNotesService = meetingNotesService;
        _captureService = captureService;

        // --- 会議情報 ---
        var dateFormat = Loc.CurrentLanguage == "ja" ? "yyyy/M/d" : "MMM d, yyyy";
        var date = _ev.Start.ToString(dateFormat, CultureInfo.InvariantCulture);
        Subtitle = _ev.IsAllDay
            ? $"{_ev.Subject} · {date}"
            : $"{_ev.Subject} · {date}, {_ev.Start:HH:mm}–{_ev.End:HH:mm}";
        if (!string.IsNullOrEmpty(_ev.LinkedTaskTitle))
        {
            var link = DialogParts.Icon(Wpf.Ui.Controls.SymbolRegular.Link20, 16);
            link.Margin = new Thickness(0, 0, 4, 0);
            DockPanel.SetDock(link, Dock.Left);
            Add(new DockPanel
            {
                Children = { link, DialogParts.Caption($"{_ev.LinkedProjectShortName} / {_ev.LinkedTaskTitle}") },
            });
        }

        // --- 議事入力 → 結果 ---
        _notesField = Add(new DialogField(Loc.Get("Str_MeetingFollowup_LabelMeetingNotes"), _notesBox));
        _notesBox.TextChanged += (_, _) => _notesField.ClearError();
        Add(_results);
        _busy = Add(DialogParts.Busy(_busyText));
        Add(_status);
        _busy.Visibility = _status.Visibility = Visibility.Collapsed;

        _analyzeButton = AddAction(Loc.Get("Str_MeetingFollowup_AnalyzeNotes"), DialogAction.Primary);
        _analyzeButton.Click += OnAnalyzeClick;
        _applyButton = AddAction(Loc.Get("Str_MeetingFollowup_ApplyAll"), DialogAction.Secondary);
        _applyButton.Visibility = Visibility.Collapsed;
        _applyButton.Click += OnApplyClick;
        AddCancel(Loc.Get("Str_Common_Close"));

        DialogParts.PressOnCtrlEnter(_notesBox, _analyzeButton);
        AskBeforeDiscard(() => !_applied && !string.IsNullOrWhiteSpace(_notesBox.Text));
        Loaded += (_, _) => _notesBox.Focus();
        Closed += (_, _) => _cts.Cancel();
    }

    private async void OnAnalyzeClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_notesBox.Text))
        {
            _notesField.ShowError(Loc.Get("Str_MeetingFollowup_ErrorEmptyNotes"));
            _notesField.FocusInput();
            return;
        }
        if (_ev.LinkedProject == null)
        {
            ShowError(Loc.Get("Str_MeetingFollowup_ErrorLinkedProjectNotFound"));
            return;
        }

        SetBusy(Loc.Get("Str_MeetingFollowup_Analyzing"));
        _analyzeButton.IsEnabled = false;
        _cts = new CancellationTokenSource();

        try
        {
            _analysisResult = await _meetingNotesService.AnalyzeAsync(
                _notesBox.Text.Trim(),
                _ev.LinkedProject,
                null,
                _cts.Token);

            ShowResults(_analysisResult);
            _applied = false;
            _applyButton.Content = Loc.Get("Str_MeetingFollowup_ApplyAll");
            _applyButton.IsEnabled = true;
            _applyButton.Visibility = Visibility.Visible;
            SetStatus("");
        }
        catch (OperationCanceledException)
        {
            SetStatus(Loc.Get("Str_MeetingFollowup_Canceled"));
        }
        catch (Exception ex)
        {
            SetStatus("");
            ShowError(Loc.Format("Str_MeetingFollowup_AnalyzeFailedFormat", ex.Message));
        }
        finally
        {
            _analyzeButton.IsEnabled = true;
        }
    }

    private void ShowResults(MeetingAnalysisResult result)
    {
        _results.Children.Clear();
        _results.Children.Add(DialogParts.AiLabel());

        void AddSection(string header, IEnumerable<string> items)
        {
            if (!items.Any()) return;
            var content = new StackPanel { Children = { DialogParts.Heading(header) } };
            foreach (var item in items)
            {
                var line = DialogParts.Text($"• {item}");
                line.Margin = new Thickness(0, 4, 0, 0);
                content.Children.Add(line);
            }
            var section = DialogParts.Panel(content);
            section.Margin = new Thickness(0, 8, 0, 0);
            _results.Children.Add(section);
        }

        AddSection(Loc.Get("Str_MeetingFollowup_SectionDecisions"), result.Decisions.Select(d => d.Title));
        AddSection(Loc.Get("Str_MeetingFollowup_SectionFocusUpdates"), result.FocusUpdate.RecentContext.Concat(result.FocusUpdate.NextActions));
        AddSection(Loc.Get("Str_MeetingFollowup_SectionOpenQuestions"), result.Tensions.OpenQuestions.Concat(result.Tensions.Concerns));
        AddSection(Loc.Get("Str_MeetingFollowup_SectionAsanaTasks"), result.AsanaTasks.Tasks.Select(t => t.Title));

        if (_results.Children.Count == 1)
        {
            var none = DialogParts.Text(Loc.Get("Str_MeetingFollowup_NothingToApply"), "AppSubtext0");
            none.Margin = new Thickness(0, 8, 0, 0);
            _results.Children.Add(none);
        }
        if (!string.IsNullOrEmpty(_ev.LinkedAsanaGid))
        {
            var note = DialogParts.Caption(Loc.Get("Str_MeetingFollowup_AsanaCommentNote"));
            note.Margin = new Thickness(0, 8, 0, 0);
            _results.Children.Add(note);
        }
        _results.Visibility = Visibility.Visible;
    }

    private async void OnApplyClick(object sender, RoutedEventArgs e)
    {
        if (_analysisResult == null || _ev.LinkedProject == null) return;

        _applyButton.IsEnabled = false;
        _analyzeButton.IsEnabled = false;
        SetBusy(Loc.Get("Str_MeetingFollowup_Applying"));
        _cts = new CancellationTokenSource();

        try
        {
            var project     = _ev.LinkedProject;
            var workstreamId = (string?)null;
            var ct          = _cts.Token;

            // Apply all sections (decisions/focus/openIssues は ct なし、asanaTasks は ct あり)
            await Task.WhenAll(
                _meetingNotesService.ApplyDecisionsAsync(_analysisResult, project, workstreamId),
                _meetingNotesService.ApplyFocusAsync(_analysisResult, project, workstreamId),
                _meetingNotesService.ApplyOpenIssuesAsync(_analysisResult, project, workstreamId),
                _meetingNotesService.ApplyAsanaTasksAsync(_analysisResult, project, workstreamId, ct)
            );
            _applied = true;

            // Asana タスクへのコメント追記
            if (!string.IsNullOrEmpty(_ev.LinkedAsanaGid))
            {
                var summary = BuildCommentText(_analysisResult);
                var (ok, msg) = await _captureService.AddTaskCommentAsync(
                    _ev.LinkedAsanaGid, summary, ct);
                SetStatus(ok ? Loc.Get("Str_MeetingFollowup_AppliedWithComment") : Loc.Get("Str_MeetingFollowup_Applied"));
                if (!ok) ShowError(Loc.Format("Str_MeetingFollowup_ErrorCommentFailedFormat", msg));
            }
            else
            {
                SetStatus(Loc.Get("Str_MeetingFollowup_Applied"));
            }

            _applyButton.Content = Loc.Get("Str_MeetingFollowup_ButtonApplied");
        }
        catch (OperationCanceledException)
        {
            SetStatus(Loc.Get("Str_MeetingFollowup_Canceled"));
            _applyButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            SetStatus("");
            ShowError(Loc.Format("Str_MeetingFollowup_ApplyFailedFormat", ex.Message));
            _applyButton.IsEnabled = true;
        }
        finally
        {
            _analyzeButton.IsEnabled = true;
        }
    }

    private static string BuildCommentText(MeetingAnalysisResult result)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Loc.Get("Str_MeetingFollowup_CommentHeader"));
        sb.AppendLine();

        if (result.Decisions.Count > 0)
        {
            sb.AppendLine(Loc.Get("Str_MeetingFollowup_CommentDecisions"));
            foreach (var d in result.Decisions)
                sb.AppendLine($"- {d.Title}");
            sb.AppendLine();
        }

        if (result.FocusUpdate.NextActions.Count > 0)
        {
            sb.AppendLine(Loc.Get("Str_MeetingFollowup_CommentNextActions"));
            foreach (var a in result.FocusUpdate.NextActions)
                sb.AppendLine($"- {a}");
            sb.AppendLine();
        }

        if (result.Tensions.OpenQuestions.Count > 0)
        {
            sb.AppendLine(Loc.Get("Str_MeetingFollowup_CommentOpenQuestions"));
            foreach (var q in result.Tensions.OpenQuestions)
                sb.AppendLine($"- {q}");
        }

        return sb.ToString().TrimEnd();
    }

    private void SetBusy(string message)
    {
        SetStatus("");
        _busyText.Text = message;
        _busy.Visibility = Visibility.Visible;
    }

    private void SetStatus(string message)
    {
        ShowError("");
        _busy.Visibility = Visibility.Collapsed;
        _status.Text = message;
        _status.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
