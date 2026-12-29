using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Curia.Helpers;
using Curia.Views.Controls;

namespace Curia.Views;

/// <summary>Agent Hub の「?」から開く、ツールごとのスキルの置き場所の表。</summary>
public static class AgentHubHelpDialog
{
    // A cell that is only a path (no prose) is shown in the monospace face.
    private static readonly Regex PathLike = new(@"^[~.\w/-]+$", RegexOptions.CultureInvariant);

    public static void Show(Window? owner)
    {
        var dialog = new AppDialog(Loc.Get("Str_AgentHub_Help"), owner, 780)
        {
            Subtitle = Loc.Get("Str_AgentHub_HelpSubtitle"),
        };

        var root = new StackPanel { Margin = new Thickness(0, 4, 16, 8) };
        root.Children.Add(BuildTable());
        root.Children.Add(BuildNotes());

        dialog.Fill(DialogParts.Scroll(root), 520);
        dialog.AllowResize(640, 360);
        var closeBtn = dialog.AddCancel(Loc.Get("Str_Common_Close"));
        dialog.Loaded += (_, _) => closeBtn.Focus();
        dialog.ShowDialog();
    }

    private static Grid BuildTable()
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        for (var c = 0; c < 4; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c == 0 ? 0.6 : 1, GridUnitType.Star) });

        void AddRow(string[] cells, bool header)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < cells.Length; c++)
            {
                var cell = header ? DialogParts.Caption(cells[c]) : DialogParts.Text(cells[c]);
                if (!header && PathLike.IsMatch(cells[c])) cell.FontFamily = DialogParts.Mono;
                cell.Margin = new Thickness(c == 0 ? 0 : 12, 8, 8, 8);
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }

            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var line = DialogParts.Divider();
            Grid.SetRow(line, row + 1);
            Grid.SetColumnSpan(line, 4);
            grid.Children.Add(line);
        }

        AddRow([Loc.Get("Str_AgentHub_HelpColTool"), Loc.Get("Str_AgentHub_HelpColProject"),
                Loc.Get("Str_AgentHub_HelpColGlobal"), Loc.Get("Str_AgentHub_HelpColAlso")], header: true);
        AddRow([Loc.Get("Str_AgentHub_CliClaude"), Loc.Get("Str_AgentHub_HelpClaudeProject"),
                Loc.Get("Str_AgentHub_HelpClaudeGlobal"), Loc.Get("Str_AgentHub_HelpNone")], header: false);
        AddRow([Loc.Get("Str_AgentHub_CliCodex"), Loc.Get("Str_AgentHub_HelpCodexProject"),
                Loc.Get("Str_AgentHub_HelpCodexGlobal"), Loc.Get("Str_AgentHub_HelpNone")], header: false);
        AddRow([Loc.Get("Str_AgentHub_CliCopilot"), Loc.Get("Str_AgentHub_HelpCopilotProject"),
                Loc.Get("Str_AgentHub_HelpCopilotGlobal"), Loc.Get("Str_AgentHub_HelpCopilotAlso")], header: false);
        AddRow([Loc.Get("Str_AgentHub_CliAntigravity"), Loc.Get("Str_AgentHub_HelpAntigravityProject"),
                Loc.Get("Str_AgentHub_HelpAntigravityGlobal"), Loc.Get("Str_AgentHub_HelpAntigravityAlso")], header: false);
        return grid;
    }

    private static StackPanel BuildNotes()
    {
        var list = new StackPanel();
        foreach (var key in new[] { "Str_AgentHub_HelpNote1", "Str_AgentHub_HelpNote2", "Str_AgentHub_HelpNote3" })
        {
            var note = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            note.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            note.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var bullet = DialogParts.Caption("\u2022", "AppSubtext0");
            bullet.Margin = new Thickness(0, 0, 8, 0);
            bullet.VerticalAlignment = VerticalAlignment.Top;
            var text = DialogParts.Text(Loc.Get(key));
            Grid.SetColumn(text, 1);
            note.Children.Add(bullet);
            note.Children.Add(text);
            list.Children.Add(note);
        }
        return list;
    }
}
