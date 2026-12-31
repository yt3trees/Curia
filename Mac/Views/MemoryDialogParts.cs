using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using FluentIcons.Avalonia;

namespace Curia.Mac.Views;

/// <summary>Memory の説明の小窓で使う、色の指定。</summary>
internal static class MemoryDialogParts
{
    public static AvaloniaProperty Bg(Control c) => c is Border ? Border.BackgroundProperty : Panel.BackgroundProperty;
    public static AvaloniaProperty Line(Control _) => Border.BorderBrushProperty;
    public static AvaloniaProperty Fill(Control _) => Shape.FillProperty;
    public static AvaloniaProperty Fg(Control c) => c is SymbolIcon ? SymbolIcon.ForegroundProperty : TextBlock.ForegroundProperty;

    public static void Ref(Control control, Func<Control, AvaloniaProperty> property, string key)
        => control.Bind(property(control), control.GetResourceObservable(key));
}
