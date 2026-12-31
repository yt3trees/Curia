using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using AvaloniaEdit;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Models;
using FluentIcons.Common;

namespace Curia.Mac.Views.Pages;

// Editor の小窓。
public partial class EditorPage
{
    private async Task<string?> ShowSnapshotPickerDialog(List<string> snapshots)
    {
        var dialog = new AppDialog(Loc.Get("Str_Editor_SnapshotPickerTitle"), OwnerWindow) { Subtitle = "current_focus.md" };
        var list = dialog.Add(DialogParts.PickList(Loc.Get("Str_Editor_SnapshotPickerLabel")));
        foreach (var path in snapshots)
            list.Items.Add(DialogParts.PickItem(Path.GetFileNameWithoutExtension(path), path));

        // 今日のものは今の内容に近いので、その前のものを初めに選ぶ
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        list.SelectedIndex = Math.Max(0, snapshots.FindIndex(path =>
            !Path.GetFileNameWithoutExtension(path).Equals(today, StringComparison.OrdinalIgnoreCase)));

        string? result = null;
        void Pick()
        {
            if ((list.SelectedItem as ListBoxItem)?.Tag is not string path) return;
            result = path;
            dialog.Accept();
        }
        dialog.AddAction(Loc.Get("Str_Editor_CompareAction"), DialogAction.Primary, isDefault: true).Click += (_, _) => Pick();
        dialog.AddCancel();
        DialogParts.PickOnDoubleClick(list, Pick);
        dialog.Opened += (_, _) => DialogParts.FocusSelected(list);
        await dialog.ShowModalAsync();
        return result;
    }

    private void ShowScrollableErrorDialog(string title, string message)
        => _ = AppDialog.ForText(OwnerWindow, title, message, wrap: true).ShowModalAsync();

    // -------------------------------------------------------------------------
    // Update Focus
    // -------------------------------------------------------------------------
    private async Task<(bool ok, string? wsId)> ShowWorkstreamSelectionDialogAsync(List<WorkstreamInfo> workstreams)
    {
        var dialog = new AppDialog(Loc.Get("Str_Editor_WorkstreamDialogTitle"), OwnerWindow);
        var list = dialog.Add(DialogParts.PickList(Loc.Get("Str_Editor_WorkstreamListLabel")));
        list.Items.Add(DialogParts.PickItem(Loc.Get("Str_Editor_WholeProject")));
        foreach (var workstream in workstreams)
            list.Items.Add(DialogParts.PickItem(
                string.IsNullOrWhiteSpace(workstream.Label) ? workstream.Id : workstream.Label, workstream.Id));
        list.SelectedIndex = 0;

        (bool ok, string? wsId) result = (false, null);
        void Pick()
        {
            if (list.SelectedItem is not ListBoxItem item) return;
            result = (true, item.Tag as string);
            dialog.Accept();
        }
        dialog.AddAction(Loc.Get("Str_Editor_ContinueAction"), DialogAction.Primary, isDefault: true).Click += (_, _) => Pick();
        dialog.AddCancel();
        DialogParts.PickOnDoubleClick(list, Pick);
        dialog.Opened += (_, _) => DialogParts.FocusSelected(list);
        await dialog.ShowModalAsync();
        return result;
    }

    private Task<(bool apply, string? content)> ShowFocusUpdateProposalDialogAsync(
        FocusUpdateResult proposal, Func<string, string, Task<string>> refineFunc)
    {
        var backupInfo = proposal.BackupStatus == BackupStatus.Created
            ? Loc.Format("Str_Editor_BackupCreatedFormat", Path.GetFileName(proposal.BackupPath))
            : Loc.Get("Str_Editor_BackupSkipped");

        return ProposalReviewDialog.ShowAsync(OwnerWindow, proposal,
            titleText: Loc.Get("Str_Editor_UpdateFocus"), extraInfo: backupInfo, refineFunc: refineFunc);
    }

    // -------------------------------------------------------------------------
    // ファイル名を尋ねる
    // -------------------------------------------------------------------------
    private Task<string?> ShowNewDecisionLogDialog()
        => AskForName(Loc.Get("Str_Editor_NewDecisionLogTitle"), Loc.Get("Str_Editor_NewDecisionLogLabel"), Loc.Get("Str_Editor_CreateLogAction"));

    private Task<string?> ShowNewObsidianNoteDialog()
        => AskForName(Loc.Get("Str_Editor_AddObsidianNoteTitle"), Loc.Get("Str_Editor_AddObsidianNoteLabel"), Loc.Get("Str_Editor_AddNoteAction"));

    private async Task<string?> AskForName(string title, string label, string actionLabel)
    {
        var input = DialogParts.Input();
        var dialog = new AppDialog(title, OwnerWindow);
        var field = dialog.Add(new DialogField(label, input));
        dialog.AddAction(actionLabel, DialogAction.Primary, isDefault: true).Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                field.ShowError(Loc.Get("Str_Editor_EnterFileName"));
                field.FocusInput();
                return;
            }
            dialog.Accept();
        };
        dialog.AddCancel();
        input.TextChanged += (_, _) => field.ClearError();
        dialog.Opened += (_, _) => input.Focus();
        return await dialog.ShowModalAsync() ? input.Text : null;
    }

    // -------------------------------------------------------------------------
    // AI Decision Log - 入力
    // -------------------------------------------------------------------------
    private async Task<AiDecisionLogInputResult?> ShowAiDecisionLogInputDialogAsync(
        List<DetectedDecision> candidates, string? prefillText)
    {
        AiDecisionLogInputResult? result = null;
        var dialog = new AppDialog(Loc.Get("Str_Editor_NewDecisionLogTitle"), OwnerWindow, AppDialog.ReadWidth);

        var inputBox = DialogParts.TextArea(96, prefillText ?? "");
        var inputField = dialog.Add(new DialogField(Loc.Get("Str_Editor_WhatWasDecided"), inputBox));

        // ---- Status ----
        var confirmedRadio = new RadioButton
        {
            Content = Loc.Get("Str_Editor_StatusConfirmed"), IsChecked = true, FontSize = 14, Margin = new Thickness(0, 0, 16, 0),
        };
        var tentativeRadio = new RadioButton { Content = Loc.Get("Str_Editor_StatusTentative"), FontSize = 14 };
        dialog.Add(new DialogField(Loc.Get("Str_Editor_StatusLabel"), confirmedRadio,
            new StackPanel { Orientation = Orientation.Horizontal, Children = { confirmedRadio, tentativeRadio } }));

        // ---- Trigger ----
        var triggerCombo = DialogParts.Combo(
            new ComboBoxItem { Content = Loc.Get("Str_Editor_TriggerSolo"), Tag = "Solo decision" },
            new ComboBoxItem { Content = Loc.Get("Str_Editor_TriggerAiSession"), Tag = "AI session" },
            new ComboBoxItem { Content = Loc.Get("Str_Editor_TriggerMeeting"), Tag = "Meeting" });
        triggerCombo.Width = 240;
        triggerCombo.HorizontalAlignment = HorizontalAlignment.Left;
        dialog.Add(new DialogField(Loc.Get("Str_Editor_TriggerLabel"), triggerCombo));

        // ---- 添付ファイル ----
        var attachedFiles = new List<string>();
        var attachedList = new StackPanel();
        var attachButton = DialogParts.Button(Loc.Get("Str_Editor_AttachFiles"));
        attachButton.HorizontalAlignment = HorizontalAlignment.Left;
        dialog.Add(new DialogField(Loc.Get("Str_Editor_FilesOptional"), attachButton, attachButton, attachedList));
        attachButton.Click += async (_, _) =>
        {
            var picked = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = true,
                FileTypeFilter = FileTypes(Loc.Get("Str_Editor_FileFilterTextMarkdown")),
            });
            foreach (var file in picked.Select(f => f.TryGetLocalPath()).OfType<string>())
            {
                if (attachedFiles.Contains(file)) continue;
                attachedFiles.Add(file);

                var name = DialogParts.Text(Path.GetFileName(file));
                ToolTip.SetTip(name, file);
                var remove = DialogParts.IconButton(Symbol.Dismiss, Loc.Format("Str_Editor_RemoveAttachmentFormat", name.Text));
                var row = DialogParts.WithTrailing(name, remove);
                row.Margin = new Thickness(0, 4, 0, 0);
                remove.Click += (_, _) =>
                {
                    attachedFiles.Remove(file);
                    attachedList.Children.Remove(row);
                    attachButton.Focus();
                };
                attachedList.Children.Add(row);
            }
        };

        // ---- 最近の変更から見つけた候補 ----
        var candidateChecks = new List<(CheckBox Check, DetectedDecision Candidate)>();
        if (candidates.Count > 0)
        {
            dialog.Add(DialogParts.AiLabel(Loc.Get("Str_Editor_DetectedByAi")));
            foreach (var candidate in candidates)
            {
                var check = DialogParts.Check("", candidate.IsSelected);
                check.Content = DialogParts.Text(candidate.Status == "tentative"
                    ? Loc.Format("Str_Editor_CandidateTentativeFormat", candidate.Summary)
                    : candidate.Summary);
                check.Click += (_, _) => inputField.ClearError();
                candidateChecks.Add((check, candidate));
                dialog.Add(check, gap: 8);
            }
        }

        var generateButton = dialog.AddAction(Loc.Get("Str_Editor_GenerateDraft"), DialogAction.Primary);
        var blankButton = dialog.AddAction(Loc.Get("Str_Editor_UseBlankTemplate"), DialogAction.Secondary);
        dialog.AddCancel();
        DialogParts.PressOnCtrlEnter(inputBox, generateButton);
        inputBox.TextChanged += (_, _) => inputField.ClearError();

        generateButton.Click += (_, _) =>
        {
            var selected = candidateChecks.Where(c => c.Check.IsChecked == true).Select(c => c.Candidate).ToList();
            if (string.IsNullOrWhiteSpace(inputBox.Text) && selected.Count == 0)
            {
                inputField.ShowError(candidates.Count > 0
                    ? Loc.Get("Str_Editor_DecisionRequiredWithCandidates")
                    : Loc.Get("Str_Editor_DecisionRequired"));
                inputField.FocusInput();
                return;
            }
            foreach (var candidate in selected) candidate.IsSelected = true;

            result = new AiDecisionLogInputResult
            {
                UseBlankTemplate = false,
                UserInput = (inputBox.Text ?? "").Trim(),
                Status = confirmedRadio.IsChecked == true ? "Confirmed" : "Tentative",
                Trigger = (triggerCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Solo decision",
                SelectedCandidates = selected,
                AttachedFilePaths = [.. attachedFiles],
            };
            dialog.Accept();
        };
        blankButton.Click += (_, _) =>
        {
            result = new AiDecisionLogInputResult { UseBlankTemplate = true };
            dialog.Accept();
        };

        dialog.Opened += (_, _) => inputBox.Focus();
        await dialog.ShowModalAsync();
        return result;
    }

    /// <summary>Windows の形式 (名前|*.a;*.b|...) のフィルターを直す。</summary>
    private static List<FilePickerFileType> FileTypes(string filter)
    {
        var parts = filter.Split('|');
        var types = new List<FilePickerFileType>();
        for (var i = 0; i + 1 < parts.Length; i += 2)
            types.Add(new FilePickerFileType(parts[i]) { Patterns = parts[i + 1].Split(';') });
        return types;
    }

    // -------------------------------------------------------------------------
    // AI Decision Log - 確認
    // -------------------------------------------------------------------------
    private Task<(bool save, string? content, string? fileName, bool removeTension)>
        ShowDecisionLogPreviewDialogAsync(DecisionLogDraftResult draft, Func<string, string, Task<string>> refineFunc)
    {
        var tcs = new TaskCompletionSource<(bool save, string? content, string? fileName, bool removeTension)>();
        var currentContent = draft.DraftContent;
        var owner = OwnerWindow;

        var dialog = new AppDialog(Loc.Get("Str_Editor_ReviewDecisionLogTitle"), owner, AppDialog.WideWidth);
        dialog.Add(DialogParts.AiLabel());

        var fileNameBox = DialogParts.Input(draft.SuggestedFileName);
        var extension = DialogParts.Text(".md", "AppSubtext0");
        dialog.Add(new DialogField(Loc.Get("Str_Editor_FileNameLabel"), fileNameBox, DialogParts.WithTrailing(fileNameBox, extension)), gap: 12);

        var viewer = ProposalReviewDialog.CreateViewer(currentContent, MarkdownHighlighting.Definition);
        viewer.ShowLineNumbers = true;
        dialog.Fill(ProposalReviewDialog.WrapViewer(viewer), 680);
        dialog.AllowResize(520, 440);

        var saveButton = dialog.AddAction(Loc.Get("Str_Editor_SaveLogAction"), DialogAction.Secondary);
        dialog.AddCancel();
        dialog.AddHelper(Loc.Get("Str_Editor_ViewDebug")).Click += async (_, _) => await AppDialog.ForText(dialog, Loc.Get("Str_Editor_AiDebugLogTitle"),
            DialogParts.JoinDebugLog(
                (Loc.Get("Str_Editor_DebugSystemPrompt"), draft.DebugSystemPrompt),
                (Loc.Get("Str_Editor_DebugUserPrompt"), draft.DebugUserPrompt),
                (Loc.Get("Str_Editor_DebugResponse"), draft.DebugResponse)), wrap: true).ShowModalAsync();

        ProposalReviewDialog.AddRefineRow(dialog, Loc.Get("Str_Editor_RefinePlaceholder"), saveButton,
            async instructions => viewer.Text = currentContent = await refineFunc(currentContent, instructions));

        // 解決した項目がある場合だけ、open_issues.md から外すかを選べる
        CheckBox? removeTension = null;
        if (!string.IsNullOrWhiteSpace(draft.ResolvedTension))
        {
            removeTension = dialog.AddBelow(DialogParts.Check(""));
            removeTension.Content = DialogParts.Text(Loc.Format("Str_Editor_RemoveResolvedItemFormat", draft.ResolvedTension));
        }

        saveButton.Click += (_, _) =>
        {
            var fileName = (fileNameBox.Text ?? "").Trim();
            tcs.TrySetResult((true, currentContent, fileName.Length == 0 ? null : fileName,
                removeTension?.IsChecked == true));
            dialog.Accept();
        };
        dialog.Closed += (_, _) =>
        {
            tcs.TrySetResult((false, null, null, false));
            owner?.Activate();
        };

        ShowModeless(dialog, owner);
        return tcs.Task;
    }

    private static void ShowModeless(AppDialog dialog, Window? owner)
    {
        if (owner != null) dialog.Show(owner);
        else dialog.Show();
        dialog.Activate();
    }

    // -------------------------------------------------------------------------
    // Meeting Notes Import - 入力
    // -------------------------------------------------------------------------
    private async Task<MeetingNotesInputResult?> ShowMeetingNotesInputDialogAsync(
        ProjectInfo project, List<WorkstreamInfo> workstreams)
    {
        MeetingNotesInputResult? result = null;
        var dialog = new AppDialog(Loc.Get("Str_Editor_ImportMeetingNotesTitle"), OwnerWindow, AppDialog.ReadWidth)
        {
            Subtitle = project.Name,
        };

        ComboBox? workstreamCombo = null;
        if (workstreams.Count > 0)
        {
            workstreamCombo = DialogParts.Combo(new ComboBoxItem { Content = Loc.Get("Str_Editor_General") });
            foreach (var workstream in workstreams)
                workstreamCombo.Items.Add(new ComboBoxItem { Content = workstream.Label, Tag = workstream.Id });
            dialog.Add(new DialogField(Loc.Get("Str_Editor_WorkstreamLabel"), workstreamCombo));
        }
        else
        {
            dialog.Add(DialogParts.Caption(Loc.Get("Str_Editor_WorkstreamGeneralCaptionFormat")));
        }

        var notesBox = DialogParts.TextArea(200);
        var notesField = dialog.Add(new DialogField(Loc.Get("Str_Editor_MeetingNotesLabel"), notesBox));
        dialog.Add(DialogParts.Caption(Loc.Get("Str_Editor_MeetingNotesHint")), gap: 4);

        var analyzeButton = dialog.AddAction(Loc.Get("Str_Editor_AnalyzeNotes"), DialogAction.Primary);
        dialog.AddCancel();
        dialog.AskBeforeDiscard(() => !string.IsNullOrWhiteSpace(notesBox.Text));
        DialogParts.PressOnCtrlEnter(notesBox, analyzeButton);
        notesBox.TextChanged += (_, _) => notesField.ClearError();

        analyzeButton.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(notesBox.Text))
            {
                notesField.ShowError(Loc.Get("Str_Editor_PasteNotesFirst"));
                notesField.FocusInput();
                return;
            }
            result = new MeetingNotesInputResult
            {
                MeetingNotes = notesBox.Text.Trim(),
                WorkstreamId = (workstreamCombo?.SelectedItem as ComboBoxItem)?.Tag as string,
            };
            dialog.Accept();
        };

        dialog.Opened += (_, _) => notesBox.Focus();
        await dialog.ShowModalAsync();
        return result;
    }

    // -------------------------------------------------------------------------
    // Meeting Notes Import - 確認
    // -------------------------------------------------------------------------
    private async Task<bool> ShowMeetingNotesPreviewDialogAsync(
        MeetingAnalysisResult analysisResult, ProjectInfo project, string? workstreamId)
    {
        // Asana のプロジェクト一覧を先に読む
        var (gids, wsMap) = _captureService.LoadAsanaProjectGids(project);
        var asanaProjectMetas = new List<AsanaProjectMeta>();
        if (gids.Count > 0)
        {
            using var metaCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            foreach (var gid in gids)
                asanaProjectMetas.Add(await _captureService.FetchProjectMetaAsync(gid, metaCts.Token)
                                      ?? new AsanaProjectMeta { Gid = gid, Name = "" });
        }
        // 初めに選ぶのは Personal Project の先頭。workstream の対応があればそちら
        var personalGids = _captureService.GetPersonalProjectGids();
        string? defaultProjectGid = personalGids.Count > 0 ? personalGids[0] : null;
        if (!string.IsNullOrWhiteSpace(workstreamId) && wsMap.TryGetValue(workstreamId, out var mapped))
            defaultProjectGid = mapped;

        var sectionCache = new Dictionary<string, List<AsanaSectionMeta>>();
        async Task<List<AsanaSectionMeta>> LoadSectionsAsync(string projectGid)
        {
            if (sectionCache.TryGetValue(projectGid, out var cached)) return cached;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var sections = await _captureService.FetchSectionsAsync(projectGid, cts.Token);
            sectionCache[projectGid] = sections;
            return sections;
        }
        if (defaultProjectGid != null) await LoadSectionsAsync(defaultProjectGid);
        var defaultProjectMeta = asanaProjectMetas.FirstOrDefault(m => m.Gid == defaultProjectGid);

        // 案件の別名はセクションの自動選択に使う
        var ankenAliases = _captureService.LoadAnkenAliases(project);

        var tcs = new TaskCompletionSource<bool>();
        var owner = OwnerWindow;

        var decisionCount = analysisResult.Decisions.Count;
        var focusCount = analysisResult.FocusUpdate.RecentContext.Count + analysisResult.FocusUpdate.NextActions.Count;
        var tensionCount = analysisResult.Tensions.OpenQuestions.Count + analysisResult.Tensions.Concerns.Count;
        var taskCount = analysisResult.AsanaTasks.Tasks.Count;

        var dialog = new AppDialog(Loc.Get("Str_Editor_ReviewMeetingNotesTitle"), owner, AppDialog.WideWidth)
        {
            Subtitle = $"{project.Name} · {DateTime.Now.ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)}",
        };
        dialog.Add(DialogParts.AiLabel());

        // まとまりごとに、入れるかどうかのチェックを先頭に置く
        static CheckBox GroupCheck(string label, bool isSelected, bool hasItems, Action<bool> onChange)
        {
            var check = DialogParts.Check(label, isSelected && hasItems);
            check.IsEnabled = hasItems;
            check.Click += (_, _) => onChange(check.IsChecked == true);
            return check;
        }
        static TextEditor MarkdownViewer(string content, double maxHeight)
        {
            var viewer = ProposalReviewDialog.CreateViewer(content, MarkdownHighlighting.Definition);
            viewer.MaxHeight = maxHeight;
            return viewer;
        }

        // ---- Decisions ----
        var decisionsPage = new StackPanel();
        if (decisionCount == 0)
            decisionsPage.Children.Add(DialogParts.Text(Loc.Get("Str_Editor_NoDecisionsFound"), "AppSubtext0"));
        foreach (var decision in analysisResult.Decisions)
        {
            var check = DialogParts.Check("", decision.IsSelected);
            check.Content = DialogParts.Text(decision.Title);
            check.Click += (_, _) => decision.IsSelected = check.IsChecked == true;
            var row = DialogParts.WithTrailing(check, DialogParts.Badge(decision.Status));
            row.Margin = new Thickness(0, 4, 0, 0);

            var draftPanel = ProposalReviewDialog.WrapViewer(
                MarkdownViewer(Curia.Services.MeetingNotesService.BuildDecisionLogContent(decision), 200));
            draftPanel.IsVisible = false;
            var toggle = DialogParts.Named(DialogParts.Button(Loc.Get("Str_Editor_ShowDraft"), "TextButton"),
                Loc.Format("Str_Editor_ShowDraftOfFormat", decision.Title));
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Margin = new Thickness(16, 0, 0, 4);
            toggle.Click += (_, _) =>
            {
                draftPanel.IsVisible = !draftPanel.IsVisible;
                toggle.Content = draftPanel.IsVisible ? Loc.Get("Str_Editor_HideDraft") : Loc.Get("Str_Editor_ShowDraft");
            };
            decisionsPage.Children.Add(row);
            decisionsPage.Children.Add(toggle);
            decisionsPage.Children.Add(draftPanel);
        }

        // ---- Focus ----
        var focusPage = new DockPanel();
        var focusCheck = GroupCheck(Loc.Get("Str_Editor_UpdateCurrentFocus"), analysisResult.FocusUpdate.IsSelected, focusCount > 0,
            selected => analysisResult.FocusUpdate.IsSelected = selected);
        focusCheck.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(focusCheck, Dock.Top);
        focusPage.Children.Add(focusCheck);
        if (!string.IsNullOrWhiteSpace(analysisResult.FocusUpdate.ProposedContent))
        {
            var focusDiff = new DiffView();
            focusDiff.Show(analysisResult.FocusUpdate.CurrentContent, analysisResult.FocusUpdate.ProposedContent);
            focusPage.Children.Add(focusDiff.Panel);
        }
        else
        {
            var none = DialogParts.Text(focusCount == 0 ? Loc.Get("Str_Editor_NoFocusUpdatesFound") : "", "AppSubtext0");
            none.VerticalAlignment = VerticalAlignment.Top;
            focusPage.Children.Add(none);
        }

        // ---- Open issues ----
        var issuesPage = new StackPanel();
        issuesPage.Children.Add(GroupCheck(Loc.Get("Str_Editor_AddToOpenIssues"), analysisResult.Tensions.IsSelected,
            analysisResult.Tensions.HasItems, selected => analysisResult.Tensions.IsSelected = selected));
        if (!analysisResult.Tensions.HasItems)
        {
            issuesPage.Children.Add(DialogParts.Text(Loc.Get("Str_Editor_NoOpenIssuesFound"), "AppSubtext0"));
        }
        else
        {
            if (string.IsNullOrWhiteSpace(analysisResult.Tensions.CurrentContent))
                issuesPage.Children.Add(DialogParts.Caption(Loc.Get("Str_Editor_OpenIssuesNotExist")));
            if (!string.IsNullOrWhiteSpace(analysisResult.Tensions.AppendContent))
            {
                var panel = ProposalReviewDialog.WrapViewer(MarkdownViewer(analysisResult.Tensions.AppendContent, 320));
                panel.Margin = new Thickness(0, 8, 0, 0);
                issuesPage.Children.Add(panel);
            }
        }

        // ---- Asana tasks (タスクごとのプロジェクト、セクション、期限) ----
        var tasksPage = new StackPanel();
        tasksPage.Children.Add(GroupCheck(Loc.Get("Str_Editor_AddToTasksMd"), analysisResult.AsanaTasks.IsSelected,
            analysisResult.AsanaTasks.HasItems, selected => analysisResult.AsanaTasks.IsSelected = selected));

        void PopulateTaskSectionCombo(ComboBox combo, List<AsanaSectionMeta> sections, MeetingAsanaTask task)
        {
            combo.Items.Clear();
            combo.Items.Add(new AsanaSectionMeta { Gid = "", Name = Loc.Get("Str_Editor_NoneOption") });
            foreach (var section in sections) combo.Items.Add(section);
            combo.IsEnabled = true;

            var match = sections.FirstOrDefault(s =>
                ankenAliases.Any(a => string.Equals(s.Name, a, StringComparison.OrdinalIgnoreCase)));
            if (match != null)
            {
                combo.SelectedItem = match;
                task.SectionGid = match.Gid;
                task.SectionName = match.Name;
            }
            else
            {
                combo.SelectedIndex = 0;
            }
        }

        if (!analysisResult.AsanaTasks.HasItems)
            tasksPage.Children.Add(DialogParts.Text(Loc.Get("Str_Editor_NoTasksFound"), "AppSubtext0"));

        foreach (var task in analysisResult.AsanaTasks.Tasks)
        {
            var check = DialogParts.Check("", task.IsSelected);
            check.Content = DialogParts.Text(task.Title);
            check.Click += (_, _) => task.IsSelected = check.IsChecked == true;
            Control row = task.Priority is "High" or "Medium" or "Low"
                ? DialogParts.WithTrailing(check, DialogParts.Badge(task.Priority))
                : check;
            tasksPage.Children.Add(new Decorator { Child = row, Margin = new Thickness(0, 12, 0, 0) });

            var details = new StackPanel { Margin = new Thickness(28, 0, 0, 0) };
            tasksPage.Children.Add(details);
            if (!string.IsNullOrWhiteSpace(task.Notes))
            {
                var notes = DialogParts.Text(task.Notes, "AppSubtext0");
                notes.Margin = new Thickness(0, 0, 0, 8);
                details.Children.Add(notes);
            }

            var projectCombo = DialogParts.Combo();
            projectCombo.ItemTemplate = new FuncDataTemplate<AsanaProjectMeta>((m, _) => new TextBlock { Text = m?.DisplayLabel });
            var sectionCombo = DialogParts.Combo();
            sectionCombo.ItemTemplate = new FuncDataTemplate<AsanaSectionMeta>((m, _) => new TextBlock { Text = m?.DisplayLabel });
            sectionCombo.IsEnabled = false;
            var due = new DueDateInput(hasShortcuts: false);

            details.Children.Add(DialogParts.Columns(
                new DialogField(Loc.Get("Str_Editor_Project"), projectCombo), new DialogField(Loc.Get("Str_Editor_SectionField"), sectionCombo)));
            due.Field.Margin = new Thickness(0, 12, 0, 0);
            details.Children.Add(due.Field);

            if (asanaProjectMetas.Count == 0)
            {
                // Asana の設定がないと、プロジェクトも期限も使われない
                projectCombo.Items.Add(new AsanaProjectMeta { Gid = "", Name = Loc.Get("Str_Editor_NoAsanaConfig") });
                projectCombo.SelectedIndex = 0;
                projectCombo.IsEnabled = false;
                due.Field.IsEnabled = false;
                continue;
            }

            foreach (var meta in asanaProjectMetas) projectCombo.Items.Add(meta);

            // プロジェクトを選び直したらセクションを読む
            projectCombo.SelectionChanged += async (_, _) =>
            {
                if (projectCombo.SelectedItem is not AsanaProjectMeta selected || string.IsNullOrEmpty(selected.Gid))
                {
                    sectionCombo.Items.Clear();
                    sectionCombo.Items.Add(new AsanaSectionMeta { Gid = "", Name = Loc.Get("Str_Editor_NoneOption") });
                    sectionCombo.SelectedIndex = 0;
                    sectionCombo.IsEnabled = false;
                    task.ProjectGid = "";
                    task.ProjectName = "";
                    return;
                }
                task.ProjectGid = selected.Gid;
                task.ProjectName = selected.Name;
                task.SectionGid = "";
                task.SectionName = "";

                sectionCombo.IsEnabled = false;
                sectionCombo.Items.Clear();
                sectionCombo.Items.Add(new AsanaSectionMeta { Gid = "", Name = Loc.Get("Str_Editor_Loading") });
                sectionCombo.SelectedIndex = 0;

                var sections = await LoadSectionsAsync(selected.Gid);
                PopulateTaskSectionCombo(sectionCombo, sections, task);
            };
            sectionCombo.SelectionChanged += (_, _) =>
            {
                var selected = sectionCombo.SelectedItem as AsanaSectionMeta;
                task.SectionGid = selected?.Gid ?? "";
                task.SectionName = selected?.Name ?? "";
            };
            // 日付と時刻は、変えたものだけを反映する (時刻は時か分を選び直したときに入る)
            DateTime? lastDate = null;
            var lastTime = "09:00";
            due.Changed += () =>
            {
                if (due.Date != lastDate)
                {
                    lastDate = due.Date;
                    task.DueOn = lastDate?.ToString("yyyy-MM-dd") ?? "";
                }
                if (!due.HasTime) task.DueTime = "";
                else if (due.Time != lastTime) task.DueTime = lastTime = due.Time;
            };

            // 初めのプロジェクトを選んでおく (上の SelectionChanged がセクションを入れる)
            if (defaultProjectMeta != null) projectCombo.SelectedItem = defaultProjectMeta;
        }

        // ---- 切り替えとボタン ----
        Control[] pages =
            [DialogParts.Scroll(decisionsPage), focusPage, DialogParts.Scroll(issuesPage), DialogParts.Scroll(tasksPage)];
        var host = new Decorator { Child = pages[0] };
        dialog.Add(DialogParts.Segments(Loc.Get("Str_Editor_SectionsAutomation"),
            [Loc.Format("Str_Editor_TabDecisionsFormat", decisionCount), Loc.Format("Str_Editor_TabFocusFormat", focusCount),
             Loc.Format("Str_Editor_TabOpenIssuesFormat", tensionCount), Loc.Format("Str_Editor_TabAsanaTasksFormat", taskCount)],
            index => host.Child = pages[index]), gap: 12);
        dialog.Fill(host, 680);
        dialog.AllowResize(560, 440);

        var applyButton = dialog.AddAction(Loc.Get("Str_Editor_ApplySelected"), DialogAction.Secondary);
        dialog.AddCancel();
        dialog.AddHelper(Loc.Get("Str_Editor_ViewDebug")).Click += async (_, _) => await AppDialog.ForText(dialog, Loc.Get("Str_Editor_AiDebugLogTitle"),
            DialogParts.JoinDebugLog(
                (Loc.Get("Str_Editor_DebugSystemPrompt"), analysisResult.DebugSystemPrompt),
                (Loc.Get("Str_Editor_DebugUserPrompt"), analysisResult.DebugUserPrompt),
                (Loc.Get("Str_Editor_DebugResponse"), analysisResult.DebugResponse)), wrap: false).ShowModalAsync();

        applyButton.Click += (_, _) =>
        {
            tcs.TrySetResult(true);
            dialog.Accept();
        };
        dialog.Closed += (_, _) =>
        {
            tcs.TrySetResult(false);
            owner?.Activate();
        };

        ShowModeless(dialog, owner);
        return await tcs.Task;
    }
}
