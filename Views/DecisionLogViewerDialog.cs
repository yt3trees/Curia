using System.Windows;
using System.Windows.Controls;
using Curia.Helpers;
using Curia.Models;
using Curia.Views.Controls;

namespace Curia.Views;

internal static class DecisionLogViewerDialog
{
    public static void ShowDialog(Window owner, string titleSuffix, List<DecisionLogItem> entries, Action<string> onOpenInEditor)
    {
        var dialog = new AppDialog(Loc.Get("Str_DecisionLog_Title"), owner, AppDialog.WideWidth) { Subtitle = titleSuffix };

        var filterBox = DialogParts.Named(
            DialogParts.Styled(new Wpf.Ui.Controls.TextBox { PlaceholderText = Loc.Get("Str_DecisionLog_FilterPlaceholder"), Width = 240 }, "InputUiTextBox"),
            Loc.Get("Str_DecisionLog_FilterPlaceholder"));
        var summary = DialogParts.Caption("");
        summary.VerticalAlignment = VerticalAlignment.Center;
        if (entries.Count > 0) dialog.Add(DialogParts.WithTrailing(summary, filterBox));
        else dialog.Add(DialogParts.Text(Loc.Get("Str_DecisionLog_Empty"), "AppSubtext0"));

        var cards = new List<(Border Element, DecisionLogItem Item)>();
        var list = new StackPanel();
        foreach (var entry in entries)
        {
            var card = BuildCard(entry, () =>
            {
                onOpenInEditor(entry.FilePath);
                dialog.Close();
            });
            list.Children.Add(card);
            cards.Add((card, entry));
        }

        void ApplyFilter()
        {
            var query = filterBox.Text?.Trim() ?? "";
            var shown = 0;
            foreach (var (element, item) in cards)
            {
                var match = query.Length == 0
                    || new[] { item.Title, item.Status, item.Trigger, item.ChosenSummary, item.WhySummary, item.Date }
                        .Any(text => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);
                element.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                if (match) shown++;
            }
            summary.Text = query.Length == 0
                ? Loc.Format(entries.Count == 1 ? "Str_DecisionLog_SummaryOneFormat" : "Str_DecisionLog_SummaryManyFormat", entries.Count)
                : Loc.Format("Str_DecisionLog_SummaryMatchFormat", shown, entries.Count);
        }
        filterBox.TextChanged += (_, _) => ApplyFilter();
        ApplyFilter();

        dialog.Fill(DialogParts.Scroll(list), 560);
        dialog.AllowResize(600, 400);
        dialog.AddCancel(Loc.Get("Str_Common_Close"));
        dialog.ShowDialog();
    }

    private static Border BuildCard(DecisionLogItem entry, Action open)
    {
        var date = DialogParts.Caption(entry.Date.Replace('-', '/'));
        date.VerticalAlignment = VerticalAlignment.Center;
        var meta = DialogParts.Row(date);
        foreach (var label in new[] { entry.Status, entry.Trigger })
        {
            if (string.IsNullOrWhiteSpace(label)) continue;
            var badge = DialogParts.Badge(label);
            badge.Margin = new Thickness(8, 0, 0, 0);
            meta.Children.Add(badge);
        }

        var title = string.IsNullOrEmpty(entry.Title) ? Loc.Get("Str_DecisionLog_Untitled") : entry.Title;
        var heading = DialogParts.Heading(title);
        heading.Margin = new Thickness(0, 8, 0, 0);
        var body = new StackPanel { Children = { meta, heading } };
        if (!string.IsNullOrWhiteSpace(entry.ChosenSummary))
        {
            var chosen = DialogParts.Text(Loc.Format("Str_DecisionLog_ChosenFormat", entry.ChosenSummary));
            chosen.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(chosen);
        }
        if (!string.IsNullOrWhiteSpace(entry.WhySummary))
        {
            var why = DialogParts.Text(Loc.Format("Str_DecisionLog_WhyFormat", entry.WhySummary), "AppSubtext0");
            why.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(why);
        }

        var openButton = DialogParts.Named(
            DialogParts.Button(Loc.Get("Str_DecisionLog_OpenInEditor")),
            Loc.Format("Str_DecisionLog_OpenInEditorNamedFormat", title));
        openButton.VerticalAlignment = VerticalAlignment.Top;
        openButton.Click += (_, _) => open();
        var row = DialogParts.WithTrailing(body, openButton);
        openButton.Margin = new Thickness(16, 0, 0, 0);

        var card = DialogParts.Panel(row, padding: 16);
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;
    }
}
