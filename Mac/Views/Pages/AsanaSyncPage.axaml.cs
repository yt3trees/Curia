using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

public partial class AsanaSyncPage : UserControl
{
    public AsanaSyncViewModel ViewModel { get; }
    private bool _logEntriesConnected;

    public AsanaSyncPage(AsanaSyncViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        Loaded += OnLoaded;
        ContentGrid.SizeChanged += OnContentSizeChanged;
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (!_logEntriesConnected)
            {
                _logEntriesConnected = true;
                ViewModel.LogEntries.CollectionChanged += OnLogEntriesChanged;
            }
            await ViewModel.RefreshProjectsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AsanaSyncPage] OnLoaded failed: {ex}");
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowErrorToast($"Failed to load Asana Sync: {ex.Message}");
        }
    }

    // 狭い画面では、左の幅を残して右の欄を縮める
    private void OnContentSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var log = ContentGrid.ColumnDefinitions[0];
        var settings = ContentGrid.ColumnDefinitions[2];
        settings.MaxWidth = Math.Max(settings.MinWidth, e.NewSize.Width - log.MinWidth - 24);
    }

    private void OnLogEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
            Dispatcher.UIThread.Post(() => LogScrollViewer.ScrollToEnd(), DispatcherPriority.Background);
        else if (e.Action == NotifyCollectionChangedAction.Reset)
            Dispatcher.UIThread.Post(() => LogScrollViewer.ScrollToHome(), DispatcherPriority.Background);
    }
}
