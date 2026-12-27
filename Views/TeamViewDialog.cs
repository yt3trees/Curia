using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.Views.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Curia.Views;

internal static class TeamViewDialog
{
    public static void ShowDialog(
        Window? owner,
        string projectName,
        string obsidianProjectPath,
        TeamViewConfig teamView,
        AsanaSyncService asanaSyncService,
        TeamTaskParser teamTaskParser)
    {
        var teamTasksFilePath = System.IO.Path.Combine(obsidianProjectPath, "team-tasks.md");
        var dialog = new AppDialog(Loc.Get("Str_TeamView_Title"), owner, AppDialog.WideWidth) { Subtitle = projectName };

        var status = dialog.Add(DialogParts.Caption(""));
        var members = new WrapPanel();
        dialog.Fill(DialogParts.Scroll(members), 640);
        dialog.AllowResize(560, 400);

        var syncButton = dialog.AddAction(Loc.Get("Str_TeamView_SyncNow"), DialogAction.Secondary);
        dialog.AddCancel(Loc.Get("Str_Common_Close"));

        void ShowTasks()
        {
            var (cards, lastSync) = teamTaskParser.Parse(teamTasksFilePath);
            members.Children.Clear();
            foreach (var card in cards) members.Children.Add(BuildMemberCard(card));

            var syncedAt = lastSync ?? "-";
            status.Text = cards.Count > 0 ? Loc.Format("Str_TeamView_LastSyncedFormat", syncedAt)
                : System.IO.File.Exists(teamTasksFilePath) ? Loc.Format("Str_TeamView_NoOpenTasksFormat", syncedAt)
                : Loc.Get("Str_TeamView_NotSynced");
        }

        async Task RunSyncAsync()
        {
            syncButton.IsEnabled = false;
            syncButton.Content = Loc.Get("Str_TeamView_Syncing");
            dialog.ShowError("");
            status.Text = Loc.Get("Str_TeamView_Syncing");
            try
            {
                await Task.Run(async () =>
                    await asanaSyncService.RunTeamSyncAsync(
                        obsidianProjectPath,
                        projectName,
                        teamView,
                        line => Application.Current.Dispatcher.InvokeAsync(
                            () => status.Text = line.TrimEnd())));
                ShowTasks();
            }
            catch (Exception ex)
            {
                ShowTasks();
                dialog.ShowError(Loc.Format("Str_TeamView_SyncFailedFormat", ex.Message));
            }
            finally
            {
                syncButton.IsEnabled = true;
                syncButton.Content = Loc.Get("Str_TeamView_SyncNow");
            }
        }

        ShowTasks();
        syncButton.Click += async (_, _) => await RunSyncAsync();
        // ウィンドウ表示時に自動Sync
        dialog.ContentRendered += async (_, _) => await RunSyncAsync();
        dialog.ShowDialog();
    }

    private static Border BuildMemberCard(TeamMemberCard member)
    {
        var stack = new StackPanel
        {
            Children = { DialogParts.WithTrailing(OneLine(DialogParts.Heading(member.MemberName)), DialogParts.Badge($"{member.TaskCount}")) },
        };

        // タスクを Asana プロジェクトごとにグループ化して表示
        foreach (var group in member.Tasks.GroupBy(t => string.IsNullOrWhiteSpace(t.ProjectTag) ? Loc.Get("Str_TeamView_NoProject") : t.ProjectTag))
        {
            var header = OneLine(DialogParts.Caption(group.Key));
            header.Margin = new Thickness(0, 12, 0, 0);
            stack.Children.Add(header);
            foreach (var task in group) stack.Children.Add(BuildTaskRow(task));
        }

        var card = DialogParts.Panel(stack, padding: 16);
        card.Width = 352;
        card.Margin = new Thickness(0, 0, 12, 12);
        card.VerticalAlignment = VerticalAlignment.Top;
        return card;
    }

    private static FrameworkElement BuildTaskRow(TeamTaskItem task)
    {
        var due = new StackPanel { Orientation = Orientation.Horizontal };
        if (task.IsOverdue)
        {
            var warning = DialogParts.Icon(SymbolRegular.Warning16, 16, "AppRed");
            warning.Margin = new Thickness(0, 0, 4, 0);
            due.Children.Add(warning);
        }
        due.Children.Add(DialogParts.Caption(
            task.IsOverdue
                ? Loc.Format("Str_TeamView_OverdueFormat", task.DueDisplay)
                : Loc.Format("Str_TeamView_DueFormat", task.DueDisplay),
            task.IsOverdue ? "AppRed" : "AppSubtext0"));

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { OneLine(DialogParts.Text(task.Name)), due } };
        if (string.IsNullOrWhiteSpace(task.AsanaGid))
        {
            text.Margin = new Thickness(0, 4, 0, 4);
            return text;
        }

        var open = DialogParts.IconButton(SymbolRegular.Open20, Loc.Get("Str_TeamView_OpenInAsana"));
        System.Windows.Automation.AutomationProperties.SetName(open, Loc.Format("Str_TeamView_OpenInAsanaNamedFormat", task.Name));
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(task.AsanaUrl) { UseShellExecute = true }); }
            catch { }
        };
        var row = DialogParts.WithTrailing(text, open);
        row.Margin = new Thickness(0, 4, 0, 4);
        return row;
    }

    private static TextBlock OneLine(TextBlock text)
    {
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.ToolTip = text.Text;
        return text;
    }
}
