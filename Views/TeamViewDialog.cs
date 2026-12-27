using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;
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
        var dialog = new AppDialog("Team", owner, AppDialog.WideWidth) { Subtitle = projectName };

        var status = dialog.Add(DialogParts.Caption(""));
        var members = new WrapPanel();
        dialog.Fill(DialogParts.Scroll(members), 640);
        dialog.AllowResize(560, 400);

        var syncButton = dialog.AddAction("Sync now", DialogAction.Secondary);
        dialog.AddCancel("Close");

        void ShowTasks()
        {
            var (cards, lastSync) = teamTaskParser.Parse(teamTasksFilePath);
            members.Children.Clear();
            foreach (var card in cards) members.Children.Add(BuildMemberCard(card));

            status.Text = cards.Count > 0 ? $"Last synced: {lastSync ?? "-"}"
                : System.IO.File.Exists(teamTasksFilePath) ? $"No open tasks. Last synced: {lastSync ?? "-"}"
                : "Not synced yet. Select Sync now to get the tasks from Asana.";
        }

        async Task RunSyncAsync()
        {
            syncButton.IsEnabled = false;
            syncButton.Content = "Syncing...";
            dialog.ShowError("");
            status.Text = "Syncing...";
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
                dialog.ShowError($"The team tasks weren’t synced. {ex.Message}");
            }
            finally
            {
                syncButton.IsEnabled = true;
                syncButton.Content = "Sync now";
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
        foreach (var group in member.Tasks.GroupBy(t => string.IsNullOrWhiteSpace(t.ProjectTag) ? "(no project)" : t.ProjectTag))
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
            task.IsOverdue ? $"Overdue: {task.DueDisplay}" : $"Due: {task.DueDisplay}",
            task.IsOverdue ? "AppRed" : "AppSubtext0"));

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { OneLine(DialogParts.Text(task.Name)), due } };
        if (string.IsNullOrWhiteSpace(task.AsanaGid))
        {
            text.Margin = new Thickness(0, 4, 0, 4);
            return text;
        }

        var open = DialogParts.IconButton(SymbolRegular.Open20, "Open in Asana");
        System.Windows.Automation.AutomationProperties.SetName(open, $"Open {task.Name} in Asana");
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
