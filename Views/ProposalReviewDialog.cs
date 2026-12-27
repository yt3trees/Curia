using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using DiffPlex;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using Curia.Helpers;
using Curia.Models;
using Curia.Views.Controls;

namespace Curia.Views;

/// <summary>
/// LLM 提案の差分確認ダイアログ。Dashboard、Editor、Capture、Agent Chat、Wiki で共用する。
/// </summary>
internal static class ProposalReviewDialog
{
    /// <summary>
    /// 差分確認ダイアログを表示する。
    /// </summary>
    /// <param name="owner">オーナーウィンドウ</param>
    /// <param name="proposal">提案内容</param>
    /// <param name="titleText">題名</param>
    /// <param name="extraInfo">サマリ下に表示する追加情報 (null で非表示)</param>
    /// <param name="refineFunc">リファイン関数 (currentProposed, instructions) → refined。null なら欄を出さない</param>
    /// <param name="onReject">Reject ボタンのコールバック。null 以外なら Reject と、後で決めるボタンを出す (どちらも apply=false で完了する)</param>
    public static Task<(bool apply, string? content)> ShowAsync(
        Window owner,
        FileUpdateProposal proposal,
        string titleText,
        string? extraInfo = null,
        Func<string, string, Task<string>>? refineFunc = null,
        Action? onReject = null)
    {
        var tcs = new TaskCompletionSource<(bool apply, string? content)>();
        var currentProposed = proposal.ProposedContent;

        var dialog = new AppDialog(titleText, owner, AppDialog.WideWidth);
        dialog.Add(DialogParts.AiLabel());
        if (!string.IsNullOrWhiteSpace(proposal.Summary))
            dialog.Add(DialogParts.Text(proposal.Summary), gap: 8);
        if (!string.IsNullOrWhiteSpace(extraInfo) && extraInfo != proposal.Summary)
            dialog.Add(DialogParts.Caption(extraInfo), gap: 8);

        var diff = new DiffView();
        diff.Show(proposal.CurrentContent, currentProposed);
        dialog.Fill(diff.Panel, 640);
        dialog.AllowResize(520, 400);

        // 適用と却下は同じ強さにし、画面から判断を誘わない
        var applyButton = dialog.AddAction(Loc.Get("Str_Proposal_Apply"), DialogAction.Secondary);
        applyButton.Click += (_, _) => Complete(true, currentProposed);
        if (onReject != null)
            dialog.AddAction(Loc.Get("Str_Proposal_Reject"), DialogAction.Secondary).Click += (_, _) =>
            {
                onReject();
                Complete(false, null);
            };
        dialog.AddCancel(onReject != null ? Loc.Get("Str_Proposal_DecideLater") : Loc.Get("Str_Common_Cancel"));
        dialog.AddHelper(Loc.Get("Str_Proposal_ViewDebug")).Click += (_, _) => AppDialog.ForText(dialog, Loc.Get("Str_Proposal_DebugLogTitle"),
            DialogParts.JoinDebugLog(
                (Loc.Get("Str_Proposal_DebugSystemPrompt"), proposal.DebugSystemPrompt),
                (Loc.Get("Str_Proposal_DebugUserPrompt"), proposal.DebugUserPrompt),
                (Loc.Get("Str_Proposal_DebugResponse"), proposal.DebugResponse)), wrap: false).ShowDialog();

        if (refineFunc != null)
            AddRefineRow(dialog, Loc.Get("Str_Proposal_RefinePlaceholder"), applyButton, async instructions =>
            {
                currentProposed = await refineFunc(currentProposed, instructions);
                diff.Show(proposal.CurrentContent, currentProposed);
            });

        void Complete(bool apply, string? content)
        {
            tcs.TrySetResult((apply, content));
            dialog.Accept();
        }
        dialog.Closed += (_, _) =>
        {
            tcs.TrySetResult((false, null));
            dialog.Owner?.Activate();
        };

        dialog.Show();
        dialog.Activate();
        return tcs.Task;
    }

    /// <summary>
    /// AI に直しを頼む行。処理中は欄と適用のボタンを止める。Ctrl+Enter でも頼める。
    /// </summary>
    internal static void AddRefineRow(AppDialog dialog, string example, Wpf.Ui.Controls.Button applyButton,
        Func<string, Task> refine)
    {
        var input = DialogParts.Named(
            DialogParts.Styled(new Wpf.Ui.Controls.TextBox { PlaceholderText = example }, "InputUiTextBox"),
            Loc.Get("Str_Proposal_RefineLabel"));
        var button = DialogParts.Button(Loc.Get("Str_Proposal_Refine"));
        var status = DialogParts.Caption("");
        status.Visibility = Visibility.Collapsed;
        void SetStatus(string text)
        {
            status.Text = text;
            status.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        dialog.AddBelow(DialogParts.WithTrailing(input, button));
        dialog.AddBelow(status);
        DialogParts.PressOnCtrlEnter(input, button);

        button.Click += async (_, _) =>
        {
            var instructions = input.Text.Trim();
            dialog.ShowError("");
            if (instructions.Length == 0)
            {
                SetStatus(Loc.Get("Str_Proposal_ErrorEnterChange"));
                input.Focus();
                return;
            }

            input.IsEnabled = button.IsEnabled = applyButton.IsEnabled = false;
            button.Content = Loc.Get("Str_Proposal_Refining");
            SetStatus("");
            try
            {
                await refine(instructions);
                input.Clear();
                SetStatus(Loc.Get("Str_Proposal_Updated"));
            }
            catch (Exception ex)
            {
                dialog.ShowError(Loc.Format("Str_Proposal_ErrorRefineFailedFormat", ex.Message));
            }
            finally
            {
                input.IsEnabled = button.IsEnabled = applyButton.IsEnabled = true;
                button.Content = Loc.Get("Str_Proposal_Refine");
            }
        };
    }

    /// <summary>
    /// 読み取り専用の等幅の表示。Shift+ホイールで横に送る。
    /// </summary>
    internal static TextEditor CreateViewer(string text = "", IHighlightingDefinition? highlighting = null)
    {
        var viewer = new TextEditor
        {
            Text = text,
            SyntaxHighlighting = highlighting,
            FontFamily = DialogParts.Mono,
            FontSize = 14,
            IsReadOnly = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        viewer.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "EditorBackground");
        viewer.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "EditorForeground");
        viewer.SetResourceReference(TextEditor.LineNumbersForegroundProperty, "AppSubtext0");

        // 最終行が横のスクロールバーに隠れないようにする
        viewer.Options.AllowScrollBelowDocument = false;
        var margin = viewer.TextArea.TextView.Margin;
        viewer.TextArea.TextView.Margin = new Thickness(margin.Left, margin.Top, margin.Right,
            SystemParameters.HorizontalScrollBarHeight + 2);

        viewer.PreviewMouseWheel += (_, e) =>
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
            if (viewer.Template?.FindName("PART_ScrollViewer", viewer) is not ScrollViewer { ScrollableWidth: > 0 } scroll) return;
            const double step = 48d;
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + (e.Delta > 0 ? -step : step));
            e.Handled = true;
        };
        return viewer;
    }

    /// <summary>表示を角丸の面に入れる。</summary>
    internal static Border WrapViewer(TextEditor viewer)
    {
        var panel = DialogParts.Panel(viewer, padding: 8);
        panel.SetResourceReference(Border.BackgroundProperty, "EditorBackground");
        return panel;
    }
}

/// <summary>2 つの全文の差分を、+ と - の行で見せる。</summary>
internal sealed class DiffView
{
    private readonly DiffLineBackgroundRenderer _renderer = new();

    public DiffView()
    {
        Viewer = ProposalReviewDialog.CreateViewer();
        Viewer.ShowLineNumbers = true;
        Viewer.TextArea.TextView.BackgroundRenderers.Add(_renderer);
        Panel = ProposalReviewDialog.WrapViewer(Viewer);
    }

    public TextEditor Viewer { get; }
    public Border Panel { get; }

    public void Show(string current, string proposed)
    {
        var text = new StringBuilder();
        var lineTypes = new Dictionary<int, ChangeType>();
        var lineNumber = 0;
        foreach (var line in new InlineDiffBuilder(new Differ()).BuildDiffModel(current, proposed).Lines)
        {
            lineNumber++;
            var mark = line.Type switch
            {
                ChangeType.Inserted => "+ ",
                ChangeType.Deleted => "- ",
                ChangeType.Modified => "~ ",
                _ => "  ",
            };
            if (mark != "  ") lineTypes[lineNumber] = line.Type;
            text.AppendLine(mark + line.Text);
        }
        _renderer.SetLineTypes(lineTypes);
        Viewer.Text = text.ToString();
    }
}

/// <summary>
/// diff ビュー用の行背景レンダラー。ProposalReviewDialog と EditorPage で共用する。
/// </summary>
internal sealed class DiffLineBackgroundRenderer : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Background;
    private Dictionary<int, ChangeType> _lineTypes = new();

    public void SetLineTypes(Dictionary<int, ChangeType> lineTypes)
    {
        _lineTypes = new Dictionary<int, ChangeType>(lineTypes);
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_lineTypes.Count == 0) return;
        foreach (var visualLine in textView.VisualLines)
        {
            var lineNumber = visualLine.FirstDocumentLine.LineNumber;
            if (!_lineTypes.TryGetValue(lineNumber, out var changeType)) continue;
            var brushKey = changeType switch
            {
                ChangeType.Inserted => "SoftGreenBg",
                ChangeType.Deleted  => "SoftRedBg",
                ChangeType.Modified => "SoftYellowBg",
                _ => null
            };
            if (brushKey == null || textView.TryFindResource(brushKey) is not System.Windows.Media.Brush brush) continue;
            var y      = visualLine.VisualTop - textView.ScrollOffset.Y;
            var height = visualLine.Height;
            drawingContext.DrawRectangle(brush, null, new System.Windows.Rect(0, y, textView.ActualWidth, height));
        }
    }
}
