using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

public partial class SetupPage : UserControl
{
    public SetupViewModel ViewModel { get; }
    private bool _propertyChangedConnected;

    public SetupPage(SetupViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = viewModel;

        ViewModel.OnOpenWorkstreamFocusInEditor = (project, filePath) =>
            (TopLevel.GetTopLevel(this) as MainWindow)?.NavigateToEditorAndOpenFile(project, filePath);
        ViewModel.OpenMemory = (project, ws) => (TopLevel.GetTopLevel(this) as MainWindow)?.NavigateToMemory(project, ws);

        InitializeComponent();
        ShowTab();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SetupViewModel.SelectedTabIndex)) ShowTab();
        };
    }

    private void OnTabClick(object? sender, RoutedEventArgs e)
        => ViewModel.SelectedTabIndex = Tabs.Children.IndexOf((Control)sender!);

    private void ShowTab()
    {
        for (var i = 0; i < Tabs.Children.Count; i++)
        {
            var selected = i == ViewModel.SelectedTabIndex;
            ((RadioButton)Tabs.Children[i]).IsChecked = selected;
            Panels.Children[i].IsVisible = selected;
        }
    }

    // 横に並ばない幅では、出力を入力の下に置く
    private void OnPageSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var beside = e.NewSize.Width >= 48 + 384 + 440;
        Body.ColumnDefinitions[1].Width = new GridLength(beside ? 384 : 0);
        Body.RowDefinitions[1].Height = beside ? new GridLength(0) : new GridLength(0.6, GridUnitType.Star);
        Grid.SetColumn(OutputCard, beside ? 1 : 0);
        Grid.SetRow(OutputCard, beside ? 0 : 1);
        Grid.SetColumnSpan(OutputCard, beside ? 1 : 2);
        OutputCard.Margin = beside ? new Thickness(24, 0, 0, 0) : new Thickness(0, 16, 0, 0);
    }

    protected override async void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        try
        {
            await ViewModel.EnsureInitializedAsync();

            // OutputText 変化時に自動スクロール
            if (!_propertyChangedConnected)
            {
                _propertyChangedConnected = true;
                ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SetupPage] OnLoaded failed: {ex}");
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowErrorToast($"Failed to load Setup page: {ex.Message}");
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 本文の高さが決まってから末尾へ送る
        if (e.PropertyName == nameof(SetupViewModel.OutputText))
            Dispatcher.UIThread.Post(OutputScrollViewer.ScrollToEnd, DispatcherPriority.Background);
    }
}
