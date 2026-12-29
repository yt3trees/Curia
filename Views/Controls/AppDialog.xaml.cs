using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Curia.Helpers;

namespace Curia.Views.Controls;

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
/// 小窓の共通の枠。題名、本文、下のボタンの列を受け取る。
/// Esc は Cancel (IsCancel)、閉じたら元の部品へフォーカスを戻す。
/// </summary>
public partial class AppDialog : Window
{
    public const double NarrowWidth = 400;
    public const double ReadWidth = 600;
    public const double WideWidth = 800;

    private readonly IInputElement? _returnFocus;
    private bool _isModal;
    private bool _accepted;

    public AppDialog(string title, Window? owner, double width = NarrowWidth)
    {
        InitializeComponent();

        Title = title;
        TitleText.Text = title;
        Width = width;
        MaxHeight = SystemParameters.WorkArea.Height;
        if (owner is not { IsVisible: true, Left: > -10000 })
            owner = null;

        Owner = owner;
        WindowStartupLocation = owner == null
            ? WindowStartupLocation.CenterScreen
            : WindowStartupLocation.CenterOwner;
        if ((owner ?? Application.Current.MainWindow) is { } source) FontFamily = source.FontFamily;

        // 浮かぶ面の上では、灰色のボタンの面を 1 段明るくする
        Resources["AppPillSurface"] = Application.Current.Resources["AppSurface2"];

        // メニューの項目から開いたときは、メニューを出した部品へ戻す
        _returnFocus = Keyboard.FocusedElement is MenuItem item ? FindMenuOwner(item) : Keyboard.FocusedElement;
        // 待つ小窓を閉じた直後などは、まだ持ち主に戻っていない。持ち主が覚えている部品へ戻す
        if (owner != null && (_returnFocus as DependencyObject is not { } focused || GetWindow(focused) is not { IsVisible: true }))
            _returnFocus = FocusManager.GetFocusedElement(owner);
        Closed += (_, _) => RestoreFocus();
    }

    /// <summary>題名の下に出す、対象の名前などの短い文。</summary>
    public string Subtitle
    {
        get => SubtitleText.Text;
        set
        {
            SubtitleText.Text = value;
            SubtitleText.Visibility = value.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public bool ShowsCloseButton
    {
        get => CloseButton.Visibility == Visibility.Visible;
        set => CloseButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>本文に足す。前の部品との間は、指定がなければ欄どうしの 16。</summary>
    public T Add<T>(T element, double gap = 16) where T : FrameworkElement
    {
        if (Body.Children.Count > 0) element.Margin = new Thickness(0, gap, 0, 0);
        Body.Children.Add(element);
        return element;
    }

    /// <summary>
    /// 実行のボタンを足す。Cancel より先に足す。isDefault は短い入力だけで true にする。
    /// </summary>
    public Wpf.Ui.Controls.Button AddAction(string label, DialogAction kind, bool isDefault = false)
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
    public Wpf.Ui.Controls.Button AddCancel(string? label = null)
    {
        var button = CreateButton(label ?? Loc.Get("Str_Common_Cancel"), "SecondaryButton");
        button.IsCancel = true;
        // ShowDialog で開いた窓は IsCancel が閉じる。ここでも閉じると Closing が 2 回起きる
        button.Click += (_, _) => { if (!_isModal) Close(); };
        return AddTo(Actions, button);
    }

    /// <summary>左端に置く、文字だけの補助の操作。</summary>
    public Wpf.Ui.Controls.Button AddHelper(string label) => AddTo(Helpers, CreateButton(label, "TextButton"));

    public new bool? ShowDialog()
    {
        _isModal = true;
        return base.ShowDialog();
    }

    /// <summary>実行できたとして閉じる。待つ間にもう閉じられていたら何もしない。</summary>
    public void Accept()
    {
        if (!IsVisible) return;
        _accepted = true;
        if (_isModal) DialogResult = true;
        else Close();
    }

    /// <summary>
    /// 窓の高さに合わせて伸びる部品を、本文の下に置く。窓は決まった高さになる。
    /// </summary>
    public T Fill<T>(T element, double height) where T : FrameworkElement
    {
        FillHost.Child = element;
        FillHost.Visibility = Visibility.Visible;
        BodyScroll.Visibility = Body.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BodyRow.Height = GridLength.Auto;
        FillRow.Height = new GridLength(1, GridUnitType.Star);
        SizeToContent = SizeToContent.Manual;
        Height = Math.Min(height, SystemParameters.WorkArea.Height);
        return element;
    }

    /// <summary>伸びる部品とボタンの間に足す。</summary>
    public T AddBelow<T>(T element) where T : FrameworkElement
    {
        element.Margin = new Thickness(0, Below.Children.Count > 0 ? 8 : 12, 0, 0);
        Below.Children.Add(element);
        return element;
    }

    /// <summary>端をつかんで大きさを変えられるようにする。</summary>
    public void AllowResize(double minWidth, double minHeight)
    {
        ResizeMode = ResizeMode.CanResize;
        MinWidth = minWidth;
        MinHeight = minHeight;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(4),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });
    }

    /// <summary>入力が残ったまま閉じようとしたときに、捨ててよいかを尋ねる。</summary>
    public void AskBeforeDiscard(Func<bool> hasInput)
        => Closing += (_, e) =>
        {
            if (_accepted || !hasInput()) return;
            e.Cancel = !Confirm(this, Loc.Get("Str_Common_DiscardChangesTitle"), Loc.Get("Str_Common_DiscardChangesMessage"),
                Loc.Get("Str_Common_DiscardChangesAction"), isDelete: true, cancelLabel: Loc.Get("Str_Common_KeepEditing"));
        };

    /// <summary>1 つの欄に属さない失敗をボタンの上に出す。空なら消す。</summary>
    public void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorRow.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 形 A：確認。最初のフォーカスは Cancel で、Enter では実行しない。
    /// </summary>
    public static bool Confirm(Window? owner, string title, string message, string actionLabel,
        bool isDelete, string? cancelLabel = null)
    {
        cancelLabel ??= Loc.Get("Str_Common_Cancel");
        var dialog = new AppDialog(title, owner) { ShowsCloseButton = false, Topmost = owner?.Topmost == true };
        dialog.Add(new TextBlock
        {
            Text = message,
            FontSize = 14,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
        });
        dialog.AddAction(actionLabel, isDelete ? DialogAction.Delete : DialogAction.Primary)
            .Click += (_, _) => dialog.Accept();
        var cancel = dialog.AddCancel(cancelLabel);
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog.ShowDialog() == true;
    }

    /// <summary>
    /// 形 F：待っている間。Show で開き、終わったら Close する。
    /// </summary>
    public static AppDialog Loading(Window? owner, string title, string message, Action cancel)
    {
        var dialog = new AppDialog(title, owner) { ShowsCloseButton = false };
        dialog.Add(DialogParts.Busy(DialogParts.Text(message)));
        dialog.AddCancel().Click += (_, _) => cancel();
        return dialog;
    }

    /// <summary>
    /// 形 E：ログや長いエラーを等幅で読む。
    /// </summary>
    public static AppDialog ForText(Window? owner, string title, string text, bool wrap, bool scrollToEnd = false)
    {
        var dialog = new AppDialog(title, owner, ReadWidth);
        var box = dialog.Fill(DialogParts.ReadOnlyText(text, wrap), 500);
        if (scrollToEnd) box.Loaded += (_, _) => box.ScrollToEnd();
        dialog.AllowResize(NarrowWidth, 300);
        dialog.AddCancel(Loc.Get("Str_Common_Close"));
        return dialog;
    }

    /// <summary>
    /// 呼び出し元の窓が分からないときの持ち主。トレイに隠れているときは null (画面の中央に出る)。
    /// </summary>
    public static Window? FindOwner(Window? window = null)
    {
        window ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                   ?? Application.Current.MainWindow;
        return window is { IsVisible: true, Left: > -10000 } ? window : null;
    }

    private static Wpf.Ui.Controls.Button CreateButton(string label, string styleKey) => new()
    {
        Content = label,
        Style = (Style)Application.Current.FindResource(styleKey),
    };

    private static Wpf.Ui.Controls.Button AddTo(StackPanel panel, Wpf.Ui.Controls.Button button)
    {
        if (panel.Children.Count > 0) button.Margin = new Thickness(8, 0, 0, 0);
        panel.Children.Add(button);
        return button;
    }

    private void OnTitleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private static IInputElement? FindMenuOwner(DependencyObject item)
    {
        for (DependencyObject? cur = item; cur != null; cur = LogicalTreeHelper.GetParent(cur))
            if (cur is ContextMenu menu) return menu.PlacementTarget;
        return null;
    }

    private void RestoreFocus()
        => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            // 消えた部品や無効になった部品には戻さない
            if (_returnFocus is UIElement { IsVisible: true, IsEnabled: true, Focusable: true } element
                && GetWindow(element) is { IsActive: true })
                element.Focus();
        });
}

/// <summary>小窓の 1 つの欄。ラベルは上、エラーは下に出す。</summary>
public class DialogField : StackPanel
{
    private readonly System.Windows.Controls.Control _input;
    private readonly DockPanel _errorRow;
    private readonly TextBlock _errorText;

    /// <param name="content">ラベルの下に置く部品。省くと input だけを置く。</param>
    public DialogField(string label, System.Windows.Controls.Control input, params UIElement[] content)
    {
        _input = input;

        var labelText = new TextBlock { Text = label, FontSize = 14, LineHeight = 20, Margin = new Thickness(0, 0, 0, 4) };
        labelText.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        AutomationProperties.SetLabeledBy(input, labelText);
        AutomationProperties.SetName(input, label);
        Children.Add(labelText);

        if (content.Length == 0) Children.Add(input);
        foreach (var element in content) Children.Add(element);

        var icon = new Wpf.Ui.Controls.SymbolIcon
        {
            Symbol = Wpf.Ui.Controls.SymbolRegular.ErrorCircle16,
            FontSize = 16,
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        icon.SetResourceReference(Wpf.Ui.Controls.IconElement.ForegroundProperty, "AppRed");
        _errorText = new TextBlock { FontSize = 12, LineHeight = 16, TextWrapping = TextWrapping.Wrap };
        _errorText.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        AutomationProperties.SetLiveSetting(_errorText, AutomationLiveSetting.Assertive);
        _errorRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
        _errorRow.Children.Add(icon);
        _errorRow.Children.Add(_errorText);
        Children.Add(_errorRow);
    }

    public bool HasError => _errorRow.Visibility == Visibility.Visible;

    public void ShowError(string message)
    {
        _errorText.Text = message;
        _errorRow.Visibility = Visibility.Visible;
        _input.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "AppRed");
    }

    public void ClearError()
    {
        if (!HasError) return;
        _errorRow.Visibility = Visibility.Collapsed;
        _input.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "AppOverlay0");
    }

    public void FocusInput() => _input.Focus();
}
