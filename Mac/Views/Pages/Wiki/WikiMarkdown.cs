using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace Curia.Mac.Views.Pages;

/// <summary>
/// MarkdownView を Wiki の読む面に合わせる。[[リンク]] の変換、front matter の表、
/// 設定の文字の大きさと色、紙の幅はここで足す。
/// </summary>
internal sealed partial class WikiMarkdown
{
    private const string LinkScheme = "wiki:";
    private readonly ScrollViewer _scroll;
    private readonly StackPanel _document;

    public MarkdownView View { get; } = new();

    /// <summary>[[リンク]] か相対のリンクが押された。引数はページ名かパス。</summary>
    public event Action<string>? LinkClicked;

    /// <param name="scrolls">false は、外側の ScrollViewer の中に並べるとき。</param>
    public WikiMarkdown(bool scrolls = true)
    {
        _scroll = View.FindControl<ScrollViewer>("RichHost")!;
        _document = View.FindControl<StackPanel>("Document")!;

        // カードの中に置くので、部品の枠と面は外して中身だけ使う
        if (View.Content is Border { Child: { } inner } frame)
        {
            frame.Child = null;
            inner.Margin = default;
            View.Content = inner;
        }
        _document.MaxWidth = 672;
        _document.HorizontalAlignment = HorizontalAlignment.Left;
        _document.Margin = new Thickness(0, 0, 16, scrolls ? 16 : 0);
        if (!scrolls)
        {
            _scroll.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
            _document.Margin = default;
        }

        View.FileLinkClicked += url => LinkClicked?.Invoke(
            Uri.UnescapeDataString(url.StartsWith(LinkScheme, StringComparison.Ordinal) ? url[LinkScheme.Length..] : url));
    }

    public void Show(string markdown, double fontSize, string? textColor, bool keepScroll = false)
    {
        var offset = _scroll.Offset;
        var (metadata, body) = SplitFrontMatter(markdown);

        _document.SetValue(TextElement.FontSizeProperty, fontSize);
        if (Color.TryParse(textColor, out var color))
            _document.SetValue(TextElement.ForegroundProperty, new SolidColorBrush(color));
        else
            _document[!TextElement.ForegroundProperty] = _document.GetResourceObservable("AppText").ToBinding();

        View.Markdown = null; // 同じ本文でも組み直す
        View.Markdown = ConvertWikiLinks(body);
        foreach (var child in _document.Children) Resize(child, fontSize);
        if (metadata != null) _document.Children.Insert(0, BuildFrontMatterCard(metadata));

        if (keepScroll) Dispatcher.UIThread.Post(() => _scroll.Offset = offset, DispatcherPriority.Loaded);
    }

    [GeneratedRegex(@"(?<code>```[\s\S]*?(```|\z)|`[^`\n]*`)|\[\[(?<link>[^\[\]\n]+)\]\]")]
    private static partial Regex WikiLinkPattern();

    private static string ConvertWikiLinks(string markdown) => WikiLinkPattern().Replace(markdown, m =>
    {
        if (m.Groups["code"].Success) return m.Value;
        var parts = m.Groups["link"].Value.Split('|', 2);
        var target = parts[0].Trim();
        var label = parts.Length > 1 ? parts[1].Trim() : target;
        return $"[{label}]({LinkScheme}{Uri.EscapeDataString(target)})";
    });

    // MarkdownView は大きさ 15 で組むので、設定の大きさに合わせ直す
    private static void Resize(Control control, double fontSize)
    {
        switch (control)
        {
            case TextBlock text:
                var size = fontSize;
                var line = 1.6;
                if (text.IsSet(TextBlock.FontSizeProperty) && text.FontSize != 14)
                {
                    size = Math.Round(fontSize * text.FontSize / 15);
                    line = 1.3;
                }
                if (text.IsSet(TextBlock.FontSizeProperty)) text.FontSize = size;
                text.LineHeight = Math.Round(size * line);
                if (text.Inlines is { } inlines)
                    foreach (var run in inlines.OfType<Run>())
                        if (run.IsSet(TextElement.FontSizeProperty)) run.FontSize = fontSize;
                break;
            case Panel panel:
                foreach (var child in panel.Children) Resize(child, fontSize);
                break;
            case Border { Child: { } inner }:
                Resize(inner, fontSize);
                break;
        }
    }

    private static (Dictionary<string, string>? Metadata, string Body) SplitFrontMatter(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        if (lines[0].Trim() != "---") return (null, markdown);
        var end = Array.FindIndex(lines, 1, l => l.Trim() == "---");
        if (end < 0) return (null, markdown);

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines[1..end])
        {
            var parts = line.Split(':', 2);
            if (parts.Length != 2) continue;
            var val = parts[1].Trim();
            if (val.Length >= 2 && val.StartsWith('"') && val.EndsWith('"')) val = val[1..^1];
            if (val.Length >= 2 && val.StartsWith('\'') && val.EndsWith('\'')) val = val[1..^1];
            result[parts[0].Trim()] = val;
        }
        var shown = result.Keys.Any(key => key.ToLowerInvariant() is "created" or "updated" or "sources" or "tags");
        return (shown ? result : null, string.Join("\n", lines[(end + 1)..]));
    }

    private static Border BuildFrontMatterCard(Dictionary<string, string> metadata)
    {
        var rows = new StackPanel();

        void AddInfo(Symbol symbol, string labelKey, string key)
        {
            if (!metadata.TryGetValue(key, out var val)) return;
            if (val.StartsWith('[') && val.EndsWith(']'))
                val = val[1..^1].Replace("\"", "").Replace("'", "");

            var icon = DialogParts.Icon(symbol, 16);
            icon.Margin = new Thickness(0, 0, 4, 0);
            var label = DialogParts.Caption(Loc.Get(labelKey));
            label.Width = 72;
            var value = DialogParts.Caption(val == "" ? "-" : val, "AppText");
            value.TextWrapping = TextWrapping.NoWrap;
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(value, new TextBlock { Text = val, TextWrapping = TextWrapping.Wrap, MaxWidth = 600 });
            DockPanel.SetDock(icon, Dock.Left);
            DockPanel.SetDock(label, Dock.Left);
            rows.Children.Add(new DockPanel
            {
                Margin = new Thickness(0, rows.Children.Count == 0 ? 0 : 4, 0, 0),
                Children = { icon, label, value },
            });
        }

        AddInfo(Symbol.Calendar, "Str_Wiki_FrontMatterCreated", "created");
        AddInfo(Symbol.Edit, "Str_Wiki_FrontMatterUpdated", "updated");
        AddInfo(Symbol.Link, "Str_Wiki_FrontMatterSources", "sources");
        AddInfo(Symbol.Tag, "Str_Wiki_FrontMatterTags", "tags");

        var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 16), Child = rows };
        card[!Border.BackgroundProperty] = card.GetResourceObservable("AppSurface1").ToBinding();
        return card;
    }
}
