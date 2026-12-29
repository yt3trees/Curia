using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Xml;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using System.Text.RegularExpressions;
using Wpf.Ui.Controls;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.Views.Controls;
using Curia.ViewModels;
using WpfUserControl = System.Windows.Controls.UserControl;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfKey = System.Windows.Input.Key;
using WpfKeyboard = System.Windows.Input.Keyboard;
using WpfModifierKeys = System.Windows.Input.ModifierKeys;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfDragDropEffects = System.Windows.DragDropEffects;
using WpfDataFormats = System.Windows.DataFormats;
using Win32OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using MediaColor = System.Windows.Media.Color;

namespace Curia.Views.Pages;

public partial class WikiPage : WpfUserControl, INavigableView<WikiViewModel>
{
    public WikiViewModel ViewModel { get; }

    private bool _isInitialized;
    private static readonly System.Windows.Media.FontFamily CodeFont = new("JetBrains Mono, Cascadia Mono, Consolas");
    private readonly TextEditor _wikiEditor;
    private readonly FlowDocumentScrollViewer _wikiRenderViewer;
    private bool _syncingEditor;
    private IHighlightingDefinition? _markdownHighlighting;
    private string? _lastRenderedPath;
    private bool _renderDirty;
    private readonly FlowDocumentScrollViewer _wikiQueryAnswerViewer;

    public WikiPage(WikiViewModel viewModel)
    {
        ViewModel = viewModel;
        ViewModel.OnOpenInEditor = (project, filePath) =>
        {
            if (Window.GetWindow(this) is MainWindow mw)
                mw.NavigateToEditorAndOpenFile(project, filePath);
        };
        DataContext = ViewModel;
        InitializeComponent();

        _wikiEditor = new TextEditor
        {
            FontFamily = CodeFont,
            FontSize = 13,
            WordWrap = true,
            ShowLineNumbers = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AddBottomViewportPadding(_wikiEditor);
        _wikiEditor.TextChanged += (_, _) =>
        {
            if (_syncingEditor) return;
            ViewModel.PreviewContent = _wikiEditor.Text;
        };
        _wikiEditor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == WpfKey.S && WpfKeyboard.Modifiers.HasFlag(WpfModifierKeys.Control))
            {
                ViewModel.SaveCurrentPageCommand.Execute(null);
                e.Handled = true;
            }
        };
        _wikiRenderViewer = new FlowDocumentScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsToolBarVisible = false,
            Document = new FlowDocument()
        };
        // スクロール速度の改善 (0.5倍に微調整：ちょうど1行ずつ追える心地よい速度)
        _wikiRenderViewer.PreviewMouseWheel += (s, e) =>
        {
            var sv = FindVisualChild<ScrollViewer>(_wikiRenderViewer);
            if (sv != null)
            {
                sv.ScrollToVerticalOffset(sv.VerticalOffset - (e.Delta * 0.5));
                e.Handled = true;
            }
        };
        WikiEditorHost.Content = _wikiEditor;
        WikiRenderHost.Content = _wikiRenderViewer;

        _wikiQueryAnswerViewer = new FlowDocumentScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsToolBarVisible = false,
            Document = new FlowDocument()
        };
        _wikiQueryAnswerViewer.PreviewMouseWheel += (s, e) =>
        {
            var sv = FindVisualChild<ScrollViewer>(_wikiQueryAnswerViewer);
            if (sv != null)
            {
                sv.ScrollToVerticalOffset(sv.VerticalOffset - (e.Delta * 0.5));
                e.Handled = true;
            }
        };
        WikiQueryAnswerHost.Content = _wikiQueryAnswerViewer;
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) => OnLanguageChanged());
    }

    private void OnLanguageChanged()
    {
        if (ViewModel.IsEditMode)
            _renderDirty = true;
        else
            SyncRenderFromViewModel();
        UpdateQueryAnswerView();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
        {
            _isInitialized = true;

            ApplyEditorTheme();
            RegisterMarkdownHighlighting();
            _wikiEditor.SyntaxHighlighting = _markdownHighlighting;

            ViewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(WikiViewModel.PreviewContent))
                {
                    SyncEditorFromViewModel();
                    if (ViewModel.IsEditMode)
                        _renderDirty = true;
                    else
                        SyncRenderFromViewModel();
                }
                else if (args.PropertyName == nameof(WikiViewModel.IsEditMode))
                {
                    if (!ViewModel.IsEditMode && (_renderDirty || _lastRenderedPath != ViewModel.SelectedPagePath))
                        SyncRenderFromViewModel();
                }
                else if (args.PropertyName == nameof(WikiViewModel.SelectedQueryRecord))
                    UpdateQueryAnswerView();
                else if (args.PropertyName == nameof(WikiViewModel.EditorFontSize))
                    _wikiEditor.FontSize = ViewModel.EditorFontSize;
                else if (args.PropertyName == nameof(WikiViewModel.MarkdownRenderFontSize))
                {
                    if (ViewModel.IsEditMode)
                        _renderDirty = true;
                    else
                        SyncRenderFromViewModel();
                    UpdateQueryAnswerView();
                }
                else if (args.PropertyName == nameof(WikiViewModel.EditorTextColor))
                    ApplyEditorTheme();
                else if (args.PropertyName == nameof(WikiViewModel.MarkdownRenderTextColor))
                {
                    if (ViewModel.IsEditMode)
                        _renderDirty = true;
                    else
                        SyncRenderFromViewModel();
                    UpdateQueryAnswerView();
                }
            };

            ViewModel.ConversationLog.CollectionChanged += (_, _) => UpdateQueryAnswerView();
            ViewModel.SessionPreviewRecords.CollectionChanged += (_, _) => UpdateQueryAnswerView();
            _wikiEditor.FontSize = ViewModel.EditorFontSize;
        }

        try
        {
            await ViewModel.EnsureInitializedAsync();
            await ViewModel.RefreshProjectsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WikiPage] OnLoaded failed: {ex}");
            (Window.GetWindow(this) as MainWindow)?.ShowErrorToast($"Failed to load Wiki page: {ex.Message}");
        }
    }

    private void ResetRenderScroll()
    {
        // UIスレッドのレイアウト更新が完全に終わるのを待ってからリセット
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            var sv = FindVisualChild<ScrollViewer>(_wikiRenderViewer);
            sv?.ScrollToHome();
        });
    }

    private static T? FindVisualChild<T>(DependencyObject obj) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
        {
            var child = VisualTreeHelper.GetChild(obj, i);
            if (child is T t) return t;
            var childOfChild = FindVisualChild<T>(child);
            if (childOfChild != null) return childOfChild;
        }
        return null;
    }

    private void SyncEditorFromViewModel()
    {
        var text = ViewModel.PreviewContent ?? "";
        if (string.Equals(_wikiEditor.Text, text, StringComparison.Ordinal))
            return;

        _syncingEditor = true;
        _wikiEditor.Text = text;
        _syncingEditor = false;
    }

    private void UpdateQueryAnswerView()
    {
        // 過去の会話を選んでいればその全体、そうでなければ今の会話
        var preview = ViewModel.SessionPreviewRecords.Count > 0;
        var records = preview ? ViewModel.SessionPreviewRecords : ViewModel.ConversationLog;
        QueryTitleText.Text = records.FirstOrDefault()?.Question ?? "";
        _wikiQueryAnswerViewer.Document = BuildConversationDocument(records, ViewModel.MarkdownRenderFontSize, ViewModel.MarkdownRenderTextColor);
        if (!preview)
            FindVisualChild<ScrollViewer>(_wikiQueryAnswerViewer)?.ScrollToEnd();
    }

    private FlowDocument BuildConversationDocument(IReadOnlyCollection<Curia.Models.WikiQueryRecord> records, double fontSize, string? textColor)
    {
        var doc = NewDocument(fontSize, textColor);
        var subtext = ResourceBrush("AppSubtext0");

        bool first = true;
        foreach (var record in records)
        {
            // 最初の質問は、答えの上の題名として出している
            if (!first)
            {
                doc.Blocks.Add(new Paragraph(new Run(record.Question))
                {
                    FontWeight = FontWeights.SemiBold,
                    FontSize = Math.Round(fontSize * 17 / 15),
                    BorderBrush = ResourceBrush("AppBorderSubtle"),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(0, 16, 0, 0),
                    Margin = new Thickness(0, 16, 0, 4)
                });
            }
            first = false;

            if (record.Answer?.StartsWith(WikiViewModel.QueryErrorPrefix, StringComparison.Ordinal) != true)
            {
                var count = record.ReferencedPages.Count;
                var label = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
                label.Children.Add(new SymbolIcon
                {
                    Symbol = SymbolRegular.Sparkle16,
                    FontSize = 16,
                    Foreground = subtext,
                    Margin = new Thickness(0, 0, 4, 0)
                });
                label.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = count == 0 ? Loc.Get("Str_Common_AiGenerated") : Loc.Format(count == 1 ? "Str_Wiki_AiGeneratedFromPageFormat" : "Str_Wiki_AiGeneratedFromPagesFormat", count),
                    FontSize = 12,
                    Foreground = subtext,
                    VerticalAlignment = VerticalAlignment.Center
                });
                doc.Blocks.Add(new BlockUIContainer(label));
            }

            // 回答 (Markdown パース)
            var answerDoc = BuildMarkdownDocument(record.Answer ?? "", fontSize, textColor);
            foreach (var block in answerDoc.Blocks.ToList())
            {
                answerDoc.Blocks.Remove(block);
                doc.Blocks.Add(block);
            }

            // 参照ページ。1問だけなら下のボタンと同じなので出さない
            if (records.Count > 1 && record.ReferencedPages.Count > 0)
            {
                doc.Blocks.Add(new Paragraph(new Run(Loc.Format("Str_Wiki_ReferencesLineFormat", string.Join(", ", record.ReferencedPages))))
                {
                    FontSize = 12,
                    LineHeight = 16,
                    Foreground = subtext,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }
        }

        return doc;
    }

    private static System.Windows.Media.Brush ResourceBrush(string key)
        => Application.Current?.Resources[key] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray;

    /// <summary>読む面の紙。書体は画面と同じ、行の高さは文字の1.6倍、幅は最大672。</summary>
    private FlowDocument NewDocument(double fontSize, string? textColor) => new()
    {
        PagePadding = new Thickness(0, 0, 8, 16),
        MaxPageWidth = 680,
        TextAlignment = TextAlignment.Left,
        FontFamily = FontFamily,
        FontSize = fontSize,
        LineHeight = Math.Round(fontSize * 1.6),
        Foreground = ParseHexColor(textColor) ?? ResourceBrush("AppText")
    };

    private void SyncRenderFromViewModel()
    {
        _renderDirty = false;
        _wikiRenderViewer.Document = BuildMarkdownDocument(ViewModel.PreviewContent ?? "", ViewModel.MarkdownRenderFontSize, ViewModel.MarkdownRenderTextColor);

        // ファイルが切り替わった時のみスクロールをリセット（編集中に上に戻るのを防ぐ）
        if (_lastRenderedPath != ViewModel.SelectedPagePath)
        {
            _lastRenderedPath = ViewModel.SelectedPagePath;
            ResetRenderScroll();
        }
    }

    private void ApplyEditorTheme()
    {
        var resources = Application.Current.Resources;
        _wikiEditor.Background = resources["EditorBackground"] as System.Windows.Media.Brush
            ?? resources["AppSurface0"] as System.Windows.Media.Brush
            ?? System.Windows.Media.Brushes.Black;
        _wikiEditor.Foreground = ParseHexColor(ViewModel.EditorTextColor)
            ?? resources["EditorForeground"] as System.Windows.Media.Brush
            ?? resources["AppText"] as System.Windows.Media.Brush
            ?? System.Windows.Media.Brushes.White;
        _wikiEditor.Padding = new Thickness(0, 4, 0, 4);
        _wikiEditor.LineNumbersForeground = resources["AppSubtext0"] as System.Windows.Media.Brush
            ?? System.Windows.Media.Brushes.Gray;
    }

    private static System.Windows.Media.SolidColorBrush? ParseHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try { return new System.Windows.Media.SolidColorBrush((MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex)); }
        catch { return null; }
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

    private FlowDocument BuildMarkdownDocument(string markdown, double fontSize, string? textColor)
    {
        var doc = NewDocument(fontSize, textColor);

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inCode = false;
        var codeTop = 0d; // コードの1行目だけ上を空ける
        var startIdx = 0;

        // --- Front Matter Parsing ---
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            var endIdx = -1;
            for (int j = 1; j < lines.Length; j++)
            {
                if (lines[j].Trim() == "---") { endIdx = j; break; }
            }

            if (endIdx != -1)
            {
                var frontMatterLines = lines.Skip(1).Take(endIdx - 1).ToList();
                var metadata = ParseFrontMatter(frontMatterLines);
                if (metadata.Keys.Any(key => key.ToLowerInvariant() is "created" or "updated" or "sources" or "tags"))
                {
                    doc.Blocks.Add(BuildFrontMatterCard(metadata));
                }
                startIdx = endIdx + 1;
            }
        }

        for (int i = startIdx; i < lines.Length; i++)
        {
            var line = lines[i] ?? string.Empty;
            var trimmed = line.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                if (inCode) codeTop = 8;
                else if (codeTop == 0 && doc.Blocks.LastBlock is { } lastBlock) lastBlock.Margin = new Thickness(0, 0, 0, 12);
                continue;
            }

            if (inCode)
            {
                var p = new Paragraph(new Run(line))
                {
                    FontFamily = CodeFont,
                    FontSize = fontSize,
                    Background = ResourceBrush("AppSurface1"),
                    Margin = new Thickness(0, codeTop, 0, 0),
                    Padding = new Thickness(12, 0, 12, 0)
                };
                codeTop = 0;
                doc.Blocks.Add(p);
                continue;
            }

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                // Skip blank lines; paragraph margins provide spacing
                continue;
            }

            // Table support
            if (trimmed.StartsWith("|", StringComparison.Ordinal) && i + 1 < lines.Length)
            {
                var nextLine = lines[i + 1]?.Trim() ?? "";
                if (nextLine.StartsWith("|", StringComparison.Ordinal) && nextLine.Contains("---"))
                {
                    var table = ParseTable(lines, ref i);
                    if (table != null)
                    {
                        doc.Blocks.Add(table);
                        continue;
                    }
                }
            }

            if (trimmed.StartsWith("#", StringComparison.Ordinal))
            {
                var level = Math.Min(6, trimmed.TakeWhile(c => c == '#').Count());
                var text = trimmed[level..].Trim();
                // 見出しサイズはベースフォントサイズに対して相対的に決定
                var size = Math.Round(fontSize * (level switch { 1 => 22d / 15, 2 => 17d / 15, _ => 1d }));
                doc.Blocks.Add(new Paragraph(new Run(text))
                {
                    FontWeight = level == 1 ? FontWeights.Bold : FontWeights.SemiBold,
                    FontSize = size,
                    LineHeight = Math.Round(size * 1.3),
                    Margin = new Thickness(0, doc.Blocks.LastBlock is null or BlockUIContainer ? 0 : level == 1 ? 24 : 16, 0, 8)
                });
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                var indentLen = line.Length - line.TrimStart().Length;
                var depth = indentLen / 2;
                var bullet = depth == 0 ? "•" : depth == 1 ? "◦" : "▪";
                var leftMargin = 8 + depth * 16;
                doc.Blocks.Add(new Paragraph(new Run(bullet + " " + trimmed[2..].Trim()))
                {
                    Margin = new Thickness(leftMargin, 0, 0, 4)
                });
                continue;
            }

            var ordered = ParseOrderedListLine(trimmed);
            if (ordered != null)
            {
                var indentLen = line.Length - line.TrimStart().Length;
                var depth = indentLen / 2;
                var leftMargin = 8 + depth * 16;
                doc.Blocks.Add(new Paragraph(new Run(ordered))
                {
                    Margin = new Thickness(leftMargin, 0, 0, 4)
                });
                continue;
            }

            if (trimmed.StartsWith("> ", StringComparison.Ordinal))
            {
                doc.Blocks.Add(new Paragraph(new Run(trimmed[2..]))
                {
                    Margin = new Thickness(0, 8, 0, 12),
                    Padding = new Thickness(12, 0, 0, 0),
                    BorderBrush = ResourceBrush("AppOverlay0"),
                    BorderThickness = new Thickness(4, 0, 0, 0),
                    Foreground = ResourceBrush("AppSubtext0")
                });
                continue;
            }

            doc.Blocks.Add(new Paragraph(new Run(line))
            {
                Margin = new Thickness(0, 0, 0, 12)
            });
        }

        return doc;
    }

    private static Table? ParseTable(string[] lines, ref int i)
    {
        var headerLine = lines[i];
        var headerCells = ExtractCells(headerLine);
        if (headerCells.Length == 0) return null;

        var table = new Table
        {
            CellSpacing = 0,
            BorderBrush = ResourceBrush("AppBorderSubtle"),
            BorderThickness = new Thickness(0, 1, 0, 1),
            Margin = new Thickness(0, 8, 0, 16)
        };

        for (int c = 0; c < headerCells.Length; c++)
        {
            table.Columns.Add(new TableColumn());
        }

        var headerRowGroup = new TableRowGroup();
        var headerRow = new TableRow();
        foreach (var cell in headerCells)
        {
            var p = new Paragraph(new Run(cell))
            {
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0)
            };
            var tableCell = new TableCell(p)
            {
                Background = ResourceBrush("AppSurface1"),
                BorderBrush = table.BorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            headerRow.Cells.Add(tableCell);
        }
        headerRowGroup.Rows.Add(headerRow);
        table.RowGroups.Add(headerRowGroup);

        var bodyRowGroup = new TableRowGroup();
        i += 2; // skip header and separator

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("|", StringComparison.Ordinal)) break;

            var cells = ExtractCells(line);
            var row = new TableRow();
            for (int c = 0; c < headerCells.Length; c++)
            {
                var cellText = c < cells.Length ? cells[c] : "";
                var p = new Paragraph(new Run(cellText))
                {
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0)
                };
                row.Cells.Add(new TableCell(p)
                {
                    BorderBrush = table.BorderBrush,
                    BorderThickness = new Thickness(0, 0, 0, 1)
                });
            }
            bodyRowGroup.Rows.Add(row);
            i++;
        }
        i--; // back up one so the outer loop points to the last table line, then increments

        table.RowGroups.Add(bodyRowGroup);
        return table;
    }

    private static string[] ExtractCells(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith("|", StringComparison.Ordinal)) trimmed = trimmed[1..];
        if (trimmed.EndsWith("|", StringComparison.Ordinal)) trimmed = trimmed[..^1];
        return trimmed.Split('|').Select(c => c.Trim()).ToArray();
    }

    private static string? ParseOrderedListLine(string trimmed)
    {
        if (trimmed.Length < 3 || !char.IsDigit(trimmed[0])) return null;
        var idx = 0;
        while (idx < trimmed.Length && char.IsDigit(trimmed[idx])) idx++;
        if (idx + 1 >= trimmed.Length || trimmed[idx] != '.' || trimmed[idx + 1] != ' ') return null;
        return trimmed;
    }

    private void RegisterMarkdownHighlighting()
    {
        if (_markdownHighlighting != null) return;

        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var resourceName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("Markdown.xshd", StringComparison.OrdinalIgnoreCase));
            if (resourceName == null) return;

            using var stream = asm.GetManifestResourceStream(resourceName);
            if (stream == null) return;
            using var reader = XmlReader.Create(stream);
            _markdownHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
            HighlightingManager.Instance.RegisterHighlighting("Markdown", new[] { ".md", ".markdown" }, _markdownHighlighting);
        }
        catch
        {
            _markdownHighlighting = BuildFallbackMarkdownHighlighting();
        }

        _markdownHighlighting ??= BuildFallbackMarkdownHighlighting();
    }

    private static IHighlightingDefinition BuildFallbackMarkdownHighlighting()
    {
        static HighlightingColor Clr(byte r, byte g, byte b) =>
            new() { Foreground = new SimpleHighlightingBrush(MediaColor.FromRgb(r, g, b)) };
        static HighlightingColor ClrBold(byte r, byte g, byte b) =>
            new() { Foreground = new SimpleHighlightingBrush(MediaColor.FromRgb(r, g, b)), FontWeight = FontWeights.Bold };
        static HighlightingColor ClrItalic(byte r, byte g, byte b) =>
            new() { Foreground = new SimpleHighlightingBrush(MediaColor.FromRgb(r, g, b)), FontStyle = FontStyles.Italic };
        static HighlightingColor ClrBoldItalic(byte r, byte g, byte b) =>
            new() { Foreground = new SimpleHighlightingBrush(MediaColor.FromRgb(r, g, b)), FontWeight = FontWeights.Bold, FontStyle = FontStyles.Italic };

        var heading    = ClrBold(0xA5, 0xB4, 0xFC); // Soft indigo
        var code       = Clr(0x7D, 0xD3, 0xFC);     // Calm sky cyan
        var emphasis   = ClrItalic(0xD8, 0xB4, 0xFE); // Soft lavender
        var strong     = ClrBold(0xF1, 0xF5, 0xF9);   // Crisp bright white
        var boldItalic = ClrBoldItalic(0xD8, 0xB4, 0xFE); // Soft lavender bold-italic
        var blockquote = Clr(0x6E, 0xE7, 0xB7);     // Soft emerald
        var link       = Clr(0x81, 0x8C, 0xF8);     // Linear indigo
        var list       = Clr(0x94, 0xA3, 0xB8);     // Muted slate
        var comment    = ClrItalic(0x9A, 0x9A, 0xA0); // Muted gray italic (4.5:1 on the editor)

        var rs = new HighlightingRuleSet();
        rs.Rules.Add(new HighlightingRule { Color = heading, Regex = new Regex(@"^\#{1,6}[^\n]*", RegexOptions.Multiline) });
        rs.Rules.Add(new HighlightingRule { Color = blockquote, Regex = new Regex(@"^\s*>.*", RegexOptions.Multiline) });
        rs.Rules.Add(new HighlightingRule
        {
            Color = new HighlightingColor { Foreground = new SimpleHighlightingBrush(MediaColor.FromRgb(0x9A, 0x9A, 0xA0)) },
            Regex = new Regex(@"^(\-{3,}|\*{3,}|_{3,})\s*$", RegexOptions.Multiline)
        });
        rs.Rules.Add(new HighlightingRule { Color = link, Regex = new Regex(@"!\[.*?\]\([^\)]*\)") });
        rs.Rules.Add(new HighlightingRule { Color = link, Regex = new Regex(@"\[.*?\]\([^\)]*\)") });
        rs.Rules.Add(new HighlightingRule { Color = list, Regex = new Regex(@"^\s*[\*\+\-]\s", RegexOptions.Multiline) });
        rs.Rules.Add(new HighlightingRule { Color = list, Regex = new Regex(@"^\s*\d+\.\s", RegexOptions.Multiline) });

        rs.Spans.Add(new HighlightingSpan { StartColor = comment, SpanColor = comment, EndColor = comment, StartExpression = new Regex(@"<!--"), EndExpression = new Regex(@"-->") });
        rs.Spans.Add(new HighlightingSpan { StartColor = code, SpanColor = code, EndColor = code, StartExpression = new Regex("```"), EndExpression = new Regex("```") });
        rs.Spans.Add(new HighlightingSpan { StartColor = code, SpanColor = code, EndColor = code, StartExpression = new Regex("`"), EndExpression = new Regex("`") });
        rs.Spans.Add(new HighlightingSpan { StartColor = boldItalic, SpanColor = boldItalic, EndColor = boldItalic, StartExpression = new Regex(@"\*\*\*"), EndExpression = new Regex(@"\*\*\*") });
        rs.Spans.Add(new HighlightingSpan { StartColor = strong, SpanColor = strong, EndColor = strong, StartExpression = new Regex(@"\*\*"), EndExpression = new Regex(@"\*\*") });
        rs.Spans.Add(new HighlightingSpan { StartColor = emphasis, SpanColor = emphasis, EndColor = emphasis, StartExpression = new Regex(@"\*"), EndExpression = new Regex(@"\*") });

        return new WikiMarkdownHighlightingDefinition(rs);
    }

    private sealed class WikiMarkdownHighlightingDefinition : IHighlightingDefinition
    {
        private readonly HighlightingRuleSet _mainRuleSet;
        public WikiMarkdownHighlightingDefinition(HighlightingRuleSet mainRuleSet) => _mainRuleSet = mainRuleSet;
        public string Name => "Markdown";
        public HighlightingRuleSet MainRuleSet => _mainRuleSet;
        public IEnumerable<HighlightingColor> NamedHighlightingColors => [];
        public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();
        public HighlightingColor GetNamedColor(string name) => null!;
        public HighlightingRuleSet GetNamedRuleSet(string name) => null!;
    }

    // ── Page tree selection ───────────────────────────────────────────────────

    private void OnTreeViewSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is WikiTreeItem item)
        {
            ViewModel.SelectedTreeItem = item;
        }
    }

    private void OnPageItemSelected(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is WikiTreeItem item)
        {
            ViewModel.SelectedTreeItem = item;
            if (sender is System.Windows.Controls.ListBox lb)
                lb.SelectedItem = null;
        }
    }

    // ── Terminal ─────────────────────────────────────────────────────────────

    private void OnWikiTermClick(object sender, RoutedEventArgs e)
    {
        ViewModel.OpenTerminalCommand.Execute(null);
    }

    private void OnWikiTermMenuAgent(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.MenuItem mi)
            ViewModel.OpenAgentTerminal(mi.Tag as string ?? "");
    }

    private void OnMoreClick(object sender, RoutedEventArgs e) => MoreMenu.Open(sender);

    // ── Prompts: 確認してから実行 ─────────────────────────────────────────────

    private void OnResetPromptsClick(object sender, RoutedEventArgs e)
    {
        if (AppDialog.Confirm(Window.GetWindow(this), Loc.Get("Str_Wiki_ResetPromptsConfirmTitle"),
                Loc.Get("Str_Wiki_ResetPromptsConfirmMessage"),
                Loc.Get("Str_Wiki_ResetAction"), isDelete: false))
            ViewModel.ResetPromptSettingsCommand.Execute(null);
    }

    private void OnDeleteCategoryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name }) return;
        if (AppDialog.Confirm(Window.GetWindow(this), Loc.Format("Str_Wiki_DeleteCategoryConfirmTitleFormat", name),
                Loc.Get("Str_Wiki_DeleteCategoryConfirmMessage"),
                Loc.Get("Str_Wiki_Delete"), isDelete: true))
            ViewModel.DeleteCategoryCommand.Execute(name);
    }

    // ── Query Enter key ──────────────────────────────────────────────────────

    private void OnQueryKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == WpfKey.Enter && !WpfKeyboard.Modifiers.HasFlag(WpfModifierKeys.Shift))
        {
            ViewModel.RunQueryCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ── Wiki Schema Ctrl+S ───────────────────────────────────────────────────

    private void OnWikiSchemaKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == WpfKey.S && WpfKeyboard.Modifiers.HasFlag(WpfModifierKeys.Control))
        {
            ViewModel.SaveWikiSchemaCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ── Import button ─────────────────────────────────────────────────────────

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Win32OpenFileDialog
        {
            Title = Loc.Get("Str_Wiki_ImportDialogTitle"),
            Filter = Loc.Get("Str_Wiki_ImportFileFilter"),
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;

        var owner = Window.GetWindow(this);
        var (ok, prompt) = ImportPromptDialog.Show(owner, dlg.FileNames);
        if (!ok) return;

        ViewModel.IngestSourceCommand.Execute((dlg.FileNames, prompt));
    }

    // ── Drag & drop ──────────────────────────────────────────────────────────

    private void OnDragEnter(object sender, WpfDragEventArgs e)
    {
        e.Effects = ViewModel.IsAiEnabled && e.Data.GetDataPresent(WpfDataFormats.FileDrop)
            ? WpfDragDropEffects.Copy
            : WpfDragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, WpfDragEventArgs e)
    {
        if (!ViewModel.IsAiEnabled)
        {
            ViewModel.StatusText = Loc.Get("Str_Wiki_AiOff");
            e.Handled = true;
            return;
        }

        if (!e.Data.GetDataPresent(WpfDataFormats.FileDrop)) return;
        var files = (string[])e.Data.GetData(WpfDataFormats.FileDrop);
        if (files == null || files.Length == 0) return;

        var supportedFiles = files.Where(f =>
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            return ext is ".md" or ".txt" or ".pdf" or ".docx";
        }).ToArray();

        if (supportedFiles.Length > 0)
        {
            var owner = Window.GetWindow(this);
            var (ok, prompt) = ImportPromptDialog.Show(owner, supportedFiles);
            if (ok)
                ViewModel.IngestSourceCommand.Execute((supportedFiles, prompt));
        }
        else
        {
            ViewModel.StatusText = Loc.Get("Str_Wiki_UnsupportedDrop");
        }
        e.Handled = true;
    }

    // ── Front Matter Helpers ──────────────────────────────────────────────────

    private static Dictionary<string, string> ParseFrontMatter(List<string> lines)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var parts = line.Split(':', 2);
            if (parts.Length != 2) continue;

            var key = parts[0].Trim();
            var val = parts[1].Trim();

            // シンプルなクォート除去
            if (val.Length >= 2 && val.StartsWith("\"") && val.EndsWith("\"")) val = val[1..^1];
            if (val.Length >= 2 && val.StartsWith("'") && val.EndsWith("'")) val = val[1..^1];

            result[key] = val;
        }
        return result;
    }

    private static BlockUIContainer BuildFrontMatterCard(Dictionary<string, string> metadata)
    {
        var rows = new StackPanel();

        void AddInfo(SymbolRegular icon, string label, string key)
        {
            if (!metadata.TryGetValue(key, out var val)) return;

            // 値の整形
            if (val.StartsWith("[") && val.EndsWith("]"))
                val = val[1..^1].Replace("\"", "").Replace("'", "");

            var row = new DockPanel { Margin = new Thickness(0, rows.Children.Count == 0 ? 0 : 4, 0, 0) };
            row.Children.Add(new SymbolIcon
            {
                Symbol = icon,
                FontSize = 16,
                Foreground = ResourceBrush("AppSubtext0"),
                Margin = new Thickness(0, 0, 4, 0)
            });
            row.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = label,
                Width = 72,
                FontSize = 12,
                Foreground = ResourceBrush("AppSubtext0"),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = val == "" ? "-" : val,
                FontSize = 12,
                Foreground = ResourceBrush("AppText"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = new System.Windows.Controls.TextBlock { Text = val, TextWrapping = TextWrapping.Wrap, MaxWidth = 600 }
            });
            rows.Children.Add(row);
        }

        AddInfo(SymbolRegular.CalendarLtr16, Loc.Get("Str_Wiki_FrontMatterCreated"), "created");
        AddInfo(SymbolRegular.Edit16, Loc.Get("Str_Wiki_FrontMatterUpdated"), "updated");
        AddInfo(SymbolRegular.Link16, Loc.Get("Str_Wiki_FrontMatterSources"), "sources");
        AddInfo(SymbolRegular.Tag16, Loc.Get("Str_Wiki_FrontMatterTags"), "tags");

        return new BlockUIContainer(new Border
        {
            Background = ResourceBrush("AppSurface1"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 16),
            Child = rows
        });
    }
}
