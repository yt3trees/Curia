using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Curia.Helpers;

namespace Curia.Mac.Views.Controls;

/// <summary>
/// 押したキーをそのまま取り込む、ショートカットの欄。値は "Ctrl+Shift+P" の形。
/// Mac の Cmd は、設定ファイルを Windows 版と共有できるよう "Win" として持つ。
/// </summary>
public class HotkeyBox : TextBox
{
    public static readonly StyledProperty<string> ComboProperty =
        AvaloniaProperty.Register<HotkeyBox, string>(nameof(Combo), "", defaultBindingMode: BindingMode.TwoWay);

    public string Combo
    {
        get => GetValue(ComboProperty);
        set => SetValue(ComboProperty, value);
    }

    /// <summary>使えないキーが押された。引数は理由。</summary>
    public event Action<HotkeyBox, string>? Rejected;

    // 見た目は TextBox と同じ
    protected override Type StyleKeyOverride => typeof(TextBox);

    public HotkeyBox()
    {
        ContextFlyout = null;
        ContextMenu = null;
        IsUndoEnabled = false;
        DragDrop.SetAllowDrop(this, false);
        CaretBrush = Brushes.Transparent;
        InputMethod.SetIsInputMethodEnabled(this, false);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ComboProperty) Text = Display(Combo);
    }

    private static string Display(string? combo)
    {
        var parts = (combo ?? "").Split('+');
        // Mac ではキーの刻印に合わせて見せる (保存する値は変えない)
        if (OperatingSystem.IsMacOS())
            parts = [.. parts.Select(p => p switch { "Win" => "Cmd", "Alt" => "Option", _ => p })];
        return string.Join(" + ", parts);
    }

    /// <summary>登録済みのショートカットはアプリに先に届くので、欄を使っている間だけここで受け取る。</summary>
    public bool TryRecord(string combo)
    {
        // 窓が隠れているときは受け取らない (受け取ると、呼び戻せなくなる)
        if (!IsFocused || TopLevel.GetTopLevel(this) is not Window { IsActive: true, IsVisible: true } window
            || window.Position.X <= -30000) return false;
        Combo = combo;
        return true;
    }

    protected override void OnTextInput(TextInputEventArgs e) => e.Handled = true;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var key = e.Key;
        var mods = e.KeyModifiers;
        var strong = (mods & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) != 0;
        if (key == Key.Tab && !strong) return; // 次の欄へ移る
        e.Handled = true;

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;

        var name = key switch
        {
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            >= Key.F1 and <= Key.F12 => key.ToString(),
            Key.Space => "Space",
            Key.Tab => "Tab",
            Key.Escape => "Esc",
            _ => null,
        };
        if (name == null)
        {
            Rejected?.Invoke(this, Loc.Get("Str_Common_HotkeyInvalidKey"));
            return;
        }
        // 修飾キーがないと、ふだんの入力を奪ってしまう
        if (!strong && key is < Key.F1 or > Key.F12)
        {
            Rejected?.Invoke(this, Loc.Get("Str_Common_HotkeyNeedModifier"));
            return;
        }

        var parts = new List<string>();
        if ((mods & KeyModifiers.Control) != 0) parts.Add("Ctrl");
        if ((mods & KeyModifiers.Shift) != 0) parts.Add("Shift");
        if ((mods & KeyModifiers.Alt) != 0) parts.Add("Alt");
        if ((mods & KeyModifiers.Meta) != 0) parts.Add("Win");
        parts.Add(name);
        Combo = string.Join("+", parts);
    }
}
