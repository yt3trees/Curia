using System.Collections.Specialized;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Models;
using Curia.Services;
using Curia.Services.Agent;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

public partial class AgentChatPage : UserControl
{
    /// <summary>(IsAssistant, Text) から、表示する Markdown を作る。</summary>
    public static readonly IMultiValueConverter AssistantText =
        new FuncMultiValueConverter<object?, string>(values => values.ToList() is [true, string text] ? text : "");

    public AgentChatViewModel ViewModel { get; }

    private readonly AgentUiActions _uiActions;

    public AgentChatPage(AgentChatViewModel viewModel, AgentUiActions uiActions)
    {
        ViewModel = viewModel;
        _uiActions = uiActions;
        DataContext = ViewModel;
        InitializeComponent();
        Loaded += OnLoaded;
        ContentRoot.SizeChanged += (_, _) => PlaceSidePanel();
        InputBox.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
        ViewModel.Messages.CollectionChanged += OnMessagesChanged;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AgentChatViewModel.IsToolsPanelVisible) or nameof(AgentChatViewModel.IsHistoryPanelVisible)) PlaceSidePanel();
        };
        _uiActions.OpenInEditorAsync = async (project, path) => await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Shell?.NavigateToEditorAndOpenFile(project, path);
        });
        _uiActions.NavigateAsync = async (page, project) => await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Shell is not { } window) return;
            if (page == "timeline" && project != null)
            {
                window.NavigateToTimeline(project);
                return;
            }
            window.NavigateTo(page switch
            {
                "dashboard" => AppPage.Dashboard, "wiki" => AppPage.Wiki, "schedule" => AppPage.Schedule,
                "editor" => AppPage.Editor, "timeline" => AppPage.Timeline, _ => AppPage.Settings
            });
        });
        ViewModel.RefreshTools();
        _uiActions.ReviewFocusUpdateAsync = (result, refine) => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (Shell is not { } owner) return (false, (string?)null);
            return await ProposalReviewDialog.ShowAsync(
                owner,
                result,
                Loc.Get("Str_AgentChat_ReviewFocusUpdate"),
                extraInfo: result.Summary,
                refineFunc: refine);
        });
        _uiActions.ReviewDecisionLogAsync = (proposal, refine) => Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (Shell is not { } owner) return (false, (string?)null);
            return await ProposalReviewDialog.ShowAsync(
                owner,
                proposal,
                Loc.Get("Str_AgentChat_ReviewDecisionLog"),
                extraInfo: proposal.Summary,
                refineFunc: refine);
        });
    }

    // 実行中に別のページへ移ると自分は画面から外れるので、その場合はアプリの主窓を使う
    private MainWindow? Shell => TopLevel.GetTopLevel(this) as MainWindow
        ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;

    // 広い画面では会話の横に、狭い画面では会話に重ねて右の欄を出す
    private void PlaceSidePanel()
    {
        var beside = (ViewModel.IsToolsPanelVisible || ViewModel.IsHistoryPanelVisible) && ContentRoot.Bounds.Width >= 48 + 360 + 24 + 480;
        ChatArea.Margin = new Thickness(0, 0, beside ? 384 : 0, 0);
    }

    // Windows 版と同じく Ctrl+Enter (Mac は Cmd+Enter も) で送る。Enter だけなら改行
    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
        // 日本語入力の変換中の Enter では送らない
        if (!string.IsNullOrEmpty(InputBox.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault()?.PreeditText)) return;
        e.Handled = true;
        if (ViewModel.SendCommand.CanExecute(null)) ViewModel.SendCommand.Execute(null);
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 足した行の高さが決まってから送る
        if (ViewModel.Messages.Count > 0)
            Dispatcher.UIThread.Post(MessageScrollViewer.ScrollToEnd, DispatcherPriority.Background);
    }

    // 答えは枠と内側の余白なしで、会話の面にそのまま置く
    private void OnMarkdownViewLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not MarkdownView { Content: Border { Child: Grid body } frame }) return;
        frame.Background = Brushes.Transparent;
        frame.BorderThickness = default;
        body.Margin = default;
        if (body.Children[0] is ScrollViewer { Content: StackPanel document }) document.Margin = default;
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.EnsureInitializedAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AgentChatPage] OnLoaded failed: {ex}");
            Shell?.ShowErrorToast($"Failed to load Agent Chat: {ex.Message}");
        }
    }
}
