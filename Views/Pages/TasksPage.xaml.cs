using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Curia.Helpers;
using Curia.Services;
using Curia.ViewModels;
using Curia.Views.Controls;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace Curia.Views.Pages;

public partial class TasksPage : WpfUserControl
{
    private readonly TasksViewModel _vm;
    private readonly ToastService _toast;
    private MarkdownLiveEditor? _live;
    private System.Windows.Controls.TextBox? _plain;
    private bool _liveUnavailable;
    private bool _syncingSelection;

    public TasksPage(TasksViewModel vm, ToastService toast)
    {
        _vm = vm;
        _toast = toast;
        InitializeComponent();
        DataContext = vm;
        vm.PropertyChanged += OnViewModelChanged;
        Loaded += async (_, _) => await vm.RefreshAsync();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TasksViewModel.Selected):
            case nameof(TasksViewModel.VisibleTasks):
                // 一覧の作り直しが終わってから選択を合わせる
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, SyncListSelection);
                break;
            case nameof(TasksViewModel.IsEditingBody):
                if (_vm.IsEditingBody) ShowEditor();
                break;
        }
    }

    private void SyncListSelection()
    {
        _syncingSelection = true;
        try
        {
            var selected = _vm.Selected != null && _vm.VisibleTasks.Contains(_vm.Selected) ? _vm.Selected : null;
            TaskList.SelectedItem = selected;
            if (selected != null) TaskList.ScrollIntoView(selected);
        }
        finally { _syncingSelection = false; }
    }

    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 読み直しで選択が外れたときは何もしない
        if (_syncingSelection || TaskList.SelectedItem is not TaskEntry entry || entry == _vm.Selected) return;
        // 確認ダイアログを、選択を反映している最中に出さない
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            if (!_vm.TrySelect(entry)) SyncListSelection();
        });
    }

    // 上の要約は、本文の場所が残る高さまでにする
    private void OnDetailSizeChanged(object sender, SizeChangedEventArgs e)
        => HeaderScroll.MaxHeight = Math.Max(120, e.NewSize.Height * 0.55);

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Window.GetWindow(this) is not MainWindow window) return;
            await window.ShowAddTaskDialogAndWaitAsync(_vm.SelectedProjectName);
            await _vm.RefreshAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Tasks] Add task failed: {ex}");
            _toast.ShowError(Loc.Format("Str_Tasks_ActionErrorFormat", ex.Message));
        }
    }

    private void OnChangeStatusClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button) return;
        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        foreach (var target in _vm.StatusTargets)
        {
            var item = new System.Windows.Controls.MenuItem { Header = target.Label };
            item.Click += async (_, _) =>
            {
                try { await _vm.ChangeStatusAsync(target.Value!); }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Tasks] Change status failed: {ex}");
                    _toast.ShowError(Loc.Format("Str_Tasks_ActionErrorFormat", ex.Message));
                }
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    // ===== 本文の編集 =====

    private void ShowEditor()
    {
        BodyTab.IsChecked = true;
        if (_liveUnavailable || !MarkdownLiveEditor.IsRuntimeAvailable())
        {
            ShowPlainEditor();
            return;
        }
        var live = _live ?? CreateLiveEditor();
        live.Load(_vm.BodyDraft);
        EditorHost.Content = live;
        if (TryFindResource("EditorBackground") is SolidColorBrush background &&
            TryFindResource("EditorForeground") is SolidColorBrush foreground)
            live.ApplyAppearance(background.Color, foreground.Color, 14);
        live.FocusEditor();
    }

    private MarkdownLiveEditor CreateLiveEditor()
    {
        var live = _live = new MarkdownLiveEditor();
        live.TextChanged += (_, _) => { if (_vm.IsEditingBody) _vm.BodyDraft = live.Text; };
        live.LinkClicked += (_, target) => OpenWebLink(target);
        live.Unavailable += (_, _) =>
        {
            _liveUnavailable = true;
            _toast.ShowError(Loc.Get("Str_Editor_LiveUnavailable"));
            if (_vm.IsEditingBody) ShowPlainEditor();
        };
        return live;
    }

    private void ShowPlainEditor()
    {
        if (_plain == null)
        {
            _plain = new System.Windows.Controls.TextBox
            {
                Style = (Style)FindResource("MultilineTextBox"),
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.Wrap,
            };
            _plain.SetBinding(System.Windows.Controls.TextBox.TextProperty,
                new System.Windows.Data.Binding(nameof(TasksViewModel.BodyDraft))
                {
                    Source = _vm,
                    Mode = BindingMode.TwoWay,
                    UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
                });
        }
        EditorHost.Content = _plain;
        _plain.Focus();
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_live != null && EditorHost.Content == _live)
            {
                await _live.FlushAsync();
                if (_vm.IsEditingBody) _vm.BodyDraft = _live.Text;
            }
            await _vm.SaveBodyCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Tasks] Save failed: {ex}");
            _toast.ShowError(Loc.Format("Str_Tasks_ActionErrorFormat", ex.Message));
        }
    }

    // 本文は信頼しないデータなので、web のアドレスだけを開く
    private static void OpenWebLink(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Debug.WriteLine($"[Tasks] Could not open link: {ex.Message}");
        }
    }
}
