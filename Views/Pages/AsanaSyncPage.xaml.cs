using System.Collections.Specialized;
using System.Windows;
using System.Windows.Threading;
using Wpf.Ui.Controls;
using Curia.ViewModels;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace Curia.Views.Pages;

public partial class AsanaSyncPage : WpfUserControl, INavigableView<AsanaSyncViewModel>
{
    public AsanaSyncViewModel ViewModel { get; }
    private bool _logEntriesConnected;

    public AsanaSyncPage(AsanaSyncViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = ViewModel;
        InitializeComponent();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!_logEntriesConnected)
            {
                _logEntriesConnected = true;
                ViewModel.LogEntries.CollectionChanged += OnLogEntriesChanged;
            }
            await ViewModel.EnsureInitializedAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AsanaSyncPage] OnLoaded failed: {ex}");
            (Window.GetWindow(this) as MainWindow)?.ShowErrorToast($"Failed to load Asana Sync: {ex.Message}");
        }
    }

    // 狭い画面では、左の幅を残して右の欄を縮める
    private void OnContentSizeChanged(object sender, SizeChangedEventArgs e)
        => SettingsColumn.MaxWidth = Math.Max(SettingsColumn.MinWidth, e.NewSize.Width - 48 - LogColumn.MinWidth - 24);

    private void OnLogEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
            Dispatcher.InvokeAsync(() => LogScrollViewer.ScrollToBottom(), DispatcherPriority.Background);
        else if (e.Action == NotifyCollectionChangedAction.Reset)
            Dispatcher.InvokeAsync(() => LogScrollViewer.ScrollToTop(), DispatcherPriority.Background);
    }
}
