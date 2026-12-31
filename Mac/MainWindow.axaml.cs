using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Mac.Services;
using Curia.Mac.Views;
using Curia.Mac.Views.Pages;
using Curia.Models;
using Curia.Services;
using Curia.ViewModels;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using Microsoft.Extensions.DependencyInjection;

namespace Curia.Mac;

public partial class MainWindow : Window, IAppShell
{
    private readonly IServiceProvider _services = null!;
    private readonly MainWindowViewModel _viewModel = null!;
    private readonly MacTrayService _tray = null!;
    private readonly MacHotkeyService _hotkeys = null!;
    private readonly ToastService _toasts = null!;
    private readonly Dictionary<AppPage, ListBoxItem> _navItems = [];
    private CaptureWindow? _captureWindow;
    private CommandPaletteWindow? _paletteWindow;
    private bool _isExiting;
    private bool _syncingNav;
    private KeyModifiers _modifiers;

    public MainWindow() => InitializeComponent();

    public MainWindow(IServiceProvider services, MainWindowViewModel viewModel, MacTrayService tray,
        MacHotkeyService hotkeys, ToastService toasts, ConfigService config) : this()
    {
        _services = services;
        _viewModel = viewModel;
        _tray = tray;
        _hotkeys = hotkeys;
        _toasts = toasts;
        DataContext = viewModel;

        Toasts.Attach(toasts);
        toasts.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ToastService.RightInset)) Toasts.Margin = new Thickness(0, 56, 24 + toasts.RightInset, 0);
        };

        AddNav(MainNav, AppPage.Dashboard, "Str_Nav_Dashboard", Symbol.Home);
        AddNav(MainNav, AppPage.Editor, "Str_Nav_Editor", Symbol.DocumentEdit);
        AddNav(MainNav, AppPage.Schedule, "Str_Nav_Schedule", Symbol.CalendarWeekNumbers);
        AddNav(MainNav, AppPage.Timeline, "Str_Nav_Timeline", Symbol.Timeline);
        AddNav(MainNav, AppPage.Memory, "Str_Nav_Memory", Symbol.Book);
        AddNav(MainNav, AppPage.Wiki, "Str_Nav_Wiki", Symbol.BookDatabase);
        AddNav(MainNav, AppPage.GitRepos, "Str_Nav_GitRepos", Symbol.BranchFork);
        AddNav(MainNav, AppPage.AsanaSync, "Str_Nav_AsanaSync", Symbol.ArrowSync);
        AddNav(MainNav, AppPage.AgentHub, "Str_Nav_AgentHub", Symbol.BotSparkle);
        AddNav(MainNav, AppPage.AgentChat, "Str_Nav_AgentChat", Symbol.Chat);
        AddNav(FooterNav, AppPage.Setup, "Str_Nav_Setup", Symbol.Wrench);
        AddNav(FooterNav, AppPage.Settings, "Str_Nav_Settings", Symbol.Settings);
        MainNav.SelectionChanged += OnNavSelected;
        FooterNav.SelectionChanged += OnNavSelected;

        viewModel.PropertyChanged += (_, _) => UpdateViewModelState();
        UpdateViewModelState();

        WeakReferenceMessenger.Default.Register<ProposalInboxChangedMessage>(this, (_, msg) => Dispatcher.UIThread.Post(() =>
        {
            _tray.UpdateBadge(msg.PendingCount);
            if (msg.AddedItem is { } added && config.LoadSettings().ProposalBalloonEnabled)
                _tray.ShowBalloonTip(Loc.Get("Str_Tray_NewProposalTitle"), $"{added.ProjectName}: {added.SummaryFirstLine}");
        }));

        Opened += OnOpenedOnce;
        Closing += OnClosing;
        Activated += (_, _) => _services.GetRequiredService<MemoryService>().Wake();
        AddHandler(KeyDownEvent, (_, e) => _modifiers = e.KeyModifiers, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, e) => _modifiers = e.KeyModifiers, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, (_, e) => _modifiers = e.KeyModifiers, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        KeyDown += OnShortcutKey;
    }

    // ---------- 画面の切り替え ----------

    private void AddNav(ListBox list, AppPage page, string textKey, Symbol symbol)
    {
        var text = new TextBlock { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        text[!TextBlock.TextProperty] = this.GetResourceObservable(textKey).ToBinding();
        var item = new ListBoxItem
        {
            Tag = page,
            Content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 12,
                Children = { new SymbolIcon { Symbol = symbol, FontSize = 20 }, text },
            },
        };
        item.Classes.Add("SideRow");
        _navItems[page] = item;
        list.Items.Add(item);
    }

    private void OnNavSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncingNav && (sender as ListBox)?.SelectedItem is ListBoxItem { Tag: AppPage page }) NavigateTo(page);
    }

    public void NavigateTo(AppPage page)
    {
        _syncingNav = true;
        MainNav.SelectedItem = MainNav.Items.Contains(_navItems[page]) ? _navItems[page] : null;
        FooterNav.SelectedItem = FooterNav.Items.Contains(_navItems[page]) ? _navItems[page] : null;
        _syncingNav = false;

        PageHost.Content = _services.GetRequiredService(page switch
        {
            AppPage.Editor => typeof(EditorPage),
            AppPage.Schedule => typeof(WeeklySchedulePage),
            AppPage.Timeline => typeof(TimelinePage),
            AppPage.Memory => typeof(MemoryPage),
            AppPage.Wiki => typeof(WikiPage),
            AppPage.GitRepos => typeof(GitReposPage),
            AppPage.AsanaSync => typeof(AsanaSyncPage),
            AppPage.AgentHub => typeof(AgentHubPage),
            AppPage.AgentChat => typeof(AgentChatPage),
            AppPage.Setup => typeof(SetupPage),
            AppPage.Settings => typeof(SettingsPage),
            _ => typeof(DashboardPage),
        });
        _viewModel.IsEditorActive = page == AppPage.Editor;
    }

    private void UpdateViewModelState()
    {
        _navItems[AppPage.AgentChat].IsVisible = _viewModel.CanUseAgent;
        StatusDirtyText.Text = _viewModel.StatusDirty ? Loc.Get("Str_Common_Modified") : "";
    }

    // ---------- 表示、非表示、終了 ----------

    private void OnOpenedOnce(object? sender, EventArgs e)
    {
        Opened -= OnOpenedOnce;
        if (PageHost.Content == null) NavigateTo(AppPage.Dashboard);
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime) return;

        _hotkeys.OnActivated = ToggleVisibility;
        _hotkeys.OnCaptureActivated = () => _ = ShowCaptureWindowAsync();
        _hotkeys.OnCommandPaletteActivated = ShowCommandPaletteWindow;
        _hotkeys.Register();

        _tray.OnActivated = ToggleVisibility;
        _tray.OnCaptureActivated = () => _ = ShowCaptureWindowAsync();
        _tray.OnProposalsActivated = () => { BringToFront(); NavigateTo(AppPage.Dashboard); };
        _tray.OnExitRequested = RequestExit;
        _tray.Initialize();
        _tray.UpdateBadge(_services.GetRequiredService<ProposalInboxService>().PendingCount);
        _tray.UpdateHotkeyDisplay(_hotkeys.HotkeyDisplayText);

        _ = _viewModel.CommandPaletteViewModel.PreBuildAsync();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // Cmd+Q や OS の終了では閉じる。閉じるボタンは隠すだけ (Shift を押しながらなら終了)
        if (_isExiting || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown) return;
        e.Cancel = true;
        if (_modifiers.HasFlag(KeyModifiers.Shift)) RequestExit();
        else Hide();
    }

    public void ToggleVisibility()
    {
        if (IsVisible && IsActive) Hide();
        else BringToFront();
    }

    public void BringToFront()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void RequestExit()
    {
        if (_isExiting) return;
        _isExiting = true;
        _hotkeys.Unregister();
        _tray.Dispose();
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    private void OnShortcutKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
            return;
        }
        // Mac は Cmd、開発用の Windows では Ctrl
        if (e.KeyModifiers != (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) return;
        AppPage? page = e.Key switch
        {
            Key.D1 => AppPage.Dashboard,
            Key.D2 => AppPage.Editor,
            Key.D3 => AppPage.Schedule,
            Key.D4 => AppPage.Timeline,
            Key.D5 => AppPage.Wiki,
            Key.D6 => AppPage.GitRepos,
            Key.D7 => AppPage.AsanaSync,
            Key.D8 => AppPage.AgentHub,
            Key.D9 => AppPage.Settings,
            _ => null,
        };
        if (page != null) NavigateTo(page.Value);
        else if (e.Key == Key.K) ShowCommandPaletteWindow();
        else return;
        e.Handled = true;
    }

    // ---------- 画面をまたぐ移動 ----------

    public void ShowErrorToast(string message) => Dispatcher.UIThread.Post(() => _toasts.ShowError(message));

    public void NavigateToMemory(ProjectInfo project, string? ws = null, string? section = null)
    {
        NavigateTo(AppPage.Memory);
        Dispatcher.UIThread.Post(() => _ = _services.GetRequiredService<MemoryViewModel>().OpenAsync(project, ws, section));
    }

    public async void NavigateToProjectWiki(ProjectInfo project)
    {
        try
        {
            NavigateTo(AppPage.Wiki);
            var vm = _services.GetRequiredService<WikiViewModel>();
            await vm.EnsureInitializedAsync();
            await vm.RefreshProjectsAsync();
            vm.SelectedProject = vm.Projects.FirstOrDefault(p => p.Path == project.Path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ShowErrorToast($"Failed to open Wiki: {ex.Message}");
        }
        catch (OperationCanceledException) { }
    }

    public void NavigateToEditor(ProjectInfo project)
    {
        var editor = _services.GetRequiredService<EditorViewModel>();
        editor.SelectedProject = EditorProject(project);
        NavigateTo(AppPage.Editor);
    }

    public void NavigateToEditorAndOpenFile(ProjectInfo project, string filePath)
    {
        _services.GetRequiredService<EditorViewModel>().NavigateToProjectAndOpenFile(EditorProject(project), filePath);
        NavigateTo(AppPage.Editor);
    }

    public void NavigateToTimeline(ProjectInfo project)
    {
        _services.GetRequiredService<TimelineViewModel>().NavigateToProjectKey = project.HiddenKey;
        NavigateTo(AppPage.Timeline);
    }

    public async Task NavigateToDashboardAndShowBriefingAsync(ProjectInfo project)
    {
        NavigateTo(AppPage.Dashboard);
        await Dispatcher.UIThread.InvokeAsync(
            () => _services.GetRequiredService<DashboardPage>().ShowBriefingForProjectAsync(project),
            DispatcherPriority.Background);
    }

    private ProjectInfo EditorProject(ProjectInfo project)
        => _services.GetRequiredService<EditorViewModel>().Projects.FirstOrDefault(p => p.HiddenKey == project.HiddenKey) ?? project;

    public void UpdateTrayHotkeyDisplay(string displayText) => _tray.UpdateHotkeyDisplay(displayText);

    // ---------- 別の窓 ----------

    public void ShowCommandPaletteWindow()
    {
        if (_paletteWindow != null) { _paletteWindow.Activate(); return; }
        var vm = _viewModel.CommandPaletteViewModel;
        vm.Prepare();
        _paletteWindow = new CommandPaletteWindow(vm, this);
        _paletteWindow.Closed += (_, _) => _paletteWindow = null;
        _paletteWindow.Show();
        _paletteWindow.Activate();
    }

    /// <summary>キャプチャの窓を開く。fixedCategory が "task" のときは、閉じたあとに今日のタスクを読み直す。</summary>
    public async Task ShowCaptureWindowAsync(string? fixedCategory = null)
    {
        if (_captureWindow != null) { _captureWindow.Activate(); return; }
        var window = new CaptureWindow(_services.GetRequiredService<CaptureService>(), _services.GetRequiredService<ProjectDiscoveryService>(),
            _services.GetRequiredService<ConfigService>(), IsVisible ? this : null, fixedCategory);
        _captureWindow = window;
        var editor = _services.GetRequiredService<EditorViewModel>();
        window.OnNavigateToFile = (name, path) =>
        {
            if (ResolveProject(name) is { } project) NavigateToEditorAndOpenFile(project, path);
            BringToFront();
        };
        window.OnNavigateToFocusUpdate = (name, path, text) =>
        {
            if (ResolveProject(name) is { } project)
            {
                editor.RequestFocusUpdateOnOpen(text);
                NavigateToEditorAndOpenFile(project, path);
                Dispatcher.UIThread.Post(() => editor.TriggerFocusUpdateIfPending(), DispatcherPriority.Background);
            }
            BringToFront();
        };
        window.OnNavigateToDecision = (name, text) =>
        {
            if (ResolveProject(name) is { } project)
            {
                editor.SelectedProject = EditorProject(project);
                editor.RequestDecisionLogOnOpen(text);
                NavigateTo(AppPage.Editor);
                Dispatcher.UIThread.Post(() => _ = RunAsync(editor.TriggerDecisionLogIfPendingAsync, "Failed to start decision log flow"), DispatcherPriority.Background);
            }
            BringToFront();
        };
        try { await window.ShowModalAsync(); }
        finally { _captureWindow = null; }
        if (fixedCategory == "task") _ = _services.GetRequiredService<DashboardViewModel>().LoadTodayQueueAsync();
    }

    /// <summary>Add Task ダイアログを開く。コマンドパレットから呼び出す。</summary>
    public async void ShowAddTaskDialog(string? initialProjectName = null)
    {
        try { await _services.GetRequiredService<DashboardPage>().ShowAddTaskDialogAsync(initialProjectName); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MainWindow] ShowAddTaskDialog failed: {ex}");
            ShowErrorToast($"Failed to open Add Task dialog: {ex.Message}");
        }
    }

    private async Task RunAsync(Func<Task> action, string errorPrefix)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MainWindow] {errorPrefix}: {ex}");
            ShowErrorToast($"{errorPrefix}: {ex.Message}");
        }
    }

    private ProjectInfo? ResolveProject(string name)
        => _services.GetRequiredService<EditorViewModel>().Projects.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
           ?? _services.GetRequiredService<ProjectDiscoveryService>().GetProjectInfoList().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}
