using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Curia.Helpers;
using Curia.Views.Controls;
using Wpf.Ui.Controls;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Rectangle = System.Windows.Shapes.Rectangle;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Curia.Views;

/// <summary>
/// Illustrated diagram guide explaining how Curia Memory connects project records,
/// Claude Code, and GitHub Copilot.
/// </summary>
public static class MemoryHelpDialog
{
    public static void Show(Window? owner)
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
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };

        dialog.Fill(scroll, 620);
        dialog.AllowResize(640, 480);
        var closeBtn = dialog.AddCancel(Loc.Get("Str_Common_Close"));
        dialog.Loaded += (_, _) => closeBtn.Focus();
        dialog.ShowDialog();
    }

    private static UIElement BuildArchitectureDiagram()
    {
        var frame = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16),
            BorderThickness = new Thickness(1),
        };
        frame.SetResourceReference(Border.BackgroundProperty, "AppSurface0");
        frame.SetResourceReference(Border.BorderBrushProperty, "AppBorderSubtle");

        var stack = new StackPanel();

        // Row 1: Claude Code & GitHub Copilot
        var clientsGrid = new Grid();
        clientsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        clientsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        clientsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var claudeCard = DiagramNodeCard("Claude Code", Loc.Get("Str_Memory_HelpClaudeSub"), SymbolRegular.Code20, "AppSurface1", "AppBorderSubtle");
        Grid.SetColumn(claudeCard, 0);
        clientsGrid.Children.Add(claudeCard);

        var copilotCard = DiagramNodeCard("GitHub Copilot", Loc.Get("Str_Memory_HelpCopilotSub"), SymbolRegular.Bot20, "AppSurface1", "AppBorderSubtle");
        Grid.SetColumn(copilotCard, 2);
        clientsGrid.Children.Add(copilotCard);
        stack.Children.Add(clientsGrid);

        // Row 2: Bidirectional arrows + clear labels between Clients and Curia Hub
        var arrowGrid = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        arrowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        arrowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        arrowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftArrows = VerticalBidirectionalArrows();
        Grid.SetColumn(leftArrows, 0);
        arrowGrid.Children.Add(leftArrows);

        var flowLabels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        flowLabels.Children.Add(FlowBadgeRow(SymbolRegular.ArrowDown16, Loc.Get("Str_Memory_HelpArrowOutLabel"), "AppBlue", "SoftBlueBg"));
        var inBadge = FlowBadgeRow(SymbolRegular.ArrowUp16, Loc.Get("Str_Memory_HelpArrowInLabel"), "AppGreen", "SoftGreenBg");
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
        hub.SetResourceReference(Border.BackgroundProperty, "SoftBlueBg");
        hub.SetResourceReference(Border.BorderBrushProperty, "AppBlue");

        var hubStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var hubTitleRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var hubIcon = new SymbolIcon { Symbol = SymbolRegular.BrainCircuit20, FontSize = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        hubIcon.SetResourceReference(IconElement.ForegroundProperty, "AppBlue");
        hubTitleRow.Children.Add(hubIcon);
        var hubTitle = new TextBlock { Text = Loc.Get("Str_Memory_HelpHubTitle"), FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        hubTitle.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        hubTitleRow.Children.Add(hubTitle);
        hubStack.Children.Add(hubTitleRow);

        var hubSub = new TextBlock
        {
            Text = Loc.Get("Str_Memory_HelpHubSub"),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        };
        hubSub.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
        hubStack.Children.Add(hubSub);
        hub.Child = hubStack;
        stack.Children.Add(hub);

        // Row 4: Branching connector down to 3 source-of-truth boxes
        stack.Children.Add(BranchConnector());

        // Row 5: 3 Source-of-truth boxes
        var sourcesGrid = new Grid();
        sourcesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourcesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        sourcesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sourcesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        sourcesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var s1 = SourceBox(Loc.Get("Str_Memory_HelpSource1Title"), Loc.Get("Str_Memory_HelpSource1Sub"), SymbolRegular.CheckmarkCircle20);
        Grid.SetColumn(s1, 0);
        sourcesGrid.Children.Add(s1);

        var s2 = SourceBox(Loc.Get("Str_Memory_HelpSource2Title"), Loc.Get("Str_Memory_HelpSource2Sub"), SymbolRegular.DocumentText20);
        Grid.SetColumn(s2, 2);
        sourcesGrid.Children.Add(s2);

        var s3 = SourceBox(Loc.Get("Str_Memory_HelpSource3Title"), Loc.Get("Str_Memory_HelpSource3Sub"), SymbolRegular.BookOpen20);
        Grid.SetColumn(s3, 4);
        sourcesGrid.Children.Add(s3);
        stack.Children.Add(sourcesGrid);

        frame.Child = stack;
        return frame;
    }

    private static Border DiagramNodeCard(string title, string subtitle, SymbolRegular symbol, string bgKey, string borderKey)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            BorderThickness = new Thickness(1),
        };
        border.SetResourceReference(Border.BackgroundProperty, bgKey);
        border.SetResourceReference(Border.BorderBrushProperty, borderKey);

        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var icon = new SymbolIcon { Symbol = symbol, FontSize = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(IconElement.ForegroundProperty, "AppText");
        row.Children.Add(icon);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var t = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        var s = new TextBlock { Text = subtitle, FontSize = 12 };
        s.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
        textStack.Children.Add(t);
        textStack.Children.Add(s);
        row.Children.Add(textStack);

        border.Child = row;
        return border;
    }

    private static UIElement VerticalBidirectionalArrows()
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var down = new SymbolIcon { Symbol = SymbolRegular.ArrowDown20, FontSize = 16, Margin = new Thickness(0, 0, 4, 0) };
        down.SetResourceReference(IconElement.ForegroundProperty, "AppBlue");
        var up = new SymbolIcon { Symbol = SymbolRegular.ArrowUp20, FontSize = 16 };
        up.SetResourceReference(IconElement.ForegroundProperty, "AppGreen");
        panel.Children.Add(down);
        panel.Children.Add(up);
        return panel;
    }

    private static Border FlowBadgeRow(SymbolRegular symbol, string text, string fgKey, string bgKey)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 10, 3),
        };
        border.SetResourceReference(Border.BackgroundProperty, bgKey);

        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new SymbolIcon { Symbol = symbol, FontSize = 13, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(IconElement.ForegroundProperty, fgKey);
        var tb = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        sp.Children.Add(icon);
        sp.Children.Add(tb);
        border.Child = sp;
        return border;
    }

    private static UIElement BranchConnector()
    {
        var grid = new Grid { Height = 22, Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Top stem from hub center
        var topStem = new Rectangle { Width = 1.5, Height = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        topStem.SetResourceReference(Shape.FillProperty, "AppBorderSubtle");
        Grid.SetColumn(topStem, 2);
        grid.Children.Add(topStem);

        // Horizontal bar spanning centers of col 0..4
        var hBar = new Border { Height = 1.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0) };
        hBar.SetResourceReference(Border.BackgroundProperty, "AppBorderSubtle");
        Grid.SetColumn(hBar, 0);
        Grid.SetColumnSpan(hBar, 5);
        // Inset by ~1/6 on each side to align roughly with card centers
        var barWrapper = new Grid();
        barWrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barWrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
        barWrapper.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(hBar, 1);
        barWrapper.Children.Add(hBar);
        Grid.SetColumn(barWrapper, 0);
        Grid.SetColumnSpan(barWrapper, 5);
        grid.Children.Add(barWrapper);

        // 3 bottom stems
        foreach (var col in new[] { 0, 2, 4 })
        {
            var stem = new Rectangle { Width = 1.5, Height = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
            stem.SetResourceReference(Shape.FillProperty, "AppBorderSubtle");
            Grid.SetColumn(stem, col);
            grid.Children.Add(stem);
        }

        return grid;
    }

    private static Border SourceBox(string title, string sub, SymbolRegular symbol)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            BorderThickness = new Thickness(1),
        };
        border.SetResourceReference(Border.BackgroundProperty, "AppSurface1");
        border.SetResourceReference(Border.BorderBrushProperty, "AppBorderSubtle");

        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var icon = new SymbolIcon { Symbol = symbol, FontSize = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(IconElement.ForegroundProperty, "AppSubtext0");
        titleRow.Children.Add(icon);
        var t = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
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
        s.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
        sp.Children.Add(s);

        border.Child = sp;
        return border;
    }

    private static UIElement BuildFourStepFlow()
    {
        var grid = new Grid();
        for (int i = 0; i < 7; i++)
        {
            grid.ColumnDefinitions.Add(i % 2 == 0
                ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
                : new ColumnDefinition { Width = new GridLength(22) });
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
            card.SetResourceReference(Border.BackgroundProperty, "AppSurface0");
            card.SetResourceReference(Border.BorderBrushProperty, "AppBorderSubtle");

            var sp = new StackPanel();
            var accentBar = new Border { Height = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 8) };
            accentBar.SetResourceReference(Border.BackgroundProperty, steps[i].Item3);
            sp.Children.Add(accentBar);

            var title = new TextBlock { Text = steps[i].Item1, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            title.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
            sp.Children.Add(title);

            var desc = new TextBlock { Text = steps[i].Item2, FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
            sp.Children.Add(desc);

            card.Child = sp;
            Grid.SetColumn(card, i * 2);
            grid.Children.Add(card);

            if (i < steps.Length - 1)
            {
                var arrow = new SymbolIcon
                {
                    Symbol = SymbolRegular.ArrowRight16,
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                arrow.SetResourceReference(IconElement.ForegroundProperty, "AppSubtext0");
                Grid.SetColumn(arrow, i * 2 + 1);
                grid.Children.Add(arrow);
            }
        }

        return grid;
    }

    private static UIElement BuildTabCards()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var tabs = new[]
        {
            (Loc.Get("Str_Memory_SharingTab"), Loc.Get("Str_Memory_HelpTab2Desc"), SymbolRegular.Share20),
            (Loc.Get("Str_Memory_Review"), Loc.Get("Str_Memory_HelpTab3Desc"), SymbolRegular.CheckmarkSquare20),
            (Loc.Get("Str_Memory_HistoryTab"), Loc.Get("Str_Memory_HelpTab4Desc"), SymbolRegular.History20),
            (Loc.Get("Str_Memory_RecordsTab"), Loc.Get("Str_Memory_HelpTab1Desc"), SymbolRegular.FolderOpen20),
        };

        for (int i = 0; i < tabs.Length; i++)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                BorderThickness = new Thickness(1),
            };
            card.SetResourceReference(Border.BackgroundProperty, "AppSurface0");
            card.SetResourceReference(Border.BorderBrushProperty, "AppBorderSubtle");

            var sp = new StackPanel();
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var icon = new SymbolIcon { Symbol = tabs[i].Item3, FontSize = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(IconElement.ForegroundProperty, "AppBlue");
            header.Children.Add(icon);

            var t = new TextBlock { Text = tabs[i].Item1, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
            header.Children.Add(t);
            sp.Children.Add(header);

            var d = new TextBlock { Text = tabs[i].Item2, FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
            d.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
            sp.Children.Add(d);

            card.Child = sp;
            Grid.SetColumn(card, i * 2);
            grid.Children.Add(card);
        }

        return grid;
    }

    private static UIElement BuildConnectionModes()
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            BorderThickness = new Thickness(1),
        };
        card.SetResourceReference(Border.BackgroundProperty, "AppSurface0");
        card.SetResourceReference(Border.BorderBrushProperty, "AppBorderSubtle");

        var sp = new StackPanel();
        sp.Children.Add(ModeRow("AppOverlay0", Loc.Get("Str_Common_Off"), Loc.Get("Str_Memory_HelpModeOffDesc"), isFirst: true));
        sp.Children.Add(ModeRow("AppBlue", Loc.Get("Str_Memory_ReadOnly"), Loc.Get("Str_Memory_HelpModeReadOnlyDesc"), isFirst: false));
        sp.Children.Add(ModeRow("AppGreen", Loc.Get("Str_Memory_TwoWay"), Loc.Get("Str_Memory_HelpModeTwoWayDesc"), isFirst: false));
        card.Child = sp;
        return card;
    }

    private static UIElement ModeRow(string dotBrushKey, string label, string description, bool isFirst)
    {
        var grid = new Grid { Margin = new Thickness(0, isFirst ? 0 : 8, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 8, 0) };
        var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, dotBrushKey);
        left.Children.Add(dot);

        var lbl = new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        left.Children.Add(lbl);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var desc = new TextBlock { Text = description, FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
        desc.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
        Grid.SetColumn(desc, 1);
        grid.Children.Add(desc);

        return grid;
    }

    private static UIElement BuildTipBox()
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 16, 0, 0),
        };
        card.SetResourceReference(Border.BackgroundProperty, "SoftBlueBg");

        var sp = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        var icon = new SymbolIcon { Symbol = SymbolRegular.Lightbulb20, FontSize = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(IconElement.ForegroundProperty, "AppBlue");
        titleRow.Children.Add(icon);
        var title = new TextBlock { Text = Loc.Get("Str_Memory_HelpTipTitle"), FontSize = 13, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        titleRow.Children.Add(title);
        sp.Children.Add(titleRow);

        var body = new TextBlock { Text = Loc.Get("Str_Memory_HelpTipBody"), FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
        body.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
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
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, topMargin, 0, 8),
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        return tb;
    }
}
