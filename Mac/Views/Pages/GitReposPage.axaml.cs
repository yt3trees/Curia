using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

public partial class GitReposPage : UserControl
{
    public GitReposViewModel ViewModel { get; }

    // 列の見出しで選んだ並び順。null なら読み込んだ順
    private string? _sortColumn;
    private bool _sortDescending;
    private bool _sortPosted;

    public GitReposPage(GitReposViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        Loaded += OnLoaded;
        ViewModel.Repos.CollectionChanged += OnReposChanged;
        RepoList.AddHandler(KeyDownEvent, OnRepoListKeyDown, RoutingStrategies.Tunnel);
        ResourcesChanged += (_, _) => UpdateHeaders();
        UpdateHeaders();
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        UpdateHeaders();
        try
        {
            await ViewModel.RefreshProjectsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GitReposPage] OnLoaded failed: {ex}");
            (TopLevel.GetTopLevel(this) as MainWindow)?.ShowErrorToast($"Failed to load Git repositories: {ex.Message}");
        }
    }

    private void OnHeaderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string column }) return;
        _sortDescending = _sortColumn == column && !_sortDescending;
        _sortColumn = column;
        UpdateHeaders();
        ApplySort();
    }

    private void UpdateHeaders()
    {
        Set(NameHeader, "Str_GitRepos_ColRepository");
        Set(RemoteHeader, "Str_GitRepos_ColRemote");
        Set(BranchHeader, "Str_GitRepos_ColBranch");
        Set(CommitHeader, "Str_GitRepos_ColLastCommit");

        void Set(Button header, string key)
            => header.Content = Loc.Get(key) + (header.Tag as string != _sortColumn ? "" : _sortDescending ? " ↓" : " ↑");
    }

    private void OnReposChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_sortColumn == null || _sortPosted) return;
        // 1 件ずつ足されるので、まとめて 1 回だけ並べ直す
        _sortPosted = true;
        Dispatcher.UIThread.Post(() => { _sortPosted = false; ApplySort(); });
    }

    private void ApplySort()
    {
        Func<GitRepoItem, string> key = _sortColumn switch
        {
            "RemoteOrigin" => r => r.RemoteOrigin,
            "Branch" => r => r.Branch,
            "LastCommitDate" => r => r.LastCommitDate,
            _ => r => r.RepoName,
        };
        var selected = ViewModel.SelectedRepo;
        RepoList.ItemsSource = _sortDescending
            ? ViewModel.Repos.OrderByDescending(key, StringComparer.CurrentCultureIgnoreCase).ToList()
            : ViewModel.Repos.OrderBy(key, StringComparer.CurrentCultureIgnoreCase).ToList();
        ViewModel.SelectedRepo = selected != null && ViewModel.Repos.Contains(selected) ? selected : null;
        RepoList.SelectedItem = ViewModel.SelectedRepo;
    }

    // 選んだ行をコピー (Mac は Cmd+C、開発用の Windows では Ctrl+C)
    private async void OnRepoListKeyDown(object? sender, KeyEventArgs e)
    {
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.Key != Key.C || e.KeyModifiers != modifier || ViewModel.SelectedRepo is not { } repo) return;
        e.Handled = true;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(string.Join('\t', repo.RepoName, repo.RemoteOrigin, repo.Branch, repo.LastCommitDate));
    }

    private async void OnShowGitLog(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: GitRepoItem repo }) return;
        var dialog = AppDialog.ForText(TopLevel.GetTopLevel(this) as Window, Loc.Get("Str_GitRepos_GitLogTitle"), ViewModel.GetGitLog(repo), wrap: false);
        dialog.Subtitle = $"{repo.RepoName} · {repo.Branch}";
        await dialog.ShowModalAsync();
    }
}
