using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

public partial class TimelinePage : UserControl
{
    public TimelineViewModel ViewModel { get; }

    public TimelinePage(TimelineViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = viewModel;

        // エントリクリック時にEditorページへ遷移
        ViewModel.OnOpenFileInEditor = (project, filePath) =>
        {
            if (TopLevel.GetTopLevel(this) is MainWindow mw)
                mw.NavigateToEditorAndOpenFile(project, filePath);
        };

        InitializeComponent();
        Loaded += OnLoaded;
        TimelineListBox.AddHandler(KeyDownEvent, OnEntryKeyDown, RoutingStrategies.Tunnel);

        // 見出し、プロジェクト名、マスのスクロール位置をそろえる
        HeatmapBodyScrollViewer.ScrollChanged += OnHeatmapBodyScrollChanged;
        HeatmapProjectScrollViewer.ScrollChanged += OnHeatmapProjectScrollChanged;
        HeatmapBodyScrollViewer.AddHandler(PointerWheelChangedEvent, OnHeatmapBodyWheel, RoutingStrategies.Tunnel);
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.EnsureInitializedAsync();
            await ViewModel.RefreshProjectsAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[TimelinePage] Initialization failed: {ex}");
        }
        ViewModel.DaysBack = 30;

        // Dashboard からのジャンプ要求があれば対応するプロジェクトを選択
        if (ViewModel.NavigateToProjectKey is { } key)
        {
            ViewModel.NavigateToProjectKey = null;
            var match = ViewModel.Projects.FirstOrDefault(p => p.HiddenKey == key);
            if (match != null)
                ViewModel.SelectedProject = match;
        }
    }

    private void OnPeriodClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string s } && int.TryParse(s, out int val))
            ViewModel.DaysBack = val;
    }

    private void OnShowEntriesClick(object? sender, RoutedEventArgs e) => ViewModel.IsGraphView = false;

    private void OnShowGraphClick(object? sender, RoutedEventArgs e) => ViewModel.IsGraphView = true;

    private void OnEntryRowTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: TimelineEntryItem entry })
            _ = ViewModel.ToggleEntryAsync(entry);
    }

    // 矢印キーで行を移り、Enter か Space で開閉する
    private void OnEntryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        if (e.Source is not ListBoxItem { DataContext: TimelineEntryItem entry }) return;
        e.Handled = true;
        _ = ViewModel.ToggleEntryAsync(entry);
    }

    private void OnOpenEntryInEditor(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TimelineEntryItem entry })
            ViewModel.OpenEntryInEditor(entry);
    }

    private void OnHeatmapBodyScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        var offset = HeatmapBodyScrollViewer.Offset;
        HeatmapHeaderScrollViewer.Offset = new Vector(offset.X, 0);
        if (e.OffsetDelta.Y != 0)
            HeatmapProjectScrollViewer.Offset = new Vector(0, offset.Y);
    }

    private void OnHeatmapProjectScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.OffsetDelta.Y != 0)
            HeatmapBodyScrollViewer.Offset = new Vector(HeatmapBodyScrollViewer.Offset.X, HeatmapProjectScrollViewer.Offset.Y);
    }

    private void OnHeatmapCellClicked(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && sender is Border { DataContext: TimelineHeatmapCellItem cell })
            ViewModel.OpenHeatmapCell(cell);
    }

    // Shift+ホイールで横に送る (Mac は OS が横の量にして渡すので、縦の量があるときだけ)
    private void OnHeatmapBodyWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Delta.Y == 0) return;
        var offset = HeatmapBodyScrollViewer.Offset;
        var max = Math.Max(0, HeatmapBodyScrollViewer.Extent.Width - HeatmapBodyScrollViewer.Viewport.Width);
        var x = Math.Clamp(offset.X + (e.Delta.Y > 0 ? -48 : 48), 0, max);
        HeatmapBodyScrollViewer.Offset = new Vector(x, offset.Y);
        e.Handled = true;
    }
}
