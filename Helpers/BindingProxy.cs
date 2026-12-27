using System.Windows;

namespace Curia.Helpers;

/// <summary>
/// 視覚ツリーの外にあるメニュー (ContextMenu) から、画面の ViewModel に Binding するための中継。
/// </summary>
public class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy), new PropertyMetadata(null));

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    protected override Freezable CreateInstanceCore() => new BindingProxy();
}
