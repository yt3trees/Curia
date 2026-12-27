using System.Windows;
using System.Windows.Input;
using Curia.Helpers;
using WpfKey = System.Windows.Input.Key;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Curia.Views.Controls;

/// <summary>押したキーをそのまま取り込む、ショートカットの欄。値は "Ctrl+Shift+P" の形。</summary>
public class HotkeyBox : System.Windows.Controls.TextBox
{
    public static readonly DependencyProperty ComboProperty = DependencyProperty.Register(
        nameof(Combo), typeof(string), typeof(HotkeyBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, e) => ((HotkeyBox)d).Text = ((string)e.NewValue).Replace("+", " + ")));

    public string Combo
    {
        get => (string)GetValue(ComboProperty);
        set => SetValue(ComboProperty, value);
    }

    /// <summary>使えないキーが押された。引数は理由。</summary>
    public event Action<HotkeyBox, string>? Rejected;

    public HotkeyBox()
    {
        ContextMenu = null;
        AllowDrop = false;
        CaretBrush = System.Windows.Media.Brushes.Transparent;
        InputMethod.SetIsInputMethodEnabled(this, false);
    }

    /// <summary>登録済みのショートカットはアプリに先に届くので、欄を使っている間だけここで受け取る。</summary>
    public bool TryRecord(string combo)
    {
        // 窓を画面の外に隠しているときは受け取らない (受け取ると、呼び戻せなくなる)
        if (!IsKeyboardFocused || Window.GetWindow(this) is not { IsActive: true, Left: > -30000 }) return false;
        Combo = combo;
        return true;
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e) => e.Handled = true;

    protected override void OnPreviewKeyDown(WpfKeyEventArgs e)
    {
        var key = e.Key switch
        {
            WpfKey.System => e.SystemKey,
            WpfKey.ImeProcessed => e.ImeProcessedKey,
            WpfKey.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key,
        };
        var win = Keyboard.IsKeyDown(WpfKey.LWin) || Keyboard.IsKeyDown(WpfKey.RWin);
        Record(key, Keyboard.Modifiers, win, e);
    }

    private void Record(WpfKey key, ModifierKeys mods, bool win, RoutedEventArgs e)
    {
        var strong = win || (mods & (ModifierKeys.Control | ModifierKeys.Alt)) != 0;
        if (key == WpfKey.Tab && !strong) return; // 次の欄へ移る
        e.Handled = true;

        if (key is WpfKey.LeftCtrl or WpfKey.RightCtrl or WpfKey.LeftShift or WpfKey.RightShift
            or WpfKey.LeftAlt or WpfKey.RightAlt or WpfKey.LWin or WpfKey.RWin) return;

        var name = key switch
        {
            >= WpfKey.A and <= WpfKey.Z => key.ToString(),
            >= WpfKey.D0 and <= WpfKey.D9 => ((char)('0' + (key - WpfKey.D0))).ToString(),
            >= WpfKey.F1 and <= WpfKey.F12 => key.ToString(),
            WpfKey.Space => "Space",
            WpfKey.Tab => "Tab",
            WpfKey.Escape => "Esc",
            _ => null,
        };
        if (name == null)
        {
            Rejected?.Invoke(this, Loc.Get("Str_Common_HotkeyInvalidKey"));
            return;
        }
        // 修飾キーがないと、ふだんの入力を奪ってしまう
        if (!strong && key is < WpfKey.F1 or > WpfKey.F12)
        {
            Rejected?.Invoke(this, Loc.Get("Str_Common_HotkeyNeedModifier"));
            return;
        }

        var parts = new List<string>();
        if ((mods & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((mods & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((mods & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if (win) parts.Add("Win");
        parts.Add(name);
        Combo = string.Join("+", parts);
    }
}
