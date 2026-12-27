using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Threading;
using Curia.Services;

namespace Curia.Views.Controls;

/// <summary>右上の知らせを描く。中身と時間は ToastService が持つ。</summary>
public partial class ToastHost : System.Windows.Controls.UserControl
{
    private ToastService? _service;

    public ToastHost()
    {
        InitializeComponent();
    }

    public void Attach(ToastService service)
    {
        _service = service;
        DataContext = service;
    }

    private static ToastItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as ToastItem;

    private void OnToastLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || ItemOf(sender) is not { } item) return;
        PropertyChangedEventHandler announce = (_, args) =>
        {
            if (args.PropertyName == nameof(ToastItem.Message)) Announce(fe);
        };
        item.PropertyChanged += announce;
        fe.Unloaded += (_, _) => item.PropertyChanged -= announce;
        Announce(fe);
    }

    // 読み上げソフトに知らせる
    private void Announce(FrameworkElement toast)
        => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (FindText(toast) is { } text)
                UIElementAutomationPeer.CreatePeerForElement(text)?
                    .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        });

    private static System.Windows.Controls.TextBlock? FindText(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.Controls.TextBlock { Name: "MessageText" } text) return text;
            if (FindText(child) is { } found) return found;
        }
        return null;
    }

    private void OnToastHoverChanged(object sender, System.Windows.Input.MouseEventArgs e) => UpdatePaused(sender);

    private void OnToastFocusChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdatePaused(sender);

    private void UpdatePaused(object sender)
    {
        if (sender is FrameworkElement fe && ItemOf(sender) is { } item)
            _service?.SetPaused(item, fe.IsMouseOver || fe.IsKeyboardFocusWithin);
    }

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (_service != null && ItemOf(sender) is { } item)
            await _service.RunActionAsync(item);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _service?.Close(item);
    }
}
