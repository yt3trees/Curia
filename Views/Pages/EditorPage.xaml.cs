using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MediaColor = System.Windows.Media.Color;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;
using ICSharpCode.AvalonEdit.Highlighting;
using DiffPlex;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using Wpf.Ui.Controls;
using Curia.Helpers;
using Curia.ViewModels;
using Curia.Views;
using Curia.Views.Controls;
using Curia.Services;
using WpfUserControl = System.Windows.Controls.UserControl;
using WpfKeyEventHandler = System.Windows.Input.KeyEventHandler;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Curia.Views.Pages;

public partial class EditorPage : WpfUserControl, INavigableView<EditorViewModel>
{
    public EditorViewModel ViewModel { get; }

    private readonly TextEditor _editor;
    private MarkdownLiveEditor? _liveEditor;
    private TextEditor? _diffViewer;
    private DiffLineBackgroundRenderer? _diffRenderer;
    private IHighlightingDefinition? _markdownDefinition;
    private readonly CaptureService _captureService;
    private readonly ToastService _toastService;

    public EditorPage(EditorViewModel viewModel, CaptureService captureService, ToastService toastService)
    {
        ViewModel = viewModel;
        _captureService = captureService;
        _toastService = toastService;
        DataContext = ViewModel;

        // AvalonEdit インスタンスを生成
        _editor = new TextEditor
        {
            FontFamily = new System.Windows.Media.FontFamily("JetBrains Mono, Cascadia Mono, Consolas"),
            FontSize = 14,
            WordWrap = true,
            ShowLineNumbers = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        AddBottomViewportPadding(_editor);

        // テキスト変更イベント
        _editor.TextChanged += (s, e) =>
        {
            ViewModel.NotifyTextChanged(_editor.Text);
        };

        // Ctrl+Click でリンクをブラウザで開く
        _editor.TextArea.PreviewMouseDown += OnEditorMouseDown;
        _editor.PreviewMouseWheel += OnEditorPreviewMouseWheel;

        InitializeComponent();

        // ContentPresenter に AvalonEdit をバインド
        EditorHost.Content = _editor;

        // 右クリックコンテキストメニュー (Work Folder パス挿入)
        var contextMenu = new ContextMenu();
        contextMenu.Opened += OnEditorContextMenuOpened;
        _editor.ContextMenu = contextMenu;

        // 整形表示の編集欄 (WebView2)
        ViewModel.IsLiveEditorAvailable = MarkdownLiveEditor.IsRuntimeAvailable();
        ViewModel.FlushEditor = () => _liveEditor != null && ViewModel.IsLiveViewActive
            ? _liveEditor.FlushAsync()
            : Task.CompletedTask;

        // decision_log 新規入力ダイアログ
        ViewModel.RequestNewDecisionLogName = ShowNewDecisionLogDialog;

        // Update Focus ダイアログ
        ViewModel.RequestWorkstreamSelection = ShowWorkstreamSelectionDialogAsync;
        ViewModel.RequestFocusUpdateApproval = (proposal, refineFunc) =>
            ShowFocusUpdateProposalDialogAsync(proposal, refineFunc);
        ViewModel.ShowScrollableError = ShowScrollableErrorDialog;

        // AI Decision Log ダイアログ
        ViewModel.RequestAiDecisionLogInput = (candidates, prefill) => ShowAiDecisionLogInputDialogAsync(candidates, prefill);
        ViewModel.RequestDecisionLogPreview = (draft, refineFunc) =>
            ShowDecisionLogPreviewDialogAsync(draft, refineFunc);

        // Meeting Notes Import ダイアログ
        ViewModel.RequestMeetingNotesInput   = ShowMeetingNotesInputDialogAsync;
        ViewModel.RequestMeetingNotesPreview = (result, project, workstreamId) =>
            ShowMeetingNotesPreviewDialogAsync(result, project, workstreamId);

        // キーバインド:
        // handledEventsToo=true で子コントロールが処理済みのキーも捕捉する。
        AddHandler(Keyboard.PreviewKeyDownEvent, new WpfKeyEventHandler(OnPageKeyDown), handledEventsToo: true);

        // CurrentFile が変わったら必ずエディタ同期 + ハイライト適用
        // (OpenFileAndSelectNodeAsync 経由で SelectedItemChanged が発火しないケースをカバー)
        ViewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(EditorViewModel.CurrentFile)
                && !string.IsNullOrEmpty(ViewModel.CurrentFile))
            {
                _editor.Text = ViewModel.EditorText;
                ApplyHighlighting(ViewModel.CurrentFile);
                _liveEditor?.Load(ViewModel.EditorText);
                ShowActiveEditor();
            }
            else if (e.PropertyName is nameof(EditorViewModel.PrefersSourceView) or nameof(EditorViewModel.IsLiveEditorAvailable))
            {
                ShowActiveEditor();
            }
            else if (e.PropertyName == nameof(EditorViewModel.IsDiffViewActive))
            {
                if (ViewModel.IsDiffViewActive)
                    ShowDiffView();
                else
                    HideDiffView();
            }
            else if (e.PropertyName == nameof(EditorViewModel.EditorFontSize))
            {
                _editor.FontSize = ViewModel.EditorFontSize;
                ApplyEditorTheme();
            }
            else if (e.PropertyName == nameof(EditorViewModel.EditorTextColor))
            {
                ApplyEditorTheme();
            }
        };
    }

    // -------------------------------------------------------------------------
    // ページロード
    // -------------------------------------------------------------------------
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // ハイライト定義を一度だけ登録
        RegisterMarkdownHighlighting();

        await ViewModel.EnsureInitializedAsync();
        ApplyEditorTheme();
        _editor.FontSize = ViewModel.EditorFontSize;
    }

    private void ApplyEditorTheme()
    {
        try
        {
            var bg = Application.Current.Resources["EditorBackground"] as System.Windows.Media.SolidColorBrush;
            var fg = ParseHexColor(ViewModel.EditorTextColor)
                  ?? Application.Current.Resources["EditorForeground"] as System.Windows.Media.SolidColorBrush
                  ?? new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#c9d1d9"));

            bg ??= new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#0d1117"));

            _editor.Background = bg;
            _editor.Foreground = fg;
            _editor.Padding = new Thickness(8, 8, 8, 8);
            _editor.LineNumbersForeground = (Application.Current.Resources["AppSubtext0"] as System.Windows.Media.SolidColorBrush)
                ?? new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#5E6673"));
            _liveEditor?.ApplyAppearance(bg.Color, fg.Color, ViewModel.EditorFontSize);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EditorPage] テーマ適用エラー: {ex.Message}");
        }
    }

    private static System.Windows.Media.SolidColorBrush? ParseHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try { return new System.Windows.Media.SolidColorBrush((MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex)); }
        catch { return null; }
    }

    // -------------------------------------------------------------------------
    // Markdown ハイライト定義の登録
    // -------------------------------------------------------------------------
    private void RegisterMarkdownHighlighting()
    {
        if (_markdownDefinition != null) return;
        try
        {
            static HighlightingColor Clr(byte r, byte g, byte b) =>
                new() { Foreground = new SimpleHighlightingBrush(MediaColor.FromRgb(r, g, b)) };
            static HighlightingColor ClrBold(byte r, byte g, byte b) =>
                new() { Foreground = new SimpleHighlightingBrush(MediaColor.FromRgb(r, g, b)), FontWeight = FontWeights.Bold };
            static HighlightingColor ClrItalic(byte r, byte g, byte b) =>
                new() { Foreground = new SimpleHighlightingBrush(MediaColor.FromRgb(r, g, b)), FontStyle = FontStyles.Italic };
            static HighlightingColor ClrBoldItalic(byte r, byte g, byte b) =>
                new() { Foreground = new SimpleHighlightingBrush(MediaColor.FromRgb(r, g, b)), FontWeight = FontWeights.Bold, FontStyle = FontStyles.Italic };

            var heading    = ClrBold      (0xA5, 0xB4, 0xFC); // Soft indigo
            var code       = Clr          (0x7D, 0xD3, 0xFC); // Calm sky cyan
            var emphasis   = ClrItalic    (0xD8, 0xB4, 0xFE); // Soft lavender
            var strong     = ClrBold      (0xF1, 0xF5, 0xF9); // Crisp bright white
            var boldItalic = ClrBoldItalic(0xD8, 0xB4, 0xFE); // Soft lavender bold-italic
            var blockquote = Clr          (0x6E, 0xE7, 0xB7); // Soft emerald
            var link       = Clr          (0x81, 0x8C, 0xF8); // Linear indigo
            var list       = Clr          (0x94, 0xA3, 0xB8); // Muted slate
            var comment    = ClrItalic    (0x9A, 0x9A, 0xA0); // Muted gray italic (4.5:1 on the editor)

            var rs = new HighlightingRuleSet();

            // Headings
            rs.Rules.Add(new HighlightingRule { Color = heading,    Regex = new Regex(@"^\#{1,6}[^\n]*",   RegexOptions.Multiline) });
            // Block quote
            rs.Rules.Add(new HighlightingRule { Color = blockquote, Regex = new Regex(@"^\s*>.*",          RegexOptions.Multiline) });
            // Horizontal rule
            rs.Rules.Add(new HighlightingRule { Color = new HighlightingColor { Foreground = new SimpleHighlightingBrush(MediaColor.FromRgb(0x9A, 0x9A, 0xA0)) },
                                                Regex = new Regex(@"^(\-{3,}|\*{3,}|_{3,})\s*$", RegexOptions.Multiline) });
            // Image (before link)
            rs.Rules.Add(new HighlightingRule { Color = link, Regex = new Regex(@"!\[.*?\]\([^\)]*\)") });
            // Link
            rs.Rules.Add(new HighlightingRule { Color = link, Regex = new Regex(@"\[.*?\]\([^\)]*\)") });
            // Unordered list
            rs.Rules.Add(new HighlightingRule { Color = list, Regex = new Regex(@"^\s*[\*\+\-]\s", RegexOptions.Multiline) });
            // Ordered list
            rs.Rules.Add(new HighlightingRule { Color = list, Regex = new Regex(@"^\s*\d+\.\s",   RegexOptions.Multiline) });

            // HTML comment: <!-- ... -->
            rs.Spans.Add(new HighlightingSpan { StartColor = comment, SpanColor = comment, EndColor = comment,
                StartExpression = new Regex(@"<!--"), EndExpression = new Regex(@"-->") });

            // Fenced code block (before inline code)
            rs.Spans.Add(new HighlightingSpan { StartColor = code, SpanColor = code, EndColor = code,
                StartExpression = new Regex("```"), EndExpression = new Regex("```") });
            // Inline code
            rs.Spans.Add(new HighlightingSpan { StartColor = code, SpanColor = code, EndColor = code,
                StartExpression = new Regex("`"), EndExpression = new Regex("`") });
            // Bold italic: ***
            rs.Spans.Add(new HighlightingSpan { StartColor = boldItalic, SpanColor = boldItalic, EndColor = boldItalic,
                StartExpression = new Regex(@"\*\*\*"), EndExpression = new Regex(@"\*\*\*") });
            // Bold: **
            rs.Spans.Add(new HighlightingSpan { StartColor = strong, SpanColor = strong, EndColor = strong,
                StartExpression = new Regex(@"\*\*"), EndExpression = new Regex(@"\*\*") });
            // Italic: *
            rs.Spans.Add(new HighlightingSpan { StartColor = emphasis, SpanColor = emphasis, EndColor = emphasis,
                StartExpression = new Regex(@"\*"), EndExpression = new Regex(@"\*") });

            _markdownDefinition = new MarkdownHighlightingDefinition(rs);
            System.Diagnostics.Debug.WriteLine("[EditorPage] Markdown ハイライト定義作成成功");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EditorPage] Markdown ハイライト定義エラー: {ex.Message}");
        }
    }

    private void ApplyHighlighting(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLower();
        if (ext is ".md" or ".markdown")
        {
            if (_markdownDefinition == null)
                RegisterMarkdownHighlighting();
            _editor.SyntaxHighlighting = _markdownDefinition;
        }
        else
        {
            _editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinitionByExtension(ext);
        }
    }

    private sealed class MarkdownHighlightingDefinition : IHighlightingDefinition
    {
        private readonly HighlightingRuleSet _mainRuleSet;
        public MarkdownHighlightingDefinition(HighlightingRuleSet mainRuleSet) => _mainRuleSet = mainRuleSet;
        public string Name => "Markdown";
        public HighlightingRuleSet MainRuleSet => _mainRuleSet;
        public IEnumerable<HighlightingColor> NamedHighlightingColors => [];
        public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();
        public HighlightingColor GetNamedColor(string name) => null!;
        public HighlightingRuleSet GetNamedRuleSet(string name) => null!;
    }

    // -------------------------------------------------------------------------
    // イベントハンドラ
    // -------------------------------------------------------------------------
    private async void OnProjectSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        await Task.CompletedTask;
    }

    private async void OnTreeSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FileTreeNode node && !node.IsDirectory)
        {
            ViewModel.SelectedNode = node;
            await ViewModel.OpenFileAsync(node.FullPath);
            // CurrentFile PropertyChanged がエディタ同期とハイライト適用を担う
        }
    }

    private void OnTreeItemPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is System.Windows.Controls.TreeViewItem treeViewItem)
            treeViewItem.IsSelected = true;
    }

    private void OnFileTreeContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;

        var selectedNode = FileTreeView.SelectedItem as FileTreeNode;
        var addItem = menu.Items.OfType<System.Windows.Controls.MenuItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, "AddObsidianNote", StringComparison.Ordinal));
        var deleteItem = menu.Items.OfType<System.Windows.Controls.MenuItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, "DeleteNode", StringComparison.Ordinal));

        if (addItem != null)
            addItem.IsEnabled = ViewModel.CanAddObsidianNote(selectedNode);
        if (deleteItem != null)
            deleteItem.IsEnabled = ViewModel.CanDeleteObsidianNote(selectedNode) || CanDeleteDecisionLog(selectedNode);
    }

    private async void OnAddObsidianNote(object sender, RoutedEventArgs e)
    {
        var selectedNode = FileTreeView.SelectedItem as FileTreeNode;
        if (!ViewModel.CanAddObsidianNote(selectedNode))
        {
            _toastService.ShowError(Loc.Get("Str_Editor_ObsidianAddInvalidLocation"));
            return;
        }

        var fileName = await ShowNewObsidianNoteDialog();
        if (string.IsNullOrWhiteSpace(fileName)) return;

        var result = await ViewModel.CreateObsidianNoteAsync(selectedNode, fileName);
        if (!result.Ok)
        {
            _toastService.ShowError(Loc.Format("Str_Editor_NoteCreateFailedFormat", result.Error));
        }
    }

    private void OnDeleteNode(object sender, RoutedEventArgs e)
    {
        var selectedNode = FileTreeView.SelectedItem as FileTreeNode;
        if (ViewModel.CanDeleteObsidianNote(selectedNode))
        {
            if (!AppDialog.Confirm(Window.GetWindow(this), Loc.Format("Str_Editor_DeleteTitleFormat", selectedNode!.Name),
                    Loc.Get("Str_Editor_DeleteNoteMessage"),
                    Loc.Get("Str_Editor_DeleteNoteAction"), isDelete: true)) return;

            var result = ViewModel.DeleteObsidianNote(selectedNode);
            if (!result.Ok)
            {
                _toastService.ShowError(Loc.Format("Str_Editor_DeleteFailedFormat", selectedNode.Name, result.Error));
            }
            return;
        }

        if (CanDeleteDecisionLog(selectedNode))
        {
            ViewModel.DeleteDecisionLogCommand.Execute(selectedNode);
            return;
        }

        _toastService.ShowError(Loc.Get("Str_Editor_DeleteNotAllowed"));
    }

    private static bool CanDeleteDecisionLog(FileTreeNode? node)
    {
        if (node == null || node.IsDirectory) return false;
        return node.FullPath.Contains("decision_log", StringComparison.OrdinalIgnoreCase);
    }

    private async void OnPageKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.S:
                    e.Handled = true;
                    ViewModel.NotifyTextChanged(CurrentText);
                    await ViewModel.SaveAsync();
                    break;
                case Key.D:
                    e.Handled = true;
                    ViewModel.IsDiffViewActive = !ViewModel.IsDiffViewActive;
                    break;
                case Key.F:
                    e.Handled = true;
                    if (ViewModel.IsSearchBarVisible)
                    {
                        ViewModel.IsSearchBarVisible = false;
                        FocusActiveEditor();
                    }
                    else
                    {
                        ViewModel.IsSearchBarVisible = true;
                        SearchTextBox.Focus();
                    }
                    break;
            }
        }
        else if (e.Key == Key.Escape && ViewModel.IsSearchBarVisible)
        {
            ViewModel.IsSearchBarVisible = false;
            FocusActiveEditor();
            e.Handled = true;
        }
    }

    // -------------------------------------------------------------------------
    // 検索・リンク・ダイアログ
    // -------------------------------------------------------------------------
    private void OnSearchKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter) { FindText(forward: Keyboard.Modifiers != ModifierKeys.Shift); e.Handled = true; }
        else if (e.Key == Key.Escape) { ViewModel.IsSearchBarVisible = false; FocusActiveEditor(); e.Handled = true; }
    }

    private void OnSearchNext(object sender, RoutedEventArgs e)
    {
        FindText(true);
    }

    private void OnSearchPrev(object sender, RoutedEventArgs e)
    {
        FindText(false);
    }
    private void OnSearchClose(object sender, RoutedEventArgs e) { ViewModel.IsSearchBarVisible = false; FocusActiveEditor(); }

    private void FindText(bool forward)
    {
        var query = ViewModel.SearchText;
        if (string.IsNullOrEmpty(query)) return;
        if (_liveEditor != null && ViewModel.IsLiveViewActive)
        {
            _liveEditor.Find(query, forward);
            return;
        }
        var text = _editor.Text;
        if (text.Length == 0) return;
        var start = Math.Clamp(_editor.CaretOffset, 0, text.Length);
        int idx = forward
            ? text.IndexOf(query, Math.Min(text.Length, start + 1), StringComparison.OrdinalIgnoreCase)
            : (start > 0
                ? text.LastIndexOf(query, start - 1, StringComparison.OrdinalIgnoreCase)
                : -1);

        if (idx < 0)
            idx = forward
                ? text.IndexOf(query, 0, StringComparison.OrdinalIgnoreCase)
                : text.LastIndexOf(query, text.Length - 1, StringComparison.OrdinalIgnoreCase);

        if (idx >= 0)
        {
            _editor.Select(idx, query.Length);
            _editor.CaretOffset = idx;
            _editor.ScrollToLine(_editor.Document.GetLineByOffset(idx).LineNumber);
        }
    }

    // -------------------------------------------------------------------------
    // 右クリックコンテキストメニュー (Work Folder パス挿入)
    // -------------------------------------------------------------------------
    private async void OnEditorContextMenuOpened(object sender, RoutedEventArgs e)
    {
        try
        {
            var menu = (ContextMenu)sender;
            menu.Items.Clear();

            var folders = await Task.Run(() => FindWorkFolders());
            if (folders.Count == 0)
            {
                menu.Items.Add(new System.Windows.Controls.MenuItem { Header = Loc.Get("Str_Editor_NoWorkFolders"), IsEnabled = false });
                return;
            }

            var header = new System.Windows.Controls.MenuItem { Header = Loc.Get("Str_Editor_InsertWorkFolderPath"), IsEnabled = false };
            menu.Items.Add(header);
            menu.Items.Add(new Separator());

            foreach (var folder in folders)
            {
                var item = new System.Windows.Controls.MenuItem { Header = Path.GetFileName(folder) };
                var captured = folder;
                item.Click += (s, args) => InsertWorkFolderLink(captured);
                menu.Items.Add(item);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EditorPage] OnEditorContextMenuOpened failed: {ex}");
            _toastService.ShowError($"Failed to load work folders: {ex.Message}");
        }
    }

    private List<string> FindWorkFolders()
    {
        var startDir = string.IsNullOrEmpty(ViewModel.CurrentFile)
            ? null
            : Path.GetDirectoryName(ViewModel.CurrentFile);

        if (startDir == null) return [];

        string? projectRoot = null;
        var current = new DirectoryInfo(startDir);
        while (current != null)
        {
            var sharedWork = Path.Combine(current.FullName, "shared", "_work");
            if (Directory.Exists(sharedWork)) { projectRoot = current.FullName; break; }
            current = current.Parent;
        }

        if (projectRoot == null) return [];

        var workRoot = Path.Combine(projectRoot, "shared", "_work");
        if (!Directory.Exists(workRoot)) return [];
        var pattern = new Regex(@"^\d{8}_");

        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true
        };

        var result = Directory
            .EnumerateDirectories(workRoot, "*", enumOptions)
            .Where(d => pattern.IsMatch(Path.GetFileName(d)))
            .OrderByDescending(d => Path.GetFileName(d))
            .Take(30)
            .ToList();

        return result;
    }

    private void InsertWorkFolderLink(string folderPath)
    {
        var name = Path.GetFileName(folderPath);
        var link = $"[{name}]({folderPath})";
        if (_liveEditor != null && ViewModel.IsLiveViewActive)
        {
            _liveEditor.InsertText(link);
            return;
        }
        _editor.Document.Insert(_editor.CaretOffset, link);
        _editor.Focus();
    }

    private static readonly HashSet<string> SafeOpenFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".txt", ".log", ".csv", ".tsv", ".json", ".yaml", ".yml", ".toml", ".ini",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".rtf",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico",
        ".mp3", ".wav", ".m4a", ".mp4", ".mov", ".zip"
    };

    private void OnEditorMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || e.ChangedButton != MouseButton.Left) return;
        var pos = _editor.GetPositionFromPoint(e.GetPosition(_editor));
        if (pos == null) return;
        var offset = _editor.Document.GetOffset(pos.Value.Line, pos.Value.Column);
        var line = _editor.Document.GetLineByOffset(offset);
        var lineText = _editor.Document.GetText(line.Offset, line.Length);

        var urlMatch = System.Text.RegularExpressions.Regex.Match(lineText, @"\[.*?\]\((https?://[^\)]+)\)");
        if (urlMatch.Success)
        {
            e.Handled = true;
            OpenLink(urlMatch.Groups[1].Value);
            return;
        }

        var pathMatch = System.Text.RegularExpressions.Regex.Match(lineText, @"\[.*?\]\((?!https?://)([^\)]+)\)");
        if (!pathMatch.Success) return;

        e.Handled = true;
        OpenLink(pathMatch.Groups[1].Value);
    }

    /// <summary>文書内のリンク先を検査してから開く。</summary>
    private void OpenLink(string target)
    {
        if (Regex.IsMatch(target.Trim(), "^https?://", RegexOptions.IgnoreCase))
        {
            var rawUrl = target.Trim();
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                _toastService.ShowError("Blocked invalid URL.");
                return;
            }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Failed to open URL: {ex.Message}");
            }
            return;
        }

        var rel = target.Trim();
        if (string.IsNullOrEmpty(rel) || rel.Contains('\0')) return;

        // Block UNC/device paths and non-file URI schemes (e.g., mailto:, javascript:, file:, ms-msdt:)
        if (rel.StartsWith(@"\\", StringComparison.Ordinal) || rel.StartsWith("//", StringComparison.Ordinal))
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
            {
                absPath = Path.GetFullPath(rel);
            }
            else if (!string.IsNullOrEmpty(ViewModel.CurrentFile))
            {
                var baseDir = Path.GetDirectoryName(ViewModel.CurrentFile);
                if (string.IsNullOrEmpty(baseDir)) return;
                absPath = Path.GetFullPath(Path.Combine(baseDir, rel));
            }
            else
            {
                return;
            }

            if (absPath.StartsWith(@"\\", StringComparison.Ordinal) || absPath.StartsWith("//", StringComparison.Ordinal))
            {
                _toastService.ShowError("Blocked opening UNC or network path.");
                return;
            }

            if (!ViewModel.TryResolveManagedLinkPath(absPath, out var resolvedPath, out var error))
            {
                _toastService.ShowError(error);
                return;
            }

            if (resolvedPath.StartsWith(@"\\", StringComparison.Ordinal) || resolvedPath.StartsWith("//", StringComparison.Ordinal))
            {
                _toastService.ShowError("Blocked opening UNC or network path.");
                return;
            }

            if (Directory.Exists(resolvedPath))
            {
                var psi = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                psi.ArgumentList.Add(resolvedPath);
                System.Diagnostics.Process.Start(psi);
            }
            else if (File.Exists(resolvedPath))
            {
                var ext = Path.GetExtension(resolvedPath);
                if (!SafeOpenFileExtensions.Contains(ext))
                {
                    _toastService.ShowError($"Blocked opening unsupported or potentially unsafe file type: '{ext}'.");
                    return;
                }
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(resolvedPath) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            _toastService.ShowError($"Failed to open link: {ex.Message}");
        }
    }

    private void OnEditorPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;

        var scrollViewer = FindVisualChild<ScrollViewer>(_editor);
        if (scrollViewer == null || scrollViewer.ScrollableWidth <= 0) return;

        const double horizontalStep = 48d;
        var direction = e.Delta > 0 ? -1d : 1d;
        scrollViewer.ScrollToHorizontalOffset(scrollViewer.HorizontalOffset + (direction * horizontalStep));
        e.Handled = true;
    }

    private static TChild? FindVisualChild<TChild>(DependencyObject parent)
        where TChild : DependencyObject
    {
        var childCount = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < childCount; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is TChild typedChild)
            {
                return typedChild;
            }

            var nestedChild = FindVisualChild<TChild>(child);
            if (nestedChild != null)
            {
                return nestedChild;
            }
        }

        return null;
    }

    // -------------------------------------------------------------------------
    // Diff ビュー
    // -------------------------------------------------------------------------
    private void EnsureDiffViewer()
    {
        if (_diffViewer != null) return;

        _diffViewer = new TextEditor
        {
            FontFamily = new System.Windows.Media.FontFamily("JetBrains Mono, Cascadia Mono, Consolas"),
            FontSize = 14,
            WordWrap = false,
            ShowLineNumbers = true,
            IsReadOnly = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        AddBottomViewportPadding(_diffViewer);

        // テーマ適用
        var bg = Application.Current.Resources["EditorBackground"] as System.Windows.Media.SolidColorBrush;
        var fg = Application.Current.Resources["EditorForeground"] as System.Windows.Media.SolidColorBrush;
        _diffViewer.Background = bg ?? new System.Windows.Media.SolidColorBrush((MediaColor)System.Windows.Media.ColorConverter.ConvertFromString("#0d1117"));
        _diffViewer.Foreground = fg ?? new System.Windows.Media.SolidColorBrush((MediaColor)System.Windows.Media.ColorConverter.ConvertFromString("#c9d1d9"));
        _diffViewer.LineNumbersForeground = (Application.Current.Resources["AppSubtext0"] as System.Windows.Media.SolidColorBrush)
            ?? new System.Windows.Media.SolidColorBrush((MediaColor)System.Windows.Media.ColorConverter.ConvertFromString("#8b949e"));

        _diffRenderer = new DiffLineBackgroundRenderer();
        _diffViewer.TextArea.TextView.BackgroundRenderers.Add(_diffRenderer);
    }

    private static void AddBottomViewportPadding(TextEditor editor)
    {
        editor.Options.AllowScrollBelowDocument = false;
        var margin = editor.TextArea.TextView.Margin;
        editor.TextArea.TextView.Margin = new Thickness(
            margin.Left,
            margin.Top,
            margin.Right,
            SystemParameters.HorizontalScrollBarHeight + 2);
    }

    private void ShowDiffView()
    {
        if (string.IsNullOrEmpty(ViewModel.CurrentFile)) return;

        var fileName = Path.GetFileName(ViewModel.CurrentFile);
        if (fileName.Equals("current_focus.md", StringComparison.OrdinalIgnoreCase))
        {
            var dir = Path.GetDirectoryName(ViewModel.CurrentFile)!;
            var histDir = Path.Combine(dir, "focus_history");
            var snapshots = GetFocusSnapshots(histDir);

            if (snapshots.Count == 0)
            {
                ViewModel.IsDiffViewActive = false;
                _toastService.ShowError(Loc.Get("Str_Editor_DiffNoSnapshots"));
                return;
            }

            var selected = ShowSnapshotPickerDialog(snapshots);
            if (selected == null)
            {
                ViewModel.IsDiffViewActive = false;
                return;
            }

            var previous = File.ReadAllText(selected);
            var current = ViewModel.EditorText ?? "";
            var headerText = Loc.Format("Str_Editor_DiffHeaderFocusFormat", Path.GetFileName(selected));
            RenderDiff(previous, current, headerText);
        }
        else
        {
            var previous = ViewModel.OriginalContent ?? "";
            var current = ViewModel.EditorText ?? "";

            if (current == previous)
            {
                ViewModel.IsDiffViewActive = false;
                _toastService.ShowError(Loc.Get("Str_Editor_DiffNoUnsavedChanges"));
                return;
            }

            var headerText = Loc.Format("Str_Editor_DiffHeaderUnsavedFormat", fileName);
            RenderDiff(previous, current, headerText);
        }
    }

    private void RenderDiff(string previous, string current, string headerText)
    {
        EnsureDiffViewer();

        var diffBuilder = new InlineDiffBuilder(new Differ());
        var diffResult = diffBuilder.BuildDiffModel(previous, current);

        var sb = new StringBuilder();
        var lineTypes = new Dictionary<int, ChangeType>();
        sb.AppendLine(headerText);
        sb.AppendLine(new string('─', Math.Min(headerText.Length + 20, 120)));
        int lineNum = 2;

        foreach (var line in diffResult.Lines)
        {
            lineNum++;
            switch (line.Type)
            {
                case ChangeType.Inserted:
                    sb.AppendLine("+ " + line.Text);
                    lineTypes[lineNum] = ChangeType.Inserted;
                    break;
                case ChangeType.Deleted:
                    sb.AppendLine("- " + line.Text);
                    lineTypes[lineNum] = ChangeType.Deleted;
                    break;
                case ChangeType.Modified:
                    sb.AppendLine("~ " + line.Text);
                    lineTypes[lineNum] = ChangeType.Modified;
                    break;
                case ChangeType.Imaginary:
                    sb.AppendLine();
                    lineTypes[lineNum] = ChangeType.Imaginary;
                    break;
                default:
                    sb.AppendLine("  " + line.Text);
                    break;
            }
        }

        _diffRenderer!.SetLineTypes(lineTypes);
        _diffViewer!.Text = sb.ToString();

        if (!string.IsNullOrEmpty(ViewModel.CurrentFile))
        {
            var ext = Path.GetExtension(ViewModel.CurrentFile).ToLower();
            if (ext is ".md" or ".markdown")
            {
                if (_markdownDefinition == null) RegisterMarkdownHighlighting();
                _diffViewer.SyntaxHighlighting = _markdownDefinition;
            }
        }

        EditorHost.Content = _diffViewer;
        LiveEditorHost.Visibility = Visibility.Collapsed;
        EditorHost.Visibility = Visibility.Visible;
    }

    private static List<string> GetFocusSnapshots(string histDir)
    {
        if (!Directory.Exists(histDir)) return [];
        return Directory.GetFiles(histDir, "*.md")
            .OrderByDescending(f => Path.GetFileNameWithoutExtension(f))
            .ToList();
    }

    private string? ShowSnapshotPickerDialog(List<string> snapshots)
    {
        var dialog = new AppDialog(Loc.Get("Str_Editor_SnapshotPickerTitle"), Window.GetWindow(this)) { Subtitle = "current_focus.md" };
        var list = dialog.Add(DialogParts.PickList(Loc.Get("Str_Editor_SnapshotPickerLabel")));
        foreach (var path in snapshots)
            list.Items.Add(DialogParts.PickItem(Path.GetFileNameWithoutExtension(path), path));

        // 今日のものは今の内容に近いので、その前のものを初めに選ぶ
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        list.SelectedIndex = Math.Max(0, snapshots.FindIndex(path =>
            !Path.GetFileNameWithoutExtension(path).Equals(today, StringComparison.OrdinalIgnoreCase)));

        string? result = null;
        void Pick()
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is not string path) return;
            result = path;
            dialog.Accept();
        }
        dialog.AddAction(Loc.Get("Str_Editor_CompareAction"), DialogAction.Primary, isDefault: true).Click += (_, _) => Pick();
        dialog.AddCancel();
        DialogParts.PickOnDoubleClick(list, Pick);
        dialog.Loaded += (_, _) => DialogParts.FocusSelected(list);
        dialog.ShowDialog();
        return result;
    }

    private void HideDiffView() => ShowActiveEditor();

    // -------------------------------------------------------------------------
    // 整形表示 / ソース表示
    // -------------------------------------------------------------------------
    /// <summary>いま編集している欄の内容。Diff の間は、直前まで編集していた内容 (ViewModel) を使う。</summary>
    private string CurrentText =>
        ViewModel.IsLiveViewActive && _liveEditor != null ? _liveEditor.Text
        : ViewModel.IsSourceViewActive ? _editor.Text
        : ViewModel.EditorText;

    /// <summary>選ばれている編集欄を出し、もう一方で編集した内容を引き継ぐ。</summary>
    private void ShowActiveEditor()
    {
        if (ViewModel.IsDiffViewActive) return;

        if (ViewModel.IsLiveViewActive)
        {
            var live = EnsureLiveEditor();
            if (live.Text != ViewModel.EditorText) live.Load(ViewModel.EditorText);
        }
        else
        {
            EditorHost.Content = _editor;
            if (_editor.Text != ViewModel.EditorText) _editor.Document.Text = ViewModel.EditorText;
        }
        LiveEditorHost.Visibility = ViewModel.IsLiveViewActive ? Visibility.Visible : Visibility.Collapsed;
        EditorHost.Visibility = ViewModel.IsLiveViewActive ? Visibility.Collapsed : Visibility.Visible;
    }

    private MarkdownLiveEditor EnsureLiveEditor()
    {
        if (_liveEditor != null) return _liveEditor;

        var live = _liveEditor = new MarkdownLiveEditor();
        live.TextChanged += (_, _) => ViewModel.NotifyTextChanged(live.Text);
        live.LinkClicked += (_, target) => OpenLink(target);
        live.MenuRequested += (_, _) =>
        {
            if (_editor.ContextMenu is not { } menu) return;
            menu.PlacementTarget = live;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        };
        live.Unavailable += (_, _) =>
        {
            ViewModel.IsLiveEditorAvailable = false;
            _toastService.ShowError(Loc.Get("Str_Editor_LiveUnavailable"));
        };
        LiveEditorHost.Content = live;
        ApplyEditorTheme();
        return live;
    }

    private void FocusActiveEditor()
    {
        if (ViewModel.IsLiveViewActive) _liveEditor?.FocusEditor();
        else _editor.Focus();
    }

    // 上の帯の切り替え。比べるものがなくて Diff に入れなかったときは、選択を元に戻す
    private void OnShowEditClick(object sender, RoutedEventArgs e) => SwitchView(diff: false, source: false);

    private void OnShowSourceClick(object sender, RoutedEventArgs e) => SwitchView(diff: false, source: true);

    private void OnShowDiffClick(object sender, RoutedEventArgs e) => SwitchView(diff: true, ViewModel.PrefersSourceView);

    private void SwitchView(bool diff, bool source)
    {
        ViewModel.PrefersSourceView = source;
        ViewModel.IsDiffViewActive = diff;
        foreach (var item in new[] { EditToggleButton, SourceToggleButton, DiffToggleButton })
            item.GetBindingExpression(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.UpdateTarget();
    }

    private void OnMoreClick(object sender, RoutedEventArgs e) => Helpers.MoreMenu.Open(sender);

    private void OnDeleteDecisionLog(object sender, RoutedEventArgs e)
    {
        if (FileTreeView.SelectedItem is FileTreeNode node && CanDeleteDecisionLog(node))
            ViewModel.DeleteDecisionLogCommand.Execute(node);
    }

    // -------------------------------------------------------------------------
    // スクロール可能なエラーダイアログ
    // -------------------------------------------------------------------------
    private void ShowScrollableErrorDialog(string title, string message)
        => AppDialog.ForText(Window.GetWindow(this), title, message, wrap: true).ShowDialog();

    // -------------------------------------------------------------------------
    // Update Focus ダイアログ
    // -------------------------------------------------------------------------
    private Task<(bool ok, string? wsId)> ShowWorkstreamSelectionDialogAsync(List<Curia.Models.WorkstreamInfo> workstreams)
    {
        var dialog = new AppDialog(Loc.Get("Str_Editor_WorkstreamDialogTitle"), Window.GetWindow(this));
        var list = dialog.Add(DialogParts.PickList(Loc.Get("Str_Editor_WorkstreamListLabel")));
        list.Items.Add(DialogParts.PickItem(Loc.Get("Str_Editor_WholeProject")));
        foreach (var workstream in workstreams)
            list.Items.Add(DialogParts.PickItem(
                string.IsNullOrWhiteSpace(workstream.Label) ? workstream.Id : workstream.Label, workstream.Id));
        list.SelectedIndex = 0;

        (bool ok, string? wsId) result = (false, null);
        void Pick()
        {
            if (list.SelectedItem is not ListBoxItem item) return;
            result = (true, item.Tag as string);
            dialog.Accept();
        }
        dialog.AddAction(Loc.Get("Str_Editor_ContinueAction"), DialogAction.Primary, isDefault: true).Click += (_, _) => Pick();
        dialog.AddCancel();
        DialogParts.PickOnDoubleClick(list, Pick);
        dialog.Loaded += (_, _) => DialogParts.FocusSelected(list);
        dialog.ShowDialog();
        return Task.FromResult(result);
    }

    private Task<(bool apply, string? content)> ShowFocusUpdateProposalDialogAsync(
        Curia.Models.FocusUpdateResult proposal,
        Func<string, string, Task<string>> refineFunc)
    {
        var backupInfo = proposal.BackupStatus == Curia.Models.BackupStatus.Created
            ? Loc.Format("Str_Editor_BackupCreatedFormat", System.IO.Path.GetFileName(proposal.BackupPath))
            : Loc.Get("Str_Editor_BackupSkipped");

        return ProposalReviewDialog.ShowAsync(
            Window.GetWindow(this),
            proposal,
            titleText:  Loc.Get("Str_Editor_UpdateFocus"),
            extraInfo:  backupInfo,
            refineFunc: refineFunc);
    }


    private Task<string?> ShowNewDecisionLogDialog()
    {
        return Task.FromResult(AskForName(Loc.Get("Str_Editor_NewDecisionLogTitle"), Loc.Get("Str_Editor_NewDecisionLogLabel"), Loc.Get("Str_Editor_CreateLogAction")));
    }

    private Task<string?> ShowNewObsidianNoteDialog()
    {
        return Task.FromResult(AskForName(Loc.Get("Str_Editor_AddObsidianNoteTitle"), Loc.Get("Str_Editor_AddObsidianNoteLabel"), Loc.Get("Str_Editor_AddNoteAction")));
    }

    private string? AskForName(string title, string label, string actionLabel)
    {
        var input = DialogParts.Input();
        var dialog = new AppDialog(title, Window.GetWindow(this));
        var field = dialog.Add(new DialogField(label, input));
        dialog.AddAction(actionLabel, DialogAction.Primary, isDefault: true).Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                field.ShowError(Loc.Get("Str_Editor_EnterFileName"));
                field.FocusInput();
                return;
            }
            dialog.Accept();
        };
        dialog.AddCancel();
        input.TextChanged += (_, _) => field.ClearError();
        dialog.Loaded += (_, _) => input.Focus();
        return dialog.ShowDialog() == true ? input.Text : null;
    }

    // -------------------------------------------------------------------------
    // AI Decision Log - 入力ダイアログ
    // -------------------------------------------------------------------------
    private Task<Curia.Models.AiDecisionLogInputResult?> ShowAiDecisionLogInputDialogAsync(
        List<Curia.Models.DetectedDecision> candidates, string? prefillText = null)
    {
        Curia.Models.AiDecisionLogInputResult? result = null;
        var dialog = new AppDialog(Loc.Get("Str_Editor_NewDecisionLogTitle"), Window.GetWindow(this), AppDialog.ReadWidth);

        var inputBox = DialogParts.TextArea(96, prefillText ?? "");
        var inputField = dialog.Add(new DialogField(Loc.Get("Str_Editor_WhatWasDecided"), inputBox));

        // ---- Status ----
        var confirmedRadio = new System.Windows.Controls.RadioButton
        {
            Content = Loc.Get("Str_Editor_StatusConfirmed"), IsChecked = true, FontSize = 14, Margin = new Thickness(0, 0, 16, 0)
        };
        var tentativeRadio = new System.Windows.Controls.RadioButton { Content = Loc.Get("Str_Editor_StatusTentative"), FontSize = 14 };
        dialog.Add(new DialogField(Loc.Get("Str_Editor_StatusLabel"), confirmedRadio,
            new StackPanel { Orientation = Orientation.Horizontal, Children = { confirmedRadio, tentativeRadio } }));

        // ---- Trigger ----
        var triggerCombo = DialogParts.Combo(
            new System.Windows.Controls.ComboBoxItem { Content = Loc.Get("Str_Editor_TriggerSolo"), Tag = "Solo decision" },
            new System.Windows.Controls.ComboBoxItem { Content = Loc.Get("Str_Editor_TriggerAiSession"), Tag = "AI session" },
            new System.Windows.Controls.ComboBoxItem { Content = Loc.Get("Str_Editor_TriggerMeeting"), Tag = "Meeting" });
        triggerCombo.Width = 240;
        triggerCombo.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        dialog.Add(new DialogField(Loc.Get("Str_Editor_TriggerLabel"), triggerCombo));

        // ---- 添付ファイル ----
        var attachedFiles = new List<string>();
        var attachedList = new StackPanel();
        var attachButton = DialogParts.Button(Loc.Get("Str_Editor_AttachFiles"));
        attachButton.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        dialog.Add(new DialogField(Loc.Get("Str_Editor_FilesOptional"), attachButton, attachButton, attachedList));
        attachButton.Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Filter = Loc.Get("Str_Editor_FileFilterTextMarkdown"),
                Multiselect = true
            };
            if (picker.ShowDialog() != true) return;

            foreach (var file in picker.FileNames)
            {
                if (attachedFiles.Contains(file)) continue;
                attachedFiles.Add(file);

                var name = DialogParts.Text(Path.GetFileName(file));
                name.ToolTip = file;
                var remove = DialogParts.IconButton(Wpf.Ui.Controls.SymbolRegular.Dismiss20, Loc.Format("Str_Editor_RemoveAttachmentFormat", name.Text));
                var row = DialogParts.WithTrailing(name, remove);
                row.Margin = new Thickness(0, 4, 0, 0);
                remove.Click += (_, _) =>
                {
                    attachedFiles.Remove(file);
                    attachedList.Children.Remove(row);
                    attachButton.Focus();
                };
                attachedList.Children.Add(row);
            }
        };

        // ---- 最近の変更から見つけた候補 ----
        var candidateChecks = new List<(System.Windows.Controls.CheckBox Check, Curia.Models.DetectedDecision Candidate)>();
        if (candidates.Count > 0)
        {
            dialog.Add(DialogParts.AiLabel(Loc.Get("Str_Editor_DetectedByAi")));
            foreach (var candidate in candidates)
            {
                var check = DialogParts.Check("", candidate.IsSelected);
                check.Content = DialogParts.Text(candidate.Status == "tentative"
                    ? Loc.Format("Str_Editor_CandidateTentativeFormat", candidate.Summary)
                    : candidate.Summary);
                check.Click += (_, _) => inputField.ClearError();
                candidateChecks.Add((check, candidate));
                dialog.Add(check, gap: 8);
            }
        }

        // ---- ボタン ----
        var generateButton = dialog.AddAction(Loc.Get("Str_Editor_GenerateDraft"), DialogAction.Primary);
        var blankButton = dialog.AddAction(Loc.Get("Str_Editor_UseBlankTemplate"), DialogAction.Secondary);
        dialog.AddCancel();
        DialogParts.PressOnCtrlEnter(inputBox, generateButton);
        inputBox.TextChanged += (_, _) => inputField.ClearError();

        generateButton.Click += (_, _) =>
        {
            var selected = candidateChecks.Where(c => c.Check.IsChecked == true).Select(c => c.Candidate).ToList();
            if (string.IsNullOrWhiteSpace(inputBox.Text) && selected.Count == 0)
            {
                inputField.ShowError(candidates.Count > 0
                    ? Loc.Get("Str_Editor_DecisionRequiredWithCandidates")
                    : Loc.Get("Str_Editor_DecisionRequired"));
                inputField.FocusInput();
                return;
            }
            foreach (var candidate in selected) candidate.IsSelected = true;

            result = new Curia.Models.AiDecisionLogInputResult
            {
                UseBlankTemplate   = false,
                UserInput          = inputBox.Text.Trim(),
                Status             = confirmedRadio.IsChecked == true ? "Confirmed" : "Tentative",
                Trigger            = (triggerCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag as string ?? "Solo decision",
                SelectedCandidates = selected,
                AttachedFilePaths  = [..attachedFiles],
            };
            dialog.Accept();
        };
        blankButton.Click += (_, _) =>
        {
            result = new Curia.Models.AiDecisionLogInputResult { UseBlankTemplate = true };
            dialog.Accept();
        };

        dialog.Loaded += (_, _) => inputBox.Focus();
        dialog.ShowDialog();
        return Task.FromResult(result);
    }

    // -------------------------------------------------------------------------
    // AI Decision Log - プレビュー/承認ダイアログ
    // -------------------------------------------------------------------------
    private Task<(bool save, string? content, string? fileName, bool removeTension)>
        ShowDecisionLogPreviewDialogAsync(
            Curia.Models.DecisionLogDraftResult draft,
            Func<string, string, Task<string>> refineFunc)
    {
        var tcs = new TaskCompletionSource<(bool save, string? content, string? fileName, bool removeTension)>();
        var currentContent = draft.DraftContent;

        var dialog = new AppDialog(Loc.Get("Str_Editor_ReviewDecisionLogTitle"), Window.GetWindow(this), AppDialog.WideWidth);
        dialog.Add(DialogParts.AiLabel());

        var fileNameBox = DialogParts.Input(draft.SuggestedFileName);
        var extension = DialogParts.Text(".md", "AppSubtext0");
        dialog.Add(new DialogField(Loc.Get("Str_Editor_FileNameLabel"), fileNameBox, DialogParts.WithTrailing(fileNameBox, extension)), gap: 12);

        var viewer = ProposalReviewDialog.CreateViewer(currentContent, _markdownDefinition);
        viewer.ShowLineNumbers = true;
        dialog.Fill(ProposalReviewDialog.WrapViewer(viewer), 680);
        dialog.AllowResize(520, 440);

        var saveButton = dialog.AddAction(Loc.Get("Str_Editor_SaveLogAction"), DialogAction.Secondary);
        dialog.AddCancel();
        dialog.AddHelper(Loc.Get("Str_Editor_ViewDebug")).Click += (_, _) => AppDialog.ForText(dialog, Loc.Get("Str_Editor_AiDebugLogTitle"),
            DialogParts.JoinDebugLog(
                (Loc.Get("Str_Editor_DebugSystemPrompt"), draft.DebugSystemPrompt),
                (Loc.Get("Str_Editor_DebugUserPrompt"), draft.DebugUserPrompt),
                (Loc.Get("Str_Editor_DebugResponse"), draft.DebugResponse)), wrap: true).ShowDialog();

        ProposalReviewDialog.AddRefineRow(dialog, Loc.Get("Str_Editor_RefinePlaceholder"), saveButton,
            async instructions => viewer.Text = currentContent = await refineFunc(currentContent, instructions));

        // 解決した項目がある場合だけ、open_issues.md から外すかを選べる
        System.Windows.Controls.CheckBox? removeTension = null;
        if (!string.IsNullOrWhiteSpace(draft.ResolvedTension))
        {
            removeTension = dialog.AddBelow(DialogParts.Check(""));
            removeTension.Content = DialogParts.Text(Loc.Format("Str_Editor_RemoveResolvedItemFormat", draft.ResolvedTension));
        }

        saveButton.Click += (_, _) =>
        {
            var fileName = fileNameBox.Text.Trim();
            tcs.TrySetResult((true, currentContent, fileName.Length == 0 ? null : fileName,
                removeTension?.IsChecked == true));
            dialog.Accept();
        };
        dialog.Closed += (_, _) =>
        {
            tcs.TrySetResult((false, null, null, false));
            dialog.Owner?.Activate();
        };

        dialog.Show();
        return tcs.Task;
    }

    // -------------------------------------------------------------------------
    // Meeting Notes Import - 入力ダイアログ
    // -------------------------------------------------------------------------
    private Task<Curia.Models.MeetingNotesInputResult?> ShowMeetingNotesInputDialogAsync(
        Curia.Models.ProjectInfo project,
        List<Curia.Models.WorkstreamInfo> workstreams)
    {
        Curia.Models.MeetingNotesInputResult? result = null;
        var dialog = new AppDialog(Loc.Get("Str_Editor_ImportMeetingNotesTitle"), Window.GetWindow(this), AppDialog.ReadWidth)
        {
            Subtitle = project.Name,
        };

        System.Windows.Controls.ComboBox? workstreamCombo = null;
        if (workstreams.Count > 0)
        {
            workstreamCombo = DialogParts.Combo(new ComboBoxItem { Content = Loc.Get("Str_Editor_General") });
            foreach (var workstream in workstreams)
                workstreamCombo.Items.Add(new ComboBoxItem { Content = workstream.Label, Tag = workstream.Id });
            dialog.Add(new DialogField(Loc.Get("Str_Editor_WorkstreamLabel"), workstreamCombo));
        }
        else
        {
            dialog.Add(DialogParts.Caption(Loc.Get("Str_Editor_WorkstreamGeneralCaptionFormat")));
        }

        var notesBox = DialogParts.TextArea(200);
        var notesField = dialog.Add(new DialogField(Loc.Get("Str_Editor_MeetingNotesLabel"), notesBox));
        dialog.Add(DialogParts.Caption(Loc.Get("Str_Editor_MeetingNotesHint")), gap: 4);

        var analyzeButton = dialog.AddAction(Loc.Get("Str_Editor_AnalyzeNotes"), DialogAction.Primary);
        dialog.AddCancel();
        dialog.AskBeforeDiscard(() => !string.IsNullOrWhiteSpace(notesBox.Text));
        DialogParts.PressOnCtrlEnter(notesBox, analyzeButton);
        notesBox.TextChanged += (_, _) => notesField.ClearError();

        analyzeButton.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(notesBox.Text))
            {
                notesField.ShowError(Loc.Get("Str_Editor_PasteNotesFirst"));
                notesField.FocusInput();
                return;
            }
            result = new Curia.Models.MeetingNotesInputResult
            {
                MeetingNotes = notesBox.Text.Trim(),
                WorkstreamId = (workstreamCombo?.SelectedItem as ComboBoxItem)?.Tag as string,
            };
            dialog.Accept();
        };

        dialog.Loaded += (_, _) => notesBox.Focus();
        dialog.ShowDialog();
        return Task.FromResult(result);
    }

    // -------------------------------------------------------------------------
    // Meeting Notes Import - プレビューダイアログ
    // -------------------------------------------------------------------------
    private async Task<bool> ShowMeetingNotesPreviewDialogAsync(
        Curia.Models.MeetingAnalysisResult analysisResult,
        Curia.Models.ProjectInfo project,
        string? workstreamId)
    {
        // Asana プロジェクト一覧を事前ロード
        var (gids, wsMap) = _captureService.LoadAsanaProjectGids(project);
        var asanaProjectMetas = new List<Curia.Models.AsanaProjectMeta>();
        if (gids.Count > 0)
        {
            using var metaCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
            foreach (var gid in gids)
            {
                var m = await _captureService.FetchProjectMetaAsync(gid, metaCts.Token)
                        ?? new Curia.Models.AsanaProjectMeta { Gid = gid, Name = "" };
                asanaProjectMetas.Add(m);
            }
        }
        // デフォルト選択 GID: Personal Project の先頭を優先
        var personalGids = _captureService.GetPersonalProjectGids();
        string? defaultProjectGid = personalGids.Count > 0
            ? personalGids[0]
            : null;
        // workstream_project_map に一致があればそちらを優先
        if (!string.IsNullOrWhiteSpace(workstreamId) && wsMap.TryGetValue(workstreamId, out var wgid))
            defaultProjectGid = wgid;

        // デフォルトプロジェクトのセクションを事前ロード
        var sectionCache = new Dictionary<string, List<Curia.Models.AsanaSectionMeta>>();
        if (defaultProjectGid != null)
        {
            using var secCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
            var defaultSections = await _captureService.FetchSectionsAsync(defaultProjectGid, secCts.Token);
            sectionCache[defaultProjectGid] = defaultSections;
        }
        var defaultProjectMeta = defaultProjectGid != null
            ? asanaProjectMetas.FirstOrDefault(m => m.Gid == defaultProjectGid)
            : null;

        // プロジェクトの AnkenAliases (+ プロジェクト名) をセクション自動選択の候補に使う
        var ankenAliases = _captureService.LoadAnkenAliases(project);

        var tcs = new TaskCompletionSource<bool>();

        var decisionCount = analysisResult.Decisions.Count;
        var focusCount    = analysisResult.FocusUpdate.RecentContext.Count + analysisResult.FocusUpdate.NextActions.Count;
        var tensionCount  = analysisResult.Tensions.OpenQuestions.Count + analysisResult.Tensions.Concerns.Count;
        var taskCount     = analysisResult.AsanaTasks.Tasks.Count;

        var dialog = new AppDialog(Loc.Get("Str_Editor_ReviewMeetingNotesTitle"), Window.GetWindow(this), AppDialog.WideWidth)
        {
            Subtitle = $"{project.Name} · {DateTime.Now.ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)}",
        };
        dialog.Add(DialogParts.AiLabel());

        // まとまりごとに、入れるかどうかのチェックを先頭に置く
        static System.Windows.Controls.CheckBox GroupCheck(string label, bool isSelected, bool hasItems, Action<bool> onChange)
        {
            var check = DialogParts.Check(label, isSelected && hasItems);
            check.IsEnabled = hasItems;
            check.Click += (_, _) => onChange(check.IsChecked == true);
            return check;
        }
        TextEditor MarkdownViewer(string content, double maxHeight)
        {
            var viewer = ProposalReviewDialog.CreateViewer(content, _markdownDefinition);
            viewer.MaxHeight = maxHeight;
            return viewer;
        }

        // ---- Decisions ----
        var decisionsPage = new StackPanel();
        if (decisionCount == 0)
            decisionsPage.Children.Add(DialogParts.Text(Loc.Get("Str_Editor_NoDecisionsFound"), "AppSubtext0"));
        foreach (var decision in analysisResult.Decisions)
        {
            var check = DialogParts.Check("", decision.IsSelected);
            check.Content = DialogParts.Text(decision.Title);
            check.Click += (_, _) => decision.IsSelected = check.IsChecked == true;
            var row = DialogParts.WithTrailing(check, DialogParts.Badge(decision.Status));
            row.Margin = new Thickness(0, 4, 0, 0);

            var draftPanel = ProposalReviewDialog.WrapViewer(
                MarkdownViewer(Curia.Services.MeetingNotesService.BuildDecisionLogContent(decision), 200));
            draftPanel.Visibility = Visibility.Collapsed;
            var toggle = DialogParts.Named(DialogParts.Button(Loc.Get("Str_Editor_ShowDraft"), "TextButton"), Loc.Format("Str_Editor_ShowDraftOfFormat", decision.Title));
            toggle.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            toggle.Margin = new Thickness(16, 0, 0, 4);
            toggle.Click += (_, _) =>
            {
                var show = draftPanel.Visibility != Visibility.Visible;
                draftPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = show ? Loc.Get("Str_Editor_HideDraft") : Loc.Get("Str_Editor_ShowDraft");
            };
            decisionsPage.Children.Add(row);
            decisionsPage.Children.Add(toggle);
            decisionsPage.Children.Add(draftPanel);
        }

        // ---- Focus ----
        var focusPage = new DockPanel();
        var focusCheck = GroupCheck(Loc.Get("Str_Editor_UpdateCurrentFocus"), analysisResult.FocusUpdate.IsSelected, focusCount > 0,
            selected => analysisResult.FocusUpdate.IsSelected = selected);
        focusCheck.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(focusCheck, Dock.Top);
        focusPage.Children.Add(focusCheck);
        if (!string.IsNullOrWhiteSpace(analysisResult.FocusUpdate.ProposedContent))
        {
            var focusDiff = new DiffView();
            focusDiff.Show(analysisResult.FocusUpdate.CurrentContent, analysisResult.FocusUpdate.ProposedContent);
            focusPage.Children.Add(focusDiff.Panel);
        }
        else
        {
            var none = DialogParts.Text(focusCount == 0 ? Loc.Get("Str_Editor_NoFocusUpdatesFound") : "", "AppSubtext0");
            none.VerticalAlignment = VerticalAlignment.Top;
            focusPage.Children.Add(none);
        }

        // ---- Open issues ----
        var issuesPage = new StackPanel();
        issuesPage.Children.Add(GroupCheck(Loc.Get("Str_Editor_AddToOpenIssues"), analysisResult.Tensions.IsSelected,
            analysisResult.Tensions.HasItems, selected => analysisResult.Tensions.IsSelected = selected));
        if (!analysisResult.Tensions.HasItems)
        {
            issuesPage.Children.Add(DialogParts.Text(Loc.Get("Str_Editor_NoOpenIssuesFound"), "AppSubtext0"));
        }
        else
        {
            if (string.IsNullOrWhiteSpace(analysisResult.Tensions.CurrentContent))
                issuesPage.Children.Add(DialogParts.Caption(Loc.Get("Str_Editor_OpenIssuesNotExist")));
            if (!string.IsNullOrWhiteSpace(analysisResult.Tensions.AppendContent))
            {
                var panel = ProposalReviewDialog.WrapViewer(MarkdownViewer(analysisResult.Tensions.AppendContent, 320));
                panel.Margin = new Thickness(0, 8, 0, 0);
                issuesPage.Children.Add(panel);
            }
        }

        // ---- Asana tasks (タスクごとのプロジェクト/セクション/期限設定) ----
        var tasksPage = new StackPanel();
        tasksPage.Children.Add(GroupCheck(Loc.Get("Str_Editor_AddToTasksMd"), analysisResult.AsanaTasks.IsSelected,
            analysisResult.AsanaTasks.HasItems, selected => analysisResult.AsanaTasks.IsSelected = selected));

        // セクションを async でロード・キャッシュするローカル関数
        async Task<List<Curia.Models.AsanaSectionMeta>> LoadSectionsAsync(string projectGid)
        {
            if (sectionCache.TryGetValue(projectGid, out var cached)) return cached;
            using var cts2 = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
            var sections = await _captureService.FetchSectionsAsync(projectGid, cts2.Token);
            sectionCache[projectGid] = sections;
            return sections;
        }

        void PopulateTaskSectionCombo(System.Windows.Controls.ComboBox secCb,
                                      List<Curia.Models.AsanaSectionMeta> sections,
                                      Curia.Models.MeetingAsanaTask t)
        {
            secCb.Items.Clear();
            secCb.Items.Add(new Curia.Models.AsanaSectionMeta { Gid = "", Name = Loc.Get("Str_Editor_NoneOption") });
            foreach (var sec in sections) secCb.Items.Add(sec);
            secCb.IsEnabled = true;

            // AnkenAliases でセクション名マッチング → 自動選択
            var match = sections.FirstOrDefault(s =>
                ankenAliases.Any(a => string.Equals(s.Name, a, StringComparison.OrdinalIgnoreCase)));
            if (match != null)
            {
                secCb.SelectedItem = match;
                t.SectionGid  = match.Gid;
                t.SectionName = match.Name;
            }
            else
            {
                secCb.SelectedIndex = 0;
            }
        }

        if (!analysisResult.AsanaTasks.HasItems)
            tasksPage.Children.Add(DialogParts.Text(Loc.Get("Str_Editor_NoTasksFound"), "AppSubtext0"));

        foreach (var task in analysisResult.AsanaTasks.Tasks)
        {
            var check = DialogParts.Check("", task.IsSelected);
            check.Content = DialogParts.Text(task.Title);
            check.Click += (_, _) => task.IsSelected = check.IsChecked == true;
            FrameworkElement row = task.Priority is "High" or "Medium" or "Low"
                ? DialogParts.WithTrailing(check, DialogParts.Badge(task.Priority))
                : check;
            tasksPage.Children.Add(new Decorator { Child = row, Margin = new Thickness(0, 12, 0, 0) });

            var details = new StackPanel { Margin = new Thickness(28, 0, 0, 0) };
            tasksPage.Children.Add(details);
            if (!string.IsNullOrWhiteSpace(task.Notes))
            {
                var notes = DialogParts.Text(task.Notes, "AppSubtext0");
                notes.Margin = new Thickness(0, 0, 0, 8);
                details.Children.Add(notes);
            }

            var projectCombo = DialogParts.Combo();
            projectCombo.DisplayMemberPath = nameof(Curia.Models.AsanaProjectMeta.DisplayLabel);
            var sectionCombo = DialogParts.Combo();
            sectionCombo.DisplayMemberPath = nameof(Curia.Models.AsanaSectionMeta.DisplayLabel);
            sectionCombo.IsEnabled = false;
            var due = new DueDateInput(hasShortcuts: false);

            details.Children.Add(DialogParts.Columns(
                new DialogField(Loc.Get("Str_Editor_Project"), projectCombo), new DialogField(Loc.Get("Str_Editor_SectionField"), sectionCombo)));
            due.Field.Margin = new Thickness(0, 12, 0, 0);
            details.Children.Add(due.Field);

            if (asanaProjectMetas.Count == 0)
            {
                // Asana の設定がないと、プロジェクトも期限も使われない
                projectCombo.Items.Add(new Curia.Models.AsanaProjectMeta { Gid = "", Name = Loc.Get("Str_Editor_NoAsanaConfig") });
                projectCombo.SelectedIndex = 0;
                projectCombo.IsEnabled = false;
                due.Field.IsEnabled = false;
                continue;
            }

            foreach (var meta in asanaProjectMetas) projectCombo.Items.Add(meta);

            // プロジェクト選択変更 → セクションをロード
            projectCombo.SelectionChanged += async (_, _) =>
            {
                if (projectCombo.SelectedItem is not Curia.Models.AsanaProjectMeta selected
                    || string.IsNullOrEmpty(selected.Gid))
                {
                    sectionCombo.Items.Clear();
                    sectionCombo.Items.Add(new Curia.Models.AsanaSectionMeta { Gid = "", Name = Loc.Get("Str_Editor_NoneOption") });
                    sectionCombo.SelectedIndex = 0;
                    sectionCombo.IsEnabled = false;
                    task.ProjectGid  = "";
                    task.ProjectName = "";
                    return;
                }
                task.ProjectGid  = selected.Gid;
                task.ProjectName = selected.Name;
                task.SectionGid  = "";
                task.SectionName = "";

                sectionCombo.IsEnabled = false;
                sectionCombo.Items.Clear();
                sectionCombo.Items.Add(new Curia.Models.AsanaSectionMeta { Gid = "", Name = Loc.Get("Str_Editor_Loading") });
                sectionCombo.SelectedIndex = 0;

                var sections = await LoadSectionsAsync(selected.Gid);
                PopulateTaskSectionCombo(sectionCombo, sections, task);
            };
            sectionCombo.SelectionChanged += (_, _) =>
            {
                var selected = sectionCombo.SelectedItem as Curia.Models.AsanaSectionMeta;
                task.SectionGid  = selected?.Gid ?? "";
                task.SectionName = selected?.Name ?? "";
            };
            // 日付と時刻は、変えたものだけを反映する (時刻は時か分を選び直したときに入る)
            DateTime? lastDate = null;
            var lastTime = "09:00";
            due.Changed += () =>
            {
                if (due.Date != lastDate)
                {
                    lastDate = due.Date;
                    task.DueOn = lastDate?.ToString("yyyy-MM-dd") ?? "";
                }
                if (!due.HasTime)
                {
                    task.DueTime = "";
                }
                else if (due.Time != lastTime)
                {
                    task.DueTime = lastTime = due.Time;
                }
            };

            // デフォルトプロジェクトを事前選択
            if (defaultProjectMeta != null)
            {
                projectCombo.SelectedItem = defaultProjectMeta;
                task.ProjectGid  = defaultProjectMeta.Gid;
                task.ProjectName = defaultProjectMeta.Name;
                // キャッシュ済みセクションで即時初期化
                if (sectionCache.TryGetValue(defaultProjectMeta.Gid, out var cachedSections))
                    PopulateTaskSectionCombo(sectionCombo, cachedSections, task);
            }
        }

        // ---- 切り替えとボタン ----
        FrameworkElement[] pages =
            [DialogParts.Scroll(decisionsPage), focusPage, DialogParts.Scroll(issuesPage), DialogParts.Scroll(tasksPage)];
        var host = new Decorator { Child = pages[0] };
        dialog.Add(DialogParts.Segments(Loc.Get("Str_Editor_SectionsAutomation"),
            [Loc.Format("Str_Editor_TabDecisionsFormat", decisionCount), Loc.Format("Str_Editor_TabFocusFormat", focusCount), Loc.Format("Str_Editor_TabOpenIssuesFormat", tensionCount), Loc.Format("Str_Editor_TabAsanaTasksFormat", taskCount)],
            index => host.Child = pages[index]), gap: 12);
        dialog.Fill(host, 680);
        dialog.AllowResize(560, 440);

        var applyButton = dialog.AddAction(Loc.Get("Str_Editor_ApplySelected"), DialogAction.Secondary);
        dialog.AddCancel();
        dialog.AddHelper(Loc.Get("Str_Editor_ViewDebug")).Click += (_, _) => AppDialog.ForText(dialog, Loc.Get("Str_Editor_AiDebugLogTitle"),
            DialogParts.JoinDebugLog(
                (Loc.Get("Str_Editor_DebugSystemPrompt"), analysisResult.DebugSystemPrompt),
                (Loc.Get("Str_Editor_DebugUserPrompt"), analysisResult.DebugUserPrompt),
                (Loc.Get("Str_Editor_DebugResponse"), analysisResult.DebugResponse)), wrap: false).Show();

        applyButton.Click += (_, _) =>
        {
            tcs.TrySetResult(true);
            dialog.Accept();
        };
        dialog.Closed += (_, _) =>
        {
            tcs.TrySetResult(false);
            dialog.Owner?.Activate();
        };

        dialog.Show();
        return await tcs.Task;
    }
}
