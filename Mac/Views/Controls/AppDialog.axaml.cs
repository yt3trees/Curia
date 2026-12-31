using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Curia.Helpers;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace Curia.Mac.Views.Controls;

public enum DialogAction
{
    /// <summary>塗りの青。1 つの窓に 1 つ。</summary>
    Primary,
    /// <summary>灰色の面。</summary>
    Secondary,
    /// <summary>塗りの赤。消す確認の最後のボタンだけ。</summary>
    Delete,
}

/// <summary>
/// 小窓の共通の枠。Windows 版の AppDialog と同じ API。
/// ただし ShowDialog の代わりに await ShowModalAsync() を使い、Loaded の代わりに Opened を使う。
/// </summary>
public partial class AppDialog : Window
{
    public const double NarrowWidth = 400;
    public const double ReadWidth = 600;
    public const double WideWidth = 800;

    private readonly Window? _owner;
    private bool _accepted;
    private bool _discardConfirmed;

    public AppDialog() : this("", null) { }

    public AppDialog(string title, Window? owner, double width = NarrowWidth)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        Width = width;
        _owner = owner is { IsVisible: true } ? owner : null;
        MaxHeight = WorkAreaHeight;
        WindowStartupLocation = _owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        // 浮かぶ面の上では、灰色のボタンの面を 1 段明るくする
        if (Application.Current!.TryGetResource("AppSurface2", ActualThemeVariant, out var pill)) Resources["AppPillSurface"] = pill;
        // 既定のボタンと Cancel は、中の部品がキーを使わなかったときだけ押す
        KeyDown += OnDialogKeyDown;
    }

    private double WorkAreaHeight
        => (_owner ?? this).Screens.ScreenFromWindow(_owner ?? this) is { } s ? s.WorkingArea.Height / s.Scaling : 900;

    public string Subtitle
    {
        get => SubtitleText.Text ?? "";
        set { SubtitleText.Text = value; SubtitleText.IsVisible = value.Length > 0; }
    }

    public bool ShowsCloseButton
    {
        get => CloseButton.IsVisible;
        set => CloseButton.IsVisible = value;
    }

    /// <summary>本文に足す。前の部品との間は、指定がなければ欄どうしの 16。</summary>
    public T Add<T>(T element, double gap = 16) where T : Control
    {
        if (Body.Children.Count > 0) element.Margin = new Thickness(0, gap, 0, 0);
        Body.Children.Add(element);
        return element;
    }

    /// <summary>実行のボタンを足す。Cancel より先に足す。isDefault は短い入力だけで true にする。</summary>
    public Button AddAction(string label, DialogAction kind, bool isDefault = false)
    {
        var button = CreateButton(label, kind switch
        {
            DialogAction.Primary => "PrimaryButton",
            DialogAction.Delete => "ConfirmDeleteButton",
            _ => "SecondaryButton",
        });
        button.IsDefault = isDefault;
        return AddTo(Actions, button);
    }

    /// <summary>やめるボタン。右端に置き、Esc でも押される。</summary>
    public Button AddCancel(string? label = null)
    {
        var button = CreateButton(label ?? Loc.Get("Str_Common_Cancel"), "SecondaryButton");
        button.Click += (_, _) => Close();
        return AddTo(Actions, button);
    }

    /// <summary>左端に置く、文字だけの補助の操作。</summary>
    public Button AddHelper(string label) => AddTo(Helpers, CreateButton(label, "TextButton"));

    /// <summary>モーダルで開き、Accept で閉じたら true。</summary>
    public async Task<bool> ShowModalAsync()
    {
        if (_owner != null)
        {
            await ShowDialog(_owner);
        }
        else
        {
            var closed = new TaskCompletionSource();
            Closed += (_, _) => closed.TrySetResult();
            Show();
            Activate();
            await closed.Task;
        }
        return _accepted;
    }

    /// <summary>実行できたとして閉じる。待つ間にもう閉じられていたら何もしない。</summary>
    public void Accept()
    {
        if (!IsVisible) return;
        _accepted = true;
        Close();
    }

    /// <summary>窓の高さに合わせて伸びる部品を、本文の下に置く。窓は決まった高さになる。</summary>
    public T Fill<T>(T element, double height) where T : Control
    {
        FillHost.Child = element;
        FillHost.IsVisible = true;
        BodyScroll.IsVisible = Body.Children.Count > 0;
        Root.RowDefinitions[1].Height = GridLength.Auto;
        Root.RowDefinitions[2].Height = GridLength.Star;
        SizeToContent = SizeToContent.Manual;
        Height = Math.Min(height, WorkAreaHeight);
        return element;
    }

    /// <summary>伸びる部品とボタンの間に足す。</summary>
    public T AddBelow<T>(T element) where T : Control
    {
        element.Margin = new Thickness(0, Below.Children.Count > 0 ? 8 : 12, 0, 0);
        Below.Children.Add(element);
        return element;
    }

    public void AllowResize(double minWidth, double minHeight)
    {
        CanResize = true;
        MinWidth = minWidth;
        MinHeight = minHeight;
    }

    /// <summary>入力が残ったまま閉じようとしたときに、捨ててよいかを尋ねる。</summary>
    public void AskBeforeDiscard(Func<bool> hasInput)
        => Closing += async (_, e) =>
        {
            if (_accepted || _discardConfirmed || !hasInput()) return;
            e.Cancel = true;
            if (!await ConfirmAsync(this, Loc.Get("Str_Common_DiscardChangesTitle"), Loc.Get("Str_Common_DiscardChangesMessage"),
                    Loc.Get("Str_Common_DiscardChangesAction"), isDelete: true, cancelLabel: Loc.Get("Str_Common_KeepEditing"))) return;
            _discardConfirmed = true;
            Close();
        };

    /// <summary>1 つの欄に属さない失敗をボタンの上に出す。空なら消す。</summary>
    public void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorRow.IsVisible = message.Length > 0;
    }

    /// <summary>確認。最初のフォーカスは Cancel で、Enter では実行しない。</summary>
    public static Task<bool> ConfirmAsync(Window? owner, string title, string message, string actionLabel,
        bool isDelete, string? cancelLabel = null)
    {
        var dialog = new AppDialog(title, owner) { ShowsCloseButton = false, Topmost = owner?.Topmost == true };
        dialog.Add(new TextBlock { Text = message, LineHeight = 20, TextWrapping = TextWrapping.Wrap });
        dialog.AddAction(actionLabel, isDelete ? DialogAction.Delete : DialogAction.Primary).Click += (_, _) => dialog.Accept();
        var cancel = dialog.AddCancel(cancelLabel);
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog.ShowModalAsync();
    }

    /// <summary>待っている間。Show で開き、終わったら Close する。</summary>
    public static AppDialog Loading(Window? owner, string title, string message, Action cancel)
    {
        var dialog = new AppDialog(title, owner) { ShowsCloseButton = false };
        dialog.Add(DialogParts.Busy(DialogParts.Text(message)));
        dialog.AddCancel().Click += (_, _) => cancel();
        return dialog;
    }

    /// <summary>ログや長いエラーを等幅で読む。</summary>
    public static AppDialog ForText(Window? owner, string title, string text, bool wrap, bool scrollToEnd = false)
    {
        var dialog = new AppDialog(title, owner, ReadWidth);
        var box = dialog.Fill(DialogParts.ReadOnlyText(text, wrap), 500);
        if (scrollToEnd) box.Loaded += (_, _) => box.CaretIndex = text.Length;
        dialog.AllowResize(NarrowWidth, 300);
        dialog.AddCancel(Loc.Get("Str_Common_Close"));
        return dialog;
    }

    /// <summary>呼び出し元の窓が分からないときの持ち主。隠れているときは null (画面の中央に出る)。</summary>
    public static Window? FindOwner(Window? window = null)
    {
        if (window == null && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            window = desktop.Windows.FirstOrDefault(w => w.IsActive) ?? desktop.MainWindow;
        return window is { IsVisible: true } ? window : null;
    }

    private static Button CreateButton(string label, string className)
    {
        var button = new Button { Content = label };
        button.Classes.Add(className);
        return button;
    }

    private static Button AddTo(StackPanel panel, Button button)
    {
        if (panel.Children.Count > 0) button.Margin = new Thickness(8, 0, 0, 0);
        panel.Children.Add(button);
        return button;
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private void OnTitlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}

/// <summary>小窓の 1 つの欄。ラベルは上、エラーは下に出す。</summary>
public class DialogField : StackPanel
{
    private readonly Control _input;
    private readonly DockPanel _errorRow;
    private readonly TextBlock _errorText;

    /// <param name="content">ラベルの下に置く部品。省くと input だけを置く。</param>
    public DialogField(string label, Control input, params Control[] content)
    {
        _input = input;
        var labelText = new TextBlock { Text = label, FontSize = 14, LineHeight = 20, Margin = new Thickness(0, 0, 0, 4) };
        AutomationProperties.SetLabeledBy(input, labelText);
        AutomationProperties.SetName(input, label);
        Children.Add(labelText);
        if (content.Length == 0) Children.Add(input);
        foreach (var element in content) Children.Add(element);

        var icon = new SymbolIcon { Symbol = Symbol.ErrorCircle, FontSize = 16, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        icon[!SymbolIcon.ForegroundProperty] = this.GetResourceObservable("AppRed").ToBinding();
        _errorText = new TextBlock { FontSize = 12, LineHeight = 16, TextWrapping = TextWrapping.Wrap };
        _errorRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0), IsVisible = false, Children = { icon, _errorText } };
        Children.Add(_errorRow);
    }

    public bool HasError => _errorRow.IsVisible;

    public void ShowError(string message)
    {
        _errorText.Text = message;
        _errorRow.IsVisible = true;
        _input.Classes.Add("error");
    }

    public void ClearError()
    {
        _errorRow.IsVisible = false;
        _input.Classes.Remove("error");
    }

    public void FocusInput() => _input.Focus();
}
