using System.Windows;
using System.Windows.Controls;
using Curia.Helpers;
using Curia.Services;
using Curia.Views.Controls;
using Wpf.Ui.Controls;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Curia.Views;

/// <summary>
/// Context-sensitive illustrated help dialogs for each item in the Memory "AI Sharing" tab.
/// </summary>
public static class MemorySharingHelpDialog
{
    public static void Show(Window? owner, MemoryFile item)
    {
        var (titleKey, subtitleKey, builder) = Resolve(item);
        ShowDialog(owner, titleKey, subtitleKey, builder);
    }

    public static void ShowRecord(Window? owner, MemoryFile item)
    {
        var (titleKey, subtitleKey, builder) = ResolveRecord(item);
        ShowDialog(owner, titleKey, subtitleKey, builder);
    }

    private static void ShowDialog(Window? owner, string titleKey, string subtitleKey, Action<StackPanel> builder)
    {
        var dialog = new AppDialog(Loc.Get(titleKey), owner, 760)
        {
            Subtitle = Loc.Get(subtitleKey),
        };

        var root = new StackPanel { Margin = new Thickness(0, 4, 16, 8) };
        builder(root);

        var scroll = new ScrollViewer
        {
            Content = root,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };

        dialog.Fill(scroll, 600);
        dialog.AllowResize(620, 460);
        var closeBtn = dialog.AddCancel(Loc.Get("Str_Common_Close"));
        dialog.Loaded += (_, _) => closeBtn.Focus();
        dialog.ShowDialog();
    }

    private static (string TitleKey, string SubtitleKey, Action<StackPanel> Builder) Resolve(MemoryFile item)
    {
        if (item.Kind == "Preview" && item.Name == "Claude Code + Copilot")
            return ("Str_Memory_ResumeHelpTitle", "Str_Memory_ResumeHelpSubtitle", BuildResumeHelp);

        if (item.Kind == "Preview" && item.Name == "Exclusions")
            return ("Str_Memory_ExclusionsHelpTitle", "Str_Memory_ExclusionsHelpSubtitle", BuildExclusionsHelp);

        if (item.Kind == "Setup")
            return ("Str_Memory_SetupHelpTitle", "Str_Memory_SetupHelpSubtitle", BuildSetupHelp);

        if (item.Kind == "Activity" && item.Name == "Check-ins")
            return ("Str_Memory_CheckinsHelpTitle", "Str_Memory_CheckinsHelpSubtitle", BuildCheckinsHelp);

        return ("Str_Memory_ActivityHelpTitle", "Str_Memory_ActivityHelpSubtitle", BuildActivityHelp);
    }

    private static (string TitleKey, string SubtitleKey, Action<StackPanel> Builder) ResolveRecord(MemoryFile item) =>
        item.Kind switch
        {
            "Index" => ("Str_Memory_RecIndexHelpTitle", "Str_Memory_RecIndexHelpSubtitle", BuildRecordIndexHelp),
            "Focus" => ("Str_Memory_RecFocusHelpTitle", "Str_Memory_RecFocusHelpSubtitle", BuildRecordFocusHelp),
            "Tasks" => ("Str_Memory_RecTasksHelpTitle", "Str_Memory_RecTasksHelpSubtitle", BuildRecordTasksHelp),
            "Daily" or "Memory" => ("Str_Memory_RecDailyHelpTitle", "Str_Memory_RecDailyHelpSubtitle", BuildRecordDailyHelp),
            "Decision" => ("Str_Memory_RecDecisionHelpTitle", "Str_Memory_RecDecisionHelpSubtitle", BuildRecordDecisionHelp),
            "History" => ("Str_Memory_RecHistoryHelpTitle", "Str_Memory_RecHistoryHelpSubtitle", BuildRecordHistoryHelp),
            _ => ("Str_Memory_RecCoreHelpTitle", "Str_Memory_RecCoreHelpSubtitle", BuildRecordCoreHelp),
        };

    // =========================================================================
    // Record Help 1: MEMORY.md (Index)
    // =========================================================================
    private static void BuildRecordIndexHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_RecIndexFlowTitle"), topMargin: 0));
        root.Children.Add(StepFlow([
            (Loc.Get("Str_Memory_RecIndexStep1Title"), Loc.Get("Str_Memory_RecIndexStep1Desc"), "AppBlue"),
            (Loc.Get("Str_Memory_RecIndexStep2Title"), Loc.Get("Str_Memory_RecIndexStep2Desc"), "AppYellow"),
            (Loc.Get("Str_Memory_RecIndexStep3Title"), Loc.Get("Str_Memory_RecIndexStep3Desc"), "AppGreen"),
        ]));

        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_RecIndexCompareTitle"), topMargin: 18));
        var compare = TwoColumnGrid();
        var generalCard = ComparisonCard(
            Loc.Get("Str_Memory_RecIndexGeneralTitle"),
            Loc.Get("Str_Memory_RecIndexGeneralBadge"),
            Loc.Get("Str_Memory_RecIndexGeneralBody"),
            "AppSurface1", "AppBorderSubtle", "AppOverlay0");
        Grid.SetColumn(generalCard, 0);
        compare.Children.Add(generalCard);

        var curiaCard = ComparisonCard(
            Loc.Get("Str_Memory_RecIndexCuriaTitle"),
            Loc.Get("Str_Memory_RecIndexCuriaBadge"),
            Loc.Get("Str_Memory_RecIndexCuriaBody"),
            "SoftBlueBg", "SoftBlueBorder", "AppBlue");
        Grid.SetColumn(curiaCard, 2);
        compare.Children.Add(curiaCard);
        root.Children.Add(compare);

        root.Children.Add(TipBox(Loc.Get("Str_Memory_RecIndexTipTitle"), Loc.Get("Str_Memory_RecIndexTipBody")));
    }

    // =========================================================================
    // Record Help 2: current_focus.md
    // =========================================================================
    private static void BuildRecordFocusHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_ResumeHelpCompareTitle"), topMargin: 0));
        var compare = TwoColumnGrid();
        var focusCard = ComparisonCard(
            Loc.Get("Str_Memory_ResumeHelpCurrentFocusTitle"),
            Loc.Get("Str_Memory_ResumeHelpCurrentFocusBadge"),
            Loc.Get("Str_Memory_ResumeHelpCurrentFocusBody"),
            "SoftBlueBg", "SoftBlueBorder", "AppBlue");
        Grid.SetColumn(focusCard, 0);
        compare.Children.Add(focusCard);

        var generatedCard = ComparisonCard(
            Loc.Get("Str_Memory_ResumeHelpGeneratedTitle"),
            Loc.Get("Str_Memory_ResumeHelpGeneratedBadge"),
            Loc.Get("Str_Memory_ResumeHelpGeneratedBody"),
            "AppSurface1", "AppBorderSubtle", "AppOverlay0");
        Grid.SetColumn(generatedCard, 2);
        compare.Children.Add(generatedCard);
        root.Children.Add(compare);

        root.Children.Add(TipBox(Loc.Get("Str_Memory_RecFocusTipTitle"), Loc.Get("Str_Memory_RecFocusTipBody")));
    }

    // =========================================================================
    // Record Help 3: tasks.md
    // =========================================================================
    private static void BuildRecordTasksHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_RecTasksFlowTitle"), topMargin: 0));
        root.Children.Add(StepFlow([
            (Loc.Get("Str_Memory_RecTasksStep1Title"), Loc.Get("Str_Memory_RecTasksStep1Desc"), "AppBlue"),
            (Loc.Get("Str_Memory_RecTasksStep2Title"), Loc.Get("Str_Memory_RecTasksStep2Desc"), "AppYellow"),
            (Loc.Get("Str_Memory_RecTasksStep3Title"), Loc.Get("Str_Memory_RecTasksStep3Desc"), "AppGreen"),
        ]));
        root.Children.Add(TipBox(Loc.Get("Str_Memory_RecTasksTipTitle"), Loc.Get("Str_Memory_RecTasksTipBody")));
    }

    // =========================================================================
    // Record Help 4: Daily & Memory (auto-generated journal / category notes)
    // =========================================================================
    private static void BuildRecordDailyHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_RecDailyFlowTitle"), topMargin: 0));
        var frame = DiagramFrame();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = NodeCard(
            Loc.Get("Str_Memory_RecDailySrcTitle"),
            Loc.Get("Str_Memory_RecDailySrcSub"),
            SymbolRegular.CheckmarkSquare20, "AppSurface1", "AppBorderSubtle", "AppBlue");
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var a1 = HorizontalArrow("AppBlue");
        Grid.SetColumn(a1, 1);
        grid.Children.Add(a1);

        var mid = NodeCard(
            Loc.Get("Str_Memory_RecDailyMidTitle"),
            Loc.Get("Str_Memory_RecDailyMidSub"),
            SymbolRegular.BrainCircuit20, "SoftBlueBg", "AppBlue", "AppBlue", isBoldBorder: true);
        Grid.SetColumn(mid, 2);
        grid.Children.Add(mid);

        var a2 = HorizontalArrow("AppGreen");
        Grid.SetColumn(a2, 3);
        grid.Children.Add(a2);

        var right = NodeCard(
            Loc.Get("Str_Memory_RecDailyOutTitle"),
            Loc.Get("Str_Memory_RecDailyOutSub"),
            SymbolRegular.BookOpen20, "AppSurface1", "AppBorderSubtle", "AppGreen");
        Grid.SetColumn(right, 4);
        grid.Children.Add(right);

        frame.Child = grid;
        root.Children.Add(frame);
        root.Children.Add(TipBox(Loc.Get("Str_Memory_RecDailyTipTitle"), Loc.Get("Str_Memory_RecDailyTipBody")));
    }

    // =========================================================================
    // Record Help 5: Decision logs
    // =========================================================================
    private static void BuildRecordDecisionHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_RecDecisionTitle"), topMargin: 0));
        var grid = TwoColumnGrid();
        var manual = InfoCard(
            Loc.Get("Str_Memory_RecDecisionManualTitle"),
            Loc.Get("Str_Memory_RecDecisionManualDesc"),
            SymbolRegular.DocumentText20, "AppBlue");
        Grid.SetColumn(manual, 0);
        grid.Children.Add(manual);

        var approved = InfoCard(
            Loc.Get("Str_Memory_RecDecisionApprovedTitle"),
            Loc.Get("Str_Memory_RecDecisionApprovedDesc"),
            SymbolRegular.CheckmarkCircle20, "AppGreen");
        Grid.SetColumn(approved, 2);
        grid.Children.Add(approved);
        root.Children.Add(grid);

        root.Children.Add(TipBox(Loc.Get("Str_Memory_RecDecisionTipTitle"), Loc.Get("Str_Memory_RecDecisionTipBody")));
    }

    // =========================================================================
    // Record Help 6: History
    // =========================================================================
    private static void BuildRecordHistoryHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_RecHistorySectionTitle"), topMargin: 0));
        root.Children.Add(InfoCard(
            Loc.Get("Str_Memory_RecHistoryCardTitle"),
            Loc.Get("Str_Memory_RecHistoryCardDesc"),
            SymbolRegular.History20, "AppBlue"));
        root.Children.Add(TipBox(Loc.Get("Str_Memory_RecHistoryTipTitle"), Loc.Get("Str_Memory_RecHistoryTipBody")));
    }

    // =========================================================================
    // Record Help 7: Core files (project_summary.md / open_issues.md)
    // =========================================================================
    private static void BuildRecordCoreHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_RecCoreSectionTitle"), topMargin: 0));
        var grid = TwoColumnGrid();
        var summary = InfoCard(
            Loc.Get("Str_Memory_RecCoreSummaryTitle"),
            Loc.Get("Str_Memory_RecCoreSummaryDesc"),
            SymbolRegular.DocumentText20, "AppBlue");
        Grid.SetColumn(summary, 0);
        grid.Children.Add(summary);

        var issues = InfoCard(
            Loc.Get("Str_Memory_RecCoreIssuesTitle"),
            Loc.Get("Str_Memory_RecCoreIssuesDesc"),
            SymbolRegular.Note20, "AppYellow");
        Grid.SetColumn(issues, 2);
        grid.Children.Add(issues);
        root.Children.Add(grid);

        root.Children.Add(TipBox(Loc.Get("Str_Memory_RecCoreTipTitle"), Loc.Get("Str_Memory_RecCoreTipBody")));
    }

    // =========================================================================
    // 1. Resume summary (focus.generated.md)
    // =========================================================================
    private static void BuildResumeHelp(StackPanel root)
    {
        // Diagram 1: How focus.generated.md is generated and separated from current_focus.md
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_ResumeHelpFlowTitle"), topMargin: 0));

        var frame = DiagramFrame();
        var flowGrid = new Grid();
        flowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        flowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        flowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        flowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        flowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        // Left: Sources
        var sources = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sources.Children.Add(NodeCard(
            Loc.Get("Str_Memory_ResumeHelpSrcTasksTitle"),
            Loc.Get("Str_Memory_ResumeHelpSrcTasksSub"),
            SymbolRegular.CheckmarkCircle20, "AppSurface1", "AppBorderSubtle", "AppBlue"));
        var handoffCard = NodeCard(
            Loc.Get("Str_Memory_ResumeHelpSrcHandoffsTitle"),
            Loc.Get("Str_Memory_ResumeHelpSrcHandoffsSub"),
            SymbolRegular.Chat20, "AppSurface1", "AppBorderSubtle", "AppGreen");
        handoffCard.Margin = new Thickness(0, 8, 0, 0);
        sources.Children.Add(handoffCard);
        Grid.SetColumn(sources, 0);
        flowGrid.Children.Add(sources);

        // Arrow 1
        var arrow1 = HorizontalArrow("AppBlue");
        Grid.SetColumn(arrow1, 1);
        flowGrid.Children.Add(arrow1);

        // Center: Curia auto-generator
        var center = NodeCard(
            Loc.Get("Str_Memory_ResumeHelpCuriaTitle"),
            Loc.Get("Str_Memory_ResumeHelpCuriaSub"),
            SymbolRegular.BrainCircuit20, "SoftBlueBg", "AppBlue", "AppBlue", isBoldBorder: true);
        center.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(center, 2);
        flowGrid.Children.Add(center);

        // Arrow 2
        var arrow2 = HorizontalArrow("AppBlue");
        Grid.SetColumn(arrow2, 3);
        flowGrid.Children.Add(arrow2);

        // Right: focus.generated.md -> AI clients
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(NodeCard(
            Loc.Get("Str_Memory_ResumeHelpOutTitle"),
            Loc.Get("Str_Memory_ResumeHelpOutSub"),
            SymbolRegular.DocumentText20, "SoftBlueBg", "SoftBlueBorder", "AppBlue"));
        var downArrow = new SymbolIcon
        {
            Symbol = SymbolRegular.ArrowDown16,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 4),
        };
        downArrow.SetResourceReference(IconElement.ForegroundProperty, "AppBlue");
        right.Children.Add(downArrow);
        right.Children.Add(NodeCard(
            Loc.Get("Str_Memory_ResumeHelpClientsTitle"),
            Loc.Get("Str_Memory_ResumeHelpClientsSub"),
            SymbolRegular.Bot20, "AppSurface1", "AppBorderSubtle", "AppText"));
        Grid.SetColumn(right, 4);
        flowGrid.Children.Add(right);

        frame.Child = flowGrid;
        root.Children.Add(frame);

        // Comparison: current_focus.md vs focus.generated.md
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_ResumeHelpCompareTitle"), topMargin: 18));
        var compareGrid = TwoColumnGrid();
        var focusCard = ComparisonCard(
            Loc.Get("Str_Memory_ResumeHelpCurrentFocusTitle"),
            Loc.Get("Str_Memory_ResumeHelpCurrentFocusBadge"),
            Loc.Get("Str_Memory_ResumeHelpCurrentFocusBody"),
            "AppSurface1", "AppBorderSubtle", "AppOverlay0");
        Grid.SetColumn(focusCard, 0);
        compareGrid.Children.Add(focusCard);

        var generatedCard = ComparisonCard(
            Loc.Get("Str_Memory_ResumeHelpGeneratedTitle"),
            Loc.Get("Str_Memory_ResumeHelpGeneratedBadge"),
            Loc.Get("Str_Memory_ResumeHelpGeneratedBody"),
            "SoftBlueBg", "SoftBlueBorder", "AppBlue");
        Grid.SetColumn(generatedCard, 2);
        compareGrid.Children.Add(generatedCard);
        root.Children.Add(compareGrid);

        // Diagram 2: How Claude Code & Copilot read it (3 steps)
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_ResumeHelpReadTitle"), topMargin: 18));
        root.Children.Add(StepFlow([
            (Loc.Get("Str_Memory_ResumeHelpStep1Title"), Loc.Get("Str_Memory_ResumeHelpStep1Desc"), "AppBlue"),
            (Loc.Get("Str_Memory_ResumeHelpStep2Title"), Loc.Get("Str_Memory_ResumeHelpStep2Desc"), "AppYellow"),
            (Loc.Get("Str_Memory_ResumeHelpStep3Title"), Loc.Get("Str_Memory_ResumeHelpStep3Desc"), "AppGreen"),
        ]));

        // Tip
        root.Children.Add(TipBox(Loc.Get("Str_Memory_ResumeHelpTipTitle"), Loc.Get("Str_Memory_ResumeHelpTipBody")));
    }

    // =========================================================================
    // 2. Exclusions (privacy policy)
    // =========================================================================
    private static void BuildExclusionsHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_ExclusionsHelpDiagramTitle"), topMargin: 0));

        var frame = DiagramFrame();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        // Left: Local data
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(NodeCard(
            Loc.Get("Str_Memory_ExclusionsHelpAllowedSrcTitle"),
            Loc.Get("Str_Memory_ExclusionsHelpAllowedSrcSub"),
            SymbolRegular.CheckmarkCircle20, "SoftGreenBg", "SoftGreenBorder", "AppGreen"));
        var blocked = NodeCard(
            Loc.Get("Str_Memory_ExclusionsHelpBlockedSrcTitle"),
            Loc.Get("Str_Memory_ExclusionsHelpBlockedSrcSub"),
            SymbolRegular.DismissCircle20, "SoftRedBg", "SoftRedBorder", "AppRed");
        blocked.Margin = new Thickness(0, 8, 0, 0);
        left.Children.Add(blocked);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        // Arrow 1
        var arrow1 = HorizontalArrow("AppSubtext0");
        Grid.SetColumn(arrow1, 1);
        grid.Children.Add(arrow1);

        // Center: Privacy filter
        var filter = NodeCard(
            Loc.Get("Str_Memory_ExclusionsHelpFilterTitle"),
            Loc.Get("Str_Memory_ExclusionsHelpFilterSub"),
            SymbolRegular.Shield20, "SoftBlueBg", "AppBlue", "AppBlue", isBoldBorder: true);
        filter.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(filter, 2);
        grid.Children.Add(filter);

        // Arrow 2
        var arrow2 = HorizontalArrow("AppBlue");
        Grid.SetColumn(arrow2, 3);
        grid.Children.Add(arrow2);

        // Right: Split output
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(NodeCard(
            Loc.Get("Str_Memory_ExclusionsHelpOutSharedTitle"),
            Loc.Get("Str_Memory_ExclusionsHelpOutSharedSub"),
            SymbolRegular.Share20, "SoftBlueBg", "SoftBlueBorder", "AppBlue"));
        var stayed = NodeCard(
            Loc.Get("Str_Memory_ExclusionsHelpOutLocalTitle"),
            Loc.Get("Str_Memory_ExclusionsHelpOutLocalSub"),
            SymbolRegular.LockClosed20, "AppSurface1", "AppBorderSubtle", "AppSubtext0");
        stayed.Margin = new Thickness(0, 8, 0, 0);
        right.Children.Add(stayed);
        Grid.SetColumn(right, 4);
        grid.Children.Add(right);

        frame.Child = grid;
        root.Children.Add(frame);

        // Configurable options
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_ExclusionsHelpOptionsTitle"), topMargin: 18));
        var optGrid = TwoColumnGrid();
        var opt1 = InfoCard(
            Loc.Get("Str_Memory_ExclusionsHelpOpt1Title"),
            Loc.Get("Str_Memory_ExclusionsHelpOpt1Desc"),
            SymbolRegular.TextDescription20, "AppBlue");
        Grid.SetColumn(opt1, 0);
        optGrid.Children.Add(opt1);

        var opt2 = InfoCard(
            Loc.Get("Str_Memory_ExclusionsHelpOpt2Title"),
            Loc.Get("Str_Memory_ExclusionsHelpOpt2Desc"),
            SymbolRegular.History20, "AppGreen");
        Grid.SetColumn(opt2, 2);
        optGrid.Children.Add(opt2);
        root.Children.Add(optGrid);

        root.Children.Add(TipBox(Loc.Get("Str_Memory_ExclusionsHelpTipTitle"), Loc.Get("Str_Memory_ExclusionsHelpTipBody")));
    }

    // =========================================================================
    // 3. AI tool setup instructions
    // =========================================================================
    private static void BuildSetupHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_SetupHelpDiagramTitle"), topMargin: 0));
        root.Children.Add(StepFlow([
            (Loc.Get("Str_Memory_SetupHelpStep1Title"), Loc.Get("Str_Memory_SetupHelpStep1Desc"), "AppBlue"),
            (Loc.Get("Str_Memory_SetupHelpStep2Title"), Loc.Get("Str_Memory_SetupHelpStep2Desc"), "AppYellow"),
            (Loc.Get("Str_Memory_SetupHelpStep3Title"), Loc.Get("Str_Memory_SetupHelpStep3Desc"), "AppGreen"),
        ]));

        // File placement map
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_SetupHelpFilesTitle"), topMargin: 18));
        var frame = DiagramFrame();
        var mapGrid = new Grid();
        mapGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mapGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        mapGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mapGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        mapGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var claudeBox = NodeCard(
            Loc.Get("Str_Memory_SetupHelpClaudeTitle"),
            Loc.Get("Str_Memory_SetupHelpClaudeSub"),
            SymbolRegular.Code20, "AppSurface1", "AppBorderSubtle", "AppBlue");
        Grid.SetColumn(claudeBox, 0);
        mapGrid.Children.Add(claudeBox);

        var copilotBox = NodeCard(
            Loc.Get("Str_Memory_SetupHelpCopilotTitle"),
            Loc.Get("Str_Memory_SetupHelpCopilotSub"),
            SymbolRegular.Bot20, "AppSurface1", "AppBorderSubtle", "AppGreen");
        Grid.SetColumn(copilotBox, 2);
        mapGrid.Children.Add(copilotBox);

        var sharedBox = NodeCard(
            Loc.Get("Str_Memory_SetupHelpSharedTitle"),
            Loc.Get("Str_Memory_SetupHelpSharedSub"),
            SymbolRegular.FolderOpen20, "SoftYellowBg", "SoftYellowBorder", "AppYellow");
        Grid.SetColumn(sharedBox, 4);
        mapGrid.Children.Add(sharedBox);

        frame.Child = mapGrid;
        root.Children.Add(frame);

        root.Children.Add(TipBox(Loc.Get("Str_Memory_SetupHelpTipTitle"), Loc.Get("Str_Memory_SetupHelpTipBody")));
    }

    // =========================================================================
    // 4. Recent activity summary (Project activity)
    // =========================================================================
    private static void BuildActivityHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_ActivityHelpDiagramTitle"), topMargin: 0));

        var frame = DiagramFrame();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });

        // Left: 4 local sources (2x2 mini grid)
        var srcGrid = new Grid();
        srcGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        srcGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        srcGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        srcGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        srcGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
        srcGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var s1 = MiniSourceBox(Loc.Get("Str_Memory_ActivityHelpSrc1"), SymbolRegular.Pin20);
        Grid.SetRow(s1, 0); Grid.SetColumn(s1, 0); srcGrid.Children.Add(s1);
        var s2 = MiniSourceBox(Loc.Get("Str_Memory_ActivityHelpSrc2"), SymbolRegular.FolderOpen20);
        Grid.SetRow(s2, 0); Grid.SetColumn(s2, 2); srcGrid.Children.Add(s2);
        var s3 = MiniSourceBox(Loc.Get("Str_Memory_ActivityHelpSrc3"), SymbolRegular.Code20);
        Grid.SetRow(s3, 2); Grid.SetColumn(s3, 0); srcGrid.Children.Add(s3);
        var s4 = MiniSourceBox(Loc.Get("Str_Memory_ActivityHelpSrc4"), SymbolRegular.Note20);
        Grid.SetRow(s4, 2); Grid.SetColumn(s4, 2); srcGrid.Children.Add(s4);
        srcGrid.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(srcGrid, 0);
        grid.Children.Add(srcGrid);

        // Arrow 1
        var arrow1 = HorizontalArrow("AppSubtext0");
        Grid.SetColumn(arrow1, 1);
        grid.Children.Add(arrow1);

        // Center: Count only
        var center = NodeCard(
            Loc.Get("Str_Memory_ActivityHelpCenterTitle"),
            Loc.Get("Str_Memory_ActivityHelpCenterSub"),
            SymbolRegular.LockClosed20, "SoftBlueBg", "AppBlue", "AppBlue", isBoldBorder: true);
        center.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(center, 2);
        grid.Children.Add(center);

        // Arrow 2
        var arrow2 = HorizontalArrow("AppBlue");
        Grid.SetColumn(arrow2, 3);
        grid.Children.Add(arrow2);

        // Right: Usage
        var usage = NodeCard(
            Loc.Get("Str_Memory_ActivityHelpUsageTitle"),
            Loc.Get("Str_Memory_ActivityHelpUsageSub"),
            SymbolRegular.Pulse20, "AppSurface1", "AppBorderSubtle", "AppGreen");
        usage.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(usage, 4);
        grid.Children.Add(usage);

        frame.Child = grid;
        root.Children.Add(frame);

        // 2 key points
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_ActivityHelpPointsTitle"), topMargin: 18));
        var ptsGrid = TwoColumnGrid();
        var p1 = InfoCard(
            Loc.Get("Str_Memory_ActivityHelpPoint1Title"),
            Loc.Get("Str_Memory_ActivityHelpPoint1Desc"),
            SymbolRegular.Shield20, "AppBlue");
        Grid.SetColumn(p1, 0);
        ptsGrid.Children.Add(p1);

        var p2 = InfoCard(
            Loc.Get("Str_Memory_ActivityHelpPoint2Title"),
            Loc.Get("Str_Memory_ActivityHelpPoint2Desc"),
            SymbolRegular.Sparkle20, "AppGreen");
        Grid.SetColumn(p2, 2);
        ptsGrid.Children.Add(p2);
        root.Children.Add(ptsGrid);

        root.Children.Add(TipBox(Loc.Get("Str_Memory_ActivityHelpTipTitle"), Loc.Get("Str_Memory_ActivityHelpTipBody")));
    }

    // =========================================================================
    // 5. Personal check-ins
    // =========================================================================
    private static void BuildCheckinsHelp(StackPanel root)
    {
        root.Children.Add(SectionHeading(Loc.Get("Str_Memory_CheckinsHelpCompareTitle"), topMargin: 0));
        var compareGrid = TwoColumnGrid();
        var dueCard = ComparisonCard(
            Loc.Get("Str_Memory_CheckinsHelpDueTitle"),
            Loc.Get("Str_Memory_CheckinsHelpDueBadge"),
            Loc.Get("Str_Memory_CheckinsHelpDueBody"),
            "SoftBlueBg", "SoftBlueBorder", "AppBlue");
        Grid.SetColumn(dueCard, 0);
        compareGrid.Children.Add(dueCard);

        var checkinCard = ComparisonCard(
            Loc.Get("Str_Memory_CheckinsHelpPrivateTitle"),
            Loc.Get("Str_Memory_CheckinsHelpPrivateBadge"),
            Loc.Get("Str_Memory_CheckinsHelpPrivateBody"),
            "AppSurface1", "AppBorderSubtle", "AppGreen");
        Grid.SetColumn(checkinCard, 2);
        compareGrid.Children.Add(checkinCard);
        root.Children.Add(compareGrid);

        root.Children.Add(TipBox(Loc.Get("Str_Memory_CheckinsHelpTipTitle"), Loc.Get("Str_Memory_CheckinsHelpTipBody")));
    }

    // =========================================================================
    // Shared visual building blocks
    // =========================================================================
    private static Border DiagramFrame()
    {
        var frame = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            BorderThickness = new Thickness(1),
        };
        frame.SetResourceReference(Border.BackgroundProperty, "AppSurface0");
        frame.SetResourceReference(Border.BorderBrushProperty, "AppBorderSubtle");
        return frame;
    }

    private static Grid TwoColumnGrid()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return grid;
    }

    private static Border NodeCard(string title, string sub, SymbolRegular symbol,
        string bgKey, string borderKey, string iconFgKey, bool isBoldBorder = false)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 9, 10, 9),
            BorderThickness = new Thickness(isBoldBorder ? 1.5 : 1),
        };
        border.SetResourceReference(Border.BackgroundProperty, bgKey);
        border.SetResourceReference(Border.BorderBrushProperty, borderKey);

        var sp = new StackPanel();
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new SymbolIcon
        {
            Symbol = symbol,
            FontSize = 15,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(IconElement.ForegroundProperty, iconFgKey);
        header.Children.Add(icon);

        var t = new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        header.Children.Add(t);
        sp.Children.Add(header);

        var s = new TextBlock
        {
            Text = sub,
            FontSize = 11.5,
            LineHeight = 16,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };
        s.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
        sp.Children.Add(s);

        border.Child = sp;
        return border;
    }

    private static Border MiniSourceBox(string label, SymbolRegular symbol)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 7, 8, 7),
            BorderThickness = new Thickness(1),
        };
        border.SetResourceReference(Border.BackgroundProperty, "AppSurface1");
        border.SetResourceReference(Border.BorderBrushProperty, "AppBorderSubtle");

        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new SymbolIcon
        {
            Symbol = symbol,
            FontSize = 14,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(IconElement.ForegroundProperty, "AppSubtext0");
        sp.Children.Add(icon);

        var tb = new TextBlock
        {
            Text = label,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        sp.Children.Add(tb);

        border.Child = sp;
        return border;
    }

    private static UIElement HorizontalArrow(string fgKey)
    {
        var icon = new SymbolIcon
        {
            Symbol = SymbolRegular.ArrowRight16,
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(IconElement.ForegroundProperty, fgKey);
        return icon;
    }

    private static Border ComparisonCard(string title, string badge, string body,
        string bgKey, string borderKey, string accentKey)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            BorderThickness = new Thickness(1),
        };
        border.SetResourceReference(Border.BackgroundProperty, bgKey);
        border.SetResourceReference(Border.BorderBrushProperty, borderKey);

        var sp = new StackPanel();
        var topBar = new Border { Height = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 8) };
        topBar.SetResourceReference(Border.BackgroundProperty, accentKey);
        sp.Children.Add(topBar);

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var pill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        pill.SetResourceReference(Border.BackgroundProperty, "AppSurface2");
        var pillText = new TextBlock { Text = badge, FontSize = 11, FontWeight = FontWeights.SemiBold };
        pillText.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
        pill.Child = pillText;
        DockPanel.SetDock(pill, Dock.Right);
        header.Children.Add(pill);

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        header.Children.Add(titleText);
        sp.Children.Add(header);

        var bodyText = new TextBlock
        {
            Text = body,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
        };
        bodyText.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
        sp.Children.Add(bodyText);

        border.Child = sp;
        return border;
    }

    private static Border InfoCard(string title, string desc, SymbolRegular symbol, string iconFgKey)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            BorderThickness = new Thickness(1),
        };
        border.SetResourceReference(Border.BackgroundProperty, "AppSurface0");
        border.SetResourceReference(Border.BorderBrushProperty, "AppBorderSubtle");

        var sp = new StackPanel();
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var icon = new SymbolIcon
        {
            Symbol = symbol,
            FontSize = 16,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(IconElement.ForegroundProperty, iconFgKey);
        header.Children.Add(icon);

        var t = new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        header.Children.Add(t);
        sp.Children.Add(header);

        var d = new TextBlock
        {
            Text = desc,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
        };
        d.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
        sp.Children.Add(d);

        border.Child = sp;
        return border;
    }

    private static UIElement StepFlow((string Title, string Desc, string AccentKey)[] steps)
    {
        var grid = new Grid();
        for (int i = 0; i < steps.Length * 2 - 1; i++)
        {
            grid.ColumnDefinitions.Add(i % 2 == 0
                ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
                : new ColumnDefinition { Width = new GridLength(22) });
        }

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
            accentBar.SetResourceReference(Border.BackgroundProperty, steps[i].AccentKey);
            sp.Children.Add(accentBar);

            var title = new TextBlock
            {
                Text = steps[i].Title,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
            sp.Children.Add(title);

            var desc = new TextBlock
            {
                Text = steps[i].Desc,
                FontSize = 12,
                LineHeight = 17,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "AppSubtext0");
            sp.Children.Add(desc);

            card.Child = sp;
            Grid.SetColumn(card, i * 2);
            grid.Children.Add(card);

            if (i < steps.Length - 1)
            {
                var arrow = HorizontalArrow("AppSubtext0");
                Grid.SetColumn(arrow, i * 2 + 1);
                grid.Children.Add(arrow);
            }
        }

        return grid;
    }

    private static Border TipBox(string titleText, string bodyText)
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
        var icon = new SymbolIcon
        {
            Symbol = SymbolRegular.Lightbulb20,
            FontSize = 16,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        icon.SetResourceReference(IconElement.ForegroundProperty, "AppBlue");
        titleRow.Children.Add(icon);

        var title = new TextBlock { Text = titleText, FontSize = 13, FontWeight = FontWeights.SemiBold };
        title.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
        titleRow.Children.Add(title);
        sp.Children.Add(titleRow);

        var body = new TextBlock
        {
            Text = bodyText,
            FontSize = 12,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap,
        };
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
