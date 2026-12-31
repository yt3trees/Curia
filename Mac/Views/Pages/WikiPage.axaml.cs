using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

public partial class WikiPage : UserControl
{
    private readonly WikiPagesView _pages;
    private readonly WikiQueryView _query;
    private bool _initialized;

    public WikiViewModel ViewModel { get; }

    public WikiPage(WikiViewModel viewModel)
    {
        ViewModel = viewModel;
        ViewModel.OnOpenInEditor = (project, filePath) =>
        {
            if (TopLevel.GetTopLevel(this) is MainWindow mw)
                mw.NavigateToEditorAndOpenFile(project, filePath);
        };
        InitializeComponent();
        DataContext = viewModel;

        _pages = this.FindControl<WikiPagesView>("PagesView")!;
        _query = this.FindControl<WikiQueryView>("QueryView")!;
        _pages.Attach(viewModel);
        _query.Attach(viewModel);
        _query.LinkClicked += _pages.OpenLink;

        this.FindControl<Button>("ImportButton")!.Click += OnImportClick;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnDrop, handledEventsToo: true);

        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this,
            (_, _) => Dispatcher.UIThread.Post(() =>
            {
                _pages.RenderPage();
                _query.Refresh();
            }));
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (!_initialized)
        {
            _initialized = true;
            ViewModel.PropertyChanged += OnViewModelPropertyChanged;
            ViewModel.ConversationLog.CollectionChanged += OnConversationChanged;
            ViewModel.SessionPreviewRecords.CollectionChanged += OnConversationChanged;
            _pages.SyncAll();
            _query.Refresh();
        }

        try
        {
            await ViewModel.EnsureInitializedAsync();
            await ViewModel.RefreshProjectsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WikiPage] OnLoaded failed: {ex}");
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowErrorToast($"Failed to load Wiki page: {ex.Message}");
        }
    }

    private void OnConversationChanged(object? sender, NotifyCollectionChangedEventArgs e) => _query.Refresh();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            case nameof(WikiViewModel.PreviewContent):
                _pages.OnContentChanged();
                break;
            case nameof(WikiViewModel.IsEditMode):
                _pages.OnModeChanged();
                break;
            case nameof(WikiViewModel.SelectedProject):
            case nameof(WikiViewModel.SelectedDomain):
                Dispatcher.UIThread.Post(SyncSelectors);
                break;
            case nameof(WikiViewModel.SelectedTreeItem):
                _pages.SyncTreeSelection();
                break;
            case nameof(WikiViewModel.SelectedQueryRecord):
                _query.Refresh();
                break;
            case nameof(WikiViewModel.EditorFontSize):
            case nameof(WikiViewModel.EditorTextColor):
                _pages.ApplyEditorTheme();
                break;
            case nameof(WikiViewModel.MarkdownRenderFontSize):
            case nameof(WikiViewModel.MarkdownRenderTextColor):
                _pages.InvalidateRender();
                _query.Refresh();
                break;
        }
    }

    // 破棄を断ると ViewModel が選択を戻すが、ComboBox は自分で書いた直後の戻りを拾わない
    private void SyncSelectors()
    {
        foreach (var name in new[] { "ProjectBox", "NewProjectBox" })
            this.FindControl<ComboBox>(name)!.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, ViewModel.SelectedProject);
        this.FindControl<ComboBox>("DomainBox")!.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, ViewModel.SelectedDomain);
    }

    private void OnTermMenuAgent(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item)
            ViewModel.OpenAgentTerminal(item.Tag as string ?? "");
    }

    // ── 取り込み ─────────────────────────────────────────────

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.Get("Str_Wiki_ImportDialogTitle"),
            AllowMultiple = true,
            FileTypeFilter = ParseFilter(Loc.Get("Str_Wiki_ImportFileFilter")),
        });
        var files = picked.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
        if (files.Length > 0) await ImportAsync(files);
    }

    // 「名前|*.a;*.b|名前|*.c」の形
    private static List<FilePickerFileType> ParseFilter(string filter)
        => filter.Split('|').Chunk(2).Where(c => c.Length == 2)
            .Select(c => new FilePickerFileType(c[0]) { Patterns = c[1].Split(';') })
            .ToList();

    private async Task ImportAsync(string[] files)
    {
        var (ok, prompt) = await ImportPromptDialog.ShowAsync(TopLevel.GetTopLevel(this) as Window, files);
        if (ok) ViewModel.IngestSourceCommand.Execute((files, prompt));
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = ViewModel.IsAiEnabled && e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!ViewModel.IsAiEnabled)
        {
            ViewModel.StatusText = Loc.Get("Str_Wiki_AiOff");
            return;
        }

        // ドロップの中身はハンドラーを抜けると読めないので、先に取り出す
        var files = (e.DataTransfer.TryGetFiles() ?? [])
            .Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
        if (files.Length == 0) return;

        var supported = files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".md" or ".txt" or ".pdf" or ".docx").ToArray();
        if (supported.Length > 0)
            await ImportAsync(supported);
        else
            ViewModel.StatusText = Loc.Get("Str_Wiki_UnsupportedDrop");
    }
}
