using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curia.Services;

namespace Curia.Mac.Views.Controls;

/// <summary>右上の知らせを描く。中身と時間は ToastService が持つ。</summary>
public partial class ToastHost : UserControl
{
    private ToastService? _service;

    public ToastHost() => InitializeComponent();

    public void Attach(ToastService service)
    {
        _service = service;
        DataContext = service;
    }

    private static ToastItem? ItemOf(object? sender) => (sender as Control)?.DataContext as ToastItem;

    private void OnToastPointerChanged(object? sender, PointerEventArgs e) => UpdatePaused(sender);

    // フォーカスが知らせの中のボタンどうしで移る間は、移り終えてから判断する
    private void OnToastFocusChanged(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() => UpdatePaused(sender));

    private void UpdatePaused(object? sender)
    {
        if (sender is Control control && ItemOf(sender) is { } item)
            _service?.SetPaused(item, control.IsPointerOver || control.IsKeyboardFocusWithin);
    }

    private async void OnActionClick(object? sender, RoutedEventArgs e)
    {
        if (_service != null && ItemOf(sender) is { } item)
            await _service.RunActionAsync(item);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _service?.Close(item);
    }
}
