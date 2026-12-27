using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.Views.Controls;

namespace Curia.ViewModels;

public partial class WorkstreamManageItem : ObservableObject
{
    public string Id { get; set; } = "";
    public string Path { get; set; } = "";

    [ObservableProperty]
    private string label = "";

    [ObservableProperty]
    private bool isClosed;

    public string StatusText => IsClosed ? Loc.Get("Str_Setup_Closed") : Loc.Get("Str_Setup_Active");
    public string LabelAutomationName => Loc.Format("Str_Setup_LabelOfFormat", Id);
    partial void OnIsClosedChanged(bool value) => OnPropertyChanged(nameof(StatusText));

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(LabelAutomationName));
    }
}

public partial class SetupViewModel : ObservableObject
{
    private readonly ProjectDiscoveryService _discoveryService;
    private readonly ContextCompressionLayerService _contextCompressionLayerService;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _manageWorkstreamsLoadLock = new(1, 1);
    private readonly AsyncInitializationGate _initialization = new();
    private bool _suppressManageProjectNameChange;

    // 内部用プロジェクト情報リスト (Tier/Category 自動判定)
    private List<ProjectInfo> _projectInfos = [];

    // --- 共有状態 ---

    [ObservableProperty]
    private bool isRunning;

    [ObservableProperty]
    private int selectedTabIndex = 0;

    [ObservableProperty]
    private string outputText = "";

    // --- New タブ ---

    [ObservableProperty]
    private bool isDetectingBoxProjects;

    public ObservableCollection<BoxOnlyProjectCandidate> BoxOnlyProjects { get; } = [];

    [ObservableProperty]
    private BoxOnlyProjectCandidate? selectedBoxOnlyProject;

    public bool HasBoxOnlyProjects => BoxOnlyProjects.Count > 0;

    public bool CanDetectBoxProjects => !IsRunning && !IsDetectingBoxProjects;

    [ObservableProperty]
    private string newProjectName = "";

    [ObservableProperty]
    private string newTier = "full";

    [ObservableProperty]
    private string newCategory = "project";

    [ObservableProperty]
    private string newExternalSharedPaths = "";

    [ObservableProperty]
    private bool newAlsoRunAiContext = true;

    [ObservableProperty]
    private bool newAiContextForce = false;

    [ObservableProperty]
    private bool newAiContextResetSkills = false;

    public bool NewAiContextForceEnabled => NewAlsoRunAiContext && !IsRunning;
    public bool NewAiContextResetSkillsEnabled => NewAlsoRunAiContext && !IsRunning;

    // --- Check / Archive / Convert 共通: プロジェクト名リスト ---

    public ObservableCollection<string> ProjectNames { get; } = [];

    // --- Check タブ ---

    [ObservableProperty]
    private string checkProjectName = "";

    // --- Archive タブ ---

    [ObservableProperty]
    private string archiveProjectName = "";

    // --- Convert タブ ---

    [ObservableProperty]
    private string convertProjectName = "";

    [ObservableProperty]
    private string convertTargetTier = "full";

    // --- Workstreams tab ---

    [ObservableProperty]
    private string manageProjectName = "";

    [ObservableProperty]
    private string newWorkstreamId = "";

    [ObservableProperty]
    private string newWorkstreamLabel = "";

    [ObservableProperty]
    private WorkstreamManageItem? selectedManageWorkstream;

    public ObservableCollection<WorkstreamManageItem> ManageWorkstreams { get; } = [];
    public bool HasManageWorkstreams => ManageWorkstreams.Count > 0;
    public bool CanManageWorkstreams => !IsRunning && !string.IsNullOrWhiteSpace(ManageProjectName);
    public Action<ProjectInfo, string>? OnOpenWorkstreamFocusInEditor;

    private static readonly Regex NonKebabCharsRx =
        new(@"[^a-z0-9-]", RegexOptions.Compiled);

    private readonly MemoryService _memory;
    [ObservableProperty] private ProjectInfo? lastSetup;
    public Action<ProjectInfo, string?>? OpenMemory;

    [RelayCommand]
    private void ConfigureMemory(string? scope)
    {
        var target = scope == null ? LastSetup : GetManageProject();
        if (target == null) { AppendOutput(Loc.Get("Str_Setup_SelectUniqueProject")); return; }
        OpenMemory?.Invoke(target, scope);
    }

    private void DisconnectAll(ProjectInfo project)
    {
        foreach (var ws in project.Workstreams.Select(w => w.Id).Prepend(""))
            _memory.Disconnect(project, ws);
        LastSetup = null;
        AppendOutput(Loc.Get("Str_Setup_MemoryDisabled"));
    }

    public SetupViewModel(
        ProjectDiscoveryService discoveryService,
        ContextCompressionLayerService contextCompressionLayerService, MemoryService memory)
    {
        _memory = memory;
        _discoveryService = discoveryService;
        _contextCompressionLayerService = contextCompressionLayerService;
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) =>
        {
            foreach (var item in ManageWorkstreams) item.RefreshLocalizedText();
        });
    }

    /// <summary>プロジェクト名リストを非同期で読み込む。ページ表示時に呼ぶ。</summary>
    public async Task LoadProjectNamesAsync()
    {
        _projectInfos = await _discoveryService.GetProjectInfoListAsync();

        _suppressManageProjectNameChange = true;
        try
        {
            ProjectNames.Clear();
            foreach (var p in _projectInfos)
                ProjectNames.Add(p.Name);

            if (string.IsNullOrWhiteSpace(ManageProjectName) && ProjectNames.Count > 0)
                ManageProjectName = ProjectNames[0];
        }
        finally
        {
            _suppressManageProjectNameChange = false;
        }

        OnPropertyChanged(nameof(CanManageWorkstreams));
        await LoadManageWorkstreamsAsync();
    }

    public Task EnsureInitializedAsync() => _initialization.EnsureAsync(LoadProjectNamesAsync);

    // --- コマンド ---

    [RelayCommand]
    private async Task RunNew()
    {
        if (string.IsNullOrWhiteSpace(NewProjectName))
        {
            AppendOutput(Loc.Get("Str_Setup_ErrorEnterProjectName"));
            return;
        }
        // LoadProjectNamesAsync が ProjectNames.Clear() を呼ぶと ComboBox 双方向バインディングで
        // NewProjectName がリセットされる。async 処理前にスナップショットを取る。
        if (NewAlsoRunAiContext && NewAiContextResetSkills
            && !AppDialog.Confirm(AppDialog.FindOwner(), Loc.Get("Str_Setup_RestoreContextTitle"),
                Loc.Format("Str_Setup_RestoreContextMessageFormat", NewProjectName),
                Loc.Get("Str_Setup_SetUpAndRestore"), isDelete: true)) return;

        LastSetup = null;
        var projectName = NewProjectName;
        var tier = NewTier;
        var category = NewCategory;
        var alsoRunAiContext = NewAlsoRunAiContext;
        var aiContextForce = NewAiContextForce;
        var aiContextResetSkills = NewAiContextResetSkills;

        await RunScript(async () =>
        {
            var externalPaths = string.IsNullOrWhiteSpace(NewExternalSharedPaths)
                ? Array.Empty<string>()
                : NewExternalSharedPaths.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var result = await _discoveryService.SetupProjectAsync(projectName, tier, category, externalPaths);

            foreach (var log in result.Logs)
            {
                AppendOutput(log);
            }

            if (result.Success)
            {
                _discoveryService.InvalidateCache();
                await LoadProjectNamesAsync();

                LastSetup = _projectInfos.FirstOrDefault(p => p.Name == projectName && p.Tier == tier && p.Category == category);
                AppendOutput(Loc.Get("Str_Setup_ConfigureSharingHint"));
                if (alsoRunAiContext)
                {
                    AppendOutput("");
                    AppendOutput(Loc.Get("Str_Setup_AiContextStarting"));
                    var contextResult = await _contextCompressionLayerService.SetupForProjectAsync(
                        projectName,
                        tier,
                        category,
                        aiContextForce,
                        aiContextResetSkills,
                        _cts!.Token);

                    foreach (var log in contextResult.Logs)
                    {
                        AppendOutput(log);
                    }

                    if (!contextResult.Success)
                    {
                        AppendOutput(Loc.Format("Str_Setup_ErrorFormat", contextResult.Message));
                    }
                }
            }
            else
            {
                AppendOutput(Loc.Format("Str_Setup_ErrorFormat", result.Message));
            }
        });
    }

    [RelayCommand]
    private async Task RunCheck()
    {
        if (string.IsNullOrWhiteSpace(CheckProjectName))
        {
            AppendOutput(Loc.Get("Str_Setup_ErrorSelectOrEnterProject"));
            return;
        }

        var project = _projectInfos.FirstOrDefault(p => p.Name == CheckProjectName);
        if (project == null)
        {
            AppendOutput(Loc.Format("Str_Setup_ErrorProjectNotFoundFormat", CheckProjectName));
            return;
        }

        await RunScript(async () =>
        {
            AppendOutput(Loc.Format("Str_Setup_CheckingProjectFormat", project.DisplayName));
            AppendOutput(Loc.Format("Str_Setup_PathFormat", project.Path));
            AppendOutput(new string('-', 32));

            var result = await _discoveryService.CheckProjectAsync(project);
            
            foreach (var item in result.Items)
            {
                var statusIcon = item.Status switch
                {
                    "OK" => "[ OK ]",
                    "Warning" => "[WARN]",
                    "Error" => "[ERR ]",
                    _ => "[INFO]"
                };
                AppendOutput($"{statusIcon} {item.Name}: {item.Message}");
            }

            AppendOutput(new string('-', 32));
            if (result.HasError)
                AppendOutput(Loc.Get("Str_Setup_ResultFailed"));
            else if (result.HasWarning)
                AppendOutput(Loc.Get("Str_Setup_ResultWarnings"));
            else
                AppendOutput(Loc.Get("Str_Setup_ResultPassed"));
        });
    }

    // 試すだけか本番かは、押したボタンで決まる。画面に値を残さない
    [RelayCommand]
    private Task PreviewArchive() => RunArchiveAsync(dryRun: true);

    [RelayCommand]
    private Task ArchiveProject() => RunArchiveAsync(dryRun: false);

    private async Task RunArchiveAsync(bool dryRun)
    {
        if (string.IsNullOrWhiteSpace(ArchiveProjectName))
        {
            AppendOutput(Loc.Get("Str_Setup_ErrorSelectOrEnterProject"));
            return;
        }

        var project = _projectInfos.FirstOrDefault(p => p.Name == ArchiveProjectName);
        if (project == null)
        {
            AppendOutput(Loc.Format("Str_Setup_ErrorProjectNotFoundFormat", ArchiveProjectName));
            return;
        }

        var moves = _discoveryService.GetProjectMoves(project, toTier: null);
        if (!dryRun && !AppDialog.Confirm(AppDialog.FindOwner(), Loc.Format("Str_Setup_ArchiveConfirmTitleFormat", project.Name),
                DescribeMoves(moves) + "\n\n" + Loc.Get("Str_Setup_ArchiveConfirmSuffix"), Loc.Get("Str_Setup_ArchiveProjectAction"), isDelete: false)) return;

        await RunScript(async () =>
        {
            var result = await _discoveryService.ArchiveProjectAsync(project, dryRun);
            
            foreach (var log in result.Logs)
            {
                AppendOutput(log);
            }

            if (!result.Success)
            {
                AppendOutput(Loc.Format("Str_Setup_ErrorFormat", result.Message));
            }
            else if (dryRun)
            {
                foreach (var (from, to) in moves) AppendOutput(Loc.Format("Str_Setup_WouldMoveFormat", from, to));
                AppendOutput(Loc.Get("Str_Setup_NothingChanged"));
            }
            else
            {
                DisconnectAll(project);
                _discoveryService.InvalidateCache();
                await LoadProjectNamesAsync();
            }
        });
    }

    // 試すだけか本番かは、押したボタンで決まる。画面に値を残さない
    [RelayCommand]
    private Task PreviewConvert() => RunConvertAsync(dryRun: true);

    [RelayCommand]
    private Task ConvertTier() => RunConvertAsync(dryRun: false);

    private async Task RunConvertAsync(bool dryRun)
    {
        if (string.IsNullOrWhiteSpace(ConvertProjectName))
        {
            AppendOutput(Loc.Get("Str_Setup_ErrorSelectOrEnterProject"));
            return;
        }

        var project = _projectInfos.FirstOrDefault(p => p.Name == ConvertProjectName);
        if (project == null)
        {
            AppendOutput(Loc.Format("Str_Setup_ErrorProjectNotFoundFormat", ConvertProjectName));
            return;
        }

        var toTier = ConvertTargetTier;
        var moves = _discoveryService.GetProjectMoves(project, toTier);
        if (!dryRun && !AppDialog.Confirm(AppDialog.FindOwner(), Loc.Format("Str_Setup_ConvertConfirmTitleFormat", project.Name, toTier),
                DescribeMoves(moves) + "\n\n" + Loc.Get("Str_Setup_ConvertConfirmSuffix"), Loc.Get("Str_Setup_ConvertTierAction"), isDelete: false)) return;

        await RunScript(async () =>
        {
            var result = await _discoveryService.ConvertProjectTierAsync(project, toTier, dryRun);
            
            foreach (var log in result.Logs)
            {
                AppendOutput(log);
            }

            if (!result.Success)
            {
                AppendOutput(Loc.Format("Str_Setup_ErrorFormat", result.Message));
            }
            else if (dryRun)
            {
                foreach (var (from, to) in moves) AppendOutput(Loc.Format("Str_Setup_WouldMoveFormat", from, to));
                AppendOutput(Loc.Get("Str_Setup_NothingChanged"));
            }
            else
            {
                DisconnectAll(project);
                _discoveryService.InvalidateCache();
                await LoadProjectNamesAsync();
            }
        });
    }

    [RelayCommand]
    private async Task ReloadWorkstreams()
    {
        await RunScript(() => LoadManageWorkstreamsAsync(forceRefresh: true));
    }

    [RelayCommand]
    private async Task AddWorkstream()
    {
        var project = GetManageProject();
        if (project == null)
        {
            AppendOutput(Loc.Get("Str_Setup_ErrorSelectProjectWorkstreams"));
            return;
        }

        var rawId = NewWorkstreamId.Trim();
        if (string.IsNullOrWhiteSpace(rawId))
        {
            AppendOutput(Loc.Get("Str_Setup_ErrorEnterWorkstreamId"));
            return;
        }

        var normalizedId = NormalizeWorkstreamId(rawId);
        if (string.IsNullOrWhiteSpace(normalizedId))
        {
            AppendOutput(Loc.Get("Str_Setup_ErrorWorkstreamIdChars"));
            return;
        }

        await RunScript(async () =>
        {
            var wsRoot = Path.Combine(project.AiContextContentPath, "workstreams");
            var wsDir = Path.Combine(wsRoot, normalizedId);
            if (Directory.Exists(wsDir))
            {
                AppendOutput(Loc.Format("Str_Setup_WarnWorkstreamExistsFormat", normalizedId));
                return;
            }

            Directory.CreateDirectory(wsDir);
            Directory.CreateDirectory(Path.Combine(wsDir, "decision_log"));
            Directory.CreateDirectory(Path.Combine(wsDir, "focus_history"));
            var focusFile = Path.Combine(wsDir, "current_focus.md");
            if (!File.Exists(focusFile))
            {
                await File.WriteAllTextAsync(focusFile, ContextCompressionLayerService.CurrentFocusTemplate, Encoding.UTF8, _cts!.Token);
            }

            var sharedWorkDir = Path.Combine(project.Path, "shared", "_work", normalizedId);
            Directory.CreateDirectory(sharedWorkDir);

            var obsidianNotes = Path.Combine(project.Path, "_ai-context", "obsidian_notes");
            string? obsidianWsDir = null;
            if (Directory.Exists(obsidianNotes))
            {
                obsidianWsDir = Path.Combine(obsidianNotes, "workstreams", normalizedId);
                Directory.CreateDirectory(obsidianWsDir);
                foreach (var folder in new[] { "troubleshooting", "daily", "meetings", "notes" })
                    Directory.CreateDirectory(Path.Combine(obsidianWsDir, folder));
            }

            var label = NewWorkstreamLabel.Trim();
            if (!string.IsNullOrWhiteSpace(label))
                await UpsertWorkstreamLabelAsync(wsRoot, normalizedId, label, _cts!.Token);

            AppendOutput(Loc.Format("Str_Setup_CreatedWorkstreamFormat", normalizedId));
            AppendOutput("  - " + Loc.Format("Str_Setup_OutputContextFormat", wsDir));
            AppendOutput("  - " + Loc.Format("Str_Setup_OutputSharedFormat", sharedWorkDir));
            if (obsidianWsDir != null)
                AppendOutput("  - " + Loc.Format("Str_Setup_OutputObsidianFormat", obsidianWsDir));

            NewWorkstreamId = "";
            NewWorkstreamLabel = "";

            _discoveryService.InvalidateCache();
            await LoadManageWorkstreamsAsync();

            if (File.Exists(focusFile))
            {
                AppendOutput(Loc.Get("Str_Setup_OpeningFocus"));
                OnOpenWorkstreamFocusInEditor?.Invoke(project, focusFile);
            }
        });
    }

    [RelayCommand]
    private async Task ToggleWorkstreamClosed(WorkstreamManageItem? item)
    {
        if (item == null) return;

        var confirmed = item.IsClosed
            ? AppDialog.Confirm(AppDialog.FindOwner(), Loc.Format("Str_Setup_ReopenConfirmTitleFormat", item.Id),
                Loc.Get("Str_Setup_ReopenConfirmMessage"), Loc.Get("Str_Setup_ReopenWorkstreamAction"), isDelete: false)
            : AppDialog.Confirm(AppDialog.FindOwner(), Loc.Format("Str_Setup_CloseConfirmTitleFormat", item.Id),
                Loc.Get("Str_Setup_CloseConfirmMessage"), Loc.Get("Str_Setup_CloseWorkstreamAction"), isDelete: false);
        if (!confirmed) return;

        await RunScript(async () =>
        {
            var marker = Path.Combine(item.Path, "_closed");
            if (item.IsClosed)
            {
                if (File.Exists(marker))
                    File.Delete(marker);
                item.IsClosed = false;
                AppendOutput(Loc.Format("Str_Setup_ReopenedWorkstreamFormat", item.Id));
            }
            else
            {
                var owner = GetManageProject() ?? throw new IOException(Loc.Get("Str_Setup_ProjectNotUnique"));
                _memory.Disconnect(owner, item.Id);
                await File.WriteAllTextAsync(marker, "", Encoding.UTF8, _cts!.Token);
                item.IsClosed = true;
                AppendOutput(Loc.Format("Str_Setup_ClosedWorkstreamFormat", item.Id));
            }

            _discoveryService.InvalidateCache();
            await LoadManageWorkstreamsAsync();
        });
    }

    [RelayCommand]
    private async Task SaveWorkstreamLabels()
    {
        var project = GetManageProject();
        if (project == null)
        {
            AppendOutput(Loc.Get("Str_Setup_ErrorSelectProjectWorkstreams"));
            return;
        }

        await RunScript(async () =>
        {
            var wsRoot = Path.Combine(project.AiContextContentPath, "workstreams");
            Directory.CreateDirectory(wsRoot);

            var map = await LoadWorkstreamLabelMapAsync(wsRoot, _cts!.Token);

            // 同一IDが重複していても、明示ラベルを優先して1件に正規化する。
            var normalizedById = ManageWorkstreams
                .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g =>
                    {
                        var preferred = g
                            .Select(x => x.Label.Trim())
                            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x) && !string.Equals(x, g.Key, StringComparison.OrdinalIgnoreCase));
                        return preferred ?? g.First().Label.Trim();
                    },
                    StringComparer.OrdinalIgnoreCase);

            foreach (var (id, rawLabel) in normalizedById)
            {
                var label = rawLabel.Trim();
                // IDと同一のラベルは「カスタム未設定」とみなす。
                if (string.IsNullOrWhiteSpace(label) || string.Equals(label, id, StringComparison.OrdinalIgnoreCase))
                {
                    map.Remove(id);
                    continue;
                }

                map[id] = new WorkstreamLabelSetting { Label = label };
            }

            await SaveWorkstreamLabelMapAsync(wsRoot, map, _cts!.Token);
            AppendOutput(Loc.Get("Str_Setup_SavedWorkstreamLabels"));

            _discoveryService.InvalidateCache();
            await LoadManageWorkstreamsAsync();
        });
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void ClearOutput() => OutputText = "";

    // --- ヘルパー ---

    /// <summary>プロジェクト情報リストから Tier/Category を参照して -Mini / -Category 引数を組み立てる。</summary>
    private string BuildProjectArgs(string projectName)
    {
        var info = _projectInfos.FirstOrDefault(p => p.Name == projectName);
        var args = $"-ProjectName \"{projectName}\"";
        if (info?.Tier == "mini") args += " -Mini";
        if (info?.Category == "domain") args += " -Category domain";
        return args;
    }

    partial void OnNewProjectNameChanged(string value)
    {
        var existing = _projectInfos.FirstOrDefault(p => p.Name == value);
        if (existing != null)
        {
            NewTier = existing.Tier;
            NewCategory = existing.Category;
            NewExternalSharedPaths = string.Join("\n", existing.ExternalSharedPaths);
        }
    }

    partial void OnNewAlsoRunAiContextChanged(bool value)
    {
        OnPropertyChanged(nameof(NewAiContextForceEnabled));
        OnPropertyChanged(nameof(NewAiContextResetSkillsEnabled));
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(NewAiContextForceEnabled));
        OnPropertyChanged(nameof(NewAiContextResetSkillsEnabled));
        OnPropertyChanged(nameof(CanManageWorkstreams));
        OnPropertyChanged(nameof(CanDetectBoxProjects));
    }

    partial void OnIsDetectingBoxProjectsChanged(bool value)
        => OnPropertyChanged(nameof(CanDetectBoxProjects));

    partial void OnSelectedBoxOnlyProjectChanged(BoxOnlyProjectCandidate? value)
    {
        if (value == null) return;
        NewProjectName         = value.Name;
        NewTier                = value.Tier;
        NewCategory            = value.Category;
        NewExternalSharedPaths = string.Join("\n", value.ExternalSharedPaths);
    }

    [RelayCommand]
    private async Task DetectBoxProjects()
    {
        IsDetectingBoxProjects = true;
        try
        {
            var candidates = await _discoveryService.ScanBoxOnlyProjectsAsync();
            BoxOnlyProjects.Clear();
            foreach (var c in candidates)
                BoxOnlyProjects.Add(c);
            OnPropertyChanged(nameof(HasBoxOnlyProjects));

            AppendOutput(candidates.Count == 0
                ? Loc.Get("Str_Setup_NoBoxProjects")
                : Loc.Format("Str_Setup_BoxProjectsFoundFormat", candidates.Count));
        }
        catch (Exception ex)
        {
            AppendOutput(Loc.Format("Str_Setup_DetectBoxErrorFormat", ex.Message));
        }
        finally
        {
            IsDetectingBoxProjects = false;
        }
    }

    partial void OnManageProjectNameChanged(string value)
    {
        OnPropertyChanged(nameof(CanManageWorkstreams));
        if (_suppressManageProjectNameChange) return;
        _ = LoadManageWorkstreamsSafeAsync();
    }

    private async Task LoadManageWorkstreamsSafeAsync()
    {
        try
        {
            await LoadManageWorkstreamsAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Workstreams] {ex.Message}");
        }
    }

    private async Task LoadManageWorkstreamsAsync(bool forceRefresh = false)
    {
        await _manageWorkstreamsLoadLock.WaitAsync();
        try
        {
            if (!forceRefresh && GetManageProject() == null)
            {
                ManageWorkstreams.Clear();
                OnPropertyChanged(nameof(HasManageWorkstreams));
                return;
            }

            var refreshed = await _discoveryService.GetProjectInfoListAsync(force: forceRefresh);
            _projectInfos = refreshed;

            ManageWorkstreams.Clear();
            var current = GetManageProject();
            if (current == null)
            {
                OnPropertyChanged(nameof(HasManageWorkstreams));
                return;
            }

            foreach (var ws in current.Workstreams
                .GroupBy(w => w.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(w => w.IsClosed)
                .ThenBy(w => w.Id))
            {
                ManageWorkstreams.Add(new WorkstreamManageItem
                {
                    Id = ws.Id,
                    Label = string.IsNullOrWhiteSpace(ws.Label) ? ws.Id : ws.Label,
                    Path = ws.Path,
                    IsClosed = ws.IsClosed
                });
            }

            OnPropertyChanged(nameof(HasManageWorkstreams));
        }
        finally
        {
            _manageWorkstreamsLoadLock.Release();
        }
    }

    private ProjectInfo? GetManageProject()
    {
        var matches = _projectInfos.Where(p => p.Name == ManageProjectName).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static string NormalizeWorkstreamId(string raw)
    {
        var normalized = raw.Trim().ToLowerInvariant()
            .Replace('_', '-')
            .Replace(' ', '-');
        normalized = NonKebabCharsRx.Replace(normalized, "-");
        normalized = Regex.Replace(normalized, "-{2,}", "-").Trim('-');
        return normalized;
    }

    private sealed class WorkstreamLabelSetting
    {
        public string Label { get; set; } = "";
    }

    private static async Task<Dictionary<string, WorkstreamLabelSetting>> LoadWorkstreamLabelMapAsync(
        string workstreamsRoot,
        CancellationToken ct)
    {
        var path = Path.Combine(workstreamsRoot, "workstream.json");
        if (!File.Exists(path)) return [];

        try
        {
            var raw = await File.ReadAllTextAsync(path, ct);
            using var doc = JsonDocument.Parse(raw);
            var result = new Dictionary<string, WorkstreamLabelSetting>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;

                string? label = null;
                if (prop.Value.TryGetProperty("label", out var lower))
                    label = lower.GetString();
                else if (prop.Value.TryGetProperty("Label", out var upper))
                    label = upper.GetString();

                if (!string.IsNullOrWhiteSpace(label))
                    result[prop.Name] = new WorkstreamLabelSetting { Label = label };
            }

            return result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[WorkstreamLabels] Load error: {ex.Message}");
            return [];
        }
    }

    private static async Task SaveWorkstreamLabelMapAsync(
        string workstreamsRoot,
        Dictionary<string, WorkstreamLabelSetting> map,
        CancellationToken ct)
    {
        var path = Path.Combine(workstreamsRoot, "workstream.json");
        var ordered = map.OrderBy(kv => kv.Key)
            .ToDictionary(
                kv => kv.Key,
                kv => new Dictionary<string, string> { ["label"] = kv.Value.Label });
        var json = JsonSerializer.Serialize(ordered, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(path, json, Encoding.UTF8, ct);
    }

    private static async Task UpsertWorkstreamLabelAsync(
        string workstreamsRoot,
        string workstreamId,
        string label,
        CancellationToken ct)
    {
        var map = await LoadWorkstreamLabelMapAsync(workstreamsRoot, ct);
        map[workstreamId] = new WorkstreamLabelSetting { Label = label };
        await SaveWorkstreamLabelMapAsync(workstreamsRoot, map, ct);
    }

    private async Task RunScript(Func<Task> action)
    {
        IsRunning = true;
        OutputText = "";
        _cts = new CancellationTokenSource();
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            AppendOutput(Loc.Get("Str_Setup_Cancelled"));
        }
        catch (Exception ex)
        {
            AppendOutput(Loc.Format("Str_Setup_ErrorFormat", ex.Message));
        }
        finally
        {
            IsRunning = false;
            OnPropertyChanged(nameof(CanManageWorkstreams));
            _cts?.Dispose();
            _cts = null;
        }
    }

    private static string DescribeMoves(IReadOnlyList<(string From, string To)> moves) => moves.Count == 0
        ? Loc.Get("Str_Setup_NoFoldersToMove")
        : string.Join("\n\n", moves.Select(m => Loc.Format("Str_Setup_FromToFormat", m.From, m.To)));

    private void AppendOutput(string line)
    {
        OutputText += line + "\n";
    }
}
