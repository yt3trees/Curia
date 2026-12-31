using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Models;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

/// <summary>Query タブ。左に会話と質問の欄、右に履歴。</summary>
public partial class WikiQueryView : UserControl
{
    private readonly StackPanel _answer;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _title;
    private WikiViewModel _vm = null!;
    private bool _refreshPending;

    /// <summary>回答の中のリンクか、参照ページが押された。</summary>
    public event Action<string>? LinkClicked;

    public WikiQueryView()
    {
        InitializeComponent();
        _answer = this.FindControl<StackPanel>("Answer")!;
        _scroll = this.FindControl<ScrollViewer>("AnswerScroll")!;
        _title = this.FindControl<TextBlock>("TitleText")!;

        // Enter で質問する
        this.FindControl<TextBox>("QueryBox")!.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
            _vm.RunQueryCommand.Execute(null);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        // 履歴は右クリックで消せる
        this.FindControl<ListBox>("HistoryList")!.ContainerPrepared += (_, e) =>
        {
            var container = e.Container;
            var delete = new MenuItem();
            delete[!MenuItem.HeaderProperty] = delete.GetResourceObservable("Str_Wiki_Delete").ToBinding();
            delete.Click += (_, _) => _vm.DeleteQueryFromHistoryCommand.Execute(container.DataContext as WikiQueryRecord);
            container.ContextMenu = new ContextMenu { Items = { delete } };
        };
    }

    public void Attach(WikiViewModel vm) => _vm = vm;

    /// <summary>会話を組み直す。続けて呼ばれても 1 回にまとめる。</summary>
    public void Refresh()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        Dispatcher.UIThread.Post(Build);
    }

    private void Build()
    {
        _refreshPending = false;
        // 過去の会話を選んでいればその全体、そうでなければ今の会話
        var preview = _vm.SessionPreviewRecords.Count > 0;
        var records = preview ? _vm.SessionPreviewRecords : _vm.ConversationLog;
        var question = records.FirstOrDefault()?.Question ?? "";
        _title.Text = question;
        ToolTip.SetTip(_title, question.Length > 0 ? question : null);

        _answer.Children.Clear();
        var fontSize = _vm.MarkdownRenderFontSize;
        var first = true;
        foreach (var record in records)
        {
            // 最初の質問は、答えの上の題名として出している
            if (!first) _answer.Children.Add(QuestionHeading(record.Question, fontSize));
            first = false;

            if (record.Answer?.StartsWith(WikiViewModel.QueryErrorPrefix, StringComparison.Ordinal) != true)
            {
                var count = record.ReferencedPages.Count;
                var label = DialogParts.AiLabel(count == 0 ? null
                    : Loc.Format(count == 1 ? "Str_Wiki_AiGeneratedFromPageFormat" : "Str_Wiki_AiGeneratedFromPagesFormat", count));
                label.Margin = new Thickness(0, 0, 0, 12);
                _answer.Children.Add(label);
            }

            var body = new WikiMarkdown(scrolls: false);
            body.LinkClicked += link => LinkClicked?.Invoke(link);
            body.Show(record.Answer ?? "", fontSize, _vm.MarkdownRenderTextColor);
            _answer.Children.Add(body.View);

            // 参照ページ。1問だけなら下のボタンと同じなので出さない
            if (records.Count > 1 && record.ReferencedPages.Count > 0)
            {
                var references = DialogParts.Caption(Loc.Format("Str_Wiki_ReferencesLineFormat", string.Join(", ", record.ReferencedPages)));
                references.Margin = new Thickness(0, 4, 0, 0);
                _answer.Children.Add(references);
            }
        }

        if (!preview) Dispatcher.UIThread.Post(_scroll.ScrollToEnd, DispatcherPriority.Background);
        else _scroll.ScrollToHome();
    }

    private static Border QuestionHeading(string question, double fontSize)
    {
        var text = DialogParts.Text(question);
        text.FontWeight = FontWeight.SemiBold;
        text.FontSize = Math.Round(fontSize * 17 / 15);
        text.LineHeight = Math.Round(fontSize * 1.6);
        var border = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 16, 0, 0),
            Margin = new Thickness(0, 16, 0, 4), Child = text,
        };
        border[!Border.BorderBrushProperty] = border.GetResourceObservable("AppBorderSubtle").ToBinding();
        return border;
    }

    private void OnReferenceClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: string page }) LinkClicked?.Invoke(page);
    }
}
