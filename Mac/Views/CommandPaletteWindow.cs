using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Models;
using Curia.Services;
using Curia.ViewModels;
using FluentIcons.Common;
using Microsoft.Extensions.DependencyInjection;

namespace Curia.Mac.Views;

/// <summary>
/// Command Palette ウィンドウ。Cmd+K (開発用の Windows では Ctrl+K) やホットキーで起動する。
/// 先頭の文字で絞り込む: &gt; プロジェクト操作、@ エディター、/ フォルダー、+ タスク追加。? は Agent Chat への質問。
/// 絞り込みそのものは CommandPaletteViewModel が行う。
/// </summary>
public class CommandPaletteWindow : Window
{
    private readonly CommandPaletteViewModel _viewModel = null!;
    private readonly IAppShell _shell = null!;
    private readonly TextBox _searchBox = null!;
    private readonly ListBox _commandList = null!;

    // IME 制御は日本語環境でのみ行う
    private static readonly bool NeedsImeControl =
        CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "ja" ||
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja";

    private bool _canCloseOnDeactivate;
    private bool _isClosed;
    private bool _suppressTextChanged;

    public CommandPaletteWindow() { }

    public CommandPaletteWindow(CommandPaletteViewModel viewModel, IAppShell shell)
    {
        _viewModel = viewModel;
        _shell = shell;

        Title = Loc.Get("Str_Palette_Commands");
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        CanResize = false;
        SizeToContent = SizeToContent.Height;
        Width = AppDialog.ReadWidth;
        MaxHeight = 520;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _searchBox = BuildSearchBox();
        _commandList = BuildCommandList();
        Content = BuildContent();
        DataContext = viewModel;
        PositionOnScreen();

        // 開ききる前の一時的な非活性化では閉じない
        Opened += (_, _) =>
        {
            PositionOnScreen();
            FocusSearchBox();
            Dispatcher.UIThread.Post(() => _canCloseOnDeactivate = true, DispatcherPriority.Background);
        };
        Deactivated += (_, _) =>
        {
            if (_canCloseOnDeactivate) Dispatcher.UIThread.Post(CloseOnce);
        };
        // ホットキー (他のアプリからの移動) でも、入力欄にフォーカスが届くようにする
        Activated += (_, _) => FocusSearchBox();

        viewModel.PropertyChanged += OnViewModelPropertyChanged;

        Func<string, Task> askAgentHandler = AskAgentAsync;
        viewModel.OnAskAgent = askAgentHandler;

        Closed += (_, _) =>
        {
            _isClosed = true;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            if (ReferenceEquals(viewModel.OnAskAgent, askAgentHandler)) viewModel.OnAskAgent = null;
        };

        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void CloseOnce()
    {
        _canCloseOnDeactivate = false;
        if (!_isClosed) Close();
    }

    private void FocusSearchBox()
    {
        _searchBox.Focus();
        if (NeedsImeControl) InputMethod.SetIsInputMethodEnabled(_searchBox, false);
    }

    /// <summary>検索の行の中心が、主画面の中央に来るように置く。</summary>
    private void PositionOnScreen()
    {
        if (Screens.Primary is not { } screen) return;
        var area = screen.WorkingArea;
        var scale = DesktopScaling;
        Position = new PixelPoint(
            area.X + (int)((area.Width - Width * scale) / 2),
            area.Y + (int)(area.Height / 2.0 - 24 * scale));
    }

    private Border BuildContent()
    {
        var searchIcon = DialogParts.Icon(Symbol.Search);
        searchIcon.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(searchIcon, Dock.Left);
        var escHint = DialogParts.Caption(Loc.Get("Str_Palette_EscToClose"));
        escHint.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(escHint, Dock.Right);
        var searchRow = new DockPanel
        {
            MinHeight = 24, Margin = new Thickness(16, 12),
            Children = { searchIcon, escHint, _searchBox },
        };

        var card = new Border
        {
            Child = new StackPanel { Children = { searchRow, DialogParts.Divider(), _commandList } },
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
        };
        card[!Border.BackgroundProperty] = card.GetResourceObservable("color.float").ToBinding();
        card[!Border.BorderBrushProperty] = card.GetResourceObservable("AppBorderSubtle").ToBinding();
        return card;
    }

    /// <summary>枠も面も持たない入力欄。窓の一番上の行そのものが欄に見えるようにする。</summary>
    private TextBox BuildSearchBox()
    {
        var box = DialogParts.Named(new TextBox
        {
            FontSize = 17,
            MinHeight = 0,
            AcceptsReturn = false,
            VerticalAlignment = VerticalAlignment.Center,
            Template = new FuncControlTemplate<TextBox>((owner, scope) =>
            {
                var presenter = new Avalonia.Controls.Presenters.TextPresenter
                {
                    Name = "PART_TextPresenter",
                    [!Avalonia.Controls.Presenters.TextPresenter.TextProperty] = owner[!!TextBox.TextProperty],
                    [!Avalonia.Controls.Presenters.TextPresenter.CaretIndexProperty] = owner[!!TextBox.CaretIndexProperty],
                    [!Avalonia.Controls.Presenters.TextPresenter.SelectionStartProperty] = owner[!!TextBox.SelectionStartProperty],
                    [!Avalonia.Controls.Presenters.TextPresenter.SelectionEndProperty] = owner[!!TextBox.SelectionEndProperty],
                    [!Avalonia.Controls.Presenters.TextPresenter.CaretBrushProperty] = owner[!TextBox.CaretBrushProperty],
                    [!Avalonia.Controls.Presenters.TextPresenter.SelectionBrushProperty] = owner[!TextBox.SelectionBrushProperty],
                }.RegisterInNameScope(scope);
                return new ScrollViewer
                {
                    Name = "PART_ScrollViewer",
                    Focusable = false,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = presenter,
                }.RegisterInNameScope(scope);
            }),
        }, Loc.Get("Str_Palette_SearchCommands"));
        box[!TextBox.ForegroundProperty] = box.GetResourceObservable("AppText").ToBinding();
        box[!TextBox.CaretBrushProperty] = box.GetResourceObservable("AppText").ToBinding();
        box[!TextBox.SelectionBrushProperty] = box.GetResourceObservable("SoftBlueBg").ToBinding();
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty && !_suppressTextChanged) _viewModel.SearchText = box.Text ?? "";
        };
        return box;
    }

    private ListBox BuildCommandList()
    {
        // 件数が多いので、見える行だけを作る (ListBox の既定のパネル)
        var list = DialogParts.Named(DialogParts.Styled(new ListBox
        {
            MaxHeight = 416,
            Padding = new Thickness(8),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Focusable = false,
            ItemsSource = _viewModel.FilteredCommands,
            ItemTemplate = new FuncDataTemplate<CommandItem>((item, _) => BuildRow(item)),
        }, "CommandRow"), Loc.Get("Str_Palette_Commands"));
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.SelectedItem = _viewModel.SelectedCommand;
        list.SelectionChanged += (_, _) => _viewModel.SelectedCommand = list.SelectedItem as CommandItem;
        list.DoubleTapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null) ExecuteAndClose();
        };
        return list;
    }

    /// <summary>左に名前、右にショートカットキー。</summary>
    private static DockPanel BuildRow(CommandItem? item)
    {
        var keys = item?.Shortcut ?? "";
        if (OperatingSystem.IsMacOS()) keys = keys.Replace("Ctrl+", "⌘");
        var shortcut = DialogParts.Caption(keys);
        shortcut.Margin = new Thickness(8, 0); // 右の 8 は送りの棒のぶん
        DockPanel.SetDock(shortcut, Dock.Right);
        var name = DialogParts.Text(item?.Display ?? "");
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        return new DockPanel { Children = { shortcut, name } };
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CommandPaletteViewModel.SearchText))
        {
            SyncSearchBoxText();
        }
        else if (e.PropertyName == nameof(CommandPaletteViewModel.SelectedCommand))
        {
            _commandList.SelectedItem = _viewModel.SelectedCommand;
            if (_viewModel.SelectedCommand is { } selected) _commandList.ScrollIntoView(selected);
        }
    }

    private void SyncSearchBoxText()
    {
        if ((_searchBox.Text ?? "") == _viewModel.SearchText) return;
        _suppressTextChanged = true;
        _searchBox.Text = _viewModel.SearchText;
        _searchBox.CaretIndex = _viewModel.SearchText.Length;
        _suppressTextChanged = false;
    }

    // Window で受けるので、入力欄にフォーカスがなくても Esc で閉じられる
    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                CloseOnce();
                break;
            case Key.Enter:
                var text = _searchBox.Text ?? "";
                if (text.StartsWith('?')) _ = _viewModel.AskAsync(text);
                else ExecuteAndClose();
                break;
            case Key.Down:
                MoveSelection(1);
                break;
            case Key.Up:
                MoveSelection(-1);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void MoveSelection(int delta)
    {
        var count = _commandList.ItemCount;
        if (count == 0) return;
        _commandList.SelectedIndex = Math.Clamp(_commandList.SelectedIndex + delta, 0, count - 1);
        _commandList.ScrollIntoView(_commandList.SelectedIndex);
    }

    private void ExecuteAndClose()
    {
        _viewModel.ExecuteSelected(command =>
        {
            CloseOnce(); // Deactivated による二重クローズを防ぐ
            command.Action?.Invoke(_shell);
        });
    }

    private async Task AskAgentAsync(string question)
    {
        _canCloseOnDeactivate = false;
        _shell.NavigateTo(AppPage.AgentChat);
        _shell.BringToFront();
        CloseOnce();
        try
        {
            var agent = ((App)Application.Current!).Services.GetRequiredService<AgentChatViewModel>();
            await agent.InitializeAsync();
            await agent.SubmitAsync(question);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _shell.ShowErrorToast(ex.Message);
        }
    }
}
