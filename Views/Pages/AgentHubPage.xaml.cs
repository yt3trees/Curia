using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.IO;
using System.Text.RegularExpressions;
using Wpf.Ui.Controls;
using MediaBrushes = System.Windows.Media.Brushes;
using Win32OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Win32SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.ViewModels;
using Curia.Views.Controls;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace Curia.Views.Pages;

public partial class AgentHubPage : WpfUserControl, INavigableView<AgentHubViewModel>
{
    private sealed record FrontmatterFieldDoc(string Field, string Type, string Required, string Description);

    public AgentHubViewModel ViewModel { get; }
    private readonly LlmClientService _llmClientService;


    public AgentHubPage(AgentHubViewModel viewModel, LlmClientService llmClientService)
    {
        ViewModel = viewModel;
        _llmClientService = llmClientService;
        DataContext = ViewModel;
        InitializeComponent();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.EnsureInitializedAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AgentHubPage] Initialization failed: {ex}");
        }
    }

    private void OnImportClick(object sender, RoutedEventArgs e) => MoreMenu.Open(sender);

    // 狭い画面では、配布の表の幅を残して左を縮める
    private void OnContentSizeChanged(object sender, SizeChangedEventArgs e)
        => LibraryColumn.MaxWidth = Math.Max(LibraryColumn.MinWidth, e.NewSize.Width - 48 - 24 - 308);

    // ─── Copy to all projects ─────────────────────────────────────────────

    private async void OnCopyToAllProjectsClick(object sender, RoutedEventArgs e)
    {
        var plan = await ViewModel.BuildCopyToAllPlanAsync();
        if (plan != null && ConfirmCopyToAll(plan))
            await ViewModel.CopyToAllProjectsAsync(plan);
    }

    private bool ConfirmCopyToAll(AgentHubViewModel.CopyToAllPlan plan)
    {
        var projects = plan.Projects.Count == 1 ? "1 project" : $"{plan.Projects.Count} projects";
        var dialog = new AppDialog($"Copy these settings to {projects}?", Window.GetWindow(this)) { ShowsCloseButton = false };
        var place = string.IsNullOrWhiteSpace(plan.TargetSubPath) ? "" : $" It uses the folder {plan.TargetSubPath} in each project.";
        dialog.Add(DialogParts.Text($"Every project in the list gets the same settings as the table.{place}")).TextWrapping = TextWrapping.Wrap;

        void AddList(string title, IReadOnlyList<string> lines)
        {
            var body = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            var heading = DialogParts.Text(title);
            heading.FontWeight = FontWeights.SemiBold;
            heading.Margin = new Thickness(0, 0, 0, 4);
            body.Children.Add(heading);
            foreach (var line in lines.Count > 0 ? lines : ["-"])
            {
                var row = DialogParts.Text(line);
                row.TextWrapping = TextWrapping.Wrap;
                body.Children.Add(row);
            }
            dialog.Add(DialogParts.Panel(new ScrollViewer
            {
                Content = body, MaxHeight = 152, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            }));
        }
        AddList("Install", plan.Installs);
        AddList("Remove", plan.Removes);
        var removed = plan.InstalledNow switch
        {
            0 => "Nothing on the Remove list is installed now.",
            1 => "1 item on the Remove list is installed now and will be deleted. This can’t be undone.",
            _ => $"{plan.InstalledNow} items on the Remove list are installed now and will be deleted. This can’t be undone.",
        };
        dialog.Add(DialogParts.Text(removed)).TextWrapping = TextWrapping.Wrap;

        dialog.AddAction($"Copy to {projects}", plan.InstalledNow > 0 ? DialogAction.Delete : DialogAction.Primary)
            .Click += (_, _) => dialog.Accept();
        var cancel = dialog.AddCancel();
        dialog.Loaded += (_, _) => cancel.Focus();
        return dialog.ShowDialog() == true;
    }

    // ─── Tab switching ────────────────────────────────────────────────────

    private void OnAgentsTabClick(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectedLibraryTab = Curia.ViewModels.LibraryTab.Agents;
    }

    private void OnRulesTabClick(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectedLibraryTab = Curia.ViewModels.LibraryTab.Rules;
    }

    private void OnSkillsTabClick(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectedLibraryTab = Curia.ViewModels.LibraryTab.Skills;
    }

    private void OnProjectScopeRadioClick(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectedScopeType = DeploymentScopeType.Project;
    }

    private void OnGlobalScopeRadioClick(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectedScopeType = DeploymentScopeType.Global;
    }

    private void OnFolderScopeRadioClick(object sender, RoutedEventArgs e)
    {
        ViewModel.SelectedScopeType = DeploymentScopeType.Folder;
    }

    private void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select folder to deploy agents/skills into",
            Multiselect = false
        };
        if (!string.IsNullOrWhiteSpace(ViewModel.FolderPath) && Directory.Exists(ViewModel.FolderPath))
            dialog.InitialDirectory = ViewModel.FolderPath;
        if (dialog.ShowDialog() != true) return;
        ViewModel.FolderPath = dialog.FolderName;
    }

    // ─── Library list selection ───────────────────────────────────────────

    private void OnAgentSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.SelectedAgentDefinition != null)
        {
            RuleListBox.UnselectAll();
            SkillListBox.UnselectAll();
        }
    }

    private void OnRuleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.SelectedRuleDefinition != null)
        {
            AgentListBox.UnselectAll();
            SkillListBox.UnselectAll();
        }
    }

    // ─── Library list selection ───────────────────────────────────────────

    private void OnSkillSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel.SelectedSkillDefinition != null)
        {
            AgentListBox.UnselectAll();
            RuleListBox.UnselectAll();
        }
    }

    private void OnSkillListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src &&
            ItemsControl.ContainerFromElement(SkillListBox, src) is ListBoxItem)
            OnEditSkillClick(sender, e);
    }

    // ─── + New unified button ─────────────────────────────────────────────

    private void OnNewItemClick(object sender, RoutedEventArgs e)
    {
        switch (ViewModel.SelectedLibraryTab)
        {
            case Curia.ViewModels.LibraryTab.Agents:
                OnNewAgentClick(sender, e);
                break;
            case Curia.ViewModels.LibraryTab.Rules:
                OnNewRuleClick(sender, e);
                break;
            case Curia.ViewModels.LibraryTab.Skills:
                OnNewSkillClick(sender, e);
                break;
        }
    }

    // ─── Agent CRUD buttons ───────────────────────────────────────────────

    private async void OnNewAgentClick(object sender, RoutedEventArgs e)
    {
        var result = await ShowItemDialogAsync("New agent", "", "", "", "", "", "", "", true);
        if (result == null) return;
        ViewModel.SaveAgent(
            null,
            result.Name,
            result.Description,
            result.Content,
            result.FrontmatterClaude,
            result.FrontmatterCodex,
            result.FrontmatterCopilot,
            result.FrontmatterGemini);
    }

    private async void OnEditAgentClick(object sender, RoutedEventArgs e)
    {
        var def = ViewModel.SelectedAgentDefinition;
        if (def == null) return;

        var (body, fmExtra) = ViewModel.GetAgentContentForEdit(def);
        var result = await ShowItemDialogAsync(
            "Edit agent",
            def.Name,
            def.Description,
            body,
            fmExtra,
            def.FrontmatterCodex,
            def.FrontmatterCopilot,
            def.FrontmatterGemini,
            true);
        if (result == null) return;
        ViewModel.SaveAgent(
            def.Id,
            result.Name,
            result.Description,
            result.Content,
            result.FrontmatterClaude,
            result.FrontmatterCodex,
            result.FrontmatterCopilot,
            result.FrontmatterGemini);
    }

    private void OnAgentListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src &&
            ItemsControl.ContainerFromElement(AgentListBox, src) is ListBoxItem)
            OnEditAgentClick(sender, e);
    }

    private void OnRuleListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src &&
            ItemsControl.ContainerFromElement(RuleListBox, src) is ListBoxItem)
            OnEditRuleClick(sender, e);
    }

    private void OnEditSelectedClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedAgentDefinition != null)
        {
            OnEditAgentClick(sender, e);
            return;
        }

        if (ViewModel.SelectedRuleDefinition != null)
        {
            OnEditRuleClick(sender, e);
            return;
        }

        if (ViewModel.SelectedSkillDefinition != null)
        {
            OnEditSkillClick(sender, e);
        }
    }

    private void OnDeleteAgentClick(object sender, RoutedEventArgs e)
    {
        var def = ViewModel.SelectedAgentDefinition;
        if (def == null) return;

        if (ConfirmDelete(def.Name, "Delete agent"))
            ViewModel.DeleteAgent(def.Id);
    }

    // ─── Rule CRUD buttons ────────────────────────────────────────────────

    private async void OnNewRuleClick(object sender, RoutedEventArgs e)
    {
        var result = await ShowItemDialogAsync("New context rule", "", "", "", "", "", "", "", false);
        if (result == null) return;
        ViewModel.SaveRule(null, result.Name, result.Description, result.Content);
    }

    private void OnDeleteSelectedClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedAgentDefinition != null)
        {
            OnDeleteAgentClick(sender, e);
            return;
        }

        if (ViewModel.SelectedRuleDefinition != null)
        {
            OnDeleteRuleClick(sender, e);
            return;
        }

        if (ViewModel.SelectedSkillDefinition != null)
        {
            OnDeleteSkillClick(sender, e);
        }
    }

    private async void OnEditRuleClick(object sender, RoutedEventArgs e)
    {
        var def = ViewModel.SelectedRuleDefinition;
        if (def == null) return;

        var content = ViewModel.SelectedPreviewContent;
        var result = await ShowItemDialogAsync("Edit context rule", def.Name, def.Description, content, "", "", "", "", false);
        if (result == null) return;
        ViewModel.SaveRule(def.Id, result.Name, result.Description, result.Content);
    }

    private void OnDeleteRuleClick(object sender, RoutedEventArgs e)
    {
        var def = ViewModel.SelectedRuleDefinition;
        if (def == null) return;

        if (ConfirmDelete(def.Name, "Delete rule"))
            ViewModel.DeleteRule(def.Id);
    }

    // ─── Skill CRUD buttons ───────────────────────────────────────────────

    private async void OnNewSkillClick(object sender, RoutedEventArgs e)
    {
        var result = await ShowSkillDialogAsync("New skill", "", "", "");
        if (result == null) return;
        ViewModel.SaveSkill(null, result.Value.Name, result.Value.Description, result.Value.Content);
    }

    private async void OnEditSkillClick(object sender, RoutedEventArgs e)
    {
        var def = ViewModel.SelectedSkillDefinition;
        if (def == null) return;

        var isReadOnly = def.IsBuiltIn;
        var content = ViewModel.GetSkillContentForEdit(def);
        var result = await ShowSkillDialogAsync(
            isReadOnly ? "View built-in skill" : "Edit skill",
            def.Name,
            def.Description,
            content,
            def.ContentDirectory,
            isReadOnly);
        if (result == null) return;
        if (isReadOnly) return;
        ViewModel.SaveSkill(def.Id, result.Value.Name, result.Value.Description, result.Value.Content);
    }

    private void OnDeleteSkillClick(object sender, RoutedEventArgs e)
    {
        var def = ViewModel.SelectedSkillDefinition;
        if (def == null || def.IsBuiltIn) return;

        if (ConfirmDelete(def.Name, "Delete skill"))
            ViewModel.DeleteSkill(def.Id);
    }

    // ─── Skill dialog ─────────────────────────────────────────────────────

    private sealed record ParsedSkillMarkdown(
        string Name,
        string Description,
        List<string> ParameterLines,
        string Body);

    private record struct SkillDialogResult(string Name, string Description, string Content);

    private Task<SkillDialogResult?> ShowSkillDialogAsync(
        string title,
        string name,
        string description,
        string content,
        string? skillFolderPath = null,
        bool isReadOnly = false)
    {
        var parsed = ParseSkillMarkdown(content);
        var nameBox = DialogParts.Input(string.IsNullOrWhiteSpace(parsed.Name) ? name : parsed.Name);
        var descriptionBox = DialogParts.Input(string.IsNullOrWhiteSpace(parsed.Description) ? description : parsed.Description);
        var parametersBox = DialogParts.TextArea(56, string.Join(Environment.NewLine, parsed.ParameterLines), mono: true);
        parametersBox.TextWrapping = TextWrapping.NoWrap;
        var contentBox = CreateContentBox(parsed.Body.TrimStart('\r', '\n'));
        System.Windows.Controls.TextBox[] boxes = [nameBox, descriptionBox, parametersBox, contentBox];
        foreach (var box in boxes) box.IsReadOnly = isReadOnly;

        var dialog = new AppDialog(title, Window.GetWindow(this), AppDialog.ReadWidth);
        var nameField = dialog.Add(new DialogField(isReadOnly ? "Name" : "Name (required)", nameBox));
        dialog.Add(new DialogField("Description", descriptionBox));
        dialog.Add(new DialogField("Other parameters", parametersBox));
        FillContent(dialog, "SKILL.md content (body only)", contentBox);

        var openFolder = dialog.AddHelper("Open folder");
        openFolder.IsEnabled = !string.IsNullOrEmpty(skillFolderPath) && Directory.Exists(skillFolderPath);
        openFolder.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(skillFolderPath) && Directory.Exists(skillFolderPath))
                Process.Start("explorer.exe", skillFolderPath);
        };

        SkillDialogResult? result = null;
        if (!isReadOnly)
        {
            var saveButton = dialog.AddAction("Save skill", DialogAction.Primary);
            DialogParts.PressOnCtrlEnter(dialog, saveButton);
            nameBox.TextChanged += (_, _) => nameField.ClearError();
            saveButton.Click += (_, _) =>
            {
                if (!RequireName(nameField, nameBox)) return;
                var markdown = BuildSkillMarkdown(nameBox.Text.Trim(), descriptionBox.Text.Trim(),
                    parametersBox.Text, contentBox.Text, parsed.ParameterLines);
                result = new SkillDialogResult(nameBox.Text.Trim(), descriptionBox.Text.Trim(), markdown);
                dialog.Accept();
            };
            var before = boxes.Select(box => box.Text).ToList();
            dialog.AskBeforeDiscard(() => !before.SequenceEqual(boxes.Select(box => box.Text)));
        }
        dialog.AddCancel(isReadOnly ? "Close" : "Cancel");
        dialog.Loaded += (_, _) => nameBox.Focus();
        dialog.ShowDialog();
        return Task.FromResult(result);
    }

    private static System.Windows.Controls.TextBox CreateContentBox(string text)
    {
        var box = DialogParts.TextArea(double.NaN, text, mono: true);
        box.MinHeight = 120;
        return box;
    }

    /// <summary>本文の欄を、窓の残りの高さいっぱいに広げる。</summary>
    private static void FillContent(AppDialog dialog, string label, System.Windows.Controls.TextBox contentBox)
    {
        var caption = DialogParts.Text(label);
        caption.Margin = new Thickness(0, 4, 0, 4);
        DockPanel.SetDock(caption, Dock.Top);
        dialog.Fill(new DockPanel { Children = { caption, DialogParts.Named(contentBox, label) } }, 720);
        dialog.AllowResize(480, 560);
    }

    private static bool RequireName(DialogField field, System.Windows.Controls.TextBox box)
    {
        if (!string.IsNullOrWhiteSpace(box.Text)) return true;
        field.ShowError("Enter a name.");
        field.FocusInput();
        return false;
    }

    private static ParsedSkillMarkdown ParseSkillMarkdown(string rawContent)
    {
        if (string.IsNullOrEmpty(rawContent))
            return new ParsedSkillMarkdown("", "", [], "");

        var match = Regex.Match(
            rawContent,
            @"\A---\r?\n(?<fm>[\s\S]*?)\r?\n---\r?\n?",
            RegexOptions.CultureInvariant);

        if (!match.Success)
            return new ParsedSkillMarkdown("", "", [], rawContent);

        var frontmatter = match.Groups["fm"].Value;
        var body = rawContent[match.Length..];
        var name = "";
        var description = "";
        var parameters = new List<string>();

        foreach (var line in frontmatter.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                continue;

            var idx = trimmed.IndexOf(':');
            if (idx <= 0)
            {
                parameters.Add(trimmed);
                continue;
            }

            var key = trimmed[..idx].Trim();
            var value = trimmed[(idx + 1)..].Trim();
            value = UnquoteYaml(value);

            if (key.Equals("name", StringComparison.OrdinalIgnoreCase))
                name = value;
            else if (key.Equals("description", StringComparison.OrdinalIgnoreCase))
                description = value;
            else
                parameters.Add(trimmed);
        }

        return new ParsedSkillMarkdown(name, description, parameters, body);
    }

    private static string BuildSkillMarkdown(
        string name,
        string description,
        string parameterText,
        string body,
        List<string> _)
    {
        var lines = new List<string>
        {
            $"name: {QuoteYaml(name)}",
            $"description: {QuoteYaml(description)}"
        };

        foreach (var rawLine in parameterText.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed == "---")
                continue;

            var idx = trimmed.IndexOf(':');
            if (idx > 0)
            {
                var key = trimmed[..idx].Trim();
                if (key.Equals("name", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("description", StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            lines.Add(trimmed);
        }

        var normalizedBody = body.TrimStart('\r', '\n');
        return $"---\n{string.Join("\n", lines)}\n---\n\n{normalizedBody}";
    }

    private static string UnquoteYaml(string value)
    {
        if (value.Length >= 2 &&
            ((value.StartsWith('"') && value.EndsWith('"')) ||
             (value.StartsWith('\'') && value.EndsWith('\''))))
        {
            return value[1..^1];
        }
        return value;
    }

    private static string QuoteYaml(string value)
    {
        var escaped = value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return $"\"{escaped}\"";
    }

    // ─── Other buttons ────────────────────────────────────────────────────


    private void OnExportLibraryZipClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Win32SaveFileDialog
        {
            Filter = "ZIP (*.zip)|*.zip",
            FileName = $"agent_hub_library_{DateTime.Now:yyyyMMdd_HHmm}.zip",
            AddExtension = true,
            DefaultExt = ".zip"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            ViewModel.ExportLibraryZip(dialog.FileName);
            ViewModel.StatusMessage = $"{ViewModel.ScopeStatusLabel} / Exported library ZIP: {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"Export error: {ex.Message}";
        }
    }

    private void OnImportFromDirectoryClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select directory containing agents and/or skills",
            Multiselect = false
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var result = ViewModel.ImportFromDirectory(dialog.FolderName);
            ViewModel.StatusMessage = result.Errors.Count > 0
                ? $"Import: {result.ToStatusMessage()} — {string.Join("; ", result.Errors)}"
                : $"Import from directory: {result.ToStatusMessage()}";
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"Import directory error: {ex.Message}";
        }
    }

    private void OnImportLibraryZipClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Win32OpenFileDialog
        {
            Filter = "ZIP (*.zip)|*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            ViewModel.ImportLibraryZip(dialog.FileName);
            ViewModel.StatusMessage = $"{ViewModel.ScopeStatusLabel} / Imported library ZIP: {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"Import ZIP error: {ex.Message}";
        }
    }

    private async void OnAiBuilderClick(object sender, RoutedEventArgs e)
    {
        var ai = await ShowAiBuilderInputDialogAsync();
        if (ai == null) return;

        try
        {
            var dialogTitle = ai.Value.IsAgent ? "Review the new agent" : "Review the new rule";
            var result = await ShowItemDialogAsync(dialogTitle, ai.Value.Name, ai.Value.Description, ai.Value.Content, "", "", "", "", ai.Value.IsAgent, isAiDraft: true);
            if (result == null) { ViewModel.StatusMessage = "AI Builder cancelled"; return; }
            if (ai.Value.IsAgent)
            {
                ViewModel.SaveAgent(null, result.Name, result.Description, result.Content,
                    result.FrontmatterClaude, result.FrontmatterCodex, result.FrontmatterCopilot, result.FrontmatterGemini);
            }
            else
            {
                ViewModel.SaveRule(null, result.Name, result.Description, result.Content);
            }
            ViewModel.StatusMessage = $"AI Builder: saved '{result.Name}'";
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"AI Builder error: {ex.Message}";
        }
    }

    // ─── Dialog helpers ───────────────────────────────────────────────────

    private record ItemDialogResult(
        string Name,
        string Description,
        string Content,
        string FrontmatterClaude,
        string FrontmatterCodex,
        string FrontmatterCopilot,
        string FrontmatterGemini);

    private Task<ItemDialogResult?> ShowItemDialogAsync(
        string title,
        string name,
        string description,
        string content,
        string frontmatterClaude,
        string frontmatterCodex,
        string frontmatterCopilot,
        string frontmatterGemini,
        bool isAgentDialog,
        bool isAiDraft = false)
    {
        var nameBox = DialogParts.Input(name);
        var descriptionBox = DialogParts.Input(description);
        var contentBox = CreateContentBox(content);

        var dialog = new AppDialog(title, Window.GetWindow(this), AppDialog.ReadWidth);
        if (isAiDraft) dialog.Add(DialogParts.AiLabel());
        var nameField = dialog.Add(new DialogField("Name (required)", nameBox));
        dialog.Add(new DialogField("Description", descriptionBox));

        // ツールごとの設定。切り替えても、書いた内容は残す
        string[] targets = ["Claude", "Codex", "Copilot", "Gemini"];
        string[] examples =
        [
            "tools: Read, Glob, Grep\nmodel: sonnet\npermissionMode: default\nmaxTurns: 30",
            "model = \"gpt-5.4-mini\"\nmodel_reasoning_effort = \"medium\"\nsandbox_mode = \"read-only\"\nnickname_candidates = [\"Mapper\", \"Scout\"]",
            "tools:\n  - read_file\n  - find_text\nmodel: gpt-5.4-mini",
            "tools:\n  - \"*\"\nmodel: gemini-3-preview\ntemperature: 0.2",
        ];
        string[] frontmatter =
            [frontmatterClaude ?? "", frontmatterCodex ?? "", frontmatterCopilot ?? "", frontmatterGemini ?? ""];
        if (isAgentDialog)
        {
            var target = 0;
            var frontmatterBox = DialogParts.TextArea(96, frontmatter[0], mono: true);
            var example = new System.Windows.Controls.TextBlock { Text = examples[0] };
            frontmatterBox.TextChanged += (_, _) => frontmatter[target] = frontmatterBox.Text;

            var help = DialogParts.IconButton(SymbolRegular.QuestionCircle20, "Show frontmatter field reference");
            help.Click += (_, _) => ShowFrontmatterHelpDialog(dialog);
            var switcher = DialogParts.WithTrailing(DialogParts.Segments("Frontmatter target", targets, index =>
            {
                target = index;
                example.Text = examples[index];
                frontmatterBox.Text = frontmatter[index];
            }), help);
            switcher.Margin = new Thickness(0, 0, 0, 8);
            dialog.Add(new DialogField("Agent config (frontmatter or TOML, optional)", frontmatterBox,
                switcher, DialogParts.WithExample(frontmatterBox, example)));
        }
        FillContent(dialog, "Content (Markdown)", contentBox);

        ItemDialogResult? result = null;
        var saveButton = dialog.AddAction(isAgentDialog ? "Save agent" : "Save rule", DialogAction.Primary);
        dialog.AddCancel();
        DialogParts.PressOnCtrlEnter(dialog, saveButton);
        nameBox.TextChanged += (_, _) => nameField.ClearError();
        saveButton.Click += (_, _) =>
        {
            if (!RequireName(nameField, nameBox)) return;
            result = new ItemDialogResult(nameBox.Text.Trim(), descriptionBox.Text.Trim(), contentBox.Text,
                frontmatter[0], frontmatter[1], frontmatter[2], frontmatter[3]);
            dialog.Accept();
        };

        string[] Entered() => [nameBox.Text, descriptionBox.Text, contentBox.Text, .. frontmatter];
        var before = Entered();
        dialog.AskBeforeDiscard(() => isAiDraft || !before.SequenceEqual(Entered()));
        dialog.Loaded += (_, _) => nameBox.Focus();
        dialog.ShowDialog();
        return Task.FromResult(result);
    }

    private bool ConfirmDelete(string name, string actionLabel)
        => AppDialog.Confirm(Window.GetWindow(this), $"Delete “{name}”?",
            "It is removed from the library. This can’t be undone.", actionLabel, isDelete: true);

    private Task<(string Name, string Description, string Content, bool IsAgent)?> ShowAiBuilderInputDialogAsync()
    {
        var agentRadio = new System.Windows.Controls.RadioButton
        {
            Content = "Agent", IsChecked = true, FontSize = 14, Margin = new Thickness(0, 0, 16, 0)
        };
        var ruleRadio = new System.Windows.Controls.RadioButton { Content = "Context rule", FontSize = 14 };
        var input = DialogParts.TextArea(96);

        var dialog = new AppDialog("Create with AI", Window.GetWindow(this), AppDialog.ReadWidth);
        dialog.Add(new DialogField("Type", agentRadio,
            new StackPanel { Orientation = Orientation.Horizontal, Children = { agentRadio, ruleRadio } }));
        var field = dialog.Add(new DialogField("What is it for?", input));
        dialog.Add(DialogParts.Caption("For example, “A strict C# code reviewer focused on SOLID principles”"), gap: 4);

        var generateButton = dialog.AddAction("Generate", DialogAction.Primary);
        var cancelButton = dialog.AddCancel();
        DialogParts.PressOnCtrlEnter(input, generateButton);
        input.TextChanged += (_, _) => field.ClearError();
        dialog.AskBeforeDiscard(() => !string.IsNullOrWhiteSpace(input.Text));

        void SetBusy(bool busy)
        {
            generateButton.Content = busy ? "Generating..." : "Generate";
            generateButton.IsEnabled = cancelButton.IsEnabled = !busy;
            input.IsEnabled = agentRadio.IsEnabled = ruleRadio.IsEnabled = !busy;
        }

        (string Name, string Description, string Content, bool IsAgent)? result = null;
        generateButton.Click += async (_, _) =>
        {
            dialog.ShowError("");
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                field.ShowError("Describe what it is for.");
                field.FocusInput();
                return;
            }

            var isAgent = agentRadio.IsChecked == true;
            SetBusy(true);
            try
            {
                var systemPrompt = isAgent
                    ? "Generate a sub-agent definition based on the user's description.\n" +
                      "IMPORTANT: Do NOT include any folder paths, directory restrictions,\n" +
                      "or working directory references. Define only the role, skills, and best practices.\n\n" +
                      "Respond with a single JSON object (no markdown fences) with exactly these fields:\n" +
                      "- \"name\": concise slug in lowercase-with-hyphens (e.g. \"strict-csharp-reviewer\")\n" +
                      "- \"description\": one sentence describing when to use this agent\n" +
                      "- \"content\": the full Markdown agent definition (role, trigger conditions, skills, best practices)"
                    : "Generate a context rule definition (coding conventions, guidelines, or instructions for AI coding assistants).\n" +
                      "IMPORTANT: Do NOT include any folder paths or directory restrictions.\n\n" +
                      "Respond with a single JSON object (no markdown fences) with exactly these fields:\n" +
                      "- \"name\": concise slug in lowercase-with-hyphens (e.g. \"typescript-strict-conventions\")\n" +
                      "- \"description\": one sentence describing what this rule enforces\n" +
                      "- \"content\": the full Markdown rule content (conventions, rationale, examples)";
                var raw = await _llmClientService.ChatCompletionAsync(systemPrompt, input.Text.Trim(), CancellationToken.None);

                var json = raw.Trim();
                if (json.StartsWith("```"))
                {
                    var firstNewline = json.IndexOf('\n');
                    var lastFence = json.LastIndexOf("```");
                    if (firstNewline >= 0 && lastFence > firstNewline)
                        json = json[(firstNewline + 1)..lastFence].Trim();
                }
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var root = doc.RootElement;
                result = (
                    root.GetProperty("name").GetString() ?? "",
                    root.GetProperty("description").GetString() ?? "",
                    root.GetProperty("content").GetString() ?? "",
                    isAgent
                );
                dialog.Accept();
            }
            catch (Exception ex)
            {
                SetBusy(false);
                dialog.ShowError($"It couldn’t be generated. {ex.Message}");
            }
        };

        dialog.Loaded += (_, _) => input.Focus();
        dialog.ShowDialog();
        return Task.FromResult(result);
    }

    private static void ShowFrontmatterHelpDialog(Window owner)
    {
        var claudeDocs = new List<FrontmatterFieldDoc>
        {
            new("name", "string", "Yes", "Unique identifier using lowercase letters and hyphens."),
            new("description", "string", "Yes", "Description used by Claude to decide delegation."),
            new("tools", "array/string", "No", "Tools the sub-agent can use. Inherits all tools if omitted."),
            new("disallowedTools", "array/string", "No", "Tools to block. Removed from inherited or explicit tool list."),
            new("model", "string", "No", "Model: sonnet, opus, haiku, full model ID, or inherit."),
            new("permissionMode", "string", "No", "Permission mode: default, acceptEdits, dontAsk, bypassPermissions, or plan."),
            new("maxTurns", "number", "No", "Maximum agent turns before the sub-agent stops."),
            new("skills", "array", "No", "Skills injected into context; parent skills are not inherited."),
            new("mcpServers", "array/object", "No", "Configured server names or inline server definitions."),
            new("hooks", "object", "No", "Lifecycle hooks scoped to this sub-agent."),
            new("memory", "string", "No", "Persistent memory scope: user, project, or local."),
            new("background", "boolean", "No", "Run this sub-agent as a background task if true."),
            new("effort", "string", "No", "Effort level: low, medium, high, max."),
            new("isolation", "string", "No", "Set worktree to run in an isolated temporary git worktree."),
            new("initialPrompt", "string", "No", "Auto-sent first turn when used as main session agent.")
        };
        var codexDocs = new List<FrontmatterFieldDoc>
        {
            new("name", "string", "Yes", "Agent name Codex uses when spawning or referring to this agent."),
            new("description", "string", "Yes", "Human-facing guidance for when Codex should use this agent."),
            new("developer_instructions", "string", "Yes", "Core instructions that define the agent behavior."),
            new("nickname_candidates", "string[]", "No", "Optional pool of display nicknames for spawned agents."),
            new("model", "string", "No", "Optional model override (e.g. gpt-5.4-mini)."),
            new("model_reasoning_effort", "string", "No", "Reasoning effort override (low/medium/high/xhigh)."),
            new("sandbox_mode", "string", "No", "Sandbox mode override (for example read-only).")
        };
        var geminiDocs = new List<FrontmatterFieldDoc>
        {
            new("name", "string", "Yes", "Unique identifier (slug) used as the tool name for the agent."),
            new("description", "string", "Yes", "Short description used by the main agent to decide invocation."),
            new("kind", "string", "No", "local (default) or remote."),
            new("tools", "array", "No", "Allowed tool names. Supports wildcards (*, mcp_*, mcp_server_*)."),
            new("model", "string", "No", "Specific model override (for example gemini-3-preview)."),
            new("temperature", "number", "No", "Model temperature (0.0 - 2.0)."),
            new("max_turns", "number", "No", "Maximum conversation turns for this agent."),
            new("timeout_mins", "number", "No", "Execution timeout in minutes.")
        };
        var copilotDocs = new List<FrontmatterFieldDoc>
        {
            new("name", "string", "No", "Display name for the custom agent."),
            new("description", "string", "Yes", "Description of purpose and capabilities."),
            new("target", "string", "No", "Target environment (vscode or github-copilot)."),
            new("tools", "list/string", "No", "Tool names. Comma-separated string or YAML array."),
            new("model", "string", "No", "Model override; inherits default when unset."),
            new("disable-model-invocation", "boolean", "No", "Disable automatic invocation by Copilot coding agent."),
            new("user-invocable", "boolean", "No", "Whether users can manually select this agent."),
            new("infer", "boolean", "No", "Retired; use disable-model-invocation and user-invocable."),
            new("mcp-servers", "object", "No", "Additional MCP servers/tools (not used in VS Code agent mode)."),
            new("metadata", "object", "No", "Arbitrary string key/value annotations.")
        };

        var table = new System.Windows.Controls.DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserResizeRows = false,
            IsReadOnly = true,
            HeadersVisibility = System.Windows.Controls.DataGridHeadersVisibility.Column,
            GridLinesVisibility = System.Windows.Controls.DataGridGridLinesVisibility.None,
            Background = MediaBrushes.Transparent,
            BorderThickness = new Thickness(0),
            RowHeaderWidth = 0,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ColumnHeaderStyle = (Style)Application.Current.FindResource("TableColumnHeader"),
            ItemsSource = claudeDocs,
        };
        // 説明が折り返すので、行の高さは中身に合わせる
        var rowStyle = new Style(typeof(System.Windows.Controls.DataGridRow), (Style)Application.Current.FindResource("TableDataGridRow"));
        rowStyle.Setters.Add(new Setter(HeightProperty, double.NaN));
        rowStyle.Setters.Add(new Setter(MinHeightProperty, 40d));
        table.RowStyle = rowStyle;
        // 列見出しと左端をそろえるため、セル側の余白をなくす
        var cellStyle = new Style(typeof(System.Windows.Controls.DataGridCell), (Style)Application.Current.FindResource(typeof(System.Windows.Controls.DataGridCell)));
        cellStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(0)));
        cellStyle.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0)));
        table.CellStyle = cellStyle;

        void AddColumn(string header, System.Windows.Controls.DataGridLength width)
        {
            var text = new Style(typeof(System.Windows.Controls.TextBlock));
            text.Setters.Add(new Setter(System.Windows.Controls.TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            text.Setters.Add(new Setter(System.Windows.Controls.TextBlock.LineHeightProperty, 20d));
            text.Setters.Add(new Setter(MarginProperty, new Thickness(8, 8, 8, 8)));
            table.Columns.Add(new System.Windows.Controls.DataGridTextColumn
            {
                Header = header, Binding = new System.Windows.Data.Binding(header), Width = width, ElementStyle = text,
            });
        }
        AddColumn(nameof(FrontmatterFieldDoc.Field), new(216));
        AddColumn(nameof(FrontmatterFieldDoc.Type), new(112));
        AddColumn(nameof(FrontmatterFieldDoc.Required), new(80));
        AddColumn(nameof(FrontmatterFieldDoc.Description), new(1, System.Windows.Controls.DataGridLengthUnitType.Star));

        var dialog = new AppDialog("Frontmatter fields", owner, AppDialog.WideWidth);
        List<FrontmatterFieldDoc>[] docs = [claudeDocs, codexDocs, copilotDocs, geminiDocs];
        dialog.Add(DialogParts.Segments("Tool", ["Claude", "Codex", "Copilot", "Gemini"], index => table.ItemsSource = docs[index]));
        dialog.Fill(table, 620);
        dialog.AllowResize(640, 420);
        dialog.AddCancel("Close");
        dialog.ShowDialog();
    }
}
