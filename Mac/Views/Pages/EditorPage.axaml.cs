using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Platform;
using Curia.Services;
using Curia.ViewModels;
using DiffPlex;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;

namespace Curia.Mac.Views.Pages;

/// <summary>
/// Editor 画面。Windows 版の整形表示 (WebView2) はないので、ViewModel の「整形表示」をプレビューとして使い、
/// 初期値はソースの編集にする。
/// </summary>
public partial class EditorPage : UserControl
{
    public EditorViewModel ViewModel { get; }

    private readonly TextEditor _editor;
    private TextEditor? _diffViewer;
    private readonly DiffLineBackgroundRenderer _diffRenderer = new();
    private readonly CaptureService _captureService;
    private readonly ToastService _toastService;
    private bool _loadingDocument;

    public EditorPage(EditorViewModel viewModel, CaptureService captureService, ToastService toastService)
    {
        ViewModel = viewModel;
        _captureService = captureService;
        _toastService = toastService;
        DataContext = viewModel;
        InitializeComponent();

        _editor = CreateEditor();
        EditorHost.Content = _editor;
        ApplyEditorTheme();
        SetUpPreview();

        // プレビューを使えることにして、開いた直後は編集にする
        ViewModel.IsLiveEditorAvailable = true;
        ViewModel.PrefersSourceView = true;
        // 入力は打つたびに ViewModel へ渡しているので、取り込み残しはない
        ViewModel.FlushEditor = () => Task.CompletedTask;

        ViewModel.RequestNewDecisionLogName = ShowNewDecisionLogDialog;
        ViewModel.RequestWorkstreamSelection = ShowWorkstreamSelectionDialogAsync;
        ViewModel.RequestFocusUpdateApproval = ShowFocusUpdateProposalDialogAsync;
        ViewModel.ShowScrollableError = ShowScrollableErrorDialog;
        ViewModel.RequestAiDecisionLogInput = ShowAiDecisionLogInputDialogAsync;
        ViewModel.RequestDecisionLogPreview = ShowDecisionLogPreviewDialogAsync;
        ViewModel.RequestMeetingNotesInput = ShowMeetingNotesInputDialogAsync;
        ViewModel.RequestMeetingNotesPreview = ShowMeetingNotesPreviewDialogAsync;

        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);
        SetKeyTooltip(SaveButton, "Str_Editor_SaveTooltip");
        SetKeyTooltip(DiffToggleButton, "Str_Editor_DiffTooltip");

        FileTreeView.SelectionChanged += OnTreeSelectionChanged;
        ViewModel.TreeNodes.CollectionChanged += (_, _) => PostSyncTreeSelection();

        // 一覧の入れ替え中に ComboBox の null が ViewModel へ戻らないよう、コードで合わせる
        ProjectComboBox.SelectionChanged += (_, _) =>
        {
            if (ProjectComboBox.SelectedItem is Curia.Models.ProjectInfo project && !ReferenceEquals(project, ViewModel.SelectedProject))
                ViewModel.SelectedProject = project;
        };
        ViewModel.Projects.CollectionChanged += (_, _) => SyncProjectSelection();

        ViewModel.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                // 開き直し (同じパス) もここに通知が来る
                case nameof(EditorViewModel.CurrentFile):
                    LoadDocument();
                    PostSyncTreeSelection();
                    break;
                case nameof(EditorViewModel.SelectedProject):
                    SyncProjectSelection();
                    break;
                case nameof(EditorViewModel.PrefersSourceView):
                case nameof(EditorViewModel.IsLiveEditorAvailable):
                    ShowActiveView();
                    break;
                case nameof(EditorViewModel.IsDiffViewActive):
                    if (ViewModel.IsDiffViewActive) _ = ShowDiffViewAsync();
                    else ShowActiveView();
                    break;
                case nameof(EditorViewModel.EditorFontSize):
                case nameof(EditorViewModel.EditorTextColor):
                    ApplyEditorTheme();
                    break;
            }
        };

        SyncProjectSelection();
        LoadDocument();
        PostSyncTreeSelection();
        Loaded += async (_, _) =>
        {
            try { await ViewModel.EnsureInitializedAsync(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _toastService.ShowError(ex.Message); }
            SyncProjectSelection();
        };
    }

    private Window? OwnerWindow => AppDialog.FindOwner(TopLevel.GetTopLevel(this) as Window);

    private static KeyModifiers CommandKey => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private static void SetKeyTooltip(Control control, string key)
        => control[!ToolTip.TipProperty] = control.GetResourceObservable(key,
            value => OperatingSystem.IsMacOS() ? (value as string)?.Replace("Ctrl+", "Cmd+") : value).ToBinding();

    private void SyncProjectSelection()
    {
        var selected = ViewModel.SelectedProject;
        ProjectComboBox.SelectedItem = selected != null && ViewModel.Projects.Contains(selected) ? selected : null;
    }

    // -------------------------------------------------------------------------
    // 編集欄
    // -------------------------------------------------------------------------
    private TextEditor CreateEditor()
    {
        var editor = new TextEditor
        {
            FontFamily = DialogParts.Mono,
            FontSize = 14,
            WordWrap = true,
            ShowLineNumbers = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(8),
        };
        editor.Options.AllowScrollBelowDocument = false;
        // 既定のリンクの色は暗い面で読めない
        var view = editor.TextArea.TextView;
        view[!AvaloniaEdit.Rendering.TextView.LinkTextForegroundBrushProperty] = view.GetResourceObservable("AppBlue").ToBinding();
        editor.TextChanged += (_, _) =>
        {
            if (!_loadingDocument) ViewModel.NotifyTextChanged(editor.Text);
        };
        editor.TextArea.AddHandler(PointerPressedEvent, OnEditorPointerPressed, RoutingStrategies.Tunnel);
        editor.TextArea.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);

        // 右クリックメニュー (Work Folder のパス挿入)
        var menu = new ContextMenu();
        menu.Opening += (_, _) => _ = FillEditorMenuAsync(menu);
        editor.ContextMenu = menu;
        return editor;
    }

    /// <summary>ViewModel の内容を編集欄に入れる。読み込みは変更として扱わず、元に戻す履歴も消す。</summary>
    private void LoadDocument()
    {
        var path = ViewModel.CurrentFile;
        _loadingDocument = true;
        try
        {
            _editor.Document = new TextDocument(string.IsNullOrEmpty(path) ? "" : ViewModel.EditorText);
        }
        finally
        {
            _loadingDocument = false;
        }
        _editor.IsReadOnly = string.IsNullOrEmpty(path);
        _editor.ScrollToHome();
        _editor.SyntaxHighlighting = HighlightingFor(path);
        ShowActiveView();
    }

    private static bool IsMarkdown(string path) => Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown";

    private static IHighlightingDefinition? HighlightingFor(string path)
        => string.IsNullOrEmpty(path) ? null
            : IsMarkdown(path) ? MarkdownHighlighting.Definition
            : HighlightingManager.Instance.GetDefinitionByExtension(Path.GetExtension(path).ToLowerInvariant());

    private void ApplyEditorTheme()
    {
        Paint(_editor, TemplatedControl.BackgroundProperty, "EditorBackground");
        Paint(_editor, TextEditor.LineNumbersForegroundProperty, "AppSubtext0");
        if (Color.TryParse(ViewModel.EditorTextColor, out var color))
            _editor.Foreground = new SolidColorBrush(color);
        else
            Paint(_editor, TemplatedControl.ForegroundProperty, "EditorForeground");
        _editor.FontSize = ViewModel.EditorFontSize;
        ApplyPreviewTheme();
    }

    // 色の設定を消したあとにリソースへ戻せるよう、直接入れた値は先に外す
    private static void Paint(Control target, AvaloniaProperty property, string key)
    {
        target.ClearValue(property);
        target[!property] = target.GetResourceObservable(key).ToBinding();
    }

    /// <summary>選ばれている表示 (編集、プレビュー、Diff) を出す。</summary>
    private void ShowActiveView()
    {
        UpdateSegments();
        if (ViewModel.IsDiffViewActive) return;

        var preview = ViewModel.IsLiveViewActive;
        EditorHost.Content = _editor;
        if (!preview && !string.IsNullOrEmpty(ViewModel.CurrentFile) && _editor.Text != ViewModel.EditorText)
        {
            _loadingDocument = true;
            try { _editor.Document.Text = ViewModel.EditorText; }
            finally { _loadingDocument = false; }
        }
        EditorHost.IsVisible = !preview;
        Preview.IsVisible = preview;
        if (preview) RenderPreview();
    }

    private void UpdateSegments()
    {
        EditToggleButton.IsChecked = ViewModel.IsSourceViewActive;
        PreviewToggleButton.IsChecked = ViewModel.IsLiveViewActive;
        DiffToggleButton.IsChecked = ViewModel.IsDiffViewActive;
    }

    private void FocusActiveView()
    {
        if (!ViewModel.IsLiveViewActive) _editor.TextArea.Focus();
    }

    private void OnShowEditClick(object? sender, RoutedEventArgs e) => SwitchView(diff: false, source: true);

    private void OnShowPreviewClick(object? sender, RoutedEventArgs e) => SwitchView(diff: false, source: false);

    private void OnShowDiffClick(object? sender, RoutedEventArgs e) => SwitchView(diff: true, ViewModel.PrefersSourceView);

    private void SwitchView(bool diff, bool source)
    {
        ViewModel.PrefersSourceView = source;
        ViewModel.IsDiffViewActive = diff;
        UpdateSegments();
    }

    // -------------------------------------------------------------------------
    // ファイルの木
    // -------------------------------------------------------------------------
    private void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (FileTreeView.SelectedItem is not FileTreeNode node) return;
        if (node.IsDirectory || IsCurrent(node)) return;

        ViewModel.SelectedNode = node;
        // 未保存の確認は入れ子で待つので、選択の処理を抜けてから開く
        Dispatcher.UIThread.Post(async () =>
        {
            if (!ReferenceEquals(FileTreeView.SelectedItem, node) || IsCurrent(node)) return;
            await ViewModel.OpenFileAsync(node.FullPath);
            // 編集を続けるときは、選択を開いたままのファイルに戻す
            if (ViewModel.IsDirty && !IsCurrent(node) && ReferenceEquals(FileTreeView.SelectedItem, node))
                SyncTreeSelection();
        });
    }

    // 木の選択は開いているファイルに合わせる。ノードの IsSelected との双方向の結び付けは、
    // 選び直しが互いに呼び合うので使わない
    private void SyncTreeSelection()
    {
        var current = AllNodes(ViewModel.TreeNodes).FirstOrDefault(IsCurrent);
        if (!ReferenceEquals(FileTreeView.SelectedItem, current)) FileTreeView.SelectedItem = current;
    }

    // 枝の展開と中身の追加が終わってから選ぶ
    private void PostSyncTreeSelection() => Dispatcher.UIThread.Post(SyncTreeSelection, DispatcherPriority.Loaded);

    private bool IsCurrent(FileTreeNode node)
        => string.Equals(node.FullPath, ViewModel.CurrentFile, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<FileTreeNode> AllNodes(IEnumerable<FileTreeNode> nodes)
        => nodes.SelectMany(n => AllNodes(n.Children).Prepend(n));

    private void OnFileTreeContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var node = FileTreeView.SelectedItem as FileTreeNode;
        AddObsidianNoteMenuItem.IsEnabled = ViewModel.CanAddObsidianNote(node);
        DeleteMenuItem.IsEnabled = ViewModel.CanDeleteObsidianNote(node) || CanDeleteDecisionLog(node);
    }

    private async void OnAddObsidianNote(object? sender, RoutedEventArgs e)
    {
        var node = FileTreeView.SelectedItem as FileTreeNode;
        if (!ViewModel.CanAddObsidianNote(node))
        {
            _toastService.ShowError(Loc.Get("Str_Editor_ObsidianAddInvalidLocation"));
            return;
        }

        var fileName = await ShowNewObsidianNoteDialog();
        if (string.IsNullOrWhiteSpace(fileName)) return;

        var result = await ViewModel.CreateObsidianNoteAsync(node, fileName);
        if (!result.Ok) _toastService.ShowError(Loc.Format("Str_Editor_NoteCreateFailedFormat", result.Error));
    }

    private async void OnDeleteNode(object? sender, RoutedEventArgs e)
    {
        var node = FileTreeView.SelectedItem as FileTreeNode;
        if (ViewModel.CanDeleteObsidianNote(node))
        {
            if (!await AppDialog.ConfirmAsync(OwnerWindow, Loc.Format("Str_Editor_DeleteTitleFormat", node!.Name),
                    Loc.Get("Str_Editor_DeleteNoteMessage"), Loc.Get("Str_Editor_DeleteNoteAction"), isDelete: true)) return;

            var result = ViewModel.DeleteObsidianNote(node);
            if (!result.Ok) _toastService.ShowError(Loc.Format("Str_Editor_DeleteFailedFormat", node.Name, result.Error));
            return;
        }

        if (CanDeleteDecisionLog(node))
        {
            ViewModel.DeleteDecisionLogCommand.Execute(node);
            return;
        }

        _toastService.ShowError(Loc.Get("Str_Editor_DeleteNotAllowed"));
    }

    private static bool CanDeleteDecisionLog(FileTreeNode? node)
        => node is { IsDirectory: false } && node.FullPath.Contains("decision_log", StringComparison.OrdinalIgnoreCase);

    // -------------------------------------------------------------------------
    // キー操作と検索
    // -------------------------------------------------------------------------
    private async void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == CommandKey && e.Key is Key.S or Key.D or Key.F)
        {
            e.Handled = true;
            switch (e.Key)
            {
                case Key.S:
                    await ViewModel.SaveAsync();
                    break;
                case Key.D:
                    ViewModel.IsDiffViewActive = !ViewModel.IsDiffViewActive;
                    break;
                case Key.F:
                    ViewModel.IsSearchBarVisible = !ViewModel.IsSearchBarVisible;
                    if (ViewModel.IsSearchBarVisible) Dispatcher.UIThread.Post(() => SearchTextBox.Focus(), DispatcherPriority.Input);
                    else FocusActiveView();
                    break;
            }
        }
        else if (e.Key == Key.Escape && ViewModel.IsSearchBarVisible)
        {
            e.Handled = true;
            CloseSearch();
        }
    }

    private void CloseSearch()
    {
        ViewModel.IsSearchBarVisible = false;
        FocusActiveView();
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        FindText(forward: e.KeyModifiers != KeyModifiers.Shift);
        e.Handled = true;
    }

    private void OnSearchNext(object? sender, RoutedEventArgs e) => FindText(true);

    private void OnSearchPrev(object? sender, RoutedEventArgs e) => FindText(false);

    private void OnSearchClose(object? sender, RoutedEventArgs e) => CloseSearch();

    private void FindText(bool forward)
    {
        var query = ViewModel.SearchText;
        if (string.IsNullOrEmpty(query)) return;
        if (ViewModel.IsLiveViewActive)
        {
            FindInPreview(query, forward);
            return;
        }
        var text = _editor.Text;
        if (ViewModel.IsDiffViewActive || text.Length == 0) return;
        var start = Math.Clamp(_editor.CaretOffset, 0, text.Length);
        var index = forward
            ? text.IndexOf(query, Math.Min(text.Length, start + 1), StringComparison.OrdinalIgnoreCase)
            : start > 0 ? text.LastIndexOf(query, start - 1, StringComparison.OrdinalIgnoreCase) : -1;
        if (index < 0)
            index = forward
                ? text.IndexOf(query, 0, StringComparison.OrdinalIgnoreCase)
                : text.LastIndexOf(query, text.Length - 1, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return;

        _editor.Select(index, query.Length);
        _editor.CaretOffset = index;
        _editor.ScrollToLine(_editor.Document.GetLineByOffset(index).LineNumber);
    }

    // -------------------------------------------------------------------------
    // Work Folder のパス挿入
    // -------------------------------------------------------------------------
    private async Task FillEditorMenuAsync(ContextMenu menu)
    {
        try
        {
            // 項目がないメニューは開かないので、先に 1 つ入れておく
            menu.Items.Clear();
            menu.Items.Add(new MenuItem { Header = Loc.Get("Str_Editor_InsertWorkFolderPath"), IsEnabled = false });

            var currentFile = ViewModel.CurrentFile;
            var folders = await Task.Run(() => FindWorkFolders(currentFile));
            if (folders.Count == 0)
            {
                menu.Items.Clear();
                menu.Items.Add(new MenuItem { Header = Loc.Get("Str_Editor_NoWorkFolders"), IsEnabled = false });
                return;
            }

            menu.Items.Add(new Separator());
            foreach (var folder in folders)
            {
                // 「_」がアクセスキーの印にならないよう TextBlock で渡す
                var item = new MenuItem { Header = new TextBlock { Text = Path.GetFileName(folder) } };
                item.Click += (_, _) => InsertWorkFolderLink(folder);
                menu.Items.Add(item);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EditorPage] FillEditorMenuAsync failed: {ex}");
            _toastService.ShowError($"Failed to load work folders: {ex.Message}");
        }
    }

    private static List<string> FindWorkFolders(string currentFile)
    {
        if (string.IsNullOrEmpty(currentFile) || Path.GetDirectoryName(currentFile) is not { } startDir) return [];

        var current = new DirectoryInfo(startDir);
        while (current != null && !Directory.Exists(Path.Combine(current.FullName, "shared", "_work")))
            current = current.Parent;
        if (current == null) return [];

        var pattern = new Regex(@"^\d{8}_");
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        return Directory
            .EnumerateDirectories(Path.Combine(current.FullName, "shared", "_work"), "*", options)
            .Where(d => pattern.IsMatch(Path.GetFileName(d)))
            .OrderByDescending(d => Path.GetFileName(d))
            .Take(30)
            .ToList();
    }

    private void InsertWorkFolderLink(string folderPath)
    {
        if (_editor.IsReadOnly || !ViewModel.IsSourceViewActive) return;
        _editor.Document.Insert(_editor.CaretOffset, $"[{Path.GetFileName(folderPath)}]({folderPath})");
        _editor.TextArea.Focus();
    }

    // -------------------------------------------------------------------------
    // リンク
    // -------------------------------------------------------------------------
    private static readonly HashSet<string> SafeOpenFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".txt", ".log", ".csv", ".tsv", ".json", ".yaml", ".yml", ".toml", ".ini",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".rtf",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico",
        ".mp3", ".wav", ".m4a", ".mp4", ".mov", ".zip"
    };

    private static bool IsNetworkPath(string path)
        => path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);

    /// <summary>文書内のリンク先を検査してから開く。</summary>
    private void OpenLink(string target)
    {
        var rel = target.Trim();
        if (Regex.IsMatch(rel, "^https?://", RegexOptions.IgnoreCase))
        {
            if (!Uri.TryCreate(rel, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                _toastService.ShowError("Blocked invalid URL.");
                return;
            }
            try { OsShell.OpenUrl(uri.AbsoluteUri); }
            catch (Exception ex) { _toastService.ShowError($"Failed to open URL: {ex.Message}"); }
            return;
        }

        if (string.IsNullOrEmpty(rel) || rel.Contains('\0')) return;

        // UNC パスと、ファイル以外の URI スキーム (mailto:, javascript:, file: など) は開かない
        if (IsNetworkPath(rel))
        {
            _toastService.ShowError("Blocked opening UNC or network path.");
            return;
        }
        if (Regex.IsMatch(rel, @"^[a-zA-Z][a-zA-Z0-9+.-]+:"))
        {
            _toastService.ShowError("Unsupported link scheme.");
            return;
        }
        if (rel.Length >= 2 && char.IsLetter(rel[0]) && rel[1] == ':' && (rel.Length == 2 || rel[2] is not ('\\' or '/')))
        {
            _toastService.ShowError("Blocked invalid drive-relative path.");
            return;
        }

        try
        {
            string absPath;
            if (Path.IsPathRooted(rel))
                absPath = Path.GetFullPath(rel);
            else if (Path.GetDirectoryName(ViewModel.CurrentFile) is { Length: > 0 } baseDir)
                absPath = Path.GetFullPath(Path.Combine(baseDir, rel));
            else
                return;

            if (IsNetworkPath(absPath))
            {
                _toastService.ShowError("Blocked opening UNC or network path.");
                return;
            }
            if (!ViewModel.TryResolveManagedLinkPath(absPath, out var resolvedPath, out var error))
            {
                _toastService.ShowError(error);
                return;
            }
            if (IsNetworkPath(resolvedPath))
            {
                _toastService.ShowError("Blocked opening UNC or network path.");
                return;
            }

            if (Directory.Exists(resolvedPath))
            {
                OsShell.OpenFolder(resolvedPath);
            }
            else if (File.Exists(resolvedPath))
            {
                var ext = Path.GetExtension(resolvedPath);
                if (!SafeOpenFileExtensions.Contains(ext))
                {
                    _toastService.ShowError($"Blocked opening unsupported or potentially unsafe file type: '{ext}'.");
                    return;
                }
                OsShell.OpenUrl(resolvedPath);
            }
        }
        catch (Exception ex)
        {
            _toastService.ShowError($"Failed to open link: {ex.Message}");
        }
    }

    // -------------------------------------------------------------------------
    // Diff ビュー
    // -------------------------------------------------------------------------
    private async Task ShowDiffViewAsync()
    {
        UpdateSegments();
        var file = ViewModel.CurrentFile;
        if (string.IsNullOrEmpty(file)) return;

        try
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("current_focus.md", StringComparison.OrdinalIgnoreCase))
            {
                var histDir = Path.Combine(Path.GetDirectoryName(file)!, "focus_history");
                var snapshots = Directory.Exists(histDir)
                    ? Directory.GetFiles(histDir, "*.md").OrderByDescending(f => Path.GetFileNameWithoutExtension(f)).ToList()
                    : [];
                if (snapshots.Count == 0)
                {
                    ViewModel.IsDiffViewActive = false;
                    _toastService.ShowError(Loc.Get("Str_Editor_DiffNoSnapshots"));
                    return;
                }

                var selected = await ShowSnapshotPickerDialog(snapshots);
                if (selected == null)
                {
                    ViewModel.IsDiffViewActive = false;
                    return;
                }
                // 選んでいる間に切り替わっていたら出さない
                if (!ViewModel.IsDiffViewActive || ViewModel.CurrentFile != file) return;
                RenderDiff(File.ReadAllText(selected), ViewModel.EditorText,
                    Loc.Format("Str_Editor_DiffHeaderFocusFormat", Path.GetFileName(selected)));
            }
            else
            {
                if (ViewModel.EditorText == ViewModel.OriginalContent)
                {
                    ViewModel.IsDiffViewActive = false;
                    _toastService.ShowError(Loc.Get("Str_Editor_DiffNoUnsavedChanges"));
                    return;
                }
                RenderDiff(ViewModel.OriginalContent, ViewModel.EditorText,
                    Loc.Format("Str_Editor_DiffHeaderUnsavedFormat", fileName));
            }
        }
        catch (Exception ex)
        {
            ViewModel.IsDiffViewActive = false;
            _toastService.ShowError(ex.Message);
        }
    }

    private void RenderDiff(string previous, string current, string headerText)
    {
        if (_diffViewer == null)
        {
            _diffViewer = ProposalReviewDialog.CreateViewer();
            _diffViewer.ShowLineNumbers = true;
            _diffViewer.TextArea.TextView.BackgroundRenderers.Add(_diffRenderer);
        }

        var text = new System.Text.StringBuilder();
        var lineTypes = new Dictionary<int, ChangeType>();
        text.AppendLine(headerText);
        text.AppendLine(new string('─', Math.Min(headerText.Length + 20, 120)));
        var lineNumber = 2;
        foreach (var line in new InlineDiffBuilder(new Differ()).BuildDiffModel(previous, current).Lines)
        {
            lineNumber++;
            var mark = line.Type switch
            {
                ChangeType.Inserted => "+ ",
                ChangeType.Deleted => "- ",
                ChangeType.Modified => "~ ",
                ChangeType.Imaginary => "",
                _ => "  ",
            };
            if (line.Type != ChangeType.Unchanged) lineTypes[lineNumber] = line.Type;
            text.AppendLine(line.Type == ChangeType.Imaginary ? "" : mark + line.Text);
        }

        _diffRenderer.SetLineTypes(lineTypes);
        _diffViewer.Text = text.ToString();
        _diffViewer.SyntaxHighlighting = IsMarkdown(ViewModel.CurrentFile) ? MarkdownHighlighting.Definition : null;
        EditorHost.Content = _diffViewer;
        Preview.IsVisible = false;
        EditorHost.IsVisible = true;
    }
}
