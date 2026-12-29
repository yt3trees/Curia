using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using Markdig;
using Markdig.Parsers.Inlines;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Block = System.Windows.Documents.Block;

namespace Curia.Views.Controls;

/// <summary>Read-only view that shows Markdown text as a formatted, selectable document.</summary>
public partial class MarkdownView : System.Windows.Controls.UserControl
{
    private const int MaxRichLength = 100_000;
    private static readonly MarkdownPipeline Pipeline = CreatePipeline();

    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(MarkdownView),
        new PropertyMetadata("", (d, _) => ((MarkdownView)d).Render()));

    public string? Markdown
    {
        get => (string?)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    /// <summary>Raised for links that are not web addresses, such as a relative file path.</summary>
    public event Action<string>? FileLinkClicked;

    public MarkdownView()
    {
        InitializeComponent();
        CommandBindings.Add(new System.Windows.Input.CommandBinding(Markdig.Wpf.Commands.Hyperlink,
            (_, e) => OpenLink(e.Parameter as string)));
        // The pages live in a Frame, which would try to load the link as an app page and crash.
        AddHandler(Hyperlink.RequestNavigateEvent,
            new System.Windows.Navigation.RequestNavigateEventHandler((_, e) => e.Handled = true));
    }

    private static MarkdownPipeline CreatePipeline()
    {
        // Raw HTML is shown as text, and single line breaks are kept as written.
        var builder = new MarkdownPipelineBuilder()
            .UsePipeTables().UseTaskLists().UseAutoLinks().UseSoftlineBreakAsHardlineBreak().DisableHtml();
        // Keep Windows paths such as C:\Users\me\.curia intact.
        builder.InlineParsers.TryRemove<EscapeInlineParser>();
        return builder.Build();
    }

    private void Render()
    {
        var text = Markdown ?? "";
        var rich = text.Length <= MaxRichLength;
        Viewer.Visibility = rich ? Visibility.Visible : Visibility.Collapsed;
        PlainHost.Visibility = rich ? Visibility.Collapsed : Visibility.Visible;
        Plain.Text = rich ? "" : text;
        PlainHost.ScrollToTop();
        Viewer.Document = rich ? Build(text) : null;
    }

    private static FlowDocument Build(string text)
    {
        var source = Markdig.Markdown.Parse(FenceFrontMatter(text), Pipeline);
        // Show images as links so that opening a file never downloads anything.
        foreach (var image in source.Descendants<LinkInline>().Where(l => l.IsImage)) image.IsImage = false;

        var document = new FlowDocument();
        document.SetResourceReference(FrameworkContentElement.StyleProperty, Markdig.Wpf.Styles.DocumentStyleKey);
        var renderer = new WpfRenderer(document);
        Pipeline.Setup(renderer);
        renderer.Render(source);
        TightenSpacing(document.Blocks);
        return document;
    }

    /// <summary>Front matter would otherwise be read as a rule and a heading.</summary>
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

    private static void TightenSpacing(IEnumerable<Block> blocks, bool inList = false)
    {
        foreach (var block in blocks)
        {
            if (inList && block is (Paragraph or List)) block.Margin = new Thickness(0, 0, 0, 4);
            if (block is Section section) TightenSpacing(section.Blocks, inList);
            if (block is List list)
                foreach (var item in list.ListItems) TightenSpacing(item.Blocks, true);
            if (block is Table table)
                foreach (var cell in table.RowGroups.SelectMany(g => g.Rows).SelectMany(r => r.Cells))
                    foreach (var content in cell.Blocks) content.Margin = new Thickness(0);
        }
    }

    private void OpenLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            FileLinkClicked?.Invoke(url);
            return;
        }
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Debug.WriteLine($"[MarkdownView] Could not open link: {ex.Message}");
        }
    }
}
