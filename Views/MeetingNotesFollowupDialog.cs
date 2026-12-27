using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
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
        Window? owner) : base("Log meeting notes", owner, ReadWidth)
    {
        _ev = ev;
        _meetingNotesService = meetingNotesService;
        _captureService = captureService;

        // --- 会議情報 ---
        var date = _ev.Start.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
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
        _notesField = Add(new DialogField("Meeting notes", _notesBox));
        _notesBox.TextChanged += (_, _) => _notesField.ClearError();
        Add(_results);
        _busy = Add(DialogParts.Busy(_busyText));
        Add(_status);
        _busy.Visibility = _status.Visibility = Visibility.Collapsed;

        _analyzeButton = AddAction("Analyze notes", DialogAction.Primary);
        _analyzeButton.Click += OnAnalyzeClick;
        _applyButton = AddAction("Apply all", DialogAction.Secondary);
        _applyButton.Visibility = Visibility.Collapsed;
        _applyButton.Click += OnApplyClick;
        AddCancel("Close");

        DialogParts.PressOnCtrlEnter(_notesBox, _analyzeButton);
        AskBeforeDiscard(() => !_applied && !string.IsNullOrWhiteSpace(_notesBox.Text));
        Loaded += (_, _) => _notesBox.Focus();
        Closed += (_, _) => _cts.Cancel();
    }

    private async void OnAnalyzeClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_notesBox.Text))
        {
            _notesField.ShowError("Paste or type the notes first.");
            _notesField.FocusInput();
            return;
        }
        if (_ev.LinkedProject == null)
        {
            ShowError("The linked project wasn’t found. Refresh the schedule and try again.");
            return;
        }

        SetBusy("Analyzing with AI...");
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
            _applyButton.Content = "Apply all";
            _applyButton.IsEnabled = true;
            _applyButton.Visibility = Visibility.Visible;
            SetStatus("");
        }
        catch (OperationCanceledException)
        {
            SetStatus("Canceled.");
        }
        catch (Exception ex)
        {
            SetStatus("");
            ShowError($"The notes couldn’t be analyzed. {ex.Message}");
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

        AddSection("Decisions", result.Decisions.Select(d => d.Title));
        AddSection("Focus updates", result.FocusUpdate.RecentContext.Concat(result.FocusUpdate.NextActions));
        AddSection("Open questions and concerns", result.Tensions.OpenQuestions.Concat(result.Tensions.Concerns));
        AddSection("Asana tasks", result.AsanaTasks.Tasks.Select(t => t.Title));

        if (_results.Children.Count == 1)
        {
            var none = DialogParts.Text("Nothing to apply was found in the notes.", "AppSubtext0");
            none.Margin = new Thickness(0, 8, 0, 0);
            _results.Children.Add(none);
        }
        if (!string.IsNullOrEmpty(_ev.LinkedAsanaGid))
        {
            var note = DialogParts.Caption("The summary is also added as a comment to the linked Asana task.");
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
        SetBusy("Applying...");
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
                SetStatus(ok ? "Applied. The comment was added in Asana." : "Applied to the project files.");
                if (!ok) ShowError($"The comment wasn’t added in Asana. {msg}");
            }
            else
            {
                SetStatus("Applied to the project files.");
            }

            _applyButton.Content = "Applied";
        }
        catch (OperationCanceledException)
        {
            SetStatus("Canceled.");
            _applyButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            SetStatus("");
            ShowError($"Not everything was applied. {ex.Message}");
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
        sb.AppendLine("Meeting notes summary (via Curia)");
        sb.AppendLine();

        if (result.Decisions.Count > 0)
        {
            sb.AppendLine("Decisions:");
            foreach (var d in result.Decisions)
                sb.AppendLine($"- {d.Title}");
            sb.AppendLine();
        }

        if (result.FocusUpdate.NextActions.Count > 0)
        {
            sb.AppendLine("Next actions:");
            foreach (var a in result.FocusUpdate.NextActions)
                sb.AppendLine($"- {a}");
            sb.AppendLine();
        }

        if (result.Tensions.OpenQuestions.Count > 0)
        {
            sb.AppendLine("Open questions:");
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
