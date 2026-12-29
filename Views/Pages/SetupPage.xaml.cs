using System.ComponentModel;
using System.Windows;
using Wpf.Ui.Controls;
using Curia.ViewModels;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace Curia.Views.Pages;

public partial class SetupPage : WpfUserControl, INavigableView<SetupViewModel>
{
    public SetupViewModel ViewModel { get; }
    private bool _propertyChangedConnected;

    public SetupPage(SetupViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = ViewModel;

        ViewModel.OnOpenWorkstreamFocusInEditor = (project, filePath) =>
        {
            if (Window.GetWindow(this) is MainWindow mw)
                mw.NavigateToEditorAndOpenFile(project, filePath);
        };

        ViewModel.OpenMemory = (project, ws) => (Window.GetWindow(this) as MainWindow)?.NavigateToMemory(project, ws);
        InitializeComponent();
        ShowTab();
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SetupViewModel.SelectedTabIndex)) ShowTab();
        };
    }

    private void OnTabClick(object sender, RoutedEventArgs e)
        => ViewModel.SelectedTabIndex = Tabs.Children.IndexOf((UIElement)sender);

    private void ShowTab()
    {
        for (var i = 0; i < Tabs.Children.Count; i++)
        {
            var selected = i == ViewModel.SelectedTabIndex;
            ((System.Windows.Controls.RadioButton)Tabs.Children[i]).IsChecked = selected;
            Panels.Children[i].Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // 横に並ばない幅では、出力を入力の下に置く
    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var beside = e.NewSize.Width >= 48 + 384 + 440;
        OutputColumn.Width = new GridLength(beside ? 384 : 0);
        OutputRow.Height = beside ? new GridLength(0) : new GridLength(0.6, GridUnitType.Star);
        System.Windows.Controls.Grid.SetColumn(OutputCard, beside ? 1 : 0);
        System.Windows.Controls.Grid.SetRow(OutputCard, beside ? 0 : 1);
        System.Windows.Controls.Grid.SetColumnSpan(OutputCard, beside ? 1 : 2);
        OutputCard.Margin = beside ? new Thickness(24, 0, 0, 0) : new Thickness(0, 16, 0, 0);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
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
            (Window.GetWindow(this) as MainWindow)?.ShowErrorToast($"Failed to load Setup page: {ex.Message}");
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SetupViewModel.OutputText))
        {
            OutputScrollViewer.ScrollToEnd();
        }
    }
}
