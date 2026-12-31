using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Curia.Mac.Views.Controls;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

public partial class SettingsPage : UserControl
{
    public SettingsViewModel ViewModel { get; }
    private bool _propertyChangedConnected;

    public SettingsPage(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = viewModel;

        // ホットキー表示更新
        ViewModel.OnHotkeyDisplayChanged = display => Dispatcher.UIThread.Post(() =>
            (TopLevel.GetTopLevel(this) as MainWindow)?.UpdateTrayHotkeyDisplay(display));

        InitializeComponent();
        Sections.SelectedIndex = 0;
    }

    protected override async void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        try
        {
            await ViewModel.EnsureInitializedAsync();
            InitAutoRefreshCombo();
            UpdateColorPreviews();
            if (!_propertyChangedConnected)
            {
                _propertyChangedConnected = true;
                ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SettingsPage] OnLoaded failed: {ex}");
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowErrorToast($"Failed to load Settings page: {ex.Message}");
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.EditorTextColor)
                           or nameof(SettingsViewModel.MarkdownRenderTextColor))
            UpdateColorPreviews();
    }

    private void UpdateColorPreviews()
    {
        EditorColorPreview.Background = MakeBrush(ViewModel.EditorColorR, ViewModel.EditorColorG, ViewModel.EditorColorB);
        MarkdownColorPreview.Background = MakeBrush(ViewModel.MarkdownColorR, ViewModel.MarkdownColorG, ViewModel.MarkdownColorB);
    }

    private static SolidColorBrush MakeBrush(int r, int g, int b)
        => new(Color.FromRgb((byte)r, (byte)g, (byte)b));

    private void InitAutoRefreshCombo()
    {
        var current = ViewModel.AutoRefreshMinutes.ToString();
        var match = SettingsAutoRefreshComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == current);
        if (match != null) SettingsAutoRefreshComboBox.SelectedItem = match;
        else SettingsAutoRefreshComboBox.SelectedIndex = 0; // Off
    }

    private void OnAutoRefreshChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SettingsAutoRefreshComboBox.SelectedItem is ComboBoxItem { Tag: string s } && int.TryParse(s, out var val))
            ViewModel.AutoRefreshMinutes = val;
    }

    // Save settings で保存する値がある項目
    private static readonly HashSet<string> SectionsWithSave = ["Hotkeys", "Workspace", "Editor and Wiki", "Dashboard", "AI", "Calendar"];

    public void ShowSection(string section)
        => Sections.SelectedItem = Sections.Items.OfType<ListBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, section, StringComparison.OrdinalIgnoreCase)) ?? Sections.SelectedItem;

    private void OnSectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Sections.SelectedItem is not ListBoxItem item) return;
        var name = item.Tag as string ?? "";
        for (var i = 0; i < Panels.Children.Count; i++)
            Panels.Children[i].IsVisible = i == Sections.SelectedIndex;
        ContentScroll.Offset = default;
        SaveBar.IsVisible = SectionsWithSave.Contains(name);
        // AI では Save connection が主のボタン
        SaveButton.Classes.Set("PrimaryButton", name != "AI");
        SaveButton.Classes.Set("SecondaryButton", name == "AI");
    }

    private void OnPageSizeChanged(object? sender, SizeChangedEventArgs e)
        => Root.ColumnDefinitions[0].Width = new GridLength(e.NewSize.Width < 700 ? 168 : 224);

    private void OnHotkeyBoxFocused(object? sender, RoutedEventArgs e)
        => ViewModel.SetHotkeyRecorder(((HotkeyBox)sender!).TryRecord);

    private void OnHotkeyBoxLeft(object? sender, RoutedEventArgs e)
        => ViewModel.SetHotkeyRecorder(null);

    private void OnHotkeyRejected(HotkeyBox box, string reason)
        => (box.DataContext as ShortcutSetting)?.SetNote(reason, isError: true);
}
