using System.Windows;
using System.Windows.Controls;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.ViewModels;
using Curia.Views.Controls;

namespace Curia.Views;

/// <summary>ポモドーロセッション開始ダイアログ。</summary>
public class PomodoroStartDialog : AppDialog
{
    private readonly System.Windows.Controls.ComboBox _projectCombo = DialogParts.Combo();
    private readonly System.Windows.Controls.ComboBox _taskCombo = DialogParts.Combo();
    private readonly System.Windows.Controls.TextBox _taskTextBox = DialogParts.Input();
    private readonly System.Windows.Controls.RadioButton _rb25 = Radio(Loc.Get("Str_PomodoroDlg_Duration25"), true);
    private readonly System.Windows.Controls.RadioButton _rb50 = Radio(Loc.Get("Str_PomodoroDlg_Duration50"), false);
    private readonly System.Windows.Controls.RadioButton _rbCustom = Radio(Loc.Get("Str_PomodoroDlg_Custom"), false);
    private readonly System.Windows.Controls.TextBox _customMinBox = DialogParts.Input("25");
    private readonly string _noneLabel = Loc.Get("Str_PomodoroDlg_None");
    private bool _isTextMode = false;

    public PomodoroSession? Result { get; private set; }

    public PomodoroStartDialog(PomodoroViewModel vm, Window owner) : base(Loc.Get("Str_PomodoroDlg_StartTitle"), owner)
    {
        // Project
        _projectCombo.DisplayMemberPath = nameof(ProjectInfo.Name);
        foreach (var p in vm.Projects)
            _projectCombo.Items.Add(p);
        if (vm.SelectedProject != null)
            _projectCombo.SelectedItem = vm.SelectedProject;
        else if (_projectCombo.Items.Count > 0)
            _projectCombo.SelectedIndex = 0;
        _projectCombo.SelectionChanged += (_, _) => PopulateTaskCombo();
        Add(new DialogField(Loc.Get("Str_PomodoroDlg_LabelProject"), _projectCombo));

        // Task (一覧から選ぶか、自分で書く)
        DialogParts.Named(_taskTextBox, Loc.Get("Str_PomodoroDlg_LabelTask"));
        _taskTextBox.Visibility = Visibility.Collapsed;
        var typeManuallyLabel = Loc.Get("Str_PomodoroDlg_TypeManually");
        var pickFromListLabel = Loc.Get("Str_PomodoroDlg_PickFromList");
        var modeButton = DialogParts.Button(typeManuallyLabel, "TextButton");
        modeButton.Click += (_, _) =>
        {
            _isTextMode = !_isTextMode;
            _taskCombo.Visibility = _isTextMode ? Visibility.Collapsed : Visibility.Visible;
            _taskTextBox.Visibility = _isTextMode ? Visibility.Visible : Visibility.Collapsed;
            modeButton.Content = _isTextMode ? pickFromListLabel : typeManuallyLabel;
            if (_isTextMode) _taskTextBox.Focus();
        };
        Add(new DialogField(Loc.Get("Str_PomodoroDlg_LabelTaskOptional"), _taskCombo,
            DialogParts.WithTrailing(new Grid { Children = { _taskCombo, _taskTextBox } }, modeButton)));

        // Duration
        _customMinBox.Width = 48;
        _customMinBox.IsEnabled = false;
        DialogParts.Named(_customMinBox, Loc.Get("Str_PomodoroDlg_CustomMinutes"));
        _rbCustom.Checked += (_, _) => { _customMinBox.IsEnabled = true; _customMinBox.Focus(); };
        _rbCustom.Unchecked += (_, _) => _customMinBox.IsEnabled = false;
        var minutes = DialogParts.Text(Loc.Get("Str_PomodoroDlg_MinutesUnit"));
        var duration = DialogParts.Row(_rb25, _rb50, _rbCustom, _customMinBox, minutes);
        _rb50.Margin = _rbCustom.Margin = new Thickness(16, 0, 0, 0);
        Add(new DialogField(Loc.Get("Str_PomodoroDlg_LabelDuration"), _rb25, duration));

        AddAction(Loc.Get("Str_PomodoroDlg_StartSession"), DialogAction.Primary, isDefault: true).Click += OnStartClick;
        AddCancel();
        Loaded += (_, _) =>
        {
            PopulateTaskCombo();
            _projectCombo.Focus();
        };
    }

    private static System.Windows.Controls.RadioButton Radio(string label, bool isChecked) => new()
    {
        Content = label, IsChecked = isChecked, FontSize = 14, MinWidth = 0, GroupName = "PomodoroDuration",
        VerticalAlignment = VerticalAlignment.Center,
    };

    private void PopulateTaskCombo()
    {
        _taskCombo.Items.Clear();
        _taskCombo.Items.Add(_noneLabel);
        _taskCombo.SelectedIndex = 0;

        if (_projectCombo.SelectedItem is not ProjectInfo proj) return;
        var tasksPath = System.IO.Path.Combine(proj.AiContextPath, "obsidian_notes", "tasks.md");
        if (!System.IO.File.Exists(tasksPath)) return;

        try
        {
            foreach (var line in System.IO.File.ReadAllLines(tasksPath))
            {
                if (!line.TrimStart().StartsWith("- [ ]", StringComparison.Ordinal)) continue;
                var title = System.Text.RegularExpressions.Regex.Replace(
                    line.Trim(), @"^-\s+\[ \]\s+(?:\[.+?\]\s+)*", "")
                    .Split("(Due:")[0]
                    .Split("[[Asana]")[0]
                    .Trim();
                if (!string.IsNullOrWhiteSpace(title) && title.Length <= 120)
                    _taskCombo.Items.Add(title);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PomodoroStartDialog] PopulateTaskCombo: {ex.Message}");
        }
    }

    private void OnStartClick(object sender, RoutedEventArgs e)
    {
        if (_projectCombo.SelectedItem is not ProjectInfo proj) { Close(); return; }

        int duration = 25;
        if (_rb50.IsChecked == true)
            duration = 50;
        else if (_rbCustom.IsChecked == true &&
                 int.TryParse(_customMinBox.Text.Trim(), out int custom) && custom is >= 1 and <= 120)
            duration = custom;

        string? task;
        if (_isTextMode)
            task = string.IsNullOrWhiteSpace(_taskTextBox.Text) ? null : _taskTextBox.Text.Trim();
        else
            task = _taskCombo.SelectedItem is string t && t != _noneLabel ? t : null;

        Result = new PomodoroSession
        {
            DurationMinutes = duration,
            ProjectKey = proj.HiddenKey,
            ProjectName = proj.Name,
            TaskTitle = task
        };
        Accept();
    }
}
