using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Curia.Mac.Views.Pages;

/// <summary>接続図の矢印。まだ何も流れていないときは灰色の破線。</summary>
public class MemoryFlowArrow : Grid
{
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<MemoryFlowArrow, bool>(nameof(IsActive));

    private readonly Line _line = new() { StartPoint = new Point(0, 1), EndPoint = new Point(2000, 1), StrokeThickness = 2 };
    private readonly Avalonia.Controls.Shapes.Path _head = new()
    {
        Data = Geometry.Parse("M0,0 L8,5 L0,10 Z"), Width = 8, Height = 10,
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
    };

    public MemoryFlowArrow()
    {
        VerticalAlignment = VerticalAlignment.Center;
        // 長い線を幅で切る
        var clip = new Canvas { Height = 2, Margin = new Thickness(0, 0, 6, 0), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
        clip.Children.Add(_line);
        Children.Add(clip);
        Children.Add(_head);
        Update();
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsActiveProperty) Update();
    }

    private void Update()
    {
        var brush = this.GetResourceObservable(IsActive ? "AppBlue" : "AppOverlay0");
        _line.Bind(Shape.StrokeProperty, brush);
        _head.Bind(Shape.FillProperty, brush);
        _line.StrokeDashArray = IsActive ? null : [3, 3];
    }
}
