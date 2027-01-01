using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Curia.Helpers;
using Curia.Mac.Views.Controls;
using Curia.Models;
using Curia.Platform;
using Curia.Services;
using Curia.ViewModels;

namespace Curia.Mac.Views.Pages;

public partial class DashboardPage
{
    private static async Task<string?> ShowPomodoroEndChoiceDialogAsync(Window owner)
    {
        string? result = null;
        // メインウィンドウを隠しているときは、AppDialog が画面の中央に出す
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_PomodoroEndTitle"), owner)
        {
            ShowsCloseButton = false,
        };
        dialog.Add(DialogParts.Text(Loc.Get("Str_Dashboard_PomodoroEndMessage")));

        void AddChoice(string label, DialogAction kind, string value)
            => dialog.AddAction(label, kind).Click += (_, _) => { result = value; dialog.Accept(); };
        AddChoice(Loc.Get("Str_Dashboard_FinishedEarly"), DialogAction.Primary, "early");
        AddChoice(Loc.Get("Str_Dashboard_Interrupted"), DialogAction.Secondary, "interrupt");
        var cancel = dialog.AddCancel(Loc.Get("Str_Dashboard_KeepGoing"));
        dialog.Opened += (_, _) => cancel.Focus();
        await dialog.ShowModalAsync();
        return result;
    }

    private sealed class RepoStatusDialogItem
    {
        public string RelativePath { get; init; } = ".";
        public string FullPath { get; init; } = "";
        public int TotalCount { get; init; }
        public int StagedCount { get; init; }
        public int ModifiedCount { get; init; }
        public int UntrackedCount { get; init; }
        public int ConflictCount { get; init; }
        public string Details { get; init; } = "";

        public string SummaryText
        {
            get
            {
                var parts = new List<string> { Loc.Format("Str_Dashboard_RepoChangesFormat", TotalCount) };
                if (StagedCount > 0) parts.Add(Loc.Format("Str_Dashboard_RepoSuffixStagedFormat", StagedCount));
                if (ModifiedCount > 0) parts.Add(Loc.Format("Str_Dashboard_RepoSuffixModifiedFormat", ModifiedCount));
                if (UntrackedCount > 0) parts.Add(Loc.Format("Str_Dashboard_RepoSuffixUntrackedFormat", UntrackedCount));
                if (ConflictCount > 0) parts.Add(Loc.Format("Str_Dashboard_RepoSuffixConflictsFormat", ConflictCount));
                return string.Join(" · ", parts);
            }
        }
    }

    private sealed class RepoStatusLocalization
    {
        public string CleanNow { get; init; } = "";
        public string GitStatusErrorFormat { get; init; } = "";
        public string GitStatusExceptionFormat { get; init; } = "";

        public static RepoStatusLocalization Capture() => new()
        {
            CleanNow = Loc.Get("Str_Dashboard_CleanNow"),
            GitStatusErrorFormat = Loc.Get("Str_Dashboard_GitStatusErrorFormat"),
            GitStatusExceptionFormat = Loc.Get("Str_Dashboard_GitStatusExceptionFormat"),
        };
    }

    private async void OnShowCaptureLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShowCaptureLogDialogAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] OnShowCaptureLogClick failed: {ex}");
            _toastService.ShowError($"Failed to load capture log: {ex.Message}");
        }
    }

    private async Task ShowCaptureLogDialogAsync()
    {
        var logPath = Path.Combine(_configService.ConfigDir, "capture_log.md");

        List<CaptureLogEntry> entries;
        if (!File.Exists(logPath))
        {
            entries = [];
        }
        else
        {
            var (content, _) = await _fileEncodingService.ReadFileAsync(logPath);
            entries = ParseCaptureLog(content);
        }

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_CaptureLog"), TopLevel.GetTopLevel(this) as Window, AppDialog.ReadWidth);
        var openButton = dialog.AddAction(Loc.Get("Str_Dashboard_OpenInEditor"), DialogAction.Secondary);
        openButton.IsEnabled = File.Exists(logPath);
        openButton.Click += (_, _) =>
        {
            try { OsShell.OpenUrl(logPath); }
            catch (Exception ex) { Debug.WriteLine($"[Dashboard] Failed to open capture log: {ex.Message}"); }
            dialog.Close();
        };
        dialog.AddCancel(Loc.Get("Str_Common_Close"));

        if (entries.Count == 0)
        {
            dialog.Add(DialogParts.Text(Loc.Get("Str_Dashboard_CaptureLogEmpty")));
            await dialog.ShowModalAsync();
            return;
        }

        dialog.Subtitle = entries.Count == 1
            ? Loc.Get("Str_Dashboard_CaptureCountOne")
            : Loc.Format("Str_Dashboard_CaptureCountFormat", entries.Count);
        var list = dialog.Add(DialogParts.PickList(Loc.Get("Str_Dashboard_CapturesListHeader")));
        foreach (var entry in entries)
        {
            var preview = DialogParts.Text(entry.Preview);
            preview.TextWrapping = TextWrapping.NoWrap;
            preview.TextTrimming = TextTrimming.CharacterEllipsis;
            var row = new ListBoxItem
            {
                Content = DialogParts.WithTrailing(preview, DialogParts.Caption(entry.DisplayTime)),
                Tag = entry,
            };
            list.Items.Add(DialogParts.Named(row, $"{entry.DisplayTime} {entry.Preview}"));
        }

        var detail = dialog.Add(DialogParts.ReadOnlyText("", wrap: true));
        detail.Height = 200;
        list.SelectionChanged += (_, _) => detail.Text = ((list.SelectedItem as ListBoxItem)?.Tag as CaptureLogEntry)?.Content ?? "";
        list.SelectedIndex = 0;
        dialog.Opened += (_, _) => DialogParts.FocusSelected(list);
        await dialog.ShowModalAsync();
    }

    private sealed class CaptureLogEntry
    {
        public string Timestamp { get; init; } = "";
        public string Content { get; init; } = "";
        public string Preview
            => Content.Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? Loc.Get("Str_Dashboard_EmptyPreview");
        public string DisplayTime
            => DateTime.TryParse(Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                ? time.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture)
                : Timestamp;
    }

    private static List<CaptureLogEntry> ParseCaptureLog(string content)
    {
        var entries = new List<CaptureLogEntry>();
        string? ts = null;
        var body = new StringBuilder();

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("## "))
            {
                if (ts != null)
                    entries.Add(new CaptureLogEntry { Timestamp = ts, Content = body.ToString().Trim() });
                ts = line[3..].Trim();
                body.Clear();
            }
            else
            {
                body.AppendLine(line);
            }
        }
        if (ts != null)
            entries.Add(new CaptureLogEntry { Timestamp = ts, Content = body.ToString().Trim() });

        entries.Reverse(); // 新しい順
        return entries;
    }

    private async Task ShowUncommittedDetailsDialogAsync(ProjectCardViewModel card)
    {
        var localization = RepoStatusLocalization.Capture();
        var items = await Task.Run(() => BuildUncommittedRepoStatusItems(card, localization));

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_UncommittedChanges"), TopLevel.GetTopLevel(this) as Window, AppDialog.WideWidth)
        {
            Subtitle = card.Info.Name,
        };
        if (items.Count == 0)
        {
            dialog.Add(DialogParts.Text(Loc.Get("Str_Dashboard_NoUncommittedChanges")));
            dialog.AddCancel(Loc.Get("Str_Common_Close"));
            await dialog.ShowModalAsync();
            return;
        }

        var list = dialog.Add(DialogParts.PickList(Loc.Get("Str_Dashboard_Repositories"), maxHeight: 168));
        foreach (var item in items)
        {
            var name = DialogParts.Text(item.RelativePath == "." ? "development/source" : item.RelativePath);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var row = new ListBoxItem
            {
                Content = DialogParts.WithTrailing(name, DialogParts.Caption(item.SummaryText)),
                Tag = item,
            };
            list.Items.Add(DialogParts.Named(row, $"{name.Text}, {item.SummaryText}"));
        }

        var details = dialog.Add(DialogParts.ReadOnlyText("", wrap: false));
        details.Height = 280;
        var folderPath = dialog.Add(DialogParts.Caption(""), gap: 8);

        RepoStatusDialogItem? Selected() => (list.SelectedItem as ListBoxItem)?.Tag as RepoStatusDialogItem;

        var openButton = dialog.AddAction(Loc.Get("Str_Dashboard_OpenFolder"), DialogAction.Secondary);
        openButton.Click += (_, _) =>
        {
            if (Selected() is not { } item || !Directory.Exists(item.FullPath)) return;
            try
            {
                OsShell.OpenFolder(item.FullPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Dashboard] Failed to open repo folder: {ex.Message}");
            }
        };
        dialog.AddCancel(Loc.Get("Str_Common_Close"));

        list.SelectionChanged += (_, _) =>
        {
            var item = Selected();
            details.Text = item?.Details ?? "";
            folderPath.Text = item?.FullPath ?? "";
            openButton.IsEnabled = item != null && Directory.Exists(item.FullPath);
        };
        list.SelectedIndex = 0;
        dialog.Opened += (_, _) => DialogParts.FocusSelected(list);
        await dialog.ShowModalAsync();
    }

    private static List<RepoStatusDialogItem> BuildUncommittedRepoStatusItems(
        ProjectCardViewModel card, RepoStatusLocalization localization)
    {
        var devSource = Path.Combine(card.Info.Path, "development", "source");
        var relativePaths = card.Info.UncommittedRepoPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p)
            .ToList();

        var results = new List<RepoStatusDialogItem>();
        foreach (var relative in relativePaths)
        {
            var fullPath = relative == "."
                ? devSource
                : Path.Combine(devSource, relative.Replace('/', Path.DirectorySeparatorChar));

            var porcelainLines = RunGitStatusPorcelain(fullPath, localization);
            var staged = 0;
            var modified = 0;
            var untracked = 0;
            var conflicts = 0;

            foreach (var line in porcelainLines)
            {
                if (line.Length < 2) continue;
                var x = line[0];
                var y = line[1];

                if (x == '?' && y == '?')
                {
                    untracked++;
                    continue;
                }

                if (x == 'U' || y == 'U')
                    conflicts++;

                if (x != ' ' && x != '?')
                    staged++;

                if (y != ' ' && y != '?')
                    modified++;
            }

            var details = porcelainLines.Count > 0
                ? string.Join(Environment.NewLine, porcelainLines)
                : localization.CleanNow;

            results.Add(new RepoStatusDialogItem
            {
                RelativePath = relative,
                FullPath = fullPath,
                TotalCount = porcelainLines.Count,
                StagedCount = staged,
                ModifiedCount = modified,
                UntrackedCount = untracked,
                ConflictCount = conflicts,
                Details = details
            });
        }

        return results;
    }

    private static List<string> RunGitStatusPorcelain(string repoPath, RepoStatusLocalization localization)
    {
        if (!Directory.Exists(repoPath)) return [];

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = $"-c core.quotepath=false -C \"{repoPath}\" status --porcelain=1 --untracked-files=normal",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                }
            };

            process.Start();
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                return [string.Format(localization.GitStatusErrorFormat, stderr.Trim())];
            }

            return stdout
                .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
                .ToList();
        }
        catch (Exception ex)
        {
            return [string.Format(localization.GitStatusExceptionFormat, ex.Message)];
        }
    }

    private async void OnAddTaskClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShowAddTaskDialogAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Dashboard] OnAddTaskClick failed: {ex}");
            _toastService.ShowError($"Failed to open Add Task dialog: {ex.Message}");
        }
    }

    internal async Task ShowAddTaskDialogAsync(string? initialProjectName = null)
    {
        var asanaGlobal = _configService.LoadAsanaGlobalConfig();
        bool asanaEnabled = !string.IsNullOrWhiteSpace(asanaGlobal.AsanaToken);

        var taskNameBox = DialogParts.Input();
        var notesBox = DialogParts.TextArea(80);
        // 担当: 選択肢の順番は TaskBriefAssignee.Options と同じ。値は番号で引く
        var assigneeCombo = DialogParts.Combo(TaskBriefAssignee.Options.Select(o => (object)Loc.Get(o.LabelKey)).ToArray());
        var projectCombo      = DialogParts.Combo();
        var streamCombo = DialogParts.Combo();
        var asanaProjectCombo = DialogParts.Combo();
        var sectionCombo      = DialogParts.Combo();
        projectCombo.IsEnabled = asanaProjectCombo.IsEnabled = sectionCombo.IsEnabled = false;
        var due = new DueDateInput();
        // 「読み込み中」などの文字列と Asana の項目が混ざるので、名前は型を見て出す
        asanaProjectCombo.ItemTemplate = sectionCombo.ItemTemplate = new FuncDataTemplate<object>((item, _) => new TextBlock
        {
            Text = item switch
            {
                AsanaProjectMeta project => project.Name,
                AsanaSectionMeta section => section.Name,
                _ => item?.ToString(),
            },
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        // ── Dialog ────────────────────────────────────────────────────────
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_AddTaskTitle"), TopLevel.GetTopLevel(this) as Window);
        var nameField = dialog.Add(new DialogField(Loc.Get("Str_Dashboard_TaskNameRequired"), taskNameBox));
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_Details"), notesBox));
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_Assignee"), assigneeCombo));
        var projectField = dialog.Add(new DialogField(Loc.Get("Str_Dashboard_ColumnProject"), projectCombo));
        dialog.Add(new DialogField(Loc.Get("Str_Dashboard_LocalWorkstream"), streamCombo));
        if (asanaEnabled)
        {
            dialog.Add(new DialogField(Loc.Get("Str_Dashboard_AsanaProject"), asanaProjectCombo));
            dialog.Add(new DialogField(Loc.Get("Str_Dashboard_Section"), sectionCombo));
        }
        dialog.Add(due.Field);

        var createBtn = dialog.AddAction(Loc.Get("Str_Dashboard_CreateTask"), DialogAction.Primary, isDefault: true);
        var cancelBtn = dialog.AddCancel();

        taskNameBox.TextChanged += (_, _) => nameField.ClearError();
        projectCombo.SelectionChanged += (_, _) =>
        {
            projectField.ClearError();
            streamCombo.Items.Clear();
            streamCombo.Items.Add(Loc.Get("Str_Dashboard_ProjectOption"));
            if (projectCombo.SelectedItem is ProjectInfo info)
                foreach (var stream in info.Workstreams.Where(w => !w.IsClosed)) streamCombo.Items.Add(stream.Id);
            streamCombo.SelectedIndex = 0;
        };

        // ── Project loading ───────────────────────────────────────────────
        List<AsanaProjectMeta> allAsanaProjects = [];

        _ = Task.Run(async () =>
        {
            var projects = await _discoveryService.GetProjectInfoListAsync();
            AppUi.Invoke(() =>
            {
                projectCombo.Items.Clear();
                foreach (var p in projects)
                    projectCombo.Items.Add(p);
                if (!string.IsNullOrEmpty(initialProjectName))
                {
                    var match = projects.FirstOrDefault(p =>
                        p.Name.Equals(initialProjectName, StringComparison.OrdinalIgnoreCase));
                    projectCombo.SelectedItem = match ?? (projectCombo.Items.Count > 0 ? projects[0] : null);
                }
                else if (projectCombo.Items.Count > 0)
                    projectCombo.SelectedIndex = 0;
                projectCombo.IsEnabled = true;
            });
        });

        // On Curia project change → load Asana projects
        projectCombo.SelectionChanged += async (_, _) =>
        {
            if (!asanaEnabled) return;
            if (projectCombo.SelectedItem is not ProjectInfo selectedProject) return;

            asanaProjectCombo.IsEnabled = false;
            asanaProjectCombo.Items.Clear();
            sectionCombo.IsEnabled = false;
            sectionCombo.Items.Clear();

            var (gids, _) = _captureService.LoadAsanaProjectGids(selectedProject);
            if (gids.Count == 0)
            {
                asanaProjectCombo.Items.Add(Loc.Get("Str_Dashboard_NoAsanaProjectConfigured"));
                asanaProjectCombo.SelectedIndex = 0;
                return;
            }

            asanaProjectCombo.Items.Add(Loc.Get("Str_Dashboard_Loading"));
            asanaProjectCombo.SelectedIndex = 0;

            var metas = new List<AsanaProjectMeta>();
            foreach (var gid in gids)
            {
                var meta = await _captureService.FetchProjectMetaAsync(gid);
                if (meta != null) metas.Add(meta);
            }

            if (!ReferenceEquals(projectCombo.SelectedItem, selectedProject)) return;
            asanaProjectCombo.Items.Clear();
            allAsanaProjects = metas;
            foreach (var m in metas)
                asanaProjectCombo.Items.Add(m);
            asanaProjectCombo.Items.Add(new AsanaProjectMeta { Name = Loc.Get("Str_Dashboard_LocalOnly"), Gid = "" });
            if (asanaProjectCombo.Items.Count > 0)
                asanaProjectCombo.SelectedIndex = 0;
            asanaProjectCombo.IsEnabled = metas.Count > 0;
        };

        // On Asana project change → load sections
        asanaProjectCombo.SelectionChanged += async (_, _) =>
        {
            if (asanaProjectCombo.SelectedItem is not AsanaProjectMeta selectedAsanaProject) return;
            streamCombo.IsEnabled = string.IsNullOrEmpty(selectedAsanaProject.Gid);
            if (streamCombo.IsEnabled) { sectionCombo.Items.Clear(); sectionCombo.IsEnabled = false; return; }

            sectionCombo.IsEnabled = false;
            sectionCombo.Items.Clear();

            var sections = await _captureService.FetchSectionsAsync(selectedAsanaProject.Gid);

            if (!ReferenceEquals(asanaProjectCombo.SelectedItem, selectedAsanaProject)) return;
            sectionCombo.Items.Add(new AsanaSectionMeta { Gid = "", Name = Loc.Get("Str_Dashboard_NoneOption") });
            foreach (var s in sections)
                sectionCombo.Items.Add(s);
            sectionCombo.SelectedIndex = 0;
            sectionCombo.IsEnabled = true;
        };

        // ── Create handler ────────────────────────────────────────────────
        void SetBusy(bool busy)
        {
            createBtn.Content = busy ? Loc.Get("Str_Dashboard_CreatingTask") : Loc.Get("Str_Dashboard_CreateTask");
            createBtn.IsEnabled = !busy;
            cancelBtn.IsEnabled = !busy;
        }

        createBtn.Click += async (_, _) =>
        {
            var taskName = (taskNameBox.Text ?? "").Trim();
            // Asana 未設定またはプロジェクト未選択 → ローカルタスク
            var asanaProject = asanaEnabled && asanaProjectCombo.SelectedItem is AsanaProjectMeta meta
                && !string.IsNullOrWhiteSpace(meta.Gid) ? meta : null;
            var localProject = projectCombo.SelectedItem as ProjectInfo;

            // 足りない所を全部一度に示し、最初の欄へ移る
            dialog.ShowError("");
            if (taskName.Length == 0) nameField.ShowError(Loc.Get("Str_Dashboard_EnterTaskName"));
            if (asanaProject == null && localProject == null) projectField.ShowError(Loc.Get("Str_Dashboard_SelectProject"));
            due.Validate();
            if (new[] { nameField, projectField, due.Field }.FirstOrDefault(f => f.HasError) is { } first)
            {
                first.FocusInput();
                return;
            }

            var assignee = assigneeCombo.SelectedIndex >= 0 && assigneeCombo.SelectedIndex < TaskBriefAssignee.Options.Count
                ? TaskBriefAssignee.Options[assigneeCombo.SelectedIndex].Value : "";

            SetBusy(true);
            string error;
            try
            {
                CaptureRouteResult result;

                if (asanaProject != null)
                {
                    var selectedSection = sectionCombo.SelectedItem as AsanaSectionMeta;
                    var sectionGid  = selectedSection?.Gid ?? "";
                    var sectionName = string.IsNullOrEmpty(sectionGid) ? "" : (selectedSection?.Name ?? "");

                    var (dueOn, dueAt) = due.ToAsana();

                    var preview = new AsanaTaskCreatePreview
                    {
                        ProjectName = asanaProject.Name,
                        ProjectGid  = asanaProject.Gid,
                        SectionName = sectionName,
                        SectionGid  = sectionGid,
                        TaskName    = taskName,
                        Notes       = (notesBox.Text ?? "").Trim(),
                        DueOn       = dueOn,
                        DueAt       = dueAt
                    };

                    result = await _captureService.CreateAsanaTaskAsync(
                        preview, $"addtask:{taskName}:{DateTime.Now:yyyyMMddHHmmss}");
                }
                else
                {
                    var classification = new CaptureClassification
                    {
                        Category    = "task",
                        ProjectName = localProject!.DisplayName,
                        Summary     = taskName,
                        WorkstreamHint = streamCombo.SelectedIndex > 0 ? (string)streamCombo.SelectedItem! : "",
                        LocalDueAt = due.ToAsana().DueAt,
                        DueOn       = due.Date?.ToString("yyyy-MM-dd") ?? "",
                        // 詳細と担当は tasks.md の行に書けないので、作業票として保存される
                        Body        = (notesBox.Text ?? "").Trim(),
                        Assignee    = assignee
                    };
                    result = await _captureService.CreateLocalTaskAsync(classification, taskName);
                }

                string? briefWarning = null;
                // Asana タスクの担当は作業票 (ref: asana:<gid>) に置く。Asana 側は変えない。詳細は Asana のメモに渡し済み
                if (result.Success && asanaProject != null && assignee.Length > 0 && localProject != null
                    && !string.IsNullOrEmpty(result.AsanaTaskGid))
                {
                    var brief = await _captureService.CreateBriefAsync(
                        localProject.DisplayName, "", "asana:" + result.AsanaTaskGid, "", assignee);
                    if (!brief.Success) briefWarning = brief.Message;
                }

                if (result.Success)
                {
                    dialog.Accept();
                    await ViewModel.LoadTodayQueueAsync();
                    var tipBody = string.IsNullOrWhiteSpace(result.AsanaTaskUrl)
                        ? taskName
                        : $"{taskName}\n{result.AsanaTaskUrl}";
                    _trayService.ShowBalloonTip(Loc.Get("Str_Dashboard_TaskCreatedTitle"), tipBody);
                    if (briefWarning != null)
                        _toastService.ShowError(Loc.Format("Str_Dashboard_TaskBriefErrorFormat", taskName, briefWarning));
                    return;
                }
                error = result.Message;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            SetBusy(false);
            if (dialog.IsVisible) dialog.ShowError(error);
            // 待つ間に窓を閉じていたら、失敗が伝わるように知らせで出す
            else _toastService.ShowError(Loc.Format("Str_Dashboard_TaskCreateErrorFormat", taskName, error));
        };

        dialog.Opened += (_, _) => taskNameBox.Focus();
        await dialog.ShowModalAsync();
    }

    private async Task ShowChangeDueDateDialogAsync(TodayQueueTask task)
    {
        var due = new DueDateInput(initial: task.DueDate,
            initialHasTime: task.Row.DueAt.Length > 0);
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_ChangeDueDateTitle"), TopLevel.GetTopLevel(this) as Window) { Subtitle = task.DisplayMainTitle };
        dialog.Add(due.Field);

        var saveBtn = dialog.AddAction(Loc.Get("Str_Dashboard_SaveDueDate"), DialogAction.Primary, isDefault: true);
        var cancelBtn = dialog.AddCancel();

        void SetBusy(bool busy)
        {
            saveBtn.Content = busy ? Loc.Get("Str_Dashboard_Saving") : Loc.Get("Str_Dashboard_SaveDueDate");
            saveBtn.IsEnabled = cancelBtn.IsEnabled = !busy;
        }

        saveBtn.Click += async (_, _) =>
        {
            dialog.ShowError("");
            if (!due.Validate())
            {
                due.Field.FocusInput();
                return;
            }

            SetBusy(true);
            var (dueOn, dueAt) = due.ToAsana();
            var (ok, message) = await ViewModel.ChangeDueDateAsync(task, dueOn, dueAt);
            if (ok)
            {
                dialog.Accept();
                return;
            }
            SetBusy(false);
            if (dialog.IsVisible) dialog.ShowError(message);
            else _toastService.ShowError(Loc.Format("Str_Dashboard_ChangeDueDateErrorFormat", task.DisplayMainTitle, message));
        };

        dialog.Opened += (_, _) => due.Field.FocusInput();
        await dialog.ShowModalAsync();
    }

    private async Task<string?> ShowWorkFolderFeatureDialogAsync(string target)
    {
        var input = DialogParts.Input();
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_CreateWorkFolderTitle"), TopLevel.GetTopLevel(this) as Window) { Subtitle = target };
        var prefix = DialogParts.Text($"{DateTime.Today:yyyyMMdd}_", "AppSubtext0");
        prefix.Margin = new Thickness(0, 0, 4, 0);
        DockPanel.SetDock(prefix, Dock.Left);
        var field = dialog.Add(new DialogField(Loc.Get("Str_Dashboard_FolderName"), input, new DockPanel { Children = { prefix, input } }));

        string? result = null;
        dialog.AddAction(Loc.Get("Str_Dashboard_CreateFolder"), DialogAction.Primary, isDefault: true).Click += (_, _) =>
        {
            var name = (input.Text ?? "").Trim();
            if (name.Length == 0)
            {
                field.ShowError(Loc.Get("Str_Dashboard_EnterFolderNameError"));
                field.FocusInput();
                return;
            }
            result = name;
            dialog.Accept();
        };
        dialog.AddCancel();
        input.TextChanged += (_, _) => field.ClearError();
        dialog.Opened += (_, _) => input.Focus();
        await dialog.ShowModalAsync();
        return result;
    }

    private async Task ShowRemotePinImportDialog(List<RemotePinCandidate> candidates)
    {
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_ImportPinsTitle"), TopLevel.GetTopLevel(this) as Window);
        dialog.Add(DialogParts.Text(Loc.Get("Str_Dashboard_ImportPinsMessage")));

        // 複数選べるので、左のチェックで選ぶ
        var checks = candidates.Select(candidate =>
        {
            var check = DialogParts.Check(candidate.DisplayLabel, isChecked: true);
            check.Tag = candidate;
            check.Height = 40;
            check.Margin = new Thickness(8, 0, 8, 0);
            ToolTip.SetTip(check, candidate.Pin.FullPath);
            return check;
        }).ToList();
        var rows = new StackPanel();
        foreach (var check in checks) rows.Children.Add(check);
        var panel = dialog.Add(DialogParts.Panel(DialogParts.Scroll(rows), padding: 4));
        panel.MaxHeight = 248;

        var importButton = dialog.AddAction("", DialogAction.Primary, isDefault: true);
        void UpdateCount()
        {
            var count = checks.Count(c => c.IsChecked == true);
            importButton.Content = count == 1
                ? Loc.Get("Str_Dashboard_ImportPinOne")
                : Loc.Format("Str_Dashboard_ImportPinsFormat", count);
            if (count > 0) dialog.ShowError("");
        }
        UpdateCount();
        foreach (var check in checks) check.Click += (_, _) => UpdateCount();

        importButton.Click += (_, _) =>
        {
            var selected = checks.Where(c => c.IsChecked == true).Select(c => (RemotePinCandidate)c.Tag!).ToList();
            if (selected.Count == 0)
            {
                dialog.ShowError(Loc.Get("Str_Dashboard_SelectAtLeastOneFolder"));
                return;
            }
            ViewModel.ImportRemotePins(selected);
            dialog.Accept();
        };
        dialog.AddCancel();
        dialog.Opened += (_, _) => checks[0].Focus();
        await dialog.ShowModalAsync();
    }

    /// <summary>名前の先頭の日付 (yyyyMMdd) を、近い日は経過、遠い日は日付で表す。</summary>
    private static string DescribeFolderDate(string folderName)
    {
        if (folderName.Length < 8 || !DateTime.TryParseExact(folderName[..8], "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return "";
        return (DateTime.Today - date).Days switch
        {
            0 => Loc.Get("Str_Common_Today"),
            1 => Loc.Get("Str_Dashboard_Yesterday"),
            > 1 and < 7 and var days => Loc.Format("Str_Dashboard_DaysAgoFormat", days),
            _ => date.ToString(date.Year == DateTime.Today.Year ? "MMM d" : "MMM d, yyyy", CultureInfo.InvariantCulture),
        };
    }

    private async Task<(string FolderName, string FullPath)?> ShowPinFolderPickerDialogAsync(
        string target,
        List<(string FolderName, string FullPath)> initialFolders,
        Func<int, Task<List<(string FolderName, string FullPath)>>>? loader = null)
    {
        // 現在のフォルダリスト (Show more で上書きされる)
        var currentFolders = initialFolders;
        const int step = 10;

        var dialog = new AppDialog(Loc.Get("Str_Dashboard_PinWorkFolderTitle"), TopLevel.GetTopLevel(this) as Window) { Subtitle = target };

        var listBox = dialog.Add(DialogParts.PickList(Loc.Get("Str_Dashboard_WorkFolders")));

        void FillList(int selectedIndex)
        {
            listBox.Items.Clear();
            foreach (var (name, _) in currentFolders)
            {
                var label = new TextBlock
                {
                    Text = name, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var row = new ListBoxItem
                {
                    Content = DialogParts.WithTrailing(label, DialogParts.Caption(DescribeFolderDate(name))),
                };
                ToolTip.SetTip(row, name);
                listBox.Items.Add(DialogParts.Named(row, name));
            }
            listBox.SelectedIndex = Math.Min(selectedIndex, listBox.Items.Count - 1);
        }
        FillList(0);

        var showMoreBtn = dialog.Add(DialogParts.Button(Loc.Get("Str_Dashboard_ShowMore"), "TextButton"), gap: 8);
        showMoreBtn.HorizontalAlignment = HorizontalAlignment.Left;
        showMoreBtn.IsVisible = loader != null && initialFolders.Count >= step;

        (string FolderName, string FullPath)? result = null;
        var wantsPath = false;

        void Pick()
        {
            if (listBox.SelectedIndex < 0) return;
            result = currentFolders[listBox.SelectedIndex];
            dialog.Accept();
        }

        dialog.AddHelper(Loc.Get("Str_Dashboard_EnterPathHelper")).Click += (_, _) => { wantsPath = true; dialog.Close(); };
        dialog.AddAction(Loc.Get("Str_Dashboard_PinFolder"), DialogAction.Primary).Click += (_, _) => Pick();
        dialog.AddCancel();

        DialogParts.PickOnDoubleClick(listBox, Pick);
        listBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Pick();
        };

        showMoreBtn.Click += async (_, _) =>
        {
            if (loader is null) return;
            showMoreBtn.IsEnabled = false;
            var nextLimit = currentFolders.Count + step;
            var more = await loader(nextLimit);
            var prevIndex = listBox.SelectedIndex;
            currentFolders = more;
            FillList(Math.Max(prevIndex, 0));
            showMoreBtn.IsEnabled = true;
            // もう取れるものがなければ消す
            if (more.Count < nextLimit) showMoreBtn.IsVisible = false;
        };

        dialog.Opened += (_, _) => DialogParts.FocusSelected(listBox);
        await dialog.ShowModalAsync();

        return wantsPath ? await ShowPinByFullPathDialogAsync(target) : result;
    }

    private async Task<(string FolderName, string FullPath)?> ShowPinByFullPathDialogAsync(string target)
    {
        static string NameOf(string path)
        {
            var name = Path.GetFileName(path.TrimEnd('\\', '/'));
            return string.IsNullOrWhiteSpace(name) ? path : name;
        }

        var pathBox = DialogParts.Input();
        var browseButton = DialogParts.Button(Loc.Get("Str_Dashboard_Browse"));
        var dialog = new AppDialog(Loc.Get("Str_Dashboard_PinByPathTitle"), TopLevel.GetTopLevel(this) as Window) { Subtitle = target };
        var field = dialog.Add(new DialogField(Loc.Get("Str_Dashboard_FolderPath"), pathBox, DialogParts.WithTrailing(pathBox, browseButton)));
        var nameText = dialog.Add(DialogParts.Caption(""), gap: 4);
        nameText.MinHeight = 16;

        pathBox.TextChanged += (_, _) =>
        {
            field.ClearError();
            var path = (pathBox.Text ?? "").Trim();
            nameText.Text = path.Length == 0 ? "" : Loc.Format("Str_Dashboard_ShownAsFormat", NameOf(path));
        };
        browseButton.Click += async (_, _) =>
        {
            var folders = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Loc.Get("Str_Dashboard_SelectFolderToPin"),
                SuggestedStartLocation = Directory.Exists(pathBox.Text)
                    ? await dialog.StorageProvider.TryGetFolderFromPathAsync(pathBox.Text!) : null,
            });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { Length: > 0 } picked)
                pathBox.Text = picked;
        };

        (string FolderName, string FullPath)? result = null;
        dialog.AddAction(Loc.Get("Str_Dashboard_PinFolder"), DialogAction.Primary, isDefault: true).Click += (_, _) =>
        {
            var fullPath = (pathBox.Text ?? "").Trim();
            if (!Directory.Exists(fullPath))
            {
                field.ShowError(fullPath.Length == 0
                    ? Loc.Get("Str_Dashboard_EnterFolderPath")
                    : Loc.Get("Str_Dashboard_FolderNotFound"));
                field.FocusInput();
                return;
            }
            result = (NameOf(fullPath), fullPath);
            dialog.Accept();
        };
        dialog.AddCancel();
        dialog.Opened += (_, _) => pathBox.Focus();
        await dialog.ShowModalAsync();
        return result;
    }
}
