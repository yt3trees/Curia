using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Curia.Platform;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Parsers.Inlines;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using MdTable = Markdig.Extensions.Tables.Table;

namespace Curia.Mac.Views.Controls;

/// <summary>Markdown を整えて表示する、読み取り専用の部品。文字は段落ごとに選んでコピーできる。</summary>
public partial class MarkdownView : UserControl
{
    private const int MaxRichLength = 100_000;
    private static readonly MarkdownPipeline Pipeline = CreatePipeline();

    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown), "");

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    /// <summary>Web のアドレスでないリンク (相対のファイルパスなど) が押された。</summary>
    public event Action<string>? FileLinkClicked;

    public MarkdownView() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty) Render();
    }

    private static MarkdownPipeline CreatePipeline()
    {
        // 生の HTML は文字として出し、改行は書いたとおりに残す
        var builder = new MarkdownPipelineBuilder()
            .UsePipeTables().UseTaskLists().UseAutoLinks().UseSoftlineBreakAsHardlineBreak().DisableHtml();
        // C:\Users\me\.curia のようなパスを崩さない
        builder.InlineParsers.TryRemove<EscapeInlineParser>();
        return builder.Build();
    }

    private void Render()
    {
        var text = Markdown ?? "";
        var rich = text.Length <= MaxRichLength;
        RichHost.IsVisible = rich;
        Plain.IsVisible = !rich;
        Plain.Text = rich ? "" : text;
        Plain.CaretIndex = 0;
        RichHost.Offset = default;
        Document.Children.Clear();
        if (rich) AddBlocks(Document, Markdig.Markdown.Parse(FenceFrontMatter(text), Pipeline), 0);
    }

    /// <summary>そのままだと front matter が区切り線と見出しになる。</summary>
    private static string FenceFrontMatter(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines[0].TrimEnd() != "---") return text;
        var end = Array.FindIndex(lines, 1, l => l.TrimEnd() == "---");
        if (end < 2 || !lines[1].Contains(':')) return text;
        lines[0] = "```yaml";
        lines[end] = "```\n";
        return string.Join("\n", lines);
    }

    // ===== ブロック =====

    private void AddBlocks(Panel host, IEnumerable<MdBlock> blocks, int listDepth)
    {
        foreach (var block in blocks)
            if (Build(block, listDepth) is { } control)
                host.Children.Add(control);
    }

    private Control? Build(MdBlock block, int listDepth)
    {
        // リストの中は行間を詰める
        var bottom = listDepth > 0 ? 4 : 12;
        switch (block)
        {
            case HeadingBlock heading:
            {
                var text = TextFor(heading.Inline);
                (text.FontSize, text.LineHeight, text.FontWeight) = heading.Level switch
                {
                    1 => (22d, 30d, FontWeight.Bold),
                    2 => (17d, 24d, FontWeight.SemiBold),
                    _ => (15d, 24d, FontWeight.SemiBold),
                };
                text.Margin = new Thickness(0, heading.Level == 1 ? 0 : 16, 0, 8);
                return text;
            }
            case ParagraphBlock paragraph:
            {
                var text = TextFor(paragraph.Inline);
                text.Margin = new Thickness(0, 0, 0, bottom);
                return text;
            }
            case CodeBlock code:
                return BuildCode(code.Lines.ToString(), bottom);
            case ListBlock list:
                return BuildList(list, listDepth);
            case QuoteBlock quote:
            {
                var body = new StackPanel();
                AddBlocks(body, quote, listDepth);
                var border = new Border
                {
                    BorderThickness = new Thickness(4, 0, 0, 0), Padding = new Thickness(12, 0, 0, 0),
                    Margin = new Thickness(0, 0, 0, bottom), Child = body,
                };
                Paint(border, Border.BorderBrushProperty, "AppOverlay0");
                Paint(border, TextElement.ForegroundProperty, "AppSubtext0");
                return border;
            }
            case MdTable table:
                return BuildTable(table, bottom);
            case ThematicBreakBlock:
            {
                var line = new Border { Height = 1, Margin = new Thickness(0, 4, 0, 12) };
                Paint(line, Border.BackgroundProperty, "AppOverlay0");
                return line;
            }
            case LinkReferenceDefinitionGroup:
                return null;
            case ContainerBlock container:
            {
                var body = new StackPanel();
                AddBlocks(body, container, listDepth);
                return body;
            }
            case LeafBlock leaf:
            {
                var text = TextFor(leaf.Inline);
                if (leaf.Inline == null) text.Text = leaf.Lines.ToString();
                text.Margin = new Thickness(0, 0, 0, bottom);
                return text;
            }
            default:
                return null;
        }
    }

    private Control BuildCode(string code, double bottom)
    {
        var text = new SelectableTextBlock
        {
            Text = code, FontFamily = DialogParts.Mono, FontSize = 14, LineHeight = 20, TextWrapping = TextWrapping.Wrap,
        };
        var border = new Border
        {
            Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 0, bottom), Child = text,
        };
        Paint(border, Border.BackgroundProperty, "AppSurface2");
        return border;
    }

    private Control BuildList(ListBlock list, int listDepth)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, listDepth > 0 ? 0 : 12) };
        var number = int.TryParse(list.OrderedStart, out var start) ? start : 1;
        foreach (var item in list.OfType<ListItemBlock>())
        {
            Control marker;
            if ((item.FirstOrDefault() as ParagraphBlock)?.Inline?.FirstChild is TaskList task)
            {
                var icon = new SymbolIcon
                {
                    Symbol = task.Checked ? Symbol.CheckboxChecked : Symbol.CheckboxUnchecked,
                    FontSize = 16, HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0),
                };
                Avalonia.Automation.AutomationProperties.SetName(icon, task.Checked ? "[x]" : "[ ]");
                marker = icon;
            }
            else
            {
                marker = new TextBlock
                {
                    Text = list.IsOrdered ? $"{number}." : (listDepth % 3) switch { 0 => "•", 1 => "◦", _ => "▪" },
                    LineHeight = 24, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 8, 0),
                };
            }
            number++;

            var body = new StackPanel();
            AddBlocks(body, item, listDepth + 1);
            Grid.SetColumn(body, 1);
            panel.Children.Add(new Grid
            {
                ColumnDefinitions = [new ColumnDefinition(GridLength.Auto) { MinWidth = 24 }, new ColumnDefinition()],
                Children = { marker, body },
            });
        }
        return panel;
    }

    private Control BuildTable(MdTable table, double bottom)
    {
        var rows = table.OfType<TableRow>().ToList();
        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        var grid = new Grid();
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());

        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < columns; c++)
            {
                var content = new StackPanel();
                if (c < rows[r].Count && rows[r][c] is TableCell cell)
                    foreach (var child in cell)
                        if (Build(child, 0) is { } control)
                        {
                            control.Margin = default;
                            if (control is TextBlock text && c < table.ColumnDefinitions.Count)
                                text.TextAlignment = table.ColumnDefinitions[c].Alignment switch
                                {
                                    TableColumnAlign.Center => TextAlignment.Center,
                                    TableColumnAlign.Right => TextAlignment.Right,
                                    _ => TextAlignment.Left,
                                };
                            content.Children.Add(control);
                        }

                var border = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(8, 4), Child = content };
                Paint(border, Border.BorderBrushProperty, "AppOverlay0");
                if (rows[r].IsHeader)
                {
                    Paint(border, Border.BackgroundProperty, "AppSurface2");
                    TextElement.SetFontWeight(border, FontWeight.SemiBold);
                }
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }

        var frame = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 0, 0, bottom), Child = grid };
        Paint(frame, Border.BorderBrushProperty, "AppOverlay0");
        return frame;
    }

    private void Paint(Control target, AvaloniaProperty property, string key)
        => target[!property] = this.GetResourceObservable(key).ToBinding();

    // ===== 文字 =====

    private sealed record LinkRange(int Start, int End, string Url);

    private sealed class TextBuilder
    {
        public readonly InlineCollection Inlines = [];
        public readonly List<LinkRange> Links = [];
        public int Length;
    }

    private readonly record struct TextStyle(bool Bold = false, bool Italic = false, bool Code = false, bool Link = false);

    private SelectableTextBlock TextFor(ContainerInline? inline)
    {
        var block = new SelectableTextBlock { LineHeight = 24, TextWrapping = TextWrapping.Wrap };
        if (inline == null) return block;
        var builder = new TextBuilder();
        AddInlines(builder, inline, default);
        block.Inlines = builder.Inlines;
        if (builder.Links.Count > 0) AttachLinks(block, builder.Links);
        return block;
    }

    private void AddInlines(TextBuilder builder, ContainerInline container, TextStyle style)
    {
        foreach (var inline in container) AddInline(builder, inline, style);
    }

    private void AddInline(TextBuilder builder, MdInline inline, TextStyle style)
    {
        switch (inline)
        {
            case LiteralInline literal:
                AddRun(builder, literal.Content.ToString(), style);
                break;
            case CodeInline code:
                AddRun(builder, code.Content, style with { Code = true });
                break;
            case LineBreakInline:
                AddRun(builder, "\n", style);
                break;
            case EmphasisInline emphasis:
                AddInlines(builder, emphasis, emphasis.DelimiterCount >= 2 ? style with { Bold = true } : style with { Italic = true });
                break;
            // 画像もリンクとして出し、開いただけでは何も取りに行かない
            case LinkInline link:
            {
                var start = builder.Length;
                AddInlines(builder, link, style with { Link = true });
                if (builder.Length == start) AddRun(builder, link.Url ?? "", style with { Link = true });
                if (!string.IsNullOrWhiteSpace(link.Url)) builder.Links.Add(new LinkRange(start, builder.Length, link.Url));
                break;
            }
            case AutolinkInline auto:
            {
                var start = builder.Length;
                AddRun(builder, auto.Url, style with { Link = true });
                builder.Links.Add(new LinkRange(start, builder.Length, auto.IsEmail ? "mailto:" + auto.Url : auto.Url));
                break;
            }
            case HtmlEntityInline entity:
                AddRun(builder, entity.Transcoded.ToString(), style);
                break;
            case TaskList: // 行頭の印として出している
                break;
            case ContainerInline nested:
                AddInlines(builder, nested, style);
                break;
            default:
                AddRun(builder, inline.ToString() ?? "", style);
                break;
        }
    }

    private void AddRun(TextBuilder builder, string text, TextStyle style)
    {
        if (text.Length == 0) return;
        var run = new Run(text);
        if (style.Bold) run.FontWeight = FontWeight.Bold;
        if (style.Italic) run.FontStyle = FontStyle.Italic;
        if (style.Code)
        {
            run.FontFamily = DialogParts.Mono;
            run.FontSize = 14;
            run[!TextElement.BackgroundProperty] = this.GetResourceObservable("AppSurface2").ToBinding();
        }
        if (style.Link)
        {
            run[!TextElement.ForegroundProperty] = this.GetResourceObservable("AppBlue").ToBinding();
            run.TextDecorations = TextDecorations.Underline;
        }
        builder.Inlines.Add(run);
        builder.Length += text.Length;
    }

    // 文字を選べるように部品は埋め込まず、押した位置の文字でリンクを判定する
    private void AttachLinks(SelectableTextBlock block, List<LinkRange> links)
    {
        LinkRange? At(PointerEventArgs e)
        {
            var point = e.GetPosition(block) - new Point(block.Padding.Left, block.Padding.Top);
            var hit = block.TextLayout.HitTestPoint(point);
            return hit.IsInside ? links.FirstOrDefault(l => hit.TextPosition >= l.Start && hit.TextPosition < l.End) : null;
        }

        LinkRange? pressed = null;
        block.AddHandler(PointerPressedEvent, (_, e) =>
            pressed = e.GetCurrentPoint(block).Properties.IsLeftButtonPressed ? At(e) : null,
            RoutingStrategies.Bubble, handledEventsToo: true);
        block.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            // ドラッグで選んだときは開かない
            if (pressed != null && pressed == At(e) && block.SelectionStart == block.SelectionEnd) OpenLink(pressed.Url);
            pressed = null;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        block.PointerMoved += (_, e) => block.Cursor = new Cursor(At(e) != null ? StandardCursorType.Hand : StandardCursorType.Ibeam);
    }

    private void OpenLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            FileLinkClicked?.Invoke(url);
            return;
        }
        try { OsShell.OpenUrl(uri.AbsoluteUri); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Debug.WriteLine($"[MarkdownView] Could not open link: {ex.Message}");
        }
    }
}
