using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Models;
using Curia.Platform;
using Curia.Services;
using FluentIcons.Common;

namespace Curia.Mac.Views;

/// <summary>
/// Global Capture ウィンドウ。どこからでもホットキーで起動する軽量入力 UI。
/// MainWindow から ShowModalAsync() で呼び出す。
/// </summary>
public class CaptureWindow : AppDialog
{
    // ── 依存サービス ──────────────────────────────────────────────────────
    private readonly CaptureService _captureService;
    private readonly ProjectDiscoveryService _discoveryService;
    private readonly ConfigService _configService;

    // ── 状態 ──────────────────────────────────────────────────────────────
    private enum Screen { Input, Loading, Confirm, TaskApproval, LocalTaskApproval, Complete }
    private Screen _currentScreen = Screen.Input;
    private CaptureClassification? _classification;
    private CancellationTokenSource? _cts;
    private List<ProjectInfo> _projects = [];
    private List<AsanaProjectMeta> _asanaProjects = [];
    private List<AsanaSectionMeta> _asanaSections = [];
    private string? _fixedCategory;

    // ── 窓の部品 ─────────────────────────────────────────────────────────
    private readonly Decorator _host;
    private readonly Dictionary<Screen, Control> _panels = [];
    private readonly List<(Screen Screen, Button Button)> _buttons = [];
    private PixelRect _workArea;
    private bool _closedByButton;
    /// <summary>保存や移動が済み、閉じても入力が消えない。</summary>
    private bool _isDone;

    // ── Input screen ─────────────────────────────────────────────────────
    private readonly TextBox _inputBox = DialogParts.TextArea(120);
    private readonly DialogField _inputField;
    private readonly ComboBox _projectCombo = DialogParts.Combo();
    private readonly ComboBox _categoryCombo = DialogParts.Combo([.. Categories]);
    private readonly DialogField _categoryField;

    // ── Loading screen ───────────────────────────────────────────────────
    private readonly TextBlock _loadingText = DialogParts.Text(Loc.Get("Str_Capture_Classifying"));

    // ── Confirm screen ───────────────────────────────────────────────────
    private static readonly string[] Categories = ["task", "tension", "focus_update", "decision", "memo"];
    private readonly TextBlock _confirmInputPreview = DialogParts.Text("", "AppSubtext0");
    private readonly ComboBox _confirmCategoryCombo = DialogParts.Combo([.. Categories]);
    private readonly ComboBox _confirmProjectCombo = DialogParts.Combo();
    private readonly DialogField _confirmProjectField;
    private readonly TextBox _confirmSummaryBox = DialogParts.Input();
    private readonly ComboBox _asanaProjectCombo = DialogParts.Combo();
    private readonly DialogField _asanaProjectField;
    private readonly ComboBox _asanaSectionCombo = DialogParts.Combo();
    private readonly Grid _asanaRow;
    private readonly Decorator _dueHost = new() { Margin = new Thickness(0, 16, 0, 0) };
    private DueDateInput _due = new(hasShortcuts: false);
    private readonly TextBlock _localTaskNoteText =
        DialogParts.Caption(Loc.Get("Str_Capture_AsanaNotConfiguredNote"));

    // ── Task Approval screen ─────────────────────────────────────────────
    private readonly TextBox _requestPreviewBox = DialogParts.ReadOnlyText("", wrap: true);
    private readonly Button _approveBtn;
    private readonly Button _saveAsMemoBtn;

    // ── Local Task Approval screen ───────────────────────────────────────
    private readonly ComboBox _localProjectCombo = DialogParts.Combo();
    private readonly DialogField _localProjectField;
    private readonly TextBox _localTaskNameBox = DialogParts.Input();
    private readonly DialogField _localTaskNameField;
    private readonly CalendarDatePicker _localDuePicker =
        DialogParts.Styled(new CalendarDatePicker { Width = 160 }, "InputDatePicker");
    private readonly Button _localCreateBtn;

    // ── Complete screen ──────────────────────────────────────────────────
    private readonly Decorator _completeIcon = new() { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _completeMessageText = DialogParts.Text("");
    private readonly Button _openFileBtn;
    private readonly Button _openAsanaBtn;

    // ── ナビゲーションコールバック ─────────────────────────────────────────
    public Action<string, string>? OnNavigateToFile { get; set; }         // (projectName, filePath)
    public Action<string, string, string>? OnNavigateToFocusUpdate { get; set; }  // (projectName, filePath, capturedText) → focus_update 専用
    public Action<string, string>? OnNavigateToDecision { get; set; }      // (projectName, capturedText)

    // ─────────────────────────────────────────────────────────────────────

    public CaptureWindow(
        CaptureService captureService,
        ProjectDiscoveryService discoveryService,
        ConfigService configService,
        Window? owner,
        string? fixedCategory = null) : base(Loc.Get("Str_Capture_Title"), owner, ReadWidth)
    {
        _captureService = captureService;
        _discoveryService = discoveryService;
        _configService = configService;
        _fixedCategory = fixedCategory;

        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        _host = Add(new Decorator());

        // ── Input ──
        _inputField = new DialogField(Loc.Get("Str_Capture_LabelNote"), _inputBox);
        _inputBox.TextChanged += (_, _) => _inputField.ClearError();
        _categoryCombo.SelectedIndex = 0;
        // AI 有効時は AI が分類するので出さない
        _categoryField = Spaced(new DialogField(Loc.Get("Str_Capture_LabelCategory"), _categoryCombo));
        _categoryField.IsVisible = false;
        _panels[Screen.Input] = Stack(_inputField, _categoryField, Spaced(new DialogField(Loc.Get("Str_Capture_LabelProject"), _projectCombo)));
        AddButton(Screen.Input, Loc.Get("Str_Capture_ButtonCapture"), DialogAction.Primary, OnCaptureClick);
        AddButton(Screen.Input, Loc.Get("Str_Common_Cancel"), DialogAction.Secondary, (_, _) => Close());

        // ── Loading ──
        _panels[Screen.Loading] = DialogParts.Busy(_loadingText);
        AddButton(Screen.Loading, Loc.Get("Str_Common_Cancel"), DialogAction.Secondary, (_, _) => { _cts?.Cancel(); ShowScreen(Screen.Input); });

        // ── Confirm ──
        _confirmInputPreview.MaxHeight = 40;
        _confirmInputPreview.TextTrimming = TextTrimming.CharacterEllipsis;
        _confirmInputPreview.Margin = new Thickness(0, 0, 0, 12);
        _confirmCategoryCombo.SelectionChanged += OnConfirmCategoryChanged;
        _confirmProjectCombo.SelectionChanged += OnConfirmProjectChanged;
        _confirmProjectField = new DialogField(Loc.Get("Str_Capture_LabelProject"), _confirmProjectCombo);
        _asanaProjectCombo.ItemTemplate = Label<AsanaProjectMeta>(m => m.DisplayLabel);
        _asanaProjectCombo.SelectionChanged += OnAsanaProjectChanged;
        _asanaProjectField = new DialogField(Loc.Get("Str_Capture_LabelAsanaProject"), _asanaProjectCombo);
        _asanaSectionCombo.ItemTemplate = Label<AsanaSectionMeta>(m => m.DisplayLabel);
        _asanaRow = Spaced(DialogParts.Columns(_asanaProjectField, new DialogField(Loc.Get("Str_Capture_LabelSectionOptional"), _asanaSectionCombo)));
        _dueHost.Child = _due.Field;
        _localTaskNoteText.Margin = new Thickness(0, 16, 0, 0);
        _panels[Screen.Confirm] = Stack(_confirmInputPreview,
            DialogParts.Columns(new DialogField(Loc.Get("Str_Capture_LabelCategory"), _confirmCategoryCombo), _confirmProjectField),
            Spaced(new DialogField(Loc.Get("Str_Capture_LabelSummary"), _confirmSummaryBox)),
            _asanaRow, _dueHost, _localTaskNoteText);
        AddButton(Screen.Confirm, Loc.Get("Str_Capture_ButtonRoute"), DialogAction.Primary, OnRouteClick);
        AddButton(Screen.Confirm, Loc.Get("Str_Capture_ButtonBack"), DialogAction.Secondary, (_, _) => ShowScreen(Screen.Input));
        AddButton(Screen.Confirm, Loc.Get("Str_Common_Cancel"), DialogAction.Secondary, (_, _) => Close());

        // ── Task approval ──
        _requestPreviewBox.Height = 240;
        _panels[Screen.TaskApproval] = Stack(new DialogField(Loc.Get("Str_Capture_LabelRequestToAsana"), _requestPreviewBox));
        _approveBtn = AddButton(Screen.TaskApproval, ApproveLabel, DialogAction.Primary, OnApproveClick);
        _saveAsMemoBtn = AddButton(Screen.TaskApproval, Loc.Get("Str_Capture_ButtonSaveAsMemo"), DialogAction.Secondary, OnSaveAsMemoClick);
        AddButton(Screen.TaskApproval, Loc.Get("Str_Capture_ButtonBackToEdit"), DialogAction.Secondary, (_, _) => ShowScreen(Screen.Confirm));
        AddButton(Screen.TaskApproval, Loc.Get("Str_Common_Cancel"), DialogAction.Secondary, (_, _) => Close());

        // ── Local task approval ──
        _localProjectField = Spaced(new DialogField(Loc.Get("Str_Capture_LabelProject"), _localProjectCombo));
        _localProjectCombo.SelectionChanged += (_, _) => _localProjectField.ClearError();
        _localTaskNameField = Spaced(new DialogField(Loc.Get("Str_Capture_LabelTaskNameRequired"), _localTaskNameBox));
        _localTaskNameBox.TextChanged += (_, _) => _localTaskNameField.ClearError();
        _panels[Screen.LocalTaskApproval] = Stack(
            DialogParts.Text(Loc.Get("Str_Capture_LocalTaskNote"), "AppSubtext0"),
            _localProjectField, _localTaskNameField, Spaced(new DialogField(Loc.Get("Str_Capture_LabelDueDateOptional"), _localDuePicker, DialogParts.Row(_localDuePicker))));
        _localCreateBtn = AddButton(Screen.LocalTaskApproval, Loc.Get("Str_Capture_ButtonCreateTask"), DialogAction.Primary, OnLocalTaskCreateClick);
        AddButton(Screen.LocalTaskApproval, Loc.Get("Str_Capture_ButtonBack"), DialogAction.Secondary, (_, _) => ShowScreen(Screen.Confirm));
        AddButton(Screen.LocalTaskApproval, Loc.Get("Str_Common_Cancel"), DialogAction.Secondary, (_, _) => Close());

        // ── Complete ──
        DockPanel.SetDock(_completeIcon, Dock.Left);
        _panels[Screen.Complete] = new DockPanel { Children = { _completeIcon, _completeMessageText } };
        _openFileBtn = AddButton(Screen.Complete, Loc.Get("Str_Capture_ButtonOpenFile"), DialogAction.Secondary, OnOpenFileClick);
        _openAsanaBtn = AddButton(Screen.Complete, Loc.Get("Str_Capture_ButtonOpenInAsana"), DialogAction.Secondary, OnOpenAsanaClick);
        AddButton(Screen.Complete, Loc.Get("Str_Capture_ButtonNewCapture"), DialogAction.Primary, (_, _) => ResetToInputScreen());
        AddButton(Screen.Complete, Loc.Get("Str_Common_Close"), DialogAction.Secondary, (_, _) => Close());

        ShowScreen(Screen.Input);
        AskBeforeDiscard(HasUnsavedInput);
        // × だけは、動いている処理も止める。入力を残すと答えたときは閉じないので止まらない
        CloseButton.Click += (_, _) => _closedByButton = true;
        Closed += (_, _) => { if (_closedByButton) _cts?.Cancel(); };
        Opened += OnOpened;
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => KeepOnScreen();
    }

    private static string ApproveLabel => Loc.Get("Str_Capture_ButtonApproveAndCreate");

    private static StackPanel Stack(params Control[] children)
    {
        var stack = new StackPanel();
        foreach (var child in children) stack.Children.Add(child);
        return stack;
    }

    private static T Spaced<T>(T element) where T : Control
    {
        element.Margin = new Thickness(0, 16, 0, 0);
        return element;
    }

    /// <summary>コンボの行に出す文字。</summary>
    private static FuncDataTemplate<T> Label<T>(Func<T, string> text) where T : class
        => new((item, _) => new TextBlock { Text = item == null ? "" : text(item) });

    /// <summary>その画面のときだけ出すボタン。</summary>
    private Button AddButton(Screen screen, string label, DialogAction kind, EventHandler<RoutedEventArgs> onClick)
    {
        var button = AddAction(label, kind);
        button.Click += onClick;
        _buttons.Add((screen, button));
        return button;
    }

    private bool HasUnsavedInput()
        => !_isDone && (!string.IsNullOrWhiteSpace(_inputBox.Text)
            || _currentScreen is Screen.Confirm or Screen.TaskApproval && !string.IsNullOrWhiteSpace(_confirmSummaryBox.Text)
            || _currentScreen == Screen.LocalTaskApproval && !string.IsNullOrWhiteSpace(_localTaskNameBox.Text));

    // ─────────────────────────────────────────────────────────────────────
    // Lifecycle
    // ─────────────────────────────────────────────────────────────────────

    private async void OnOpened(object? sender, EventArgs e)
    {
        // ウィンドウ位置とフォーカスを先に設定する。
        // GetProjectInfoListAsync は初回がディスク全スキャンで数秒かかるため、
        // await より前に完了させておかないとその間キーボード入力が効かない。
        // 中身に合わせた高さが決まってから置く
        Dispatcher.UIThread.Post(PositionNearCursor, DispatcherPriority.Background);
        Activate();

        // fixedCategory モード: Loading 画面を先出しして Input 画面の誤操作を防ぐ
        if (_fixedCategory != null)
        {
            ShowScreen(Screen.Loading);
        }
        else
        {
            _inputBox.Focus();
        }

        // AI 有効かチェック (コンボ表示はプロジェクト読み込み前でも確定できる)
        var settings = _configService.LoadSettings();
        if (!settings.AiEnabled)
            _categoryField.IsVisible = true;

        // プロジェクト一覧を非同期で取得 (非表示プロジェクトを除外)
        try
        {
            var all = await _discoveryService.GetProjectInfoListAsync();
            var hiddenKeys = _configService.LoadHiddenProjects();
            _projects = all.Where(p => !hiddenKeys.Contains(p.HiddenKey)).ToList();
        }
        catch
        {
            _projects = [];
        }

        // Project コンボを初期化 (取得完了後)
        PopulateProjectCombos();

        // fixedCategory モード: AI 分類をスキップし直接タスク入力画面へ
        if (_fixedCategory == "task")
        {
            var projectName = (_projects.Count > 0 ? _projects[0].Name : "");
            _classification = _captureService.BuildManualClassification("", "task", projectName);
            if (_configService.IsAsanaConfigured())
                ShowConfirmScreen("");
            else
                ShowLocalTaskApprovalScreen();
        }
        else if (_fixedCategory != null)
        {
            // 他の fixedCategory は通常フローへ戻す
            ShowScreen(Screen.Input);
            _inputBox.Focus();
        }
    }

    // フォーカスのあるボタンが Enter を先に受け取るので、Tunnel で受ける
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        // 待っている間の Esc は、窓を閉じずに処理を止める
        if (e.Key == Key.Escape && _currentScreen == Screen.Loading)
        {
            _cts?.Cancel();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            switch (_currentScreen)
            {
                case Screen.Input:
                    OnCaptureClick(null, null!);
                    break;
                case Screen.Confirm:
                    OnRouteClick(null, null!);
                    break;
                case Screen.TaskApproval when _approveBtn.IsEnabled:
                    OnApproveClick(null, null!);
                    break;
                case Screen.LocalTaskApproval when _localCreateBtn.IsEnabled:
                    OnLocalTaskCreateClick(null, null!);
                    break;
            }
            e.Handled = true;
        }
    }

    // ─────────────────────────────────────────────────────────────────────
    // Event handlers
    // ─────────────────────────────────────────────────────────────────────

    private async void OnCaptureClick(object? sender, RoutedEventArgs e)
    {
        var input = _inputBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(input))
        {
            _inputField.ShowError(Loc.Get("Str_Capture_ErrorEmptyInput"));
            _inputField.FocusInput();
            return;
        }

        // 機密文字列チェック (簡易)
        if (ContainsSensitivePattern(input))
        {
            var send = await AppDialog.ConfirmAsync(this, Loc.Get("Str_Capture_SecretTitle"),
                Loc.Get("Str_Capture_SecretMessage"),
                Loc.Get("Str_Capture_SecretCaptureAnyway"), isDelete: false, cancelLabel: Loc.Get("Str_Common_KeepEditing"));
            if (!send) return;
        }

        var settings = _configService.LoadSettings();
        var selectedProject = (_projectCombo.SelectedItem as ProjectInfo)?.Name;

        if (!settings.AiEnabled)
        {
            // AI 無効: 手動分類
            var category = (_categoryCombo.SelectedItem as string) ?? "memo";
            _classification = _captureService.BuildManualClassification(input, category, selectedProject ?? "");
            ShowConfirmScreen(input);
            return;
        }

        // AI 分類
        ShowLoading(Loc.Get("Str_Capture_Classifying"));
        _cts = new CancellationTokenSource();
        try
        {
            _classification = await _captureService.ClassifyAsync(input, selectedProject, _cts.Token);
            ShowConfirmScreen(input);
        }
        catch (OperationCanceledException)
        {
            ShowScreen(Screen.Input);
        }
        catch (Exception ex)
        {
            // LLM エラー: 手動モードにフォールバック
            _classification = _captureService.BuildManualClassification(input, "memo", selectedProject ?? "");
            ShowConfirmScreen(input);
            SetConfirmError(Loc.Format("Str_Capture_AiClassifyFailedFormat", ex.Message));
        }
    }

    private async void OnRouteClick(object? sender, RoutedEventArgs e)
    {
        if (_classification == null) return;

        _classification.Category = (_confirmCategoryCombo.SelectedItem as string) ?? _classification.Category;
        _classification.ProjectName = (_confirmProjectCombo.SelectedItem as ProjectInfo)?.Name ?? _classification.ProjectName;
        _classification.Summary = _confirmSummaryBox.Text?.Trim() ?? "";

        SetConfirmError("");

        if (string.IsNullOrWhiteSpace(_classification.ProjectName) && _classification.Category != "memo")
        {
            _confirmProjectField.ShowError(Loc.Get("Str_Capture_ErrorSelectProject"));
            _confirmProjectField.FocusInput();
            return;
        }

        if (_classification.Category == "task")
        {
            // task: Asana 設定済みなら Asana 承認画面、未設定ならローカル承認画面へ
            if (_configService.IsAsanaConfigured())
            {
                await ShowTaskApprovalScreenAsync();
            }
            else
            {
                ShowLocalTaskApprovalScreen();
            }
            return;
        }

        // tension + AI: 差分確認ダイアログ
        if (_classification.Category == "tension" && _configService.LoadSettings().AiEnabled)
        {
            _cts = new CancellationTokenSource();
            await HandleTensionWithReviewAsync(_classification, _cts.Token);
            return;
        }

        // focus_update / decision / tension(AI無効) / memo
        _cts = new CancellationTokenSource();
        CaptureRouteResult result;
        try
        {
            result = await _captureService.RouteAsync(_classification, _inputBox.Text ?? "", _cts.Token);
        }
        catch (Exception ex)
        {
            SetConfirmError(Loc.Format("Str_Capture_ErrorSaveNoteFormat", ex.Message));
            return;
        }

        HandleRouteResult(result);
    }

    private async Task HandleTensionWithReviewAsync(CaptureClassification classification, CancellationToken ct)
    {
        var project  = _projects.FirstOrDefault(p =>
            string.Equals(p.Name, classification.ProjectName, StringComparison.OrdinalIgnoreCase));

        if (project == null)
        {
            SetConfirmError(Loc.Get("Str_Capture_ErrorProjectNotFound"));
            return;
        }

        ShowLoading(Loc.Get("Str_Capture_DraftingChange"));

        FileUpdateProposal proposal;
        string encoding;
        try
        {
            (proposal, encoding) = await _captureService.GenerateOpenIssuesProposalAsync(classification, project, ct);
        }
        catch (OperationCanceledException)
        {
            ShowScreen(Screen.Confirm);
            return;
        }
        catch (Exception ex)
        {
            ShowScreen(Screen.Confirm);
            SetConfirmError(Loc.Format("Str_Capture_DraftFailedFormat", ex.Message));
            return;
        }

        // リファイン用の状態
        var refineHistory     = new List<(string instruction, string result)>();
        var initialUserPrompt = proposal.DebugUserPrompt;
        var initialProposed   = proposal.ProposedContent;

        Func<string, string, Task<string>> refineFunc = async (_, instructions) =>
        {
            var refined = await _captureService.RefineTensionsAsync(
                initialUserPrompt, initialProposed, instructions, refineHistory, ct);
            refineHistory.Add((instructions, refined));
            return refined;
        };

        // 最前面のままだと、差分の確認の窓が後ろに隠れる
        Topmost = false;
        var (apply, content) = await ProposalReviewDialog.ShowAsync(
            this, proposal,
            titleText:  Loc.Get("Str_Proposal_ReviewOpenIssue"),
            refineFunc: refineFunc);
        Topmost = true;

        if (!apply || content == null)
        {
            ShowScreen(Screen.Confirm);
            return;
        }

        var openIssuesPath = System.IO.Path.Combine(project.AiContextContentPath, "open_issues.md");
        try
        {
            await _captureService.WriteOpenIssuesAsync(openIssuesPath, content, encoding, ct);
        }
        catch (Exception ex)
        {
            ShowScreen(Screen.Confirm);
            SetConfirmError(Loc.Format("Str_Capture_OpenIssuesUpdateFailedFormat", ex.Message));
            return;
        }

        // capture_log.md に副次記録
        var proj = $" [{classification.ProjectName}]";
        _ = _captureService.AppendCaptureLogEntryAsync(
            $"[open_issue]{proj} {classification.Summary}\n{_inputBox.Text}", ct);

        HandleRouteResult(new CaptureRouteResult
        {
            Success        = true,
            Message        = Loc.Format("Str_Capture_AddedToOpenIssuesFormat", project.Name),
            TargetFilePath = openIssuesPath
        });
    }

    private async Task ShowTaskApprovalScreenAsync()
    {
        if (_classification == null) return;

        var selectedAsanaProject = _asanaProjectCombo.SelectedItem as AsanaProjectMeta;
        var selectedSection = _asanaSectionCombo.SelectedItem as AsanaSectionMeta;

        if (selectedAsanaProject == null)
        {
            _asanaProjectField.ShowError(Loc.Get("Str_Capture_ErrorSelectAsanaProject"));
            _asanaProjectField.FocusInput();
            return;
        }

        // section 整合性検証
        if (selectedSection != null && !string.IsNullOrWhiteSpace(selectedSection.Gid))
        {
            var valid = _asanaSections.Any(s => s.Gid == selectedSection.Gid);
            if (!valid)
            {
                SetConfirmError(Loc.Get("Str_Capture_ErrorSectionCleared"));
                _asanaSectionCombo.SelectedIndex = 0;
                selectedSection = null;
            }
        }

        // payload 組み立て (最終確定値から)
        var notes = _classification.Body;
        if (!_due.Validate())
        {
            _due.Field.FocusInput();
            return;
        }
        var (dueOn, dueAt) = _due.ToAsana();

        var preview = new AsanaTaskCreatePreview
        {
            ProjectName = selectedAsanaProject.Name,
            ProjectGid = selectedAsanaProject.Gid,
            SectionName = selectedSection?.Name ?? "",
            SectionGid = selectedSection?.Gid ?? "",
            TaskName = _classification.Summary,
            Notes = notes,
            DueOn = dueOn,
            DueAt = dueAt
        };

        // request JSON 組み立て (機密除外)
        var requestData = new System.Collections.Generic.Dictionary<string, object>
        {
            ["name"] = preview.TaskName,
            ["notes"] = preview.Notes,
            ["projects"] = new[] { preview.ProjectGid }
        };
        if (!string.IsNullOrWhiteSpace(preview.DueAt))
            requestData["due_at"] = preview.DueAt;
        else if (!string.IsNullOrWhiteSpace(preview.DueOn))
            requestData["due_on"] = preview.DueOn;
        if (!string.IsNullOrWhiteSpace(preview.SectionGid))
            requestData["memberships"] = new[]
            {
                new System.Collections.Generic.Dictionary<string, string>
                {
                    ["project"] = preview.ProjectGid,
                    ["section"] = preview.SectionGid
                }
            };

        var requestJson = System.Text.Json.JsonSerializer.Serialize(
            new { data = requestData },
            new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });

        var displayText = $"POST https://app.asana.com/api/1.0/tasks\n\n{requestJson}";
        if (!string.IsNullOrWhiteSpace(preview.SectionName))
            displayText += "\n\n" + Loc.Format("Str_Capture_RequestSectionFormat", preview.SectionName, preview.SectionGid);

        preview.RequestJson = requestJson;

        // 承認画面に表示
        _requestPreviewBox.Text = displayText;

        // approval ボタンに preview を紐付け
        _approveBtn.Tag = preview;
        _approveBtn.Content = ApproveLabel;

        ShowScreen(Screen.TaskApproval);
    }

    private void ShowLocalTaskApprovalScreen()
    {
        if (_classification == null) return;

        // プロジェクト選択コンボを初期化
        _localProjectCombo.Items.Clear();
        foreach (var p in _projects)
            _localProjectCombo.Items.Add(p);
        _localProjectCombo.ItemTemplate = Label<ProjectInfo>(p => p.DisplayName);

        var selectedProject = _projects.FirstOrDefault(p =>
            string.Equals(p.Name, _classification.ProjectName, StringComparison.OrdinalIgnoreCase));
        if (selectedProject != null)
            _localProjectCombo.SelectedItem = selectedProject;
        else if (_localProjectCombo.Items.Count > 0)
            _localProjectCombo.SelectedIndex = 0;

        _localTaskNameBox.Text = _classification.Summary;
        _localDuePicker.SelectedDate = DateTime.TryParse(_classification.DueOn, out var due) ? due : null;

        ShowScreen(Screen.LocalTaskApproval);
    }

    private async void OnLocalTaskCreateClick(object? sender, RoutedEventArgs e)
    {
        if (_classification == null) return;

        var taskName = _localTaskNameBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(taskName))
        {
            _localTaskNameField.ShowError(Loc.Get("Str_Capture_ErrorEnterTaskName"));
            _localTaskNameField.FocusInput();
            return;
        }

        var selectedProject = _localProjectCombo.SelectedItem as ProjectInfo;
        if (selectedProject == null)
        {
            _localProjectField.ShowError(Loc.Get("Str_Capture_ErrorSelectProject"));
            _localProjectField.FocusInput();
            return;
        }

        _localCreateBtn.IsEnabled = false;
        ShowError("");

        _classification.Summary = taskName;
        _classification.ProjectName = selectedProject.DisplayName;
        _classification.DueOn = _localDuePicker.SelectedDate?.ToString("yyyy-MM-dd") ?? "";

        _cts = new CancellationTokenSource();
        CaptureRouteResult result;
        try
        {
            result = await _captureService.CreateLocalTaskAsync(_classification, _inputBox.Text ?? "", _cts.Token);
        }
        catch (Exception ex)
        {
            ShowError(Loc.Format("Str_Capture_ErrorTaskNotCreatedFormat", ex.Message));
            _localCreateBtn.IsEnabled = true;
            return;
        }

        _localCreateBtn.IsEnabled = true;
        HandleRouteResult(result);
    }

    private async void OnApproveClick(object? sender, RoutedEventArgs e)
    {
        if (_approveBtn.Tag is not AsanaTaskCreatePreview preview) return;

        _approveBtn.IsEnabled = false;
        ShowError("");
        _saveAsMemoBtn.IsVisible = false;

        var idempotencyKey = CaptureService.BuildIdempotencyKey(
            preview.ProjectGid, preview.TaskName, preview.Notes);

        _cts = new CancellationTokenSource();
        CaptureRouteResult result;
        try
        {
            result = await _captureService.CreateAsanaTaskAsync(preview, idempotencyKey, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            _approveBtn.IsEnabled = true;
            return;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CaptureWindow] OnApproveClick failed: {ex}");
            _approveBtn.IsEnabled = true;
            ShowError(Loc.Format("Str_Capture_ErrorAsanaTaskNotCreatedFormat", ex.Message));
            _approveBtn.Content = Loc.Get("Str_Capture_ButtonTryAgain");
            _saveAsMemoBtn.IsVisible = true;
            return;
        }

        _approveBtn.IsEnabled = true;

        if (!result.Success)
        {
            ShowError(Loc.Format("Str_Capture_ErrorAsanaTaskNotCreatedFormat", result.Message));
            _approveBtn.Content = Loc.Get("Str_Capture_ButtonTryAgain");
            _saveAsMemoBtn.IsVisible = true;
            return;
        }

        ShowCompleteScreen(result);
    }

    private async void OnSaveAsMemoClick(object? sender, RoutedEventArgs e)
    {
        if (_classification == null) return;

        _saveAsMemoBtn.IsEnabled = false;
        _cts = new CancellationTokenSource();
        try
        {
            var memoClassification = new CaptureClassification
            {
                Category = "memo",
                Summary = _classification.Summary,
                Body = _classification.Body
            };
            var result = await _captureService.RouteAsync(memoClassification, _inputBox.Text ?? "", _cts.Token);
            ShowCompleteScreen(result);
        }
        catch (Exception ex)
        {
            ShowError(Loc.Format("Str_Capture_ErrorMemoNotSavedFormat", ex.Message));
        }
        finally
        {
            _saveAsMemoBtn.IsEnabled = true;
        }
    }

    private void OnConfirmCategoryChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_classification == null) return;
        var cat = _confirmCategoryCombo.SelectedItem as string ?? "memo";
        var isTask = cat == "task";
        var asanaConfigured = _configService.IsAsanaConfigured();
        var showAsanaRows = isTask && asanaConfigured;
        _asanaRow.IsVisible = showAsanaRows;
        _dueHost.IsVisible = isTask;
        _localTaskNoteText.IsVisible = isTask && !asanaConfigured;

        if (showAsanaRows)
            _ = LoadAsanaProjectsForCurrentProjectAsync();
    }

    private async void OnConfirmProjectChanged(object? sender, SelectionChangedEventArgs e)
    {
        try
        {
            _confirmProjectField.ClearError();
            var cat = _confirmCategoryCombo.SelectedItem as string ?? "memo";
            if (cat == "task")
                await LoadAsanaProjectsForCurrentProjectAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CaptureWindow] OnConfirmProjectChanged failed: {ex}");
            ShowError($"Failed to load Asana projects: {ex.Message}");
        }
    }

    private async void OnAsanaProjectChanged(object? sender, SelectionChangedEventArgs e)
    {
        try
        {
            var projectMeta = _asanaProjectCombo.SelectedItem as AsanaProjectMeta;
            if (projectMeta == null) return;

            _asanaSections = await _captureService.FetchSectionsAsync(projectMeta.Gid);
            PopulateAsanaSectionCombo(_classification?.AsanaSectionCandidateGid ?? "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CaptureWindow] OnAsanaProjectChanged failed: {ex}");
            ShowError($"Failed to load Asana sections: {ex.Message}");
        }
    }

    private void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        var result = (sender as Button)?.Tag as CaptureRouteResult;
        if (result?.TargetFilePath == null) return;

        if (_classification?.ProjectName is { } projName &&
            OnNavigateToFile != null)
        {
            var projects = _projects;
            var project = projects.FirstOrDefault(p =>
                string.Equals(p.Name, projName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p.DisplayName, projName, StringComparison.OrdinalIgnoreCase));
            if (project != null)
                OnNavigateToFile(project.Name, result.TargetFilePath);
        }
        Close();
    }

    private void OnOpenAsanaClick(object? sender, RoutedEventArgs e)
    {
        var url = (sender as Button)?.Tag as string;
        if (!string.IsNullOrWhiteSpace(url)) OsShell.OpenUrl(url);
    }

    // ─────────────────────────────────────────────────────────────────────
    // Screen transitions
    // ─────────────────────────────────────────────────────────────────────

    private void ShowScreen(Screen screen)
    {
        _currentScreen = screen;
        ShowError("");
        _host.Child = _panels[screen];
        foreach (var (owner, button) in _buttons)
            button.IsVisible = owner == screen;
        // Asana に作れなかったときだけ出す
        _saveAsMemoBtn.IsVisible = false;

        // 消えた部品にフォーカスが残ると、Esc と Ctrl+Enter が届かなくなる
        Control? first = screen switch
        {
            Screen.Input             => _inputBox,
            Screen.Confirm           => _confirmSummaryBox,
            Screen.LocalTaskApproval => _localTaskNameBox,
            _                        => null,
        };
        UpdateLayout();
        if (first != null) first.Focus();
        else _buttons.Last(b => b.Screen == screen).Button.Focus(); // 右端の Cancel か Close
    }

    private void ShowLoading(string message)
    {
        _loadingText.Text = message;
        ShowScreen(Screen.Loading);
    }

    private void ShowConfirmScreen(string originalInput)
    {
        if (_classification == null) return;

        // 入力テキストプレビュー (2行分)
        var preview = originalInput.Length > 120 ? originalInput[..120] + "…" : originalInput;
        _confirmInputPreview.Text = preview;
        _confirmInputPreview.IsVisible = preview.Length > 0;

        // 設定中はイベントを一時停止して LoadAsanaProjectsForCurrentProjectAsync の多重呼び出しを防ぐ
        _confirmCategoryCombo.SelectionChanged -= OnConfirmCategoryChanged;
        _confirmProjectCombo.SelectionChanged -= OnConfirmProjectChanged;

        // Category
        var catIdx = Array.IndexOf(["task", "tension", "focus_update", "decision", "memo"], _classification.Category);
        _confirmCategoryCombo.SelectedIndex = catIdx >= 0 ? catIdx : 4;

        // Project
        var projMatch = _projects.FirstOrDefault(p =>
            string.Equals(p.Name, _classification.ProjectName, StringComparison.OrdinalIgnoreCase));
        _confirmProjectCombo.SelectedItem = projMatch;

        // Summary
        _confirmSummaryBox.Text = _classification.Summary;

        // task / asana rows
        var isTask = _classification.Category == "task";
        var asanaConfigured = _configService.IsAsanaConfigured();
        var showAsanaRows = isTask && asanaConfigured;
        _asanaRow.IsVisible = showAsanaRows;
        _dueHost.IsVisible = isTask;
        // Asana 未設定かつ task の場合は注記を表示
        _localTaskNoteText.IsVisible = isTask && !asanaConfigured;

        // AI が提案した期限を初期値にセット
        DateTime? suggested = isTask && DateTime.TryParse(_classification.DueOn, out var parsedDate) ? parsedDate : null;
        _due = new DueDateInput(initial: suggested, hasShortcuts: false);
        _dueHost.Child = _due.Field;
        SetConfirmError("");

        // イベント再登録
        _confirmCategoryCombo.SelectionChanged += OnConfirmCategoryChanged;
        _confirmProjectCombo.SelectionChanged += OnConfirmProjectChanged;

        ShowScreen(Screen.Confirm);

        if (showAsanaRows)
            _ = LoadAsanaProjectsForCurrentProjectAsync();
    }

    private void ShowCompleteScreen(CaptureRouteResult result)
    {
        _isDone = result.Success || result.RequiresNavigation;
        _completeIcon.Child = result.Success
            ? DialogParts.Icon(Symbol.CheckmarkCircle, 20, "AppGreen")
            : DialogParts.Icon(Symbol.ErrorCircle, 20, "AppRed");
        _completeMessageText.Text = result.Message;

        ShowScreen(Screen.Complete);
        _openFileBtn.IsVisible = result.TargetFilePath != null;
        _openFileBtn.Tag = result;

        _openAsanaBtn.IsVisible = result.AsanaTaskUrl != null;
        _openAsanaBtn.Tag = result.AsanaTaskUrl;

        // focus_update / decision は Editor に遷移してウィンドウを閉じる
        if (result.RequiresNavigation)
        {
            if (result.NavigationFilePath != null && result.NavigationProjectName != null)
            {
                if (_classification?.Category == "focus_update" && OnNavigateToFocusUpdate != null)
                {
                    var capturedText = _classification.Body ?? _inputBox.Text ?? "";
                    OnNavigateToFocusUpdate(result.NavigationProjectName, result.NavigationFilePath, capturedText);
                }
                else
                    OnNavigateToFile?.Invoke(result.NavigationProjectName, result.NavigationFilePath);
            }
            else if (result.NavigationProjectName != null)
            {
                var capturedText = _classification?.Body ?? _inputBox.Text ?? "";
                OnNavigateToDecision?.Invoke(result.NavigationProjectName, capturedText);
            }
            Close();
        }
    }

    private void HandleRouteResult(CaptureRouteResult result)
    {
        if (result.RequiresNavigation)
        {
            ShowCompleteScreen(result);
            return;
        }
        ShowCompleteScreen(result);
    }

    // ─────────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────────

    private void PopulateProjectCombos()
    {
        // Input screen
        _projectCombo.Items.Clear();
        _projectCombo.Items.Add(Loc.Get("Str_Capture_AutoDetect"));
        foreach (var p in _projects) _projectCombo.Items.Add(p);
        _projectCombo.SelectedIndex = 0;

        // Confirm screen
        _confirmProjectCombo.Items.Clear();
        _confirmProjectCombo.Items.Add(Loc.Get("Str_Capture_NotSpecified"));
        foreach (var p in _projects) _confirmProjectCombo.Items.Add(p);
        _confirmProjectCombo.SelectedIndex = 0;
    }

    private async Task LoadAsanaProjectsForCurrentProjectAsync()
    {
        var selectedProject = _confirmProjectCombo.SelectedItem as ProjectInfo;
        if (selectedProject == null)
        {
            _asanaProjectCombo.Items.Clear();
            _asanaProjectCombo.Items.Add(new AsanaProjectMeta { Gid = "", Name = Loc.Get("Str_Capture_SelectProjectFirst") });
            _asanaProjectCombo.SelectedIndex = 0;
            return;
        }

        var (gids, wsMap) = _captureService.LoadAsanaProjectGids(selectedProject);

        if (gids.Count == 0)
        {
            _asanaProjectCombo.Items.Clear();
            _asanaProjectCombo.Items.Add(new AsanaProjectMeta { Gid = "", Name = Loc.Get("Str_Capture_NoAsanaConfig") });
            _asanaProjectCombo.SelectedIndex = 0;
            _asanaProjectField.ShowError(Loc.Get("Str_Capture_NoAsanaProjectError"));
            return;
        }
        _asanaProjectField.ClearError();

        // workstream 逆引き
        string? resolvedGid = null;
        if (!string.IsNullOrWhiteSpace(_classification?.WorkstreamHint) &&
            wsMap.TryGetValue(_classification.WorkstreamHint, out var wsGid))
            resolvedGid = wsGid;

        // AI 候補
        if (resolvedGid == null && !string.IsNullOrWhiteSpace(_classification?.AsanaProjectCandidateGid) &&
            gids.Contains(_classification.AsanaProjectCandidateGid))
            resolvedGid = _classification.AsanaProjectCandidateGid;

        // メタデータ取得
        _asanaProjects = [];
        _asanaProjectCombo.Items.Clear();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        foreach (var gid in gids)
        {
            var meta = await _captureService.FetchProjectMetaAsync(gid, cts.Token) ??
                       new AsanaProjectMeta { Gid = gid, Name = "" };
            _asanaProjects.Add(meta);
            _asanaProjectCombo.Items.Add(meta);
        }


        // 自動選択
        if (resolvedGid != null)
        {
            var target = _asanaProjects.FirstOrDefault(p => p.Gid == resolvedGid);
            if (target != null) _asanaProjectCombo.SelectedItem = target;
        }
        else if (_asanaProjects.Count == 1)
        {
            _asanaProjectCombo.SelectedIndex = 0;
        }
    }

    private void PopulateAsanaSectionCombo(string candidateGid)
    {
        _asanaSectionCombo.Items.Clear();
        _asanaSectionCombo.Items.Add(new AsanaSectionMeta { Gid = "", Name = Loc.Get("Str_Capture_None") });
        foreach (var s in _asanaSections)
            _asanaSectionCombo.Items.Add(s);
        _asanaSectionCombo.SelectedIndex = 0;

        if (!string.IsNullOrWhiteSpace(candidateGid))
        {
            var match = _asanaSections.FirstOrDefault(s => s.Gid == candidateGid);
            if (match != null) _asanaSectionCombo.SelectedItem = match;
        }
    }

    private void ResetToInputScreen()
    {
        _inputBox.Text = "";
        _classification = null;
        _isDone = false;
        ShowScreen(Screen.Input);
    }

    private void SetConfirmError(string msg) => ShowError(msg);

    /// <summary>カーソルのあるモニターの作業領域の中央に出す。分からないときは持ち主か主画面。</summary>
    private void PositionNearCursor()
    {
        var screen = (CursorPosition() is { } cursor ? Screens.ScreenFromPoint(cursor) : null)
            ?? (Owner is Window owner ? Screens.ScreenFromWindow(owner) : null)
            ?? Screens.Primary;
        if (screen == null) return;
        _workArea = screen.WorkingArea;
        // DesktopScaling は、窓の大きさを画面の座標に直す倍率 (Mac は 1)
        var width = (int)(Bounds.Width * DesktopScaling);
        var height = (int)(Bounds.Height * DesktopScaling);
        Position = new PixelPoint(_workArea.X + (_workArea.Width - width) / 2, _workArea.Y + (_workArea.Height - height) / 2);
    }

    /// <summary>画面が切り替わって窓が高くなったとき、下のボタンが画面の外に出ないようにする。</summary>
    private void KeepOnScreen()
    {
        if (!IsVisible || _workArea.Height == 0) return;
        var height = (int)(Bounds.Height * DesktopScaling);
        if (Position.Y + height > _workArea.Bottom)
            Position = new PixelPoint(Position.X, Math.Max(_workArea.Y, _workArea.Bottom - height));
    }

    private static PixelPoint? CursorPosition()
    {
        if (OperatingSystem.IsMacOS())
        {
            var created = CGEventCreate(IntPtr.Zero);
            if (created == IntPtr.Zero) return null;
            var point = CGEventGetLocation(created);
            CFRelease(created);
            return new PixelPoint((int)point.X, (int)point.Y);
        }
        return OperatingSystem.IsWindows() && GetCursorPos(out var p) ? new PixelPoint(p.X, p.Y) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint { public double X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point { public int X, Y; }

    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [DllImport(CoreGraphics)]
    private static extern IntPtr CGEventCreate(IntPtr source);

    [DllImport(CoreGraphics)]
    private static extern CGPoint CGEventGetLocation(IntPtr e);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static extern void CFRelease(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Win32Point point);

    private static bool ContainsSensitivePattern(string text)
    {
        return Regex.IsMatch(text,
            @"(api[_-]?key|secret|token|bearer|password|passwd|pwd)\s*[:=]\s*\S+",
            RegexOptions.IgnoreCase);
    }
}
