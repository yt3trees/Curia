using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Models;
using Curia.Services;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

public partial class MemoryPage : UserControl
{
    private readonly MemoryViewModel _vm;
    private readonly ListBox _entryList;
    private readonly ListBox _proposalList;
    private bool _syncingSelection;

    public MemoryViewModel ViewModel => _vm;

    public MemoryPage(MemoryViewModel vm, MemoryService memory)
    {
        InitializeComponent();
        DataContext = _vm = vm;

        var list = Required<MemoryListView>(this, "ListView");
        var records = Required<MemoryRecordsView>(list, "Records");
        _entryList = Required<ListBox>(records, "EntryList");
        _proposalList = Required<ListBox>(Required<MemoryProposalsView>(list, "ProposalsView"), "ProposalList");
        var files = Required<MemoryFilesView>(this, "FilesView");
        var raw = Required<MemoryRawView>(this, "RawView");

        vm.OpenEditor = (p, file) => (TopLevel.GetTopLevel(this) as MainWindow)?.NavigateToEditorAndOpenFile(p, file);
        vm.OpenWiki = p => (TopLevel.GetTopLevel(this) as MainWindow)?.NavigateToProjectWiki(p);
        vm.ClearProposalSelection = () =>
        {
            if (_proposalList.SelectedItems is not { Count: > 0 }) return;
            _syncingSelection = true;
            try { _proposalList.UnselectAll(); }
            finally { _syncingSelection = false; }
        };

        // 本文
        var recordView = new MarkdownView();
        recordView.Bind(MarkdownView.MarkdownProperty, new Avalonia.Data.Binding("SelectedFileItem.Body"));
        recordView.FileLinkClicked += vm.OpenRecordLink;
        Required<ContentControl>(files, "RecordHost").Content = recordView;
        var sharingView = new MarkdownView();
        sharingView.Bind(MarkdownView.MarkdownProperty, new Avalonia.Data.Binding("SelectedSharingItem.Body"));
        Required<ContentControl>(raw, "SharingHost").Content = sharingView;

        // ボタン
        Required<Button>(this, "HelpButton").Click += async (_, _) => await MemoryHelpDialog.Show(Owner);
        Required<Button>(Required<MemoryConnectionView>(this, "ConnectionView"), "BrowseWorkRootButton").Click += OnBrowseWorkRootClick;
        Required<Button>(files, "RecordHelpButton").Click += async (_, _) =>
        {
            if (_vm.SelectedFileItem?.Source is { } source) await MemorySharingHelpDialog.ShowRecord(Owner, source);
        };
        Required<Button>(raw, "SharingHelpButton").Click += async (_, _) =>
        {
            if (_vm.SelectedSharingItem?.Source is { } source) await MemorySharingHelpDialog.Show(Owner, source);
        };

        // 記録の一覧
        var sharedRow = (IDataTemplate)records.Resources["SharedEntryRow"]!;
        var plainRow = (IDataTemplate)records.Resources["EntryRow"]!;
        void ApplyRowTemplate()
        {
            var template = vm.IsSharingSection ? sharedRow : plainRow;
            if (_entryList.ItemTemplate != template) _entryList.ItemTemplate = template;
        }
        ApplyRowTemplate();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MemoryViewModel.IsSharingSection)) ApplyRowTemplate();
        };
        _entryList.AddHandler(Button.ClickEvent, OnShareSwitchClick);
        _entryList.SelectionChanged += (_, _) => { if (_entryList.SelectedItem is { } item) _entryList.ScrollIntoView(item); };
        vm.EntryAdvanced = FocusSelectedEntry;

        // 次の記録が同じ場所に出るので、ダブルクリックの 2 回目では決めない
        Required<StackPanel>(records, "EntryActions").AddHandler(PointerPressedEvent,
            (_, e) => { if (e.ClickCount > 1) e.Handled = true; }, RoutingStrategies.Tunnel);
        var menu = (MenuFlyout)Required<Button>(records, "MoreButton").Flyout!;
        ((MenuItem)menu.Items[1]!).Click += OnExcludeClick;

        _proposalList.SelectionChanged += OnProposalSelectionChanged;

        Loaded += async (_, _) => { if (vm.Project == null) await vm.OpenAsync(); };
        memory.Refreshed += () => Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(this) is Window { IsVisible: true }) vm.AutoRefresh();
        });
    }

    private Window? Owner => TopLevel.GetTopLevel(this) as Window;

    private static T Required<T>(Control scope, string name) where T : Control
        => scope.FindControl<T>(name) ?? throw new InvalidOperationException($"{name} was not found.");

    private async void OnBrowseWorkRootClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var initial = !string.IsNullOrWhiteSpace(_vm.Root) && Directory.Exists(_vm.Root) ? _vm.Root : _vm.Project?.Path;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.Get("Str_Memory_WorkRoot"),
            SuggestedStartLocation = !string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)
                ? await top.StorageProvider.TryGetFolderFromPathAsync(initial) : null,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { Length: > 0 } path)
            _vm.AddOrSelectWorkRoot(path);
    }

    private void FocusSelectedEntry()
    {
        if (!_entryList.IsEffectivelyVisible || _entryList.SelectedItem is not { } item) return;
        _entryList.UpdateLayout();
        _entryList.ContainerFromItem(item)?.Focus();
    }

    /// <summary>スイッチはすぐ切り替わる。保存できなかったときは戻す。</summary>
    private async void OnShareSwitchClick(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not ToggleSwitch { DataContext: MemoryEntry entry } toggle) return;
        await _vm.SetSharedAsync(entry.Note.RequestId, toggle.IsChecked == true);
        if (toggle.DataContext is MemoryEntry current)
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, current.IsShared);
    }

    private async void OnExcludeClick(object? sender, RoutedEventArgs e)
    {
        if (_vm.Entry is not { } entry) return;
        var text = entry.Text.Length > 60 ? entry.Text[..60] + "…" : entry.Text;
        if (await AppDialog.ConfirmAsync(Owner, Loc.Get("Str_Memory_ExcludeTitle"),
                Loc.Format("Str_Memory_ExcludeBodyFormat", text), Loc.Get("Str_Memory_Exclude"), isDelete: true)
            && _vm.Entry?.Note.RequestId == entry.Note.RequestId)
            _vm.ReviewCommand.Execute("Exclude");
    }

    private void OnProposalSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || _proposalList.SelectedItems is not { } items) return;
        var selected = items.OfType<ProposalReceipt>().Where(p => p.State == "Pending").ToList();
        var invalid = items.OfType<ProposalReceipt>().Where(p => p.State != "Pending").ToList();
        if (invalid.Count > 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _syncingSelection = true;
                try { foreach (var item in invalid) items.Remove(item); }
                finally { _syncingSelection = false; }
                _vm.SetSelectedProposals(items.OfType<ProposalReceipt>().Where(p => p.State == "Pending"));
            }, DispatcherPriority.Background);
        }
        _vm.SetSelectedProposals(selected);
    }
}
