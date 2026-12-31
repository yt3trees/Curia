using System.Diagnostics;
using System.Reflection;
using System.Xml;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;

namespace Curia.Mac.Views.Controls;

/// <summary>エディターの Markdown の色分け。Windows 版と同じ Markdown.xshd を読む。</summary>
public static class MarkdownHighlighting
{
    private static readonly Lazy<IHighlightingDefinition?> Loaded = new(Load);

    /// <summary>読めなかったときは null (色分けなしで表示する)。</summary>
    public static IHighlightingDefinition? Definition => Loaded.Value;

    private static IHighlightingDefinition? Load()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Markdown.xshd")
                ?? throw new FileNotFoundException("Embedded resource not found: Markdown.xshd");
            using var text = new StreamReader(stream);
            // AvaloniaEdit はこの名前空間でないと新しい書式と見なさない
            var xshd = text.ReadToEnd().Replace("sharpdevelop/avalonedit/syntaxdefinition", "sharpdevelop/syntaxdefinition");
            using var reader = XmlReader.Create(new StringReader(xshd));
            var definition = HighlightingLoader.Load(reader, HighlightingManager.Instance);
            HighlightingManager.Instance.RegisterHighlighting("Markdown", [".md", ".markdown"], definition);
            return definition;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MarkdownHighlighting] {ex.Message}");
            return null;
        }
    }
}
