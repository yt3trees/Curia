using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.ViewModels;
using Curia.Views.Controls;

namespace Curia.Views.Pages;

public partial class MemoryPage : System.Windows.Controls.UserControl
{
    private readonly MemoryViewModel _vm;
    private bool _syncingSelection;

    public MemoryPage(MemoryViewModel vm, MemoryService memory)
    {
        InitializeComponent();
        DataContext = vm;
        _vm = vm;
        vm.OpenEditor = (p, file) => (Window.GetWindow(this) as MainWindow)?.NavigateToEditorAndOpenFile(p, file);
        vm.OpenWiki = p => (Window.GetWindow(this) as MainWindow)?.NavigateToProjectWiki(p);
        vm.ClearProposalSelection = () =>
        {
            if (ProposalList.SelectedItems.Count == 0) return;
            _syncingSelection = true;
            try { ProposalList.UnselectAll(); }
            finally { _syncingSelection = false; }
        };
        RecordView.FileLinkClicked += vm.OpenRecordLink;
        vm.EntryAdvanced = FocusSelectedEntry;
        EntryList.SelectionChanged += (_, _) => { if (EntryList.SelectedItem is { } item) EntryList.ScrollIntoView(item); };
        Loaded += async (_, _) => { if (vm.Project == null) await vm.OpenAsync(); };
        memory.Refreshed += () => Dispatcher.InvokeAsync(() => { if (IsVisible) vm.AutoRefresh(); });
    }

    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        MemoryHelpDialog.Show(Window.GetWindow(this));
    }

    private void OnBrowseWorkRootClick(object sender, RoutedEventArgs e)
    {
        var initial = !string.IsNullOrWhiteSpace(_vm.Root) && System.IO.Directory.Exists(_vm.Root)
            ? _vm.Root
            : _vm.Project?.Path;
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Loc.Get("Str_Memory_WorkRoot"),
            InitialDirectory = !string.IsNullOrWhiteSpace(initial) && System.IO.Directory.Exists(initial) ? initial : ""
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            _vm.AddOrSelectWorkRoot(dialog.FolderName);
    }

    private void OnSharingItemHelpClick(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedSharingItem?.Source is not { } source) return;
        MemorySharingHelpDialog.Show(Window.GetWindow(this), source);
    }

    private void OnRecordItemHelpClick(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedFileItem?.Source is not { } source) return;
        MemorySharingHelpDialog.ShowRecord(Window.GetWindow(this), source);
    }

    private void FocusSelectedEntry()
    {
        if (!EntryList.IsVisible || EntryList.SelectedItem == null) return;
        EntryList.UpdateLayout();
        (EntryList.ItemContainerGenerator.ContainerFromItem(EntryList.SelectedItem) as ListBoxItem)?.Focus();
    }

    private async void OnRejectAllStaleClick(object sender, RoutedEventArgs e)
    {
        if (!AppDialog.Confirm(Window.GetWindow(this), _vm.RejectAllStaleTitle,
                Loc.Get("Str_Memory_RejectAllStaleBody"), Loc.Get("Str_Memory_Reject"), isDelete: false)) return;
        await _vm.RejectAllStaleAsync();
    }

    /// <summary>The next record opens in the same place, so a double click must not decide on it too.</summary>
    private void OnEntryActionsMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount > 1) e.Handled = true;
    }

    /// <summary>The switch shows the new state at once. It goes back when the change could not be saved.</summary>
    private async void OnShareSwitchClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: MemoryEntry entry } toggle) return;
        var hadFocus = toggle.IsKeyboardFocusWithin;
        await _vm.SetSharedAsync(entry.Note.RequestId, toggle.IsChecked == true);
        toggle.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateTarget();
        // The rows were replaced, so give the focus back to the same switch.
        if (!hadFocus || !EntryList.IsVisible) return;
        EntryList.UpdateLayout();
        if (_vm.VisibleEntries.FirstOrDefault(x => x.Note.RequestId == entry.Note.RequestId) is { } row &&
            EntryList.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item)
            FindToggle(item)?.Focus();
    }

    private static ToggleButton? FindToggle(DependencyObject parent)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if ((child as ToggleButton ?? FindToggle(child)) is { } found) return found;
        }
        return null;
    }

    private void OnExcludeClick(object sender, RoutedEventArgs e)
    {
        if (_vm.Entry is not { } entry) return;
        var text = entry.Text.Length > 60 ? entry.Text[..60] + "…" : entry.Text;
        if (AppDialog.Confirm(Window.GetWindow(this), Loc.Get("Str_Memory_ExcludeTitle"),
                Loc.Format("Str_Memory_ExcludeBodyFormat", text), Loc.Get("Str_Memory_Exclude"), isDelete: true)
            && _vm.Entry?.Note.RequestId == entry.Note.RequestId)
            _vm.ReviewCommand.Execute("Exclude");
    }

    private void OnEntryMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.ContextMenu is not { } menu) return;
        menu.PlacementTarget = el;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void ProposalList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || sender is not System.Windows.Controls.ListBox list) return;
        var selected = list.SelectedItems.OfType<ProposalReceipt>().Where(p => p.State == "Pending").ToList();
        var invalid = list.SelectedItems.OfType<ProposalReceipt>().Where(p => p.State != "Pending").ToList();
        if (invalid.Count > 0)
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                _syncingSelection = true;
                try { foreach (var item in invalid) list.SelectedItems.Remove(item); }
                finally { _syncingSelection = false; }
                if (DataContext is MemoryViewModel current)
                    current.SetSelectedProposals(list.SelectedItems.OfType<ProposalReceipt>().Where(p => p.State == "Pending"));
            }));
        }
        _vm.SetSelectedProposals(selected);
    }
}
