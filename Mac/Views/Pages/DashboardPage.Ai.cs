using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Models;
using Curia.Services;
using Curia.ViewModels;
using FluentIcons.Common;

namespace Curia.Mac.Views.Pages;

public partial class DashboardPage
{
    private static DateTime? _planMyDayShownToday = null;

    // ===== Context Briefing =====

    private const string BriefingSystemPrompt = """
        You are a context-switching assistant for a professional managing multiple projects.
        The user is about to resume work on a specific project. Your job is to give them a quick briefing so they can get productive immediately.

        ## Output format
        Write exactly 3 sections in Markdown:

        ## Where you left off
        A 2-4 sentence narrative summary of the current state of the project. Connect the dots between focus, recent decisions, and open tensions. Do not just list facts.

        ## Suggested next steps
        3-5 numbered action items, ordered by priority. Each item should be specific and actionable. Include due labels if tasks are overdue or due today.

        ## Key context
        Bullet points of factual metadata that are relevant now.

        ## Rules
        - Be concise. The user wants to scan this quickly.
        - Prioritize what needs attention now: overdue tasks, stale focus, unresolved tensions, uncommitted changes.
        - If there is a conflict between focus plan and task progress, flag it.
        - If tensions relate to recent decisions, connect them explicitly.
        - Write in the same language as the project's context content when possible.
        - Output ONLY the 3 sections. No preamble, no closing.
        """;

    private static readonly Regex DecisionFileNameRx =
        new(@"^(?<date>\d{4}-\d{2}-\d{2})_(?<topic>.+)$", RegexOptions.Compiled);

    private static readonly Regex InProgressHeadingRx =
        new(@"^\s*#{2,3}\s*In\s+Progress\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DoneHeadingRx =
        new(@"^\s*#{2,3}\s*Completed\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex AnyHeadingRx =
        new(@"^\s*#{2,3}\s+\S", RegexOptions.Compiled);

    private static readonly Regex UncheckedTaskRx =
        new(@"^\s*-\s+\[ \]\s+(.+)$", RegexOptions.Compiled);

    private static readonly Regex CompletedTaskRx =
        new(@"^\s*-\s+\[x\]\s+(.+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DueRx =
        new(@"\((?:Due|期限)\s*:\s*([^)]+)\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CompletedMarkerRx =
        new(@"<!--\s*completed:\s*(\d{4}-\d{2}-\d{2})\s*-->", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex MarkdownNumberedRx =
        new(@"^\d+\.\s+.+$", RegexOptions.Compiled);

    private sealed class BriefingDecisionItem
    {
        public DateTime Date { get; init; }
        public string Topic { get; init; } = "";
        public string Preview { get; init; } = "";
    }

    private sealed class BriefingTaskItem
    {
        public string Name { get; init; } = "";
        public string DueLabel { get; init; } = "";
        public bool IsOverdue { get; init; }
    }

    private sealed class BriefingCompletedTaskItem
    {
        public string Name { get; init; } = "";
        public DateTime CompletedDate { get; init; }
    }

    private sealed class BriefingWorkstreamItem
    {
        public string Label { get; init; } = "";
        public int? FocusAge { get; init; }
        public int DecisionLogCount { get; init; }
        public bool IsClosed { get; init; }
    }

    private sealed class BriefingData
    {
        public required ProjectInfo Project { get; init; }
        public string FocusContent { get; set; } = "(no focus file)";
        public string OpenIssuesContent { get; set; } = "(no open issues file)";
        public List<string> WorkstreamFocusSnippets { get; } = [];
        public List<BriefingDecisionItem> Decisions { get; } = [];
        public List<BriefingTaskItem> ActiveTasks { get; } = [];
        public List<BriefingCompletedTaskItem> CompletedTasks { get; } = [];
        public List<BriefingWorkstreamItem> Workstreams { get; } = [];
        public int FocusAgeDays { get; set; } = -1;
        public int SummaryAgeDays { get; set; } = -1;
        public int UncommittedRepoCount { get; set; }
        public int DecisionLogThisMonth { get; set; }
        public int OpenIssuesCount { get; set; }
        public int OverdueTaskCount { get; set; }
        public bool HasCoreContext { get; set; }
    }

    public async Task ShowBriefingForProjectAsync(ProjectInfo project)
        => await ShowBriefingForProjectCoreAsync(project);

    private async void OnBriefingClickAsync(object sender, RoutedEventArgs e)
    {
        if (GetCard(sender) is not { } card)
            return;
        await ShowBriefingForProjectCoreAsync(card.Info);
    }

    private async Task ShowBriefingForProjectCoreAsync(ProjectInfo project)
    {
        if (!ViewModel.IsAiEnabled)
            return;

        using var cts = new System.Threading.CancellationTokenSource();
        var loadingWindow = AppDialog.Loading(TopLevel.GetTopLevel(this) as Window, Loc.Format("Str_Dashboard_BriefingTitleFormat", project.Name), Loc.Get("Str_Dashboard_ReadingProjectFiles"), cts.Cancel);
        ShowOverMainWindow(loadingWindow);

        try
        {
            var data = await CollectBriefingDataAsync(project, cts.Token);
            if (!data.HasCoreContext)
            {
                if (loadingWindow.IsVisible) loadingWindow.Close();
                _toastService.ShowError(Loc.Format("Str_Dashboard_BriefingNoContextFormat", project.Name));
                return;
            }

            var userPrompt = BuildBriefingUserPrompt(data);
            var language = _configService.LoadSettings().LlmLanguage;
            var systemPrompt = language.Equals("English", StringComparison.OrdinalIgnoreCase)
                ? BriefingSystemPrompt
                : BriefingSystemPrompt + $"\n\nRespond in {language}.";

            var response = await _llmClientService.ChatCompletionAsync(systemPrompt, userPrompt, cts.Token);
            if (string.IsNullOrWhiteSpace(response))
            {
                if (loadingWindow.IsVisible) loadingWindow.Close();
                _toastService.ShowError(Loc.Format("Str_Dashboard_BriefingEmptyFormat", project.Name));
                return;
            }

            if (loadingWindow.IsVisible) loadingWindow.Close();
            await ShowBriefingDialog(project, response.Trim());
        }
        catch (OperationCanceledException)
        {
            // cancelled
        }
        catch (InvalidOperationException ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            if (await AppDialog.ConfirmAsync(TopLevel.GetTopLevel(this) as Window, Loc.Get("Str_Dashboard_OpenSettingsAiTitle"),
                    Loc.Format("Str_Dashboard_BriefingErrorFormat", ex.Message), Loc.Get("Str_Dashboard_OpenSettings"), isDelete: false)
                && TopLevel.GetTopLevel(this) is MainWindow mw)
            {
                mw.NavigateTo(AppPage.Settings);
                (mw.PageHost.Content as SettingsPage)?.ShowSection("AI");
            }
        }
        catch (Exception ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            _toastService.ShowError(Loc.Format("Str_Dashboard_BriefingFailedFormat", project.Name, ex.Message));
        }
    }

    private async Task<BriefingData> CollectBriefingDataAsync(ProjectInfo project, System.Threading.CancellationToken ct)
    {
        var data = new BriefingData { Project = project };
        data.FocusAgeDays = project.FocusAge ?? -1;
        data.SummaryAgeDays = project.SummaryAge ?? -1;
        data.UncommittedRepoCount = project.UncommittedRepoStatuses.Count;
        data.DecisionLogThisMonth = project.DecisionLogDates.Count(d => d.Year == DateTime.Today.Year && d.Month == DateTime.Today.Month);

        ct.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(project.FocusFile) && File.Exists(project.FocusFile))
        {
            var (focusContent, _) = await _fileEncodingService.ReadFileAsync(project.FocusFile, ct);
            data.FocusContent = TrimForPrompt(focusContent, 3000);
            data.HasCoreContext = true;
        }

        ct.ThrowIfCancellationRequested();
        var openIssuesPath = Path.Combine(project.AiContextContentPath, "open_issues.md");
        if (File.Exists(openIssuesPath))
        {
            var (openIssuesContent, _) = await _fileEncodingService.ReadFileAsync(openIssuesPath, ct);
            data.OpenIssuesContent = TrimForPrompt(openIssuesContent, 2000);
            data.OpenIssuesCount = openIssuesContent
                .Split('\n')
                .Count(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal) || l.TrimStart().StartsWith("* ", StringComparison.Ordinal));
            data.HasCoreContext = true;
        }

        foreach (var ws in project.Workstreams)
        {
            data.Workstreams.Add(new BriefingWorkstreamItem
            {
                Label = string.IsNullOrWhiteSpace(ws.Label) ? ws.Id : ws.Label,
                FocusAge = ws.FocusAge,
                DecisionLogCount = ws.DecisionLogCount,
                IsClosed = ws.IsClosed,
            });

            if (string.IsNullOrWhiteSpace(ws.FocusFile) || !File.Exists(ws.FocusFile))
                continue;

            try
            {
                var (wsFocusContent, _) = await _fileEncodingService.ReadFileAsync(ws.FocusFile, ct);
                var snippet = TrimForPrompt(wsFocusContent, 500);
                if (!string.IsNullOrWhiteSpace(snippet))
                    data.WorkstreamFocusSnippets.Add($"{(string.IsNullOrWhiteSpace(ws.Label) ? ws.Id : ws.Label)}: {snippet}");
            }
            catch
            {
                // best effort
            }
        }

        var decisionFiles = new List<string>();
        var rootDecisionDir = Path.Combine(project.AiContextContentPath, "decision_log");
        if (Directory.Exists(rootDecisionDir))
            decisionFiles.AddRange(Directory.EnumerateFiles(rootDecisionDir, "*.md", SearchOption.TopDirectoryOnly));

        foreach (var ws in project.Workstreams)
        {
            var wsDecisionDir = Path.Combine(ws.Path, "decision_log");
            if (Directory.Exists(wsDecisionDir))
                decisionFiles.AddRange(Directory.EnumerateFiles(wsDecisionDir, "*.md", SearchOption.TopDirectoryOnly));
        }

        var decisionItems = new List<(DateTime date, string topic, string path)>();
        foreach (var file in decisionFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileNameWithoutExtension(file);
            var match = DecisionFileNameRx.Match(fileName);
            var date = match.Success && DateTime.TryParse(match.Groups["date"].Value, out var parsed)
                ? parsed
                : File.GetLastWriteTime(file).Date;
            var topic = match.Success ? match.Groups["topic"].Value : fileName;
            decisionItems.Add((date, topic, file));
        }

        foreach (var item in decisionItems
            .OrderByDescending(x => x.date)
            .ThenByDescending(x => File.GetLastWriteTime(x.path))
            .Take(3))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var (content, _) = await _fileEncodingService.ReadFileAsync(item.path, ct);
                data.Decisions.Add(new BriefingDecisionItem
                {
                    Date = item.date,
                    Topic = item.topic,
                    Preview = TrimForPrompt(content, 300),
                });
                data.HasCoreContext = true;
            }
            catch
            {
                // best effort
            }
        }

        var asanaRootPath = Path.Combine(project.AiContextPath, "obsidian_notes", "tasks.md");
        if (File.Exists(asanaRootPath))
            await CollectAsanaTaskContextAsync(asanaRootPath, data, ct);

        var workstreamsAsanaRoot = Path.Combine(project.AiContextPath, "obsidian_notes", "workstreams");
        if (Directory.Exists(workstreamsAsanaRoot))
        {
            foreach (var ws in project.Workstreams.Where(w => !w.IsClosed))
            {
                ct.ThrowIfCancellationRequested();
                var wsAsana = Path.Combine(workstreamsAsanaRoot, ws.Id, "tasks.md");
                if (File.Exists(wsAsana))
                    await CollectAsanaTaskContextAsync(wsAsana, data, ct);
            }
        }

        data.ActiveTasks.Sort((a, b) =>
        {
            if (a.IsOverdue && !b.IsOverdue) return -1;
            if (!a.IsOverdue && b.IsOverdue) return 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        data.CompletedTasks.Sort((a, b) => b.CompletedDate.CompareTo(a.CompletedDate));

        data.OverdueTaskCount = data.ActiveTasks.Count(t => t.IsOverdue);
        if (data.ActiveTasks.Count > 20)
            data.ActiveTasks.RemoveRange(20, data.ActiveTasks.Count - 20);
        if (data.CompletedTasks.Count > 5)
            data.CompletedTasks.RemoveRange(5, data.CompletedTasks.Count - 5);

        return data;
    }

    private async Task CollectAsanaTaskContextAsync(string asanaPath, BriefingData data, System.Threading.CancellationToken ct)
    {
        var (content, _) = await _fileEncodingService.ReadFileAsync(asanaPath, ct);
        data.ActiveTasks.AddRange(ParseInProgressTasks(content));
        data.CompletedTasks.AddRange(ParseCompletedTasks(content, DateTime.Today.AddDays(-7)));
    }

    private static List<BriefingTaskItem> ParseInProgressTasks(string markdown)
    {
        var result = new List<BriefingTaskItem>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inProgress = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (InProgressHeadingRx.IsMatch(line))
            {
                inProgress = true;
                continue;
            }
            if (inProgress && AnyHeadingRx.IsMatch(line) && !InProgressHeadingRx.IsMatch(line))
            {
                inProgress = false;
                continue;
            }
            if (!inProgress) continue;

            var m = UncheckedTaskRx.Match(line);
            if (!m.Success) continue;

            var body = m.Groups[1].Value.Trim();
            if (string.IsNullOrWhiteSpace(body) || body.StartsWith("<!--", StringComparison.Ordinal))
                continue;

            var dueLabel = BuildDueLabel(body, out var isOverdue);
            var name = NormalizeTaskName(body);
            if (string.IsNullOrWhiteSpace(name)) continue;

            result.Add(new BriefingTaskItem { Name = name, DueLabel = dueLabel, IsOverdue = isOverdue });
        }

        return result;
    }

    private static List<BriefingCompletedTaskItem> ParseCompletedTasks(string markdown, DateTime sinceDate)
    {
        var result = new List<BriefingCompletedTaskItem>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var inDone = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (DoneHeadingRx.IsMatch(line))
            {
                inDone = true;
                continue;
            }
            if (inDone && AnyHeadingRx.IsMatch(line) && !DoneHeadingRx.IsMatch(line))
            {
                inDone = false;
                continue;
            }
            if (!inDone || !CompletedTaskRx.IsMatch(line)) continue;

            var completedMarker = CompletedMarkerRx.Match(line);
            if (!completedMarker.Success) continue;
            if (!DateTime.TryParse(completedMarker.Groups[1].Value, out var completedDate)) continue;
            if (completedDate.Date < sinceDate.Date) continue;

            var name = NormalizeTaskName(line);
            if (string.IsNullOrWhiteSpace(name)) continue;

            result.Add(new BriefingCompletedTaskItem { Name = name, CompletedDate = completedDate.Date });
        }

        return result;
    }

    private static string BuildDueLabel(string line, out bool isOverdue)
    {
        isOverdue = false;
        var m = DueRx.Match(line);
        if (!m.Success) return Loc.Get("Str_Dashboard_NoDue");

        var rawDue = m.Groups[1].Value.Trim();
        if (!DateTime.TryParse(rawDue, out var dueDate))
            return rawDue;

        var delta = (dueDate.Date - DateTime.Today).Days;
        if (delta < 0)
        {
            isOverdue = true;
            return Loc.Format("Str_Dashboard_OverdueDaysFormat", Math.Abs(delta));
        }
        if (delta == 0) return Loc.Get("Str_Dashboard_TodayLower");
        return Loc.Format("Str_Dashboard_InDaysFormat", delta);
    }

    private static string NormalizeTaskName(string raw)
    {
        var normalized = raw;
        normalized = Regex.Replace(normalized, @"<!--.*?-->", "", RegexOptions.Singleline);
        normalized = Regex.Replace(normalized, @"\[\[Asana\]\([^)]+\)\]", "", RegexOptions.IgnoreCase);
        normalized = DueRx.Replace(normalized, "");
        normalized = Regex.Replace(normalized, @"^\s*-\s+\[[ xX]\]\s+", "");
        normalized = Regex.Replace(normalized, @"^\s*\[(Owner|Collab|Other)\]\s*", "");
        return normalized.Trim();
    }

    private static string TrimForPrompt(string s, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var normalized = s.Replace("\r\n", "\n").Trim();
        if (normalized.Length <= maxChars) return normalized;
        return normalized[..maxChars] + "\n...(truncated)";
    }

    private static string BuildBriefingUserPrompt(BriefingData data)
    {
        var sb = new StringBuilder();
        var p = data.Project;

        sb.AppendLine($"## Project: {p.Name}");
        sb.AppendLine($"Date: {DateTime.Today:yyyy-MM-dd}");
        sb.AppendLine();

        sb.AppendLine("## Current Focus");
        sb.AppendLine(string.IsNullOrWhiteSpace(data.FocusContent) ? "(no focus file)" : data.FocusContent);
        if (data.WorkstreamFocusSnippets.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Workstream Focus Snippets");
            foreach (var wsFocus in data.WorkstreamFocusSnippets.Take(8))
                sb.AppendLine($"- {wsFocus}");
        }
        sb.AppendLine();

        sb.AppendLine("## Open Issues");
        sb.AppendLine(string.IsNullOrWhiteSpace(data.OpenIssuesContent) ? "(no open issues file)" : data.OpenIssuesContent);
        sb.AppendLine();

        sb.AppendLine("## Recent Decisions (latest 3)");
        if (data.Decisions.Count == 0)
        {
            sb.AppendLine("(no recent decisions)");
        }
        else
        {
            foreach (var d in data.Decisions)
            {
                sb.AppendLine($"### {d.Date:yyyy-MM-dd}: {d.Topic}");
                sb.AppendLine(string.IsNullOrWhiteSpace(d.Preview) ? "(no preview)" : d.Preview);
                sb.AppendLine();
            }
        }

        sb.AppendLine("## Active Tasks (in progress)");
        if (data.ActiveTasks.Count == 0)
            sb.AppendLine("(no active tasks)");
        else
            foreach (var t in data.ActiveTasks.Take(20))
                sb.AppendLine($"- {t.Name} (Due: {t.DueLabel})");
        sb.AppendLine();

        sb.AppendLine("## Recently Completed Tasks");
        if (data.CompletedTasks.Count == 0)
            sb.AppendLine("(none)");
        else
            foreach (var c in data.CompletedTasks.Take(5))
                sb.AppendLine($"- {c.Name} (completed: {c.CompletedDate:yyyy-MM-dd})");
        sb.AppendLine();

        var repoNames = data.Project.UncommittedRepoStatuses.Count == 0
            ? "none"
            : string.Join(", ", data.Project.UncommittedRepoStatuses.Select(r => r.RelativePath));

        sb.AppendLine("## Project Metrics");
        sb.AppendLine($"- Focus age: {(data.FocusAgeDays >= 0 ? $"{data.FocusAgeDays} days" : "missing")}");
        sb.AppendLine($"- Summary age: {(data.SummaryAgeDays >= 0 ? $"{data.SummaryAgeDays} days" : "missing")}");
        sb.AppendLine($"- Open issues: {data.OpenIssuesCount}");
        sb.AppendLine($"- Uncommitted repos: {data.UncommittedRepoCount} ({repoNames})");
        sb.AppendLine($"- Decision log entries this month: {data.DecisionLogThisMonth}");
        sb.AppendLine($"- Overdue tasks: {data.OverdueTaskCount}");
        sb.AppendLine();

        sb.AppendLine("## Workstreams");
        if (data.Workstreams.Count == 0)
            sb.AppendLine("(no workstreams)");
        else
            foreach (var ws in data.Workstreams.OrderBy(w => w.IsClosed).ThenBy(w => w.Label, StringComparer.OrdinalIgnoreCase))
            {
                var closedText = ws.IsClosed ? " (closed)" : "";
                var focusAge = ws.FocusAge.HasValue ? $"{ws.FocusAge}d" : "missing";
                sb.AppendLine($"{ws.Label}: Focus age {focusAge}, {ws.DecisionLogCount} decisions{closedText}");
            }

        return sb.ToString().TrimEnd();
    }

    private async Task ShowBriefingDialog(ProjectInfo project, string markdown)
    {
        var mw = TopLevel.GetTopLevel(this) as MainWindow;

        Control content;
        try
        {
            content = DialogParts.Scroll(BuildBriefingMarkdownPanel(markdown));
        }
        catch
        {
            content = DialogParts.ReadOnlyText(markdown, wrap: true);
        }

        var dialog = new AppDialog(Loc.Format("Str_Dashboard_BriefingTitleFormat", project.Name), TopLevel.GetTopLevel(this) as Window, AppDialog.ReadWidth);
        dialog.Add(DialogParts.AiLabel());
        dialog.Fill(content, 640);
        dialog.AllowResize(480, 460);

        dialog.AddHelper(Loc.Get("Str_Dashboard_ViewDebug")).Click += async (_, _) => await ShowWhatsNextLogDialog(dialog, Loc.Get("Str_Dashboard_BriefingDebugLog"), LastLlmLog());
        DialogParts.CopyOnClick(dialog.AddAction(Loc.Get("Str_Dashboard_Copy"), DialogAction.Secondary), () => markdown);
        dialog.AddAction(Loc.Get("Str_Dashboard_OpenInEditor"), DialogAction.Secondary).Click += (_, _) =>
        {
            dialog.Close();
            mw?.NavigateToEditor(project);
            mw?.Activate();
        };
        dialog.AddCancel(Loc.Get("Str_Common_Close"));
        await dialog.ShowModalAsync();
    }

    private string LastLlmLog() => DialogParts.JoinDebugLog(
        ("SYSTEM PROMPT", _llmClientService.LastSystemPrompt),
        ("USER PROMPT", _llmClientService.LastUserPrompt),
        ("RESPONSE", _llmClientService.LastResponse));

    private Control BuildBriefingMarkdownPanel(string markdown)
    {
        var sectionBg = AiThemeBrush("AppSurface0");
        var itemBg = AiThemeBrush("AppSurface1");
        var (text, subtext) = ResolveDashboardMarkdownTextBrushes(sectionBg, Application.Current!);
        var red = AiThemeBrush("AppRed", text);
        var yellow = AiThemeBrush("AppYellow", text);

        var panel = new StackPanel();
        var sectionStack = new StackPanel();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var hasSection = false;
        var currentSectionTitle = "";
        StackPanel? currentStepPanel = null;

        void FlushSection()
        {
            if (sectionStack.Children.Count == 0) return;
            var section = DialogParts.Panel(sectionStack, padding: 16);
            if (panel.Children.Count > 0) section.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(section);
            sectionStack = new StackPanel();
        }

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            var cleanLine = CleanMarkdownLine(line);

            if (cleanLine.StartsWith("## ", StringComparison.Ordinal) || cleanLine.StartsWith("### ", StringComparison.Ordinal))
            {
                if (hasSection) FlushSection();
                hasSection = true;
                currentSectionTitle = cleanLine.TrimStart('#', ' ').Trim();
                currentStepPanel = null;
            }

            var isSuggestedStepsSection = currentSectionTitle.Contains("Suggested next steps", StringComparison.OrdinalIgnoreCase)
                || currentSectionTitle.Contains("次にやること", StringComparison.Ordinal)
                || currentSectionTitle.Contains("次のステップ", StringComparison.Ordinal);

            if (isSuggestedStepsSection && MarkdownNumberedRx.IsMatch(cleanLine))
            {
                var stepText = FormatSuggestedStepLine(cleanLine);
                var stepPriority = GetDuePriority(stepText);
                var stepBlock = new TextBlock
                {
                    Text = stepText,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 15,
                    LineHeight = 24,
                    Foreground = ResolveDueBrush(stepText, text, yellow, red),
                };
                var stepRow = new DockPanel();
                if (stepPriority == 2)
                {
                    var warning = DialogParts.Icon(Symbol.Warning, 20, "AppYellow");
                    warning.VerticalAlignment = VerticalAlignment.Top;
                    warning.Margin = new Thickness(0, 2, 4, 0);
                    DockPanel.SetDock(warning, Dock.Left);
                    stepRow.Children.Add(warning);
                }
                stepRow.Children.Add(stepBlock);

                currentStepPanel = new StackPanel();
                currentStepPanel.Children.Add(stepRow);

                sectionStack.Children.Add(new Border
                {
                    Background = itemBg,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 8),
                    Child = currentStepPanel
                });
                continue;
            }

            if (isSuggestedStepsSection && currentStepPanel != null && cleanLine.StartsWith("- ", StringComparison.Ordinal))
            {
                currentStepPanel.Children.Add(new TextBlock
                {
                    Text = $"• {cleanLine[2..]}",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 15,
                    LineHeight = 24,
                    Margin = new Thickness(0, 4, 0, 0),
                    Foreground = ResolveDueBrush(cleanLine, subtext, yellow, red)
                });
                continue;
            }

            var block = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 15,
                LineHeight = 24,
            };

            if (string.IsNullOrWhiteSpace(cleanLine))
            {
                currentStepPanel = null;
                block.Text = "";
                block.LineHeight = 8;
                block.Margin = new Thickness(0, 0, 0, 0);
                block.Foreground = text;
            }
            else if (cleanLine.StartsWith("## ", StringComparison.Ordinal) || cleanLine.StartsWith("### ", StringComparison.Ordinal))
            {
                block.Text = cleanLine.TrimStart('#', ' ');
                block.FontWeight = FontWeight.SemiBold;
                block.FontSize = 17;
                block.LineHeight = 24;
                block.Margin = new Thickness(0, 0, 0, 8);
                block.Foreground = text;
            }
            else if (cleanLine.StartsWith("- ", StringComparison.Ordinal))
            {
                block.Text = $"• {cleanLine[2..]}";
                block.Margin = new Thickness(8, 0, 0, 4);
                block.Foreground = ResolveDueBrush(cleanLine, text, yellow, red);
            }
            else if (MarkdownNumberedRx.IsMatch(cleanLine))
            {
                currentStepPanel = null;
                block.Text = cleanLine;
                block.Margin = new Thickness(8, 0, 0, 4);
                block.Foreground = ResolveDueBrush(cleanLine, text, yellow, red);
            }
            else
            {
                block.Text = cleanLine;
                block.Margin = new Thickness(0, 0, 0, 4);
                block.Foreground = text;
            }

            sectionStack.Children.Add(block);
        }

        FlushSection();
        if (panel.Children.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = markdown,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 15,
                LineHeight = 24,
                Foreground = text
            });
        }

        return panel;
    }

    private static string FormatSuggestedStepLine(string line)
    {
        var formatted = line.Trim();
        formatted = formatted.Replace("（Active:", "\n（Active:", StringComparison.Ordinal);
        formatted = formatted.Replace(" (Active:", "\n(Active:", StringComparison.Ordinal);
        formatted = formatted.Replace("）で、", "）\n- ", StringComparison.Ordinal);
        formatted = formatted.Replace(")で、", ")\n- ", StringComparison.Ordinal);
        return formatted;
    }

    private static string CleanMarkdownLine(string line)
    {
        var cleaned = line.Replace("**", "", StringComparison.Ordinal);
        cleaned = cleaned.Replace("__", "", StringComparison.Ordinal);
        cleaned = cleaned.Replace("`", "", StringComparison.Ordinal);
        return cleaned;
    }

    private static int GetDuePriority(string line)
    {
        var lower = line.ToLowerInvariant();
        if (lower.Contains("due: today") || lower.Contains("overdue"))
            return 2;
        if (lower.Contains("due: in ") || lower.Contains("due: tomorrow"))
            return 1;
        return 0;
    }

    private static IBrush ResolveDueBrush(
        string line,
        IBrush normal,
        IBrush yellow,
        IBrush _red)
    {
        return GetDuePriority(line) >= 1 ? yellow : normal;
    }

    // ===== What's Next =====

    private const string WhatsNextSystemPrompt = """
        You are a productivity assistant for a professional managing multiple parallel projects.
        Your job is to suggest the 3-5 most impactful actions they should take right now.

        ## Output rules
        - Return a JSON array of 3-5 suggestions, ordered by priority (highest first).
        - Each suggestion object:
          {
            "project": "exact project name",
            "action": "concise action (imperative, max 10 words)",
            "reason": "why this matters now (1-2 sentences)",
            "target_file": "relative file path if applicable, or null",
            "category": "task|focus|decision|commit|tension|review"
          }
        - Output ONLY the JSON array. No explanation, no markdown fences.

        ## Priority rules (in order)
        1. Overdue tasks - any task past its due date is highest priority
        2. Today-due tasks - tasks due today
        3. Stale focus - current_focus.md not updated in 7+ days with recent task activity
        4. Uncommitted changes - repos with changes that should be committed
        5. Unrecorded decisions - focus file mentions conclusions/choices without matching decision log
        6. Unresolved tensions - open items in open_issues.md
        7. Upcoming tasks (1-2 days) - tasks due soon

        ## Category mapping
        - "task": Complete an overdue or due-today Asana task
        - "focus": Update current_focus.md (stale or missing)
        - "decision": Record a decision in decision_log
        - "commit": Commit or review uncommitted changes
        - "tension": Address an item in open_issues.md
        - "review": Review or update project_summary.md

        ## Tone
        - Action-oriented, concise
        - Focus on outcomes ("Ship the migration script") not process ("Review the task list")
        - Include specific task/file names when available
        """;

    private sealed class WhatsNextSuggestion
    {
        public string Project { get; set; } = "";
        public string Action { get; set; } = "";
        public string Reason { get; set; } = "";
        public string? TargetFile { get; set; }
        public string Category { get; set; } = "";
    }

    private async void OnWhatsNextClickAsync(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.IsAiEnabled) return;

        var projects = ViewModel.Projects.Select(c => c.Info).ToList();
        if (projects.Count == 0)
        {
            _toastService.ShowError(Loc.Get("Str_Dashboard_NoProjectsForAi"));
            return;
        }

        using var cts = new System.Threading.CancellationTokenSource();
        var loadingWindow = AppDialog.Loading(TopLevel.GetTopLevel(this) as Window, Loc.Get("Str_Dashboard_WhatsNext"), Loc.Get("Str_Dashboard_ReadingTasksAndFocus"), cts.Cancel);
        ShowOverMainWindow(loadingWindow);

        try
        {
            var focusPreviews = await CollectFocusPreviewsAsync(projects, cts.Token);
            var tasks = ViewModel.GetTopTasksForAi(30);
            var tasksDetail = await CollectAsanaTasksDetailAsync(projects, cts.Token);
            var userPrompt = BuildWhatsNextUserPrompt(projects, tasks, focusPreviews, tasksDetail);

            var language = _configService.LoadSettings().LlmLanguage;
            var systemPrompt = language.Equals("English", StringComparison.OrdinalIgnoreCase)
                ? WhatsNextSystemPrompt
                : WhatsNextSystemPrompt + $"\n\nRespond entirely in {language}.";

            var response = await _llmClientService.ChatCompletionAsync(
                systemPrompt, userPrompt, cts.Token);

            var suggestions = ParseWhatsNextResponse(response);

            if (loadingWindow.IsVisible) loadingWindow.Close();
            ShowWhatsNextResultsDialog(suggestions, response);
        }
        catch (OperationCanceledException)
        {
            // ユーザーキャンセル
        }
        catch (InvalidOperationException ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            _toastService.ShowError(Loc.Format("Str_Dashboard_SuggestionsErrorSettingsFormat", ex.Message));
        }
        catch (Exception ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            _toastService.ShowError(Loc.Format("Str_Dashboard_SuggestionsErrorFormat", ex.Message));
        }
    }

    private async Task<Dictionary<string, string>> CollectFocusPreviewsAsync(
        List<ProjectInfo> projects, System.Threading.CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        foreach (var proj in projects)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(proj.FocusFile) || !File.Exists(proj.FocusFile))
            {
                result[proj.Name] = "(no focus file)";
                continue;
            }
            try
            {
                var (content, _) = await _fileEncodingService.ReadFileAsync(proj.FocusFile, ct);
                var preview = content.Length > 500 ? content[..500] : content;
                result[proj.Name] = preview.Replace("\r\n", "\n").Trim();
            }
            catch
            {
                result[proj.Name] = "(error reading focus file)";
            }
        }
        return result;
    }

    /// <summary>
    /// プロジェクトごとに tasks.md を解析し、InProgress タスク (+ description) を返す。
    /// key = project.Name, value = 整形済みテキスト
    /// </summary>
    private async Task<Dictionary<string, string>> CollectAsanaTasksDetailAsync(
        List<ProjectInfo> projects, System.Threading.CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        foreach (var proj in projects)
        {
            ct.ThrowIfCancellationRequested();
            var obsidianNotes = Path.Combine(proj.AiContextPath, "obsidian_notes");
            var sb = new StringBuilder();

            // root tasks.md
            var rootTasksPath = Path.Combine(obsidianNotes, "tasks.md");
            if (File.Exists(rootTasksPath))
                AppendParsedInProgress(rootTasksPath, null, sb);

            // workstream tasks.md
            foreach (var ws in proj.Workstreams.Where(w => !w.IsClosed))
            {
                var wsTasksPath = Path.Combine(obsidianNotes, "workstreams", ws.Id, "tasks.md");
                if (File.Exists(wsTasksPath))
                    AppendParsedInProgress(wsTasksPath, string.IsNullOrWhiteSpace(ws.Label) ? ws.Id : ws.Label, sb);
            }

            var text = sb.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(text))
                result[proj.Name] = text;
        }
        return await Task.FromResult(result);
    }

    private void AppendParsedInProgress(string tasksPath, string? workstreamLabel, StringBuilder sb)
    {
        try
        {
            var parsed = _asanaTaskParser.ParseFile(tasksPath);
            if (parsed.InProgress.Count == 0) return;

            var header = workstreamLabel != null ? $"In Progress [{workstreamLabel}]:" : "In Progress:";
            sb.AppendLine(header);
            foreach (var t in parsed.InProgress)
            {
                var due = t.DueDate != null ? $"  [due: {t.DueDate}]" : "";
                sb.AppendLine($"  - {t.Title}{due}");
                if (!string.IsNullOrWhiteSpace(t.Description))
                    sb.AppendLine($"    (notes: {t.Description})");
            }
        }
        catch
        {
            // best effort
        }
    }

    private static string BuildWhatsNextUserPrompt(
        List<ProjectInfo> projects,
        List<TodayQueueTask> tasks,
        Dictionary<string, string> focusPreviews,
        Dictionary<string, string> tasksDetail)
    {
        var sb = new StringBuilder();
        var today = DateTime.Today;
        sb.AppendLine("## Date");
        sb.AppendLine($"{today:yyyy-MM-dd} ({today:dddd})");
        sb.AppendLine();

        sb.AppendLine("## Today Queue (sorted by priority)");
        if (tasks.Count == 0)
            sb.AppendLine("(no tasks)");
        else
            foreach (var t in tasks)
                sb.AppendLine($"- [{t.ProjectShortName}] {t.DisplayMainTitle} ({t.DueLabel})");
        sb.AppendLine();

        sb.AppendLine("## Project Signals");
        sb.AppendLine();
        foreach (var proj in projects)
        {
            var openIssuesPath = Path.Combine(proj.AiContextContentPath, "open_issues.md");
            int openIssuesCount = 0;
            bool openIssuesExists = File.Exists(openIssuesPath);
            if (openIssuesExists)
            {
                try
                {
                    openIssuesCount = File.ReadAllLines(openIssuesPath)
                        .Count(l => l.TrimStart().StartsWith("- ") || l.TrimStart().StartsWith("* "));
                }
                catch { }
            }

            var latestDecision = proj.DecisionLogDates.Count > 0
                ? proj.DecisionLogDates.Max().ToString("yyyy-MM-dd")
                : "none";

            var focusStale = proj.FocusAge.HasValue && proj.FocusAge > 7 ? " (stale)" : "";
            var uncommittedCount = proj.UncommittedRepoPaths.Count;

            sb.AppendLine($"### {proj.Name}");
            sb.AppendLine($"- Focus age: {(proj.FocusAge.HasValue ? $"{proj.FocusAge}d{focusStale}" : "missing")}");
            sb.AppendLine($"- Uncommitted repos: {uncommittedCount}");
            if (openIssuesExists)
                sb.AppendLine($"- Open issues: yes ({openIssuesCount} items)");
            else
                sb.AppendLine("- Open issues: no");
            sb.AppendLine($"- Recent decisions: {latestDecision}");
            if (focusPreviews.TryGetValue(proj.Name, out var preview) && !string.IsNullOrWhiteSpace(preview))
                sb.AppendLine($"- Focus preview: {preview}");
            if (tasksDetail.TryGetValue(proj.Name, out var detail) && !string.IsNullOrWhiteSpace(detail))
            {
                sb.AppendLine($"- Active tasks (from tasks.md):");
                foreach (var line in detail.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    sb.AppendLine($"  {line}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Instruction");
        sb.AppendLine("Suggest 3-5 highest-priority actions based on the data above.");
        sb.AppendLine("Return JSON array only.");

        return sb.ToString();
    }

    private static List<WhatsNextSuggestion> ParseWhatsNextResponse(string response)
    {
        var json = response.Trim();
        if (json.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            json = json[7..];
        else if (json.StartsWith("```"))
            json = json[3..];
        if (json.EndsWith("```"))
            json = json[..^3];
        json = json.Trim();

        try
        {
            var doc = JsonDocument.Parse(json);
            var suggestions = new List<WhatsNextSuggestion>();
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                suggestions.Add(new WhatsNextSuggestion
                {
                    Project = elem.TryGetProperty("project", out var p) ? p.GetString() ?? "" : "",
                    Action = elem.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "",
                    Reason = elem.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "",
                    TargetFile = elem.TryGetProperty("target_file", out var tf) && tf.ValueKind != JsonValueKind.Null
                        ? tf.GetString() : null,
                    Category = elem.TryGetProperty("category", out var c) ? c.GetString() ?? "" : "",
                });
            }
            return suggestions;
        }
        catch
        {
            return [];
        }
    }

    private void ShowWhatsNextResultsDialog(List<WhatsNextSuggestion> suggestions, string rawResponse)
    {
        var mw = TopLevel.GetTopLevel(this) as MainWindow;
        var (text, subtext) = ResolveDashboardMarkdownTextBrushes(
            AiThemeBrush("color.float"), Application.Current!);

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_WhatsNext"), TopLevel.GetTopLevel(this) as Window, AppDialog.ReadWidth);
        dialog.MaxHeight = Math.Min(dialog.MaxHeight, 640);
        dialog.Add(DialogParts.AiLabel());

        if (suggestions.Count == 0)
        {
            dialog.Add(DialogParts.ReadOnlyText(
                string.IsNullOrWhiteSpace(rawResponse) ? Loc.Get("Str_Dashboard_NoSuggestions") : rawResponse, wrap: true)).MaxHeight = 400;
        }
        for (var i = 0; i < suggestions.Count; i++)
        {
            var suggestion = suggestions[i];
            if (i > 0) dialog.Add(DialogParts.Divider(), gap: 0);
            var row = DialogParts.ResultRow(DialogParts.Text($"{i + 1}", "AppSubtext0"),
                suggestion.Action, suggestion.Project, suggestion.Reason, text, subtext, () =>
                {
                    NavigateToSuggestionDirect(mw, suggestion);
                    mw?.Activate();
                });
            dialog.Add(new Decorator { Child = row }, gap: 0);
        }

        dialog.AddHelper(Loc.Get("Str_Dashboard_ViewDebug")).Click += async (_, _) => await ShowWhatsNextLogDialog(dialog, Loc.Get("Str_Dashboard_WhatsNextDebugLog"), LastLlmLog());
        DialogParts.CopyOnClick(dialog.AddAction(Loc.Get("Str_Dashboard_Copy"), DialogAction.Secondary),
            () => BuildWhatsNextClipboardText(suggestions, rawResponse));
        dialog.AddCancel(Loc.Get("Str_Common_Close"));
        ShowOverMainWindow(dialog);
    }

    // 結果の小窓の上に重ねるので、持ち主にはその小窓を渡す
    private Task ShowWhatsNextLogDialog(Window owner, string title, string message)
        => AppDialog.ForText(owner, title, message, wrap: true).ShowModalAsync();

    private void NavigateToSuggestionDirect(MainWindow? mw, WhatsNextSuggestion suggestion)
    {
        if (mw == null) return;

        var card = ViewModel.Projects.FirstOrDefault(c =>
            string.Equals(c.Info.Name, suggestion.Project, StringComparison.OrdinalIgnoreCase));
        if (card == null) return;

        if (!string.IsNullOrWhiteSpace(suggestion.TargetFile))
        {
            var fullPath = ResolveWhatsNextTargetFile(card.Info, suggestion.TargetFile);
            if (!string.IsNullOrWhiteSpace(fullPath) && File.Exists(fullPath))
            {
                mw.NavigateToEditorAndOpenFile(card.Info, fullPath);
                return;
            }
        }

        mw.NavigateToEditor(card.Info);
    }

    private static string? ResolveWhatsNextTargetFile(ProjectInfo project, string targetFile)
    {
        if (Path.IsPathRooted(targetFile))
            return targetFile;

        var candidate1 = Path.Combine(project.AiContextContentPath, targetFile);
        if (File.Exists(candidate1)) return candidate1;

        var candidate2 = Path.Combine(project.Path, targetFile);
        if (File.Exists(candidate2)) return candidate2;

        return null;
    }

    private static string BuildWhatsNextClipboardText(List<WhatsNextSuggestion> suggestions, string rawResponse)
    {
        if (suggestions.Count == 0)
            return rawResponse;

        var sb = new StringBuilder();
        sb.AppendLine(Loc.Get("Str_Dashboard_WhatsNextClipboardHeader"));
        for (int i = 0; i < suggestions.Count; i++)
        {
            var s = suggestions[i];
            sb.AppendLine($"{i + 1}. [{s.Project}] {s.Action}");
            if (!string.IsNullOrWhiteSpace(s.Reason))
                sb.AppendLine($"   {s.Reason}");
        }
        return sb.ToString().TrimEnd();
    }

    // ===== Plan My Day =====

    private const string PlanMyDaySystemPrompt = """
        You are a daily planning assistant for a professional managing multiple parallel projects.
        Your job is to create a time-blocked plan for today that maximizes productivity and prevents things from falling through the cracks.

        ## Output rules
        - Return a JSON object with this structure:
          {
            "blocks": [
              {
                "period": "morning" | "afternoon" | "late_afternoon",
                "items": [
                  {
                    "project": "exact project name",
                    "action": "concise action (imperative, max 10 words)",
                    "reason": "why today AND why this time slot (1-2 sentences)",
                    "target_file": "relative file path if applicable, or null",
                    "category": "task|focus|decision|commit|tension|meeting_prep|review"
                  }
                ]
              }
            ],
            "overall_advice": "one sentence of overall advice for the day, or null"
          }
        - Output ONLY the JSON object. No explanation, no markdown fences.
        - Generate 4-7 items total across all time blocks.
        - Every time block must have at least 1 item.

        ## Time block principles
        - morning: Deep work, critical decisions, creative tasks. Brain is freshest.
        - afternoon: Meetings, collaborative work, reviews. Lower cognitive demand tasks.
        - late_afternoon: Wrap-up tasks — commits, focus updates, quick maintenance. Closing the loop.

        ## Schedule hint handling
        - If the user provides meeting times, plan around them:
          - Place meeting prep BEFORE the meeting time
          - Place meeting follow-up (notes, decisions) AFTER
          - Protect deep work blocks from meeting interruption
        - If no schedule hint, assume a standard workday.

        ## Planning rules (in priority order)
        1. Overdue tasks — must be in morning block
        2. Today-due tasks — morning or early afternoon
        3. Meeting prep/follow-up — anchored to meeting times
        4. Stale focus (7+ days) — afternoon or late_afternoon
        5. Uncommitted changes — late_afternoon (end-of-day cleanup)
        6. Unresolved tensions (5+ days old) — morning (needs thinking)
        7. Upcoming tasks (1-2 days) — afternoon if time permits
        8. Decision recording — late_afternoon

        ## Day-of-week awareness
        - Monday: Include a "review weekly priorities" item if not already planned
        - Friday: Include a "review and close the week" item (commit, update focus, resolve quick tensions)

        ## Anti-patterns to avoid
        - Do not schedule more than 3 projects in morning (focus fragmentation)
        - Do not put deep thinking tasks after 15:00
        - Do not ignore overdue items regardless of other priorities

        ## Category mapping
        - "task": Complete an Asana task
        - "focus": Update current_focus.md
        - "decision": Record a decision in decision_log
        - "commit": Commit or review uncommitted changes
        - "tension": Address an item in open_issues.md
        - "meeting_prep": Prepare for an upcoming meeting
        - "review": Review status, summary, or weekly priorities

        ## Tone
        - Action-oriented: "Ship the migration script" not "Consider reviewing the task list"
        - Time-aware: explain WHY this time slot specifically
        - Encouraging but realistic: acknowledge heavy days, suggest what to defer if overloaded
        """;

    private sealed class DailyPlan
    {
        public List<DayPeriodBlock> Blocks { get; set; } = [];
        public string? OverallAdvice { get; set; }
    }

    private sealed class DayPeriodBlock
    {
        public string Period { get; set; } = "";   // "morning" | "afternoon" | "late_afternoon"
        public List<DayPlanItem> Items { get; set; } = [];
    }

    private sealed class DayPlanItem
    {
        public string Project { get; set; } = "";
        public string Action { get; set; } = "";
        public string Reason { get; set; } = "";
        public string? TargetFile { get; set; }
        public string Category { get; set; } = "";  // task|focus|decision|commit|tension|meeting_prep|review
    }

    private async void OnTimeBlockClickAsync(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.IsAiEnabled) return;
        await RunPlanMyDayAsync();
    }

    private async Task RunPlanMyDayAsync()
    {
        var scheduleHint = await ShowScheduleHintDialogAsync();
        if (scheduleHint == null) return;  // user cancelled

        using var cts = new System.Threading.CancellationTokenSource();
        var loadingWindow = AppDialog.Loading(TopLevel.GetTopLevel(this) as Window, Loc.Get("Str_Dashboard_PlanningYourDay"), Loc.Get("Str_Dashboard_ReadingTasksAndFocus"), cts.Cancel);
        ShowOverMainWindow(loadingWindow);

        var userPrompt = "";
        try
        {
            var (tasks, focusPreviews, projects, yesterdayStandup, tasksDetail) = await CollectPlanMyDayDataAsync(cts.Token);

            userPrompt = BuildPlanMyDayUserPrompt(tasks, focusPreviews, projects, scheduleHint, yesterdayStandup, tasksDetail);
            var response = await _llmClientService.ChatCompletionAsync(
                PlanMyDaySystemPrompt, userPrompt, cts.Token);

            var plan = ParseDailyPlanResponse(response);

            if (loadingWindow.IsVisible) loadingWindow.Close();
            await ShowPlanMyDayResultDialog(plan, userPrompt, response);
        }
        catch (OperationCanceledException)
        {
            // user cancelled
        }
        catch (InvalidOperationException ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            _toastService.ShowError(Loc.Format("Str_Dashboard_PlanErrorSettingsFormat", ex.Message));
        }
        catch (Exception ex)
        {
            if (loadingWindow.IsVisible) loadingWindow.Close();
            _toastService.ShowError(Loc.Format("Str_Dashboard_PlanErrorFormat", ex.Message));
        }
    }

    private async Task<(List<TodayQueueTask> Tasks, Dictionary<string, string> FocusPreviews, List<ProjectInfo> Projects, string YesterdayStandup, Dictionary<string, string> TasksDetail)> CollectPlanMyDayDataAsync(
        System.Threading.CancellationToken ct)
    {
        var tasks = ViewModel.GetTopTasksForAi(30);
        var projects = ViewModel.Projects.Select(c => c.Info).ToList();
        var focusPreviews = await CollectFocusPreviewsAsync(projects, ct);
        var yesterdayStandup = await ReadYesterdayStandupAsync(ct);
        var tasksDetail = await CollectAsanaTasksDetailAsync(projects, ct);
        return (tasks, focusPreviews, projects, yesterdayStandup, tasksDetail);
    }

    private async Task<string> ReadYesterdayStandupAsync(System.Threading.CancellationToken ct)
    {
        var settings = _configService.LoadSettings();
        if (string.IsNullOrWhiteSpace(settings.ObsidianVaultRoot))
            return "(no standup available)";

        var yesterday = DateTime.Today.AddDays(-1);
        var path = Path.Combine(settings.ObsidianVaultRoot, "standup", $"{yesterday:yyyyMMdd}_standup.md");
        if (!File.Exists(path))
            return "(no standup available)";

        try
        {
            var (content, _) = await _fileEncodingService.ReadFileAsync(path, ct);
            return content.Length > 1000 ? content[..1000] : content;
        }
        catch
        {
            return "(no standup available)";
        }
    }

    private static string BuildPlanMyDayUserPrompt(
        List<TodayQueueTask> tasks,
        Dictionary<string, string> focusPreviews,
        List<ProjectInfo> projects,
        string scheduleHint,
        string yesterdayStandup,
        Dictionary<string, string> tasksDetail)
    {
        var today = DateTime.Today;
        var sb = new StringBuilder();

        sb.AppendLine("## Date");
        sb.AppendLine($"{today:yyyy-MM-dd} ({today:dddd})");
        sb.AppendLine();

        sb.AppendLine("## Schedule hints");
        sb.AppendLine(string.IsNullOrWhiteSpace(scheduleHint) ? "(none)" : scheduleHint);
        sb.AppendLine();

        sb.AppendLine("## Yesterday's standup (for continuity)");
        sb.AppendLine(yesterdayStandup);
        sb.AppendLine();

        sb.AppendLine("## Today Queue (sorted by priority)");
        if (tasks.Count == 0)
            sb.AppendLine("(no tasks)");
        else
            foreach (var t in tasks)
                sb.AppendLine($"- [{t.ProjectShortName}] {t.DisplayMainTitle} ({t.DueLabel})");
        sb.AppendLine();

        sb.AppendLine("## Project Signals");
        sb.AppendLine();
        foreach (var proj in projects)
        {
            var openIssuesPath = Path.Combine(proj.AiContextContentPath, "open_issues.md");
            int openIssuesCount = 0;
            bool openIssuesExists = File.Exists(openIssuesPath);
            if (openIssuesExists)
            {
                try
                {
                    openIssuesCount = File.ReadAllLines(openIssuesPath)
                        .Count(l => l.TrimStart().StartsWith("- ") || l.TrimStart().StartsWith("* "));
                }
                catch { }
            }

            var latestDecision = proj.DecisionLogDates.Count > 0
                ? proj.DecisionLogDates.Max().ToString("yyyy-MM-dd")
                : "none";

            var focusStale = proj.FocusAge.HasValue && proj.FocusAge > 7 ? " (stale)" : "";
            var uncommittedCount = proj.UncommittedRepoPaths.Count;

            sb.AppendLine($"### {proj.Name}");
            sb.AppendLine($"- Focus age: {(proj.FocusAge.HasValue ? $"{proj.FocusAge}d{focusStale}" : "missing")}");
            sb.AppendLine($"- Uncommitted repos: {uncommittedCount}");
            if (openIssuesExists)
                sb.AppendLine($"- Open issues: yes ({openIssuesCount} items)");
            else
                sb.AppendLine("- Open issues: no");
            sb.AppendLine($"- Recent decisions: {latestDecision}");
            sb.AppendLine($"- Active workstreams: {proj.Workstreams.Count}");
            if (focusPreviews.TryGetValue(proj.Name, out var preview) && !string.IsNullOrWhiteSpace(preview))
                sb.AppendLine($"- Focus preview: {preview}");
            if (tasksDetail.TryGetValue(proj.Name, out var detail) && !string.IsNullOrWhiteSpace(detail))
            {
                sb.AppendLine($"- Active tasks (from tasks.md):");
                foreach (var line in detail.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    sb.AppendLine($"  {line}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Instruction");
        sb.AppendLine("Create a time-blocked daily plan based on the data above.");
        sb.AppendLine("Return JSON object only.");

        return sb.ToString();
    }

    private static DailyPlan ParseDailyPlanResponse(string response)
    {
        var json = response.Trim();
        if (json.StartsWith("```json", StringComparison.OrdinalIgnoreCase))
            json = json[7..];
        else if (json.StartsWith("```"))
            json = json[3..];
        if (json.EndsWith("```"))
            json = json[..^3];
        json = json.Trim();

        try
        {
            var doc = JsonDocument.Parse(json);
            var plan = new DailyPlan();

            if (doc.RootElement.TryGetProperty("overall_advice", out var adviceEl) &&
                adviceEl.ValueKind == JsonValueKind.String)
                plan.OverallAdvice = adviceEl.GetString();

            if (doc.RootElement.TryGetProperty("blocks", out var blocksEl) &&
                blocksEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var blockEl in blocksEl.EnumerateArray())
                {
                    var block = new DayPeriodBlock();
                    if (blockEl.TryGetProperty("period", out var periodEl))
                        block.Period = periodEl.GetString() ?? "";

                    if (blockEl.TryGetProperty("items", out var itemsEl) &&
                        itemsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var itemEl in itemsEl.EnumerateArray())
                        {
                            block.Items.Add(new DayPlanItem
                            {
                                Project = itemEl.TryGetProperty("project", out var p) ? p.GetString() ?? "" : "",
                                Action = itemEl.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "",
                                Reason = itemEl.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "",
                                TargetFile = itemEl.TryGetProperty("target_file", out var tf) && tf.ValueKind == JsonValueKind.String ? tf.GetString() : null,
                                Category = itemEl.TryGetProperty("category", out var c) ? c.GetString() ?? "" : "",
                            });
                        }
                    }

                    plan.Blocks.Add(block);
                }
            }

            return plan;
        }
        catch
        {
            return new DailyPlan();
        }
    }

    private async Task ShowPlanMyDayResultDialog(DailyPlan plan, string userPrompt, string rawResponse)
    {
        var mw = TopLevel.GetTopLevel(this) as MainWindow;
        var (text, subtext) = ResolveDashboardMarkdownTextBrushes(
            AiThemeBrush("color.float"), Application.Current!);

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_TodaysPlan"), TopLevel.GetTopLevel(this) as Window, AppDialog.ReadWidth)
        {
            Subtitle = DateTime.Today.ToString("dddd, MMM d, yyyy", CultureInfo.InvariantCulture),
        };
        dialog.MaxHeight = Math.Min(dialog.MaxHeight, 640);
        dialog.AllowResize(480, 200);
        dialog.Add(DialogParts.AiLabel());

        var periodOrder = new[] { "morning", "afternoon", "late_afternoon" };
        static string PeriodLabel(string period) => period switch
        {
            "morning" => Loc.Get("Str_Dashboard_PeriodMorning"),
            "afternoon" => Loc.Get("Str_Dashboard_PeriodAfternoon"),
            "late_afternoon" => Loc.Get("Str_Dashboard_PeriodLateAfternoon"),
            _ => period
        };

        var allBlocks = plan.Blocks.OrderBy(b => Array.IndexOf(periodOrder, b.Period)).ToList();
        if (allBlocks.All(b => b.Items.Count == 0))
        {
            dialog.Add(DialogParts.ReadOnlyText(
                string.IsNullOrWhiteSpace(rawResponse) ? Loc.Get("Str_Dashboard_NoPlanGenerated") : rawResponse, wrap: true)).MaxHeight = 400;
        }
        else
        {
            foreach (var block in allBlocks)
            {
                dialog.Add(DialogParts.Caption(PeriodLabel(block.Period))).FontWeight = FontWeight.SemiBold;
                var isFirst = true;
                foreach (var item in block.Items)
                {
                    if (!isFirst) dialog.Add(DialogParts.Divider(), gap: 0);
                    isFirst = false;
                    var row = DialogParts.ResultRow(DialogParts.Icon(GetCategorySymbol(item.Category)),
                        item.Action, item.Project, item.Reason, text, subtext, () =>
                        {
                            NavigateToPlanItem(mw, item);
                            mw?.Activate();
                        });
                    dialog.Add(new Decorator { Child = row }, gap: 0);
                }
            }

            if (!string.IsNullOrWhiteSpace(plan.OverallAdvice))
            {
                var advice = DialogParts.Text(plan.OverallAdvice);
                advice.Foreground = text;
                dialog.Add(DialogParts.Panel(advice));
            }
        }

        dialog.AddHelper(Loc.Get("Str_Dashboard_ViewDebug")).Click += async (_, _) => await ShowWhatsNextLogDialog(dialog, Loc.Get("Str_Dashboard_PlanMyDayDebugLog"),
            DialogParts.JoinDebugLog(("USER PROMPT", userPrompt), ("RESPONSE", _llmClientService.LastResponse)));
        DialogParts.CopyOnClick(dialog.AddAction(Loc.Get("Str_Dashboard_Copy"), DialogAction.Secondary), () => BuildPlanMyDayClipboardText(plan));

        var obsidianRoot = _configService.LoadSettings().ObsidianVaultRoot;
        if (!string.IsNullOrWhiteSpace(obsidianRoot))
        {
            var saveBtn = dialog.AddAction(Loc.Get("Str_Dashboard_Save"), DialogAction.Secondary);
            ToolTip.SetTip(saveBtn, Loc.Get("Str_Dashboard_SavePlanTooltip"));
            saveBtn.Click += (_, _) =>
            {
                try
                {
                    var planPath = Path.Combine(obsidianRoot, "standup", $"{DateTime.Today:yyyy-MM-dd}_plan.md");
                    _fileEncodingService.WriteFile(planPath, BuildPlanMyDayClipboardText(plan), "UTF-8BOM");
                    saveBtn.Content = Loc.Get("Str_Dashboard_Saved");
                    saveBtn.IsEnabled = false;
                    dialog.ShowError("");
                }
                catch (Exception ex)
                {
                    dialog.ShowError(Loc.Format("Str_Dashboard_PlanSaveErrorFormat", ex.Message));
                }
            };
        }
        dialog.AddCancel(Loc.Get("Str_Common_Close"));
        await dialog.ShowModalAsync();
    }

    private static Symbol GetCategorySymbol(string category) => category switch
    {
        "task"         => Symbol.TaskListSquare,
        "focus"        => Symbol.DocumentEdit,
        "decision"     => Symbol.Gavel,
        "commit"       => Symbol.BranchFork,
        "tension"      => Symbol.Important,
        "meeting_prep" => Symbol.PeopleAudience,
        "review"       => Symbol.Eye,
        _              => Symbol.AlertBadge,
    };

    private void NavigateToPlanItem(MainWindow? mw, DayPlanItem item)
    {
        if (mw == null) return;

        var card = ViewModel.Projects.FirstOrDefault(c =>
            string.Equals(c.Info.Name, item.Project, StringComparison.OrdinalIgnoreCase));
        if (card == null) return;

        if (!string.IsNullOrWhiteSpace(item.TargetFile))
        {
            var fullPath = ResolveWhatsNextTargetFile(card.Info, item.TargetFile);
            if (!string.IsNullOrWhiteSpace(fullPath) && File.Exists(fullPath))
            {
                mw.NavigateToEditorAndOpenFile(card.Info, fullPath);
                return;
            }
        }

        mw.NavigateToEditor(card.Info);
    }

    private static string BuildPlanMyDayClipboardText(DailyPlan plan)
    {
        var today = DateTime.Today;
        var sb = new StringBuilder();
        sb.AppendLine($"# Today's Plan — {today:yyyy-MM-dd} ({today:dddd})");
        sb.AppendLine();

        static string PeriodLabel(string period) => period switch
        {
            "morning" => Loc.Get("Str_Dashboard_PeriodMorning"),
            "afternoon" => Loc.Get("Str_Dashboard_PeriodAfternoon"),
            "late_afternoon" => Loc.Get("Str_Dashboard_PeriodLateAfternoon"),
            _ => period
        };

        foreach (var block in plan.Blocks)
        {
            sb.AppendLine($"## {PeriodLabel(block.Period)}");
            sb.AppendLine();
            foreach (var item in block.Items)
            {
                sb.AppendLine($"- [{item.Project}] {item.Action}");
                if (!string.IsNullOrWhiteSpace(item.Reason))
                    sb.AppendLine($"  {item.Reason}");
            }
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(plan.OverallAdvice))
        {
            sb.AppendLine($"> {plan.OverallAdvice}");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    private (IBrush text, IBrush subtext) ResolveDashboardMarkdownTextBrushes(
        IBrush surfaceBrush,
        IResourceHost resources)
    {
        var fallbackText = AiThemeBrush("AppText");
        var fallbackSubtext = AiThemeBrush("AppSubtext0");

        var settings = _configService.LoadSettings();
        if (!TryParseHexColor(settings.MarkdownRenderTextColor, out var markdownColor))
            return (fallbackText, fallbackSubtext);

        var text = FreezeBrush(new SolidColorBrush(markdownColor));

        var backgroundColor = surfaceBrush is ISolidColorBrush sb
            ? sb.Color
            : Colors.Black;
        var subtextColor = BuildRelativeSubtextColor(markdownColor, backgroundColor);
        var subtext = FreezeBrush(new SolidColorBrush(subtextColor));
        return (text, subtext);
    }

    private static IBrush FreezeBrush(SolidColorBrush brush) => brush.ToImmutable();

    // テーマの色をいまの表示から引く
    private static IBrush AiThemeBrush(string key, IBrush? fallback = null)
        => Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var value) && value is IBrush brush
            ? brush
            : fallback ?? Brushes.Gray;

    // 隠れている窓は持ち主にできないので、そのときは単独で出す
    private void ShowOverMainWindow(Window dialog)
    {
        if (TopLevel.GetTopLevel(this) is Window { IsVisible: true } owner) dialog.Show(owner);
        else dialog.Show();
    }

    private static bool TryParseHexColor(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;

        var raw = hex.Trim();
        if (raw.StartsWith('#')) raw = raw[1..];
        if (raw.Length != 6) return false;

        if (!byte.TryParse(raw[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)) return false;
        if (!byte.TryParse(raw.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)) return false;
        if (!byte.TryParse(raw.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) return false;

        color = Color.FromRgb(r, g, b);
        return true;
    }

    private static Color BuildRelativeSubtextColor(
        Color baseTextColor,
        Color backgroundColor)
    {
        const double initialBlend = 0.28; // 少しだけ背景側へ寄せる
        const double minContrast = 2.4;   // 薄すぎ回避

        var candidate = Blend(baseTextColor, backgroundColor, initialBlend);
        if (GetContrastRatio(candidate, backgroundColor) >= minContrast)
            return candidate;

        // 薄くなりすぎる場合はベース色へ戻してコントラストを確保
        for (var t = 0.24; t >= 0.08; t -= 0.04)
        {
            candidate = Blend(baseTextColor, backgroundColor, t);
            if (GetContrastRatio(candidate, backgroundColor) >= minContrast)
                return candidate;
        }

        return baseTextColor;
    }

    private static Color Blend(
        Color from,
        Color to,
        double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        byte Mix(byte a, byte b) => (byte)Math.Clamp((int)Math.Round(a + ((b - a) * t)), 0, 255);
        return Color.FromRgb(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }

    private static double GetContrastRatio(Color a, Color b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        var bright = Math.Max(la, lb);
        var dark = Math.Min(la, lb);
        return (bright + 0.05) / (dark + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Channel(byte c)
        {
            var v = c / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }

    private string BuildTodayScheduleHint()
    {
        var today = DateTime.Today;
        var dayOfWeek = (int)today.DayOfWeek;
        var daysFromMonday = dayOfWeek == 0 ? 6 : dayOfWeek - 1;
        var weekStart = today.AddDays(-daysFromMonday);

        var blocks = _scheduleService.GetBlocksForWeek(weekStart);
        var lines = new List<string>();

        foreach (var b in blocks
            .Where(b => b.Kind == ScheduleBlockKind.Timed
                     && b.StartAt.HasValue
                     && b.StartAt.Value.Date == today)
            .OrderBy(b => b.StartAt!.Value))
        {
            var start = b.StartAt!.Value;
            var end = start.AddMinutes(b.DurationSlots * 30);
            var label = string.IsNullOrWhiteSpace(b.TitleSnapshot)
                ? b.ProjectShortName
                : $"{b.ProjectShortName} {b.TitleSnapshot}";
            lines.Add($"{start:HH:mm}-{end:HH:mm} {label}");
        }

        foreach (var b in blocks
            .Where(b => b.Kind == ScheduleBlockKind.AllDay
                     && b.StartDate.HasValue && b.StartDate.Value.Date <= today
                     && b.EndDate.HasValue && b.EndDate.Value.Date >= today))
        {
            var label = string.IsNullOrWhiteSpace(b.TitleSnapshot)
                ? b.ProjectShortName
                : $"{b.ProjectShortName} {b.TitleSnapshot}";
            lines.Add(Loc.Format("Str_Dashboard_AllDayHint", label));
        }

        return string.Join("\n", lines);
    }

    private async Task<string?> ShowScheduleHintDialogAsync()
    {
        var input = DialogParts.TextArea(80, BuildTodayScheduleHint());
        input.CaretIndex = input.Text?.Length ?? 0;

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_PlanMyDay"), TopLevel.GetTopLevel(this) as Window);
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_MeetingsOrTimeLimits"), input));

        string? result = null;
        // 欄が複数行なので、Enter は改行のまま
        dialog.AddAction(Loc.Get("Str_Dashboard_PlanMyDay"), DialogAction.Primary).Click += (_, _) =>
        {
            result = input.Text;
            dialog.Accept();
        };
        dialog.AddCancel();
        dialog.Opened += (_, _) => input.Focus();
        await dialog.ShowModalAsync();
        return result;
    }

    private Task<bool> ShowMorningConfirmDialogAsync()
        => AppDialog.ConfirmAsync(TopLevel.GetTopLevel(this) as Window, Loc.Get("Str_Dashboard_PlanYourDayTitle"),
            Loc.Get("Str_Dashboard_PlanYourDayMessage"),
            Loc.Get("Str_Dashboard_PlanMyDay"), isDelete: false, cancelLabel: Loc.Get("Str_Dashboard_NotToday"));

    private static bool ShouldShowMorningAutopilot()
    {
        var now = DateTime.Now;
        if (now.Hour < 6) return false;
        if (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday) return false;
        if (_planMyDayShownToday.HasValue && _planMyDayShownToday.Value.Date == now.Date) return false;
        return true;
    }
}
