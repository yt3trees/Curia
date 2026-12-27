using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using Curia.ViewModels;
using Curia.Views.Controls;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace Curia.Views.Pages;

public partial class SettingsPage : WpfUserControl, INavigableView<SettingsViewModel>
{
    public SettingsViewModel ViewModel { get; }
    private bool _propertyChangedConnected;

    public SettingsPage(SettingsViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = ViewModel;

        // ホットキー表示更新
        ViewModel.OnHotkeyDisplayChanged = display =>
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                if (Window.GetWindow(this) is MainWindow mw)
                    mw.UpdateTrayHotkeyDisplay(display);
            });
        };

        // 更新適用のための再起動リクエスト
        ViewModel.OnRequestRestartForUpdate = () =>
        {
            if (Window.GetWindow(this) is MainWindow mw)
            {
                mw.RequestRestartForUpdate(out var err);
                return err;
            }
            return null;
        };

        InitializeComponent();
        Sections.SelectedIndex = 0;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await ViewModel.EnsureInitializedAsync();
        InitAutoRefreshCombo();
        // PasswordBox はバインディング非対応のため、ロード後に手動でセット
        LlmApiKeyBox.Password = ViewModel.LlmApiKey;
        AsanaTokenBox.Password = ViewModel.AsanaToken;
        UpdateColorPreviews();
        if (!_propertyChangedConnected)
        {
            _propertyChangedConnected = true;
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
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
        EditorColorPreview.Background   = MakeBrush(ViewModel.EditorColorR,   ViewModel.EditorColorG,   ViewModel.EditorColorB);
        MarkdownColorPreview.Background = MakeBrush(ViewModel.MarkdownColorR, ViewModel.MarkdownColorG, ViewModel.MarkdownColorB);
    }

    private static System.Windows.Media.SolidColorBrush MakeBrush(int r, int g, int b)
        => new(System.Windows.Media.Color.FromRgb((byte)r, (byte)g, (byte)b));

    private void InitAutoRefreshCombo()
    {
        foreach (ComboBoxItem item in SettingsAutoRefreshComboBox.Items)
        {
            if (item.Tag is string s && s == ViewModel.AutoRefreshMinutes.ToString())
            {
                SettingsAutoRefreshComboBox.SelectedItem = item;
                return;
            }
        }
        SettingsAutoRefreshComboBox.SelectedIndex = 0; // Off
    }

    private void OnAutoRefreshChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SettingsAutoRefreshComboBox.SelectedItem is ComboBoxItem item &&
            item.Tag is string s && int.TryParse(s, out int val))
        {
            ViewModel.AutoRefreshMinutes = val;
        }
    }

    // Save settings で保存する値がある項目
    private static readonly HashSet<string> SectionsWithSave = ["Hotkeys", "Workspace", "Editor and Wiki", "Dashboard", "AI", "Calendar"];

    public void ShowSection(string name)
        => Sections.SelectedItem = Sections.Items.OfType<ListBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, name, StringComparison.OrdinalIgnoreCase)) ?? Sections.SelectedItem;

    private void OnSectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Sections.SelectedItem is not ListBoxItem item) return;
        var name = item.Tag as string ?? "";
        for (var i = 0; i < Panels.Children.Count; i++)
            Panels.Children[i].Visibility = i == Sections.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        ContentScroll.ScrollToTop();
        SaveBar.Visibility = SectionsWithSave.Contains(name) ? Visibility.Visible : Visibility.Collapsed;
        // AI では Save connection が主のボタン
        SaveButton.Style = (Style)FindResource(name == "AI" ? "SecondaryButton" : "PrimaryButton");
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
        => SectionColumn.Width = new GridLength(e.NewSize.Width < 700 ? 168 : 224);

    private void OnHotkeyBoxFocused(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
        => ViewModel.SetHotkeyRecorder(((HotkeyBox)sender).TryRecord);

    private void OnHotkeyBoxLeft(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
        => ViewModel.SetHotkeyRecorder(null);

    private void OnHotkeyRejected(HotkeyBox box, string reason)
        => (box.DataContext as ShortcutSetting)?.SetNote(reason, isError: true);

    private void OnLlmApiKeyChanged(object sender, RoutedEventArgs e)
    {
        // PasswordBox → ViewModel に手動同期
        ViewModel.LlmApiKey = LlmApiKeyBox.Password;
    }

    private void OnAsanaTokenChanged(object sender, RoutedEventArgs e)
    {
        // PasswordBox → ViewModel に手動同期
        ViewModel.AsanaToken = AsanaTokenBox.Password;
    }

}
