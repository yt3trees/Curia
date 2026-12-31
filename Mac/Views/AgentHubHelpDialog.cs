using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Curia.Helpers;
using Curia.Mac.Views.Controls;

namespace Curia.Mac.Views;

/// <summary>Agent Hub の「?」から開く、ツールごとのスキルの置き場所の表。</summary>
public static class AgentHubHelpDialog
{
    // 説明文のない、パスだけのマスは等幅で出す
    private static readonly Regex PathLike = new(@"^[~.\w/-]+$", RegexOptions.CultureInvariant);

    public static Task Show(Window? owner)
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
        var closeButton = dialog.AddCancel(Loc.Get("Str_Common_Close"));
        dialog.Opened += (_, _) => closeButton.Focus();
        return dialog.ShowModalAsync();
    }

    private static Grid BuildTable()
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 16), ColumnDefinitions = new ColumnDefinitions("0.6*,*,*,*") };

        void AddRow(string[] cells, bool header)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var c = 0; c < cells.Length; c++)
            {
                var cell = header ? DialogParts.Caption(cells[c]) : DialogParts.Text(cells[c]);
                if (!header && PathLike.IsMatch(cells[c])) cell.FontFamily = DialogParts.Mono;
                cell.Margin = new Thickness(c == 0 ? 0 : 12, 8, 8, 8);
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }

            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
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
            var note = new Grid { Margin = new Thickness(0, 0, 0, 8), ColumnDefinitions = new ColumnDefinitions("Auto,*") };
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
