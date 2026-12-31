using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using FluentIcons.Avalonia;
using Markdig;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;

namespace Curia.Mac.Views.Pages;

// Markdown の編集の補助とプレビュー。Windows 版の整形表示が持つ操作 (チェックの切り替え、
// リストの継続、字下げ、リンク) をここで受け持つ。
public partial class EditorPage
{
    private static readonly MarkdownPipeline TaskPipeline =
        new MarkdownPipelineBuilder().UsePipeTables().UseTaskLists().UsePreciseSourceLocation().Build();

    private static readonly Regex ListPrefix =
        new(@"^(?<indent>[ \t]*(?:>[ \t]?)*)(?:(?<bullet>[-*+])|(?<number>\d{1,9})(?<delimiter>[.)]))(?<space>[ \t]+)(?<task>\[[ xX]\][ \t]+)?");
    private static readonly Regex QuotePrefix = new(@"^[ \t]*(?:>[ \t]?)+");

    /// <summary>チェック欄の「[」の位置。コードの中などは含まない。</summary>
    private static List<int> TaskOffsets(string text)
        => Markdig.Markdown.Parse(text, TaskPipeline).Descendants<TaskList>()
            .Select(t => t.Span.Start)
            .Where(i => i >= 0 && i + 2 < text.Length && text[i] == '[' && text[i + 2] == ']')
            .ToList();

    private void ToggleTask(int offset)
        => _editor.Document.Replace(offset + 1, 1, _editor.Document.GetCharAt(offset + 1) == ' ' ? "x" : " ");

    private void OnEditorPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_editor).Properties.IsLeftButtonPressed) return;
        var view = _editor.TextArea.TextView;
        if (view.GetPositionFloor(e.GetPosition(view) + view.ScrollOffset) is not { } position) return;
        var offset = _editor.Document.GetOffset(position.Location);
        var line = _editor.Document.GetLineByOffset(offset);

        // Cmd+クリックでリンクを開く
        if (e.KeyModifiers == CommandKey)
        {
            var match = Regex.Match(_editor.Document.GetText(line), @"\[.*?\]\(([^\)]+)\)");
            if (!match.Success) return;
            e.Handled = true;
            OpenLink(match.Groups[1].Value);
            return;
        }

        // Windows 版の整形表示と同じく、カーソルのない行のチェック欄は押すと切り替わる
        if (e.KeyModifiers != KeyModifiers.None || e.ClickCount != 1 || _editor.IsReadOnly
            || !IsMarkdown(ViewModel.CurrentFile)
            || (_editor.TextArea.IsKeyboardFocusWithin && _editor.TextArea.Caret.Line == line.LineNumber)) return;
        var task = TaskOffsets(_editor.Text).Where(i => offset >= i && offset < i + 3).Select(i => (int?)i).FirstOrDefault();
        if (task is not { } start) return;
        e.Handled = true;
        ToggleTask(start);
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_editor.IsReadOnly || !IsMarkdown(ViewModel.CurrentFile)) return;
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) e.Handled = ContinueList();
        else if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            Indent(outdent: e.KeyModifiers == KeyModifiers.Shift);
            e.Handled = true;
        }
    }

    /// <summary>リストと引用の行で Enter を押したら、次の行にも印を付ける。印だけの行では印を消す。</summary>
    private bool ContinueList()
    {
        if (_editor.SelectionLength > 0) return false;
        var document = _editor.Document;
        var caret = _editor.CaretOffset;
        var line = document.GetLineByOffset(caret);
        var text = document.GetText(line);

        // コードブロックの中では何もしない
        if (Regex.Count(document.GetText(0, line.Offset), "^[ \t]*```", RegexOptions.Multiline) % 2 == 1) return false;

        string next;
        int prefix;
        var list = ListPrefix.Match(text);
        if (list.Success)
        {
            prefix = list.Length;
            var marker = list.Groups["bullet"].Success
                ? list.Groups["bullet"].Value
                : $"{long.Parse(list.Groups["number"].Value) + 1}{list.Groups["delimiter"].Value}";
            next = list.Groups["indent"].Value + marker + list.Groups["space"].Value + (list.Groups["task"].Success ? "[ ] " : "");
        }
        else if (QuotePrefix.Match(text) is { Success: true } quote)
        {
            prefix = quote.Length;
            next = quote.Value;
        }
        else return false;

        if (caret - line.Offset < prefix) return false;
        if (text[prefix..].Trim().Length == 0)
        {
            document.Remove(line.Offset, line.Length);
            return true;
        }
        var insert = TextUtilities.GetNewLineFromDocument(document, line.LineNumber) + next;
        document.Insert(caret, insert);
        _editor.CaretOffset = caret + insert.Length;
        _editor.TextArea.Caret.BringCaretToView();
        return true;
    }

    private void Indent(bool outdent)
    {
        var document = _editor.Document;
        var start = _editor.SelectionLength > 0 ? _editor.SelectionStart : _editor.CaretOffset;
        var end = start + _editor.SelectionLength;
        var first = document.GetLineByOffset(start).LineNumber;
        var last = document.GetLineByOffset(end).LineNumber;
        // 次の行の先頭まで選んだときは、その行を含めない
        if (last > first && document.GetLineByNumber(last).Offset == end) last--;

        using (document.RunUpdate())
        {
            for (var number = first; number <= last; number++)
            {
                var line = document.GetLineByNumber(number);
                if (!outdent)
                {
                    document.Insert(line.Offset, "  ", AnchorMovementType.AfterInsertion);
                    continue;
                }
                var text = document.GetText(line);
                var count = text.StartsWith('\t') ? 1 : text.StartsWith("  ") ? 2 : text.StartsWith(' ') ? 1 : 0;
                if (count > 0) document.Remove(line.Offset, count);
            }
        }
    }

    // ===== プレビュー =====

    private int _previewHit = -1;
    private string _previewQuery = "";

    private void SetUpPreview()
    {
        Preview.FileLinkClicked += OpenLink;
        ApplyPreviewTheme();
    }

    // MarkdownView には文字の大きさと色の口がないので、中の本文に入れる
    private void ApplyPreviewTheme()
    {
        if (Preview.FindControl<StackPanel>("Document") is not { } body) return;
        TextElement.SetFontSize(body, ViewModel.EditorFontSize);
        if (Avalonia.Media.Color.TryParse(ViewModel.EditorTextColor, out var color))
            TextElement.SetForeground(body, new Avalonia.Media.SolidColorBrush(color));
        else
            body[!TextElement.ForegroundProperty] = body.GetResourceObservable("AppText").ToBinding();
    }

    private void RenderPreview()
    {
        _previewHit = -1;
        var text = ViewModel.EditorText;
        if (Preview.Markdown == text) return;
        Preview.Markdown = text;
        AttachPreviewChecks();
    }

    /// <summary>プレビューのチェック欄を押して切り替えられるようにする。</summary>
    private void AttachPreviewChecks()
    {
        if (Preview.FindControl<StackPanel>("Document") is not { } body) return;
        var icons = body.GetLogicalDescendants().OfType<SymbolIcon>()
            .Where(i => Avalonia.Automation.AutomationProperties.GetName(i) is "[x]" or "[ ]").ToList();
        var offsets = TaskOffsets(_editor.Text);
        // 対応が取れないときは、違う行を書き換えないよう付けない
        if (icons.Count != offsets.Count) return;

        for (var i = 0; i < icons.Count; i++)
        {
            var index = i;
            icons[i].Cursor = new Cursor(StandardCursorType.Hand);
            icons[i].PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(Preview).Properties.IsLeftButtonPressed) return;
                var current = TaskOffsets(_editor.Text);
                if (index >= current.Count) return;
                e.Handled = true;
                var scroll = Preview.FindControl<ScrollViewer>("RichHost");
                var position = scroll?.Offset ?? default;
                ToggleTask(current[index]);
                RenderPreview();
                Dispatcher.UIThread.Post(() => { if (scroll != null) scroll.Offset = position; }, DispatcherPriority.Loaded);
            };
        }
    }

    private void FindInPreview(string query, bool forward)
    {
        var hits = new List<(SelectableTextBlock Block, int Index)>();
        foreach (var block in Preview.GetVisualDescendants().OfType<SelectableTextBlock>())
        {
            block.ClearSelection();
            var text = block.Inlines is { Count: > 0 } inlines
                ? string.Concat(inlines.OfType<Run>().Select(r => r.Text))
                : block.Text ?? "";
            for (var i = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); i >= 0;
                 i = text.IndexOf(query, i + query.Length, StringComparison.OrdinalIgnoreCase))
                hits.Add((block, i));
        }
        if (hits.Count == 0) return;

        if (_previewQuery != query) _previewHit = -1;
        _previewQuery = query;
        _previewHit = _previewHit < 0
            ? forward ? 0 : hits.Count - 1
            : (_previewHit + (forward ? 1 : hits.Count - 1)) % hits.Count;

        var (hit, start) = hits[_previewHit];
        hit.SelectionStart = start;
        hit.SelectionEnd = start + query.Length;
        hit.BringIntoView();
    }
}
