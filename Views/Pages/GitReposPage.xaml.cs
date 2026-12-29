using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wpf.Ui.Controls;
using Curia.Helpers;
using Curia.ViewModels;
using Curia.Views.Controls;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace Curia.Views.Pages;

public partial class GitReposPage : WpfUserControl, INavigableView<GitReposViewModel>
{
    public GitReposViewModel ViewModel { get; }

    public GitReposPage(GitReposViewModel viewModel)
    {
        ViewModel = viewModel;
        DataContext = ViewModel;
        InitializeComponent();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.EnsureInitializedAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[GitReposPage] OnLoaded failed: {ex}");
            (Window.GetWindow(this) as MainWindow)?.ShowErrorToast($"Failed to load Git repositories: {ex.Message}");
        }
    }

    private void OnMoreClick(object sender, RoutedEventArgs e) => MoreMenu.Open(sender);

    private void OnShowGitLog(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement btn || btn.Tag is not GitRepoItem repo) return;
        ShowGitLogDialog(repo);
    }

    private void ShowGitLogDialog(GitRepoItem repo)
    {
        var dialog = AppDialog.ForText(Window.GetWindow(this), Loc.Get("Str_GitRepos_GitLogTitle"), ViewModel.GetGitLog(repo), wrap: false);
        dialog.Subtitle = $"{repo.RepoName} · {repo.Branch}";
        dialog.ShowDialog();
    }
}
