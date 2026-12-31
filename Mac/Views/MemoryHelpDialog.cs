using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using static Curia.Mac.Views.MemoryDialogParts;

namespace Curia.Mac.Views;

/// <summary>
/// Illustrated diagram guide explaining how Curia Memory connects project records,
/// Claude Code, and GitHub Copilot.
/// </summary>
public static class MemoryHelpDialog
{
    public static Task Show(Window? owner)
    {
        var dialog = new AppDialog(Loc.Get("Str_Memory_HelpTitle"), owner, 780)
        {
            Subtitle = Loc.Get("Str_Memory_HelpSubtitle"),
        };

        var root = new StackPanel { Margin = new Thickness(0, 4, 16, 8) };

        // ===== 1. Visual Architecture Diagram =====
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_HelpDiagramTitle"), topMargin: 0));
        root.Children.Add(BuildArchitectureDiagram());

        // ===== 2. 4-Step Handoff Cycle =====
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_HelpFlowTitle"), topMargin: 20));
        root.Children.Add(BuildFourStepFlow());

        // ===== 3. What each tab is for =====
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_HelpTabsTitle"), topMargin: 20));
        root.Children.Add(BuildTabCards());

        // ===== 4. Connection modes =====
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_HelpModesTitle"), topMargin: 20));
        root.Children.Add(BuildConnectionModes());

        // ===== 5. Quick tips =====
        root.Children.Add(BuildTipBox());

        var scroll = new ScrollViewer
        {
            Content = root,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Focusable = false,
        };

        dialog.Fill(scroll, 620);
        dialog.AllowResize(640, 480);
        var closeBtn = dialog.AddCancel(Loc.Get("Str_Common_Close"));
        dialog.Opened += (_, _) => closeBtn.Focus();
        return dialog.ShowModalAsync();
    }

    private static Control BuildArchitectureDiagram()
    {
        var frame = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            BorderThickness = new Thickness(1),
        };
        Ref(frame, Bg, "AppSurface0");
        Ref(frame, Line, "AppBorderSubtle");

        var stack = new StackPanel();

        // Row 1: Claude Code & GitHub Copilot
        var clientsGrid = new Grid();
        clientsGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        clientsGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(16)));
        clientsGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));

        var claudeCard = DiagramNodeCard("Claude Code", Loc.Get("Str_Memory_HelpClaudeSub"), Symbol.Code, "AppSurface1", "AppBorderSubtle");
        Grid.SetColumn(claudeCard, 0);
        clientsGrid.Children.Add(claudeCard);

        var copilotCard = DiagramNodeCard("GitHub Copilot", Loc.Get("Str_Memory_HelpCopilotSub"), Symbol.Bot, "AppSurface1", "AppBorderSubtle");
        Grid.SetColumn(copilotCard, 2);
        clientsGrid.Children.Add(copilotCard);
        stack.Children.Add(clientsGrid);

        // Row 2: Bidirectional arrows + clear labels between Clients and Curia Hub
        var arrowGrid = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        arrowGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        arrowGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        arrowGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));

        var leftArrows = VerticalBidirectionalArrows();
        Grid.SetColumn(leftArrows, 0);
        arrowGrid.Children.Add(leftArrows);

        var flowLabels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        flowLabels.Children.Add(FlowBadgeRow(Symbol.ArrowDown, Loc.Get("Str_Memory_HelpArrowOutLabel"), "AppBlue", "SoftBlueBg"));
        var inBadge = FlowBadgeRow(Symbol.ArrowUp, Loc.Get("Str_Memory_HelpArrowInLabel"), "AppGreen", "SoftGreenBg");
        inBadge.Margin = new Thickness(0, 4, 0, 0);
        flowLabels.Children.Add(inBadge);
        Grid.SetColumn(flowLabels, 1);
        arrowGrid.Children.Add(flowLabels);

        var rightArrows = VerticalBidirectionalArrows();
        Grid.SetColumn(rightArrows, 2);
        arrowGrid.Children.Add(rightArrows);
        stack.Children.Add(arrowGrid);

        // Row 3: Curia Memory Hub (center)
        var hub = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 12, 16, 12),
            BorderThickness = new Thickness(1.5),
        };
        Ref(hub, Bg, "SoftBlueBg");
        Ref(hub, Line, "AppBlue");

        var hubStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var hubTitleRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var hubIcon = new SymbolIcon { Symbol = Symbol.BrainCircuit, FontSize = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Ref(hubIcon, Fg, "AppBlue");
        hubTitleRow.Children.Add(hubIcon);
        var hubTitle = new TextBlock { Text = Loc.Get("Str_Memory_HelpHubTitle"), FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Ref(hubTitle, Fg, "AppText");
        hubTitleRow.Children.Add(hubTitle);
        hubStack.Children.Add(hubTitleRow);

        var hubSub = new TextBlock
        {
            Text = Loc.Get("Str_Memory_HelpHubSub"),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        };
        Ref(hubSub, Fg, "AppSubtext0");
        hubStack.Children.Add(hubSub);
        hub.Child = hubStack;
        stack.Children.Add(hub);

        // Row 4: Branching connector down to 3 source-of-truth boxes
        stack.Children.Add(BranchConnector());

        // Row 5: 3 Source-of-truth boxes
        var sourcesGrid = new Grid();
        sourcesGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        sourcesGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(12)));
        sourcesGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        sourcesGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(12)));
        sourcesGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));

        var s1 = SourceBox(Loc.Get("Str_Memory_HelpSource1Title"), Loc.Get("Str_Memory_HelpSource1Sub"), Symbol.CheckmarkCircle);
        Grid.SetColumn(s1, 0);
        sourcesGrid.Children.Add(s1);

        var s2 = SourceBox(Loc.Get("Str_Memory_HelpSource2Title"), Loc.Get("Str_Memory_HelpSource2Sub"), Symbol.DocumentText);
        Grid.SetColumn(s2, 2);
        sourcesGrid.Children.Add(s2);

        var s3 = SourceBox(Loc.Get("Str_Memory_HelpSource3Title"), Loc.Get("Str_Memory_HelpSource3Sub"), Symbol.BookOpen);
        Grid.SetColumn(s3, 4);
        sourcesGrid.Children.Add(s3);
        stack.Children.Add(sourcesGrid);

        frame.Child = stack;
        return frame;
    }

    private static Border DiagramNodeCard(string title, string subtitle, Symbol symbol, string bgKey, string borderKey)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            BorderThickness = new Thickness(1),
        };
        Ref(border, Bg, bgKey);
        Ref(border, Line, borderKey);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var icon = new SymbolIcon { Symbol = symbol, FontSize = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Ref(icon, Fg, "AppText");
        row.Children.Add(icon);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.SemiBold };
        Ref(t, Fg, "AppText");
        var s = new TextBlock { Text = subtitle, FontSize = 12 };
        Ref(s, Fg, "AppSubtext0");
        textStack.Children.Add(t);
        textStack.Children.Add(s);
        row.Children.Add(textStack);

        border.Child = row;
        return border;
    }

    private static Control VerticalBidirectionalArrows()
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var down = new SymbolIcon { Symbol = Symbol.ArrowDown, FontSize = 16, Margin = new Thickness(0, 0, 4, 0) };
        Ref(down, Fg, "AppBlue");
        var up = new SymbolIcon { Symbol = Symbol.ArrowUp, FontSize = 16 };
        Ref(up, Fg, "AppGreen");
        panel.Children.Add(down);
        panel.Children.Add(up);
        return panel;
    }

    private static Border FlowBadgeRow(Symbol symbol, string text, string fgKey, string bgKey)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 10, 3),
        };
        Ref(border, Bg, bgKey);

        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new SymbolIcon { Symbol = symbol, FontSize = 13, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        Ref(icon, Fg, fgKey);
        var tb = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Ref(tb, Fg, "AppText");
        sp.Children.Add(icon);
        sp.Children.Add(tb);
        border.Child = sp;
        return border;
    }

    private static Control BranchConnector()
    {
        var grid = new Grid { Height = 22, Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(12)));
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(12)));
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));

        // Top stem from hub center
        var topStem = new Rectangle { Width = 1.5, Height = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        Ref(topStem, Fill, "AppBorderSubtle");
        Grid.SetColumn(topStem, 2);
        grid.Children.Add(topStem);

        // Horizontal bar spanning centers of col 0..4
        var hBar = new Border { Height = 1.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0) };
        Ref(hBar, Bg, "AppBorderSubtle");
        Grid.SetColumn(hBar, 0);
        Grid.SetColumnSpan(hBar, 5);
        // Inset by ~1/6 on each side to align roughly with card centers
        var barWrapper = new Grid();
        barWrapper.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        barWrapper.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(4, GridUnitType.Star)));
        barWrapper.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        Grid.SetColumn(hBar, 1);
        barWrapper.Children.Add(hBar);
        Grid.SetColumn(barWrapper, 0);
        Grid.SetColumnSpan(barWrapper, 5);
        grid.Children.Add(barWrapper);

        // 3 bottom stems
        foreach (var col in new[] { 0, 2, 4 })
        {
            var stem = new Rectangle { Width = 1.5, Height = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            Ref(stem, Fill, "AppBorderSubtle");
            Grid.SetColumn(stem, col);
            grid.Children.Add(stem);
        }

        return grid;
    }

    private static Border SourceBox(string title, string sub, Symbol symbol)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            BorderThickness = new Thickness(1),
        };
        Ref(border, Bg, "AppSurface1");
        Ref(border, Line, "AppBorderSubtle");

        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var icon = new SymbolIcon { Symbol = symbol, FontSize = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        Ref(icon, Fg, "AppSubtext0");
        titleRow.Children.Add(icon);
        var t = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Ref(t, Fg, "AppText");
        titleRow.Children.Add(t);
        sp.Children.Add(titleRow);

        var s = new TextBlock
        {
            Text = sub,
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        };
        Ref(s, Fg, "AppSubtext0");
        sp.Children.Add(s);

        border.Child = sp;
        return border;
    }

    private static Control BuildFourStepFlow()
    {
        var grid = new Grid();
        for (int i = 0; i < 7; i++)
        {
            grid.ColumnDefinitions.Add(i % 2 == 0
                ? new ColumnDefinition(new GridLength(1, GridUnitType.Star))
                : new ColumnDefinition(new GridLength(22)));
        }

        var steps = new[]
        {
            (Loc.Get("Str_Memory_HelpStep1Title"), Loc.Get("Str_Memory_HelpStep1Desc"), "AppBlue"),
            (Loc.Get("Str_Memory_HelpStep2Title"), Loc.Get("Str_Memory_HelpStep2Desc"), "AppSubtext0"),
            (Loc.Get("Str_Memory_HelpStep3Title"), Loc.Get("Str_Memory_HelpStep3Desc"), "AppYellow"),
            (Loc.Get("Str_Memory_HelpStep4Title"), Loc.Get("Str_Memory_HelpStep4Desc"), "AppGreen"),
        };

        for (int i = 0; i < steps.Length; i++)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10),
                BorderThickness = new Thickness(1),
            };
            Ref(card, Bg, "AppSurface0");
            Ref(card, Line, "AppBorderSubtle");

            var sp = new StackPanel();
            var accentBar = new Border { Height = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 8) };
            Ref(accentBar, Bg, steps[i].Item3);
            sp.Children.Add(accentBar);

            var title = new TextBlock { Text = steps[i].Item1, FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            Ref(title, Fg, "AppText");
            sp.Children.Add(title);

            var desc = new TextBlock { Text = steps[i].Item2, FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            Ref(desc, Fg, "AppSubtext0");
            sp.Children.Add(desc);

            card.Child = sp;
            Grid.SetColumn(card, i * 2);
            grid.Children.Add(card);

            if (i < steps.Length - 1)
            {
                var arrow = new SymbolIcon
                {
                    Symbol = Symbol.ArrowRight,
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Ref(arrow, Fg, "AppSubtext0");
                Grid.SetColumn(arrow, i * 2 + 1);
                grid.Children.Add(arrow);
            }
        }

        return grid;
    }

    private static Control BuildTabCards()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(12)));
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(12)));
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));

        var tabs = new[]
        {
            (Loc.Get("Str_Memory_SharingTab"), Loc.Get("Str_Memory_HelpTab2Desc"), Symbol.Share),
            (Loc.Get("Str_Memory_Review"), Loc.Get("Str_Memory_HelpTab3Desc"), Symbol.CheckboxChecked),
            (Loc.Get("Str_Memory_HistoryTab"), Loc.Get("Str_Memory_HelpTab4Desc"), Symbol.History),
            (Loc.Get("Str_Memory_RecordsTab"), Loc.Get("Str_Memory_HelpTab1Desc"), Symbol.FolderOpen),
        };

        for (int i = 0; i < tabs.Length; i++)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                BorderThickness = new Thickness(1),
            };
            Ref(card, Bg, "AppSurface0");
            Ref(card, Line, "AppBorderSubtle");

            var sp = new StackPanel();
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var icon = new SymbolIcon { Symbol = tabs[i].Item3, FontSize = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            Ref(icon, Fg, "AppBlue");
            header.Children.Add(icon);

            var t = new TextBlock { Text = tabs[i].Item1, FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Ref(t, Fg, "AppText");
            header.Children.Add(t);
            sp.Children.Add(header);

            var d = new TextBlock { Text = tabs[i].Item2, FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
            Ref(d, Fg, "AppSubtext0");
            sp.Children.Add(d);

            card.Child = sp;
            Grid.SetColumn(card, i * 2);
            grid.Children.Add(card);
        }

        return grid;
    }

    private static Control BuildConnectionModes()
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            BorderThickness = new Thickness(1),
        };
        Ref(card, Bg, "AppSurface0");
        Ref(card, Line, "AppBorderSubtle");

        var sp = new StackPanel();
        sp.Children.Add(ModeRow("AppOverlay0", Loc.Get("Str_Common_Off"), Loc.Get("Str_Memory_HelpModeOffDesc"), isFirst: true));
        sp.Children.Add(ModeRow("AppBlue", Loc.Get("Str_Memory_ReadOnly"), Loc.Get("Str_Memory_HelpModeReadOnlyDesc"), isFirst: false));
        sp.Children.Add(ModeRow("AppGreen", Loc.Get("Str_Memory_TwoWay"), Loc.Get("Str_Memory_HelpModeTwoWayDesc"), isFirst: false));
        card.Child = sp;
        return card;
    }

    private static Control ModeRow(string dotBrushKey, string label, string description, bool isFirst)
    {
        var grid = new Grid { Margin = new Thickness(0, isFirst ? 0 : 8, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(130)));
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 8, 0) };
        var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Ref(dot, Fill, dotBrushKey);
        left.Children.Add(dot);

        var lbl = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Ref(lbl, Fg, "AppText");
        left.Children.Add(lbl);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var desc = new TextBlock { Text = description, FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
        Ref(desc, Fg, "AppSubtext0");
        Grid.SetColumn(desc, 1);
        grid.Children.Add(desc);

        return grid;
    }

    private static Control BuildTipBox()
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 16, 0, 0),
        };
        Ref(card, Bg, "SoftBlueBg");

        var sp = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        var icon = new SymbolIcon { Symbol = Symbol.Lightbulb, FontSize = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        Ref(icon, Fg, "AppBlue");
        titleRow.Children.Add(icon);
        var title = new TextBlock { Text = Loc.Get("Str_Memory_HelpTipTitle"), FontSize = 13, FontWeight = FontWeight.SemiBold };
        Ref(title, Fg, "AppText");
        titleRow.Children.Add(title);
        sp.Children.Add(titleRow);

        var body = new TextBlock { Text = Loc.Get("Str_Memory_HelpTipBody"), FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
        Ref(body, Fg, "AppText");
        sp.Children.Add(body);

        card.Child = sp;
        return card;
    }

    private static TextBlock SectionHeading(string text, double topMargin)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, topMargin, 0, 8),
        };
        Ref(tb, Fg, "AppText");
        return tb;
    }
}
