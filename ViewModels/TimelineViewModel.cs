using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using Curia.Platform;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;

namespace Curia.ViewModels;

/// <summary>タイムラインの1行 (記録の行、または日付の見出し)</summary>
public partial class TimelineEntryItem : ObservableObject
{
    public bool IsHeader { get; init; }
    public int GapDays { get; init; }            // 見出しの行で、1つ上の日との間に空いた日数
    public DateTime Date { get; init; }
    public string EntryType { get; init; } = ""; // "Focus" | "Decision" | "Work" | "Pomodoro"
    public string Preview { get; init; } = "";
    public string FilePath { get; init; } = "";
    public string ProjectName { get; init; } = "";
    public string ProjectHiddenKey { get; init; } = "";

    [ObservableProperty]
    private bool isExpanded;

    [ObservableProperty]
    private string expandedContent = "";

    public string GapText => GapDays switch
    {
        <= 0 => "",
        1    => Loc.Get("Str_Timeline_GapOneDay"),
        _    => Loc.Format("Str_Timeline_GapDaysFormat", GapDays),
    };
    public string DateText
    {
        get
        {
            if (Loc.CurrentLanguage == "ja")
            {
                var ja = CultureInfo.GetCultureInfo("ja-JP");
                return Date.ToString(Date.Year == DateTime.Today.Year ? "M月d日 (ddd)" : "yyyy年M月d日 (ddd)", ja);
            }
            return Date.ToString(Date.Year == DateTime.Today.Year ? "MMM d, ddd" : "MMM d, yyyy, ddd", CultureInfo.InvariantCulture);
        }
    }
    public string EntryTypeLabel => EntryType switch
    {
        "Focus"    => Loc.Get("Str_Timeline_FilterFocus"),
        "Decision" => Loc.Get("Str_Timeline_FilterDecision"),
        "Work"     => Loc.Get("Str_Timeline_FilterWork"),
        "Pomodoro" => Loc.Get("Str_Timeline_FilterPomodoro"),
        _          => EntryType,
    };
    public string OpenButtonLabel => EntryType == "Work" ? Loc.Get("Str_Timeline_OpenInExplorer") : Loc.Get("Str_Timeline_OpenInEditor");
}

public class TimelineHeatmapCellItem
{
    public string ProjectHiddenKey { get; init; } = "";
    public string BucketLabel { get; init; } = "";
    public DateTime BucketDate { get; init; }
    public int Count { get; init; }
    public string ToolTipText { get; init; } = "";
    public string DominantType { get; init; } = "";  // "Focus" | "Decision" | "Work" | "Pomodoro"
    public string TypeInitial => DominantType switch
    {
        "Focus"    => Loc.Get("Str_Timeline_InitialFocus"),
        "Decision" => Loc.Get("Str_Timeline_InitialDecision"),
        "Work"     => Loc.Get("Str_Timeline_InitialWork"),
        "Pomodoro" => Loc.Get("Str_Timeline_InitialPomodoro"),
        _          => "",
    };
    public int FocusCount { get; init; }
    public int DecisionCount { get; init; }
    public int WorkCount { get; init; }
}

public class TimelineHeatmapBucketItem
{
    public DateTime Date { get; init; }
    public string Label { get; init; } = "";
    public string ShortLabel { get; init; } = "";
}

public class TimelineHeatmapRowItem
{
    public string ProjectName { get; init; } = "";
    public string ProjectKey { get; init; } = "";
    public ObservableCollection<TimelineHeatmapCellItem> Cells { get; } = [];
}

/// <summary>プロジェクトの選択肢。Project が null なら全プロジェクト。</summary>
public record TimelineProjectChoice(string Label, ProjectInfo? Project);

public partial class TimelineViewModel : ObservableObject
{
    private readonly ProjectDiscoveryService _discoveryService;
    private readonly ConfigService _configService;
    private List<ProjectInfo> _allProjects = [];
    private List<string> _hiddenKeys = [];
    private List<TimelineRawEntry> _cachedRawEntries = [];
    private CancellationTokenSource? _heatmapCts;
    private readonly AsyncInitializationGate _initialization = new();
    private Exception? _initializationError;

    // focus_history プレビューキャッシュ: filePath → (LastWriteTimeUtc, previewText)
    // ファイルが更新されていなければ再読み込みしない
    private static readonly Dictionary<string, (DateTime Lwt, string Preview)> _previewCache = [];
    private static readonly object _previewCacheLock = new();

    [ObservableProperty]
    private ObservableCollection<ProjectInfo> projects = [];

    [ObservableProperty]
    private bool showHidden = false;

    public int HiddenCount => _allProjects.Count(p => _hiddenKeys.Contains(p.HiddenKey));
    public string HiddenMenuLabel => Loc.Format("Str_Timeline_ShowHiddenProjectsFormat", HiddenCount);

    [ObservableProperty]
    private ProjectInfo? selectedProject;

    [ObservableProperty]
    private int daysBack = 30;  // 0 = All

    public bool IsPeriod30  => DaysBack == 30;
    public bool IsPeriod90  => DaysBack == 90;
    public bool IsPeriodAll => DaysBack == 0;

    [ObservableProperty]
    private bool isGraphView;

    [ObservableProperty]
    private bool isLoading;

    [ObservableProperty]
    private bool isGraphLoading;

    [ObservableProperty]
    private string statsText = "";

    [ObservableProperty]
    private string graphStatsText = "";

    [ObservableProperty]
    private string graphEmptyText = "";

    [ObservableProperty]
    private string selectedGraphScope = "";

    [ObservableProperty]
    private bool showFocus = true;

    [ObservableProperty]
    private bool showDecision = true;

    [ObservableProperty]
    private bool showWork = true;

    [ObservableProperty]
    private bool showPomodoro = true;

    [ObservableProperty]
    private string searchText = "";

    /// <summary>プロジェクト未選択時は全プロジェクト横断表示モード。</summary>
    public bool IsCrossProjectMode => SelectedProject == null;

    /// <summary>上の帯の選択肢。先頭は「All projects」。</summary>
    public ObservableCollection<TimelineProjectChoice> ProjectChoices { get; } = [];
    private bool _isRebuildingChoices;

    public TimelineProjectChoice? SelectedProjectChoice
    {
        get => ProjectChoices.FirstOrDefault(c => c.Project?.HiddenKey == SelectedProject?.HiddenKey);
        set
        {
            // 選択肢の作り直し中に ComboBox が返す null は無視する
            if (value == null || _isRebuildingChoices) return;
            SelectedProject = value.Project;
        }
    }

    public ObservableCollection<TimelineEntryItem> Entries { get; } = [];
    public ObservableCollection<TimelineHeatmapBucketItem> HeatmapBuckets { get; } = [];
    public ObservableCollection<TimelineHeatmapRowItem> HeatmapRows { get; } = [];
    public ObservableCollection<string> GraphScopes { get; } = [];
    private string _graphScopeAllLabel = "";
    private string _graphScopeSelectedLabel = "";

    /// <summary>エントリクリック時のコールバック (ProjectInfo, filePath)</summary>
    public Action<ProjectInfo, string>? OnOpenFileInEditor;

    /// <summary>Dashboard からジャンプ時のターゲットキー (InitAsync後にSelectedProjectへ反映)</summary>
    public string? NavigateToProjectKey { get; set; }

    public TimelineViewModel(ProjectDiscoveryService discoveryService, ConfigService configService)
    {
        _discoveryService = discoveryService;
        _configService = configService;

        _graphScopeAllLabel = Loc.Get("Str_Timeline_ScopeAllProjects");
        _graphScopeSelectedLabel = Loc.Get("Str_Timeline_ScopeSelectedProject");
        GraphScopes.Add(_graphScopeAllLabel);
        GraphScopes.Add(_graphScopeSelectedLabel);
        selectedGraphScope = _graphScopeAllLabel;
        statsText = Loc.Get("Str_Timeline_Loading");
        graphEmptyText = Loc.Get("Str_Timeline_NoEventsForRange");

        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) => RefreshLocalizedText());
    }

    private void RefreshLocalizedText()
    {
        var wasSelectedScope = SelectedGraphScope == _graphScopeSelectedLabel;
        _graphScopeAllLabel = Loc.Get("Str_Timeline_ScopeAllProjects");
        _graphScopeSelectedLabel = Loc.Get("Str_Timeline_ScopeSelectedProject");
        if (GraphScopes.Count >= 2)
        {
            GraphScopes[0] = _graphScopeAllLabel;
            GraphScopes[1] = _graphScopeSelectedLabel;
        }
        else
        {
            GraphScopes.Clear();
            GraphScopes.Add(_graphScopeAllLabel);
            GraphScopes.Add(_graphScopeSelectedLabel);
        }

        var newScope = wasSelectedScope ? _graphScopeSelectedLabel : _graphScopeAllLabel;
        if (SelectedGraphScope != newScope)
            SelectedGraphScope = newScope;
        else
            _ = LoadHeatmapAsync();

        ApplyProjectFilter();
        OnPropertyChanged(nameof(HiddenMenuLabel));
        ApplyEntryFilters();
    }

    /// <summary>ページ表示時に呼ぶ。プロジェクトリストを読み込む。</summary>
    public async Task InitAsync()
    {
        _initializationError = null;
        IsLoading = true;
        try
        {
            var infos = await Task.Run(() => _discoveryService.GetProjectInfoList());
            _hiddenKeys = _configService.LoadHiddenProjects();
            _allProjects = infos;
            ApplyProjectFilter();
            OnPropertyChanged(nameof(HiddenCount));
            OnPropertyChanged(nameof(HiddenMenuLabel));
        }
        catch (Exception ex)
        {
            _initializationError = ex;
            Debug.WriteLine($"[Timeline] InitAsync failed: {ex}");
        }
        finally
        {
            IsLoading = false;
        }

        await Task.WhenAll(LoadEntriesAsync(), LoadHeatmapAsync());
    }

    public Task EnsureInitializedAsync() => _initialization.EnsureAsync(async () =>
    {
        await InitAsync();
        if (_initializationError != null)
            throw new InvalidOperationException(Loc.Get("Str_Timeline_InitFailed"), _initializationError);
    });

    /// <summary>ページを開くたびに呼ぶ。プロジェクトの増減や非表示の切り替えがあったときだけ読み直す。</summary>
    public async Task RefreshProjectsAsync()
    {
        var infos = await Task.Run(() => _discoveryService.GetProjectInfoList());
        var hiddenKeys = _configService.LoadHiddenProjects();
        if (infos.Select(p => p.HiddenKey).SequenceEqual(_allProjects.Select(p => p.HiddenKey))
            && hiddenKeys.SequenceEqual(_hiddenKeys))
            return;

        _allProjects = infos;
        _hiddenKeys = hiddenKeys;
        ApplyProjectFilter();
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(HiddenMenuLabel));
        await Task.WhenAll(LoadEntriesAsync(), LoadHeatmapAsync());
    }

    partial void OnShowHiddenChanged(bool value)
    {
        ApplyProjectFilter();
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(HiddenMenuLabel));
        _ = LoadHeatmapAsync();
    }

    private void ApplyProjectFilter()
    {
        var current = SelectedProject?.HiddenKey;
        var src = ShowHidden ? _allProjects : _allProjects.Where(p => !_hiddenKeys.Contains(p.HiddenKey));
        Projects.Clear();
        foreach (var p in src) Projects.Add(p);

        _isRebuildingChoices = true;
        ProjectChoices.Clear();
        ProjectChoices.Add(new TimelineProjectChoice(Loc.Get("Str_Timeline_AllProjects"), null));
        foreach (var p in Projects) ProjectChoices.Add(new TimelineProjectChoice(p.DisplayName, p));
        _isRebuildingChoices = false;

        // 選択中プロジェクトがフィルタで消えた場合は選択解除
        if (current != null && !Projects.Any(p => p.HiddenKey == current))
            SelectedProject = null;
        OnPropertyChanged(nameof(SelectedProjectChoice));
    }

    partial void OnSelectedProjectChanged(ProjectInfo? value)
    {
        OnPropertyChanged(nameof(IsCrossProjectMode));
        OnPropertyChanged(nameof(SelectedProjectChoice));
        _ = LoadEntriesAsync();
        _ = LoadHeatmapAsync();
    }

    partial void OnDaysBackChanged(int value)
    {
        OnPropertyChanged(nameof(IsPeriod30));
        OnPropertyChanged(nameof(IsPeriod90));
        OnPropertyChanged(nameof(IsPeriodAll));
        _ = LoadEntriesAsync();
        _ = LoadHeatmapAsync();
    }

    partial void OnSelectedGraphScopeChanged(string value)
        => _ = LoadHeatmapAsync();

    partial void OnShowFocusChanged(bool value)    => ApplyEntryFilters();
    partial void OnShowDecisionChanged(bool value) => ApplyEntryFilters();
    partial void OnShowWorkChanged(bool value)     => ApplyEntryFilters();
    partial void OnShowPomodoroChanged(bool value) => ApplyEntryFilters();
    partial void OnSearchTextChanged(string value) => ApplyEntryFilters();

    /// <summary>ファイルIOを行い rawEntries をキャッシュしてフィルタを適用する。</summary>
    public async Task LoadEntriesAsync()
    {
        Entries.Clear();
        StatsText = Loc.Get("Str_Timeline_Loading");
        IsLoading = true;

        var projectList = Projects.ToList();
        var selectedProject = SelectedProject;
        var daysBack = DaysBack;
        var bgText = TimelineText.Capture();

        try
        {
            _cachedRawEntries = await Task.Run(() =>
            {
                var cutoff = daysBack > 0 ? DateTime.Today.AddDays(-daysBack) : DateTime.MinValue;
                var raw = new List<TimelineRawEntry>();

                if (selectedProject != null)
                {
                    raw.AddRange(BuildRawEntries(selectedProject, cutoff, bgText));
                }
                else
                {
                    foreach (var p in projectList)
                        raw.AddRange(BuildRawEntries(p, cutoff, bgText));
                }
                return raw;
            });

            ApplyEntryFilters();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Timeline] LoadEntriesAsync failed: {ex}");
            StatsText = Loc.Format("Str_Timeline_LoadEntriesErrorFormat", ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>キャッシュ済み rawEntries にタイプ/検索フィルタを適用してエントリリストを再構築する (ファイルIO なし)。</summary>
    private void ApplyEntryFilters()
    {
        var filtered = _cachedRawEntries.AsEnumerable();

        if (!ShowFocus)    filtered = filtered.Where(e => e.Type != "Focus");
        if (!ShowDecision) filtered = filtered.Where(e => e.Type != "Decision");
        if (!ShowWork)     filtered = filtered.Where(e => e.Type != "Work");
        if (!ShowPomodoro) filtered = filtered.Where(e => e.Type != "Pomodoro");

        var search = SearchText.Trim();
        if (!string.IsNullOrEmpty(search))
        {
            filtered = filtered.Where(e =>
                e.Topic.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                e.PreviewText.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        var rawList = filtered
            .OrderByDescending(e => e.Date)
            .ThenBy(e => e.Type, StringComparer.Ordinal)
            .ToList();

        var result = new List<TimelineEntryItem>();
        DateTime? prevDate = null;

        foreach (var raw in rawList)
        {
            if (prevDate?.Date != raw.Date.Date)
            {
                int gap = prevDate.HasValue ? (int)(prevDate.Value.Date - raw.Date.Date).TotalDays - 1 : 0;
                result.Add(new TimelineEntryItem { IsHeader = true, Date = raw.Date.Date, GapDays = gap });
            }

            string preview = raw.Type is "Focus" or "Pomodoro" ? raw.PreviewText : raw.Topic;

            result.Add(new TimelineEntryItem
            {
                Date             = raw.Date,
                EntryType        = raw.Type,
                Preview          = preview,
                FilePath         = raw.Path,
                ProjectName      = raw.ProjectName,
                ProjectHiddenKey = raw.ProjectHiddenKey,
            });

            prevDate = raw.Date;
        }

        Entries.Clear();
        foreach (var e in result) Entries.Add(e);

        if (rawList.Count == 0)
        {
            StatsText = Loc.Get("Str_Timeline_ZeroEntries");
            return;
        }

        int focusCount    = rawList.Count(e => e.Type == "Focus");
        int decisionCount = rawList.Count(e => e.Type == "Decision");
        int pomodoroCount = rawList.Count(e => e.Type == "Pomodoro");
        int workCount     = rawList.Count(e => e.Type == "Work");
        var uniqueDays    = rawList.Select(e => e.Date.Date).Distinct().Count();
        var en = CultureInfo.InvariantCulture;
        var newest = FormatLongDate(rawList.First().Date);
        var oldest = FormatLongDate(rawList.Last().Date);

        var entriesText = FormatCount(rawList.Count, "Str_Timeline_EntryCountOneFormat", "Str_Timeline_EntryCountManyFormat");
        var daysText = FormatCount(uniqueDays, "Str_Timeline_DayCountOneFormat", "Str_Timeline_DayCountManyFormat");
        var activeSuffix = DaysBack > 0
            ? " " + Loc.Format("Str_Timeline_ActiveDaysSuffixFormat", (uniqueDays * 100.0 / DaysBack).ToString("F1", en))
            : "";

        StatsText = Loc.Format(
            "Str_Timeline_StatsFormat",
            entriesText, daysText, focusCount, decisionCount, workCount, pomodoroCount, oldest, newest, activeSuffix);
    }

    private static string FormatCount(int count, string oneFormatKey, string manyFormatKey)
        => Loc.Format(count == 1 ? oneFormatKey : manyFormatKey, count);

    private static string FormatLongDate(DateTime date)
        => Loc.CurrentLanguage == "ja"
            ? date.ToString("yyyy/M/d", CultureInfo.InvariantCulture)
            : date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);

    public async Task LoadHeatmapAsync()
    {
        // 前回の実行をキャンセルして重複ロードを防ぐ
        _heatmapCts?.Cancel();
        _heatmapCts?.Dispose();
        _heatmapCts = new CancellationTokenSource();
        var cts = _heatmapCts;

        HeatmapBuckets.Clear();
        HeatmapRows.Clear();
        GraphStatsText = "";
        GraphEmptyText = Loc.Get("Str_Timeline_NoEventsForRange");

        if (Projects.Count == 0)
        {
            GraphEmptyText = Loc.Get("Str_Timeline_NoProjectsAvailable");
            return;
        }

        IsGraphLoading = true;
        try
        {
            var snapshot = Projects.ToList();
            var selectedOnly = SelectedGraphScope == _graphScopeSelectedLabel;
            var bgText = TimelineText.Capture();
            var result = await Task.Run(() => BuildHeatmap(
                snapshot,
                SelectedProject,
                DaysBack,
                selectedOnly,
                bgText), cts.Token);

            if (cts.IsCancellationRequested)
                return;

            foreach (var bucket in result.Buckets)
                HeatmapBuckets.Add(bucket);
            foreach (var row in result.Rows)
                HeatmapRows.Add(row);

            GraphStatsText = result.Stats;
            GraphEmptyText = result.EmptyText;
        }
        catch (OperationCanceledException)
        {
            // 後続の呼び出しがあるため無視
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Timeline] LoadHeatmapAsync failed: {ex}");
            GraphEmptyText = Loc.Format("Str_Timeline_LoadGraphErrorFormat", ex.Message);
        }
        finally
        {
            if (!cts.IsCancellationRequested)
                IsGraphLoading = false;
        }
    }

    /// <summary>エントリクリック時に呼ぶ。展開/折りたたみをトグルし、展開時はファイル内容を読み込む。</summary>
    public async Task ToggleEntryAsync(TimelineEntryItem entry)
    {
        if (entry.IsHeader || string.IsNullOrEmpty(entry.FilePath))
            return;

        if (entry.IsExpanded)
        {
            entry.IsExpanded = false;
            return;
        }

        if (entry.EntryType == "Work")
        {
            entry.ExpandedContent = entry.FilePath;
            entry.IsExpanded = true;
            return;
        }

        try
        {
            var content = await Task.Run(() =>
            {
                var (text, _) = EncodingDetector.ReadFile(entry.FilePath);
                var lines = text.Split('\n').Take(30);
                return string.Join("\n", lines).TrimEnd();
            });
            entry.ExpandedContent = content;
        }
        catch (Exception ex)
        {
            entry.ExpandedContent = Loc.Format("Str_Timeline_LoadFileErrorFormat", ex.Message);
        }
        entry.IsExpanded = true;
    }

    /// <summary>エディタ/エクスプローラーで開くボタン押下時に呼ぶ。</summary>
    public void OpenEntryInEditor(TimelineEntryItem entry)
    {
        if (entry.IsHeader || string.IsNullOrEmpty(entry.FilePath))
            return;

        if (entry.EntryType == "Work")
        {
            if (Directory.Exists(entry.FilePath))
                OsShell.OpenFolder(entry.FilePath);
            return;
        }

        var project = Projects.FirstOrDefault(p => p.HiddenKey == entry.ProjectHiddenKey) ?? SelectedProject;
        if (project == null)
            return;

        OnOpenFileInEditor?.Invoke(project, entry.FilePath);
    }

    public void OpenHeatmapCell(TimelineHeatmapCellItem? cell)
    {
        if (cell == null || cell.Count <= 0)
            return;

        var project = Projects.FirstOrDefault(p => p.HiddenKey == cell.ProjectHiddenKey);
        if (project == null)
            return;

        var focusPath = Path.Combine(project.AiContextContentPath, "focus_history", $"{cell.BucketDate:yyyy-MM-dd}.md");
        if (File.Exists(focusPath))
        {
            OnOpenFileInEditor?.Invoke(project, focusPath);
            return;
        }

        var decisionDir = Path.Combine(project.AiContextContentPath, "decision_log");
        if (!Directory.Exists(decisionDir))
            return;

        var pattern = $"{cell.BucketDate:yyyy-MM-dd}_*.md";
        var decisionPath = Directory.EnumerateFiles(decisionDir, pattern)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(decisionPath))
            OnOpenFileInEditor?.Invoke(project, decisionPath);
    }

    // ----- プライベート -----

    private static TimelineHeatmapBuildResult BuildHeatmap(
        IReadOnlyList<ProjectInfo> allProjects,
        ProjectInfo? selectedProject,
        int daysBack,
        bool selectedOnly,
        TimelineText text)
    {
        var scopeProjects = selectedOnly && selectedProject != null
            ? new List<ProjectInfo> { selectedProject }
            : [.. allProjects];

        if (scopeProjects.Count == 0)
        {
            return new TimelineHeatmapBuildResult
            {
                EmptyText = text.NoProjectSelected,
            };
        }

        var cutoff = daysBack > 0
            ? DateTime.Today.AddDays(-daysBack)
            : DateTime.MinValue;

        var rawEntries = new List<TimelineRawEntry>();
        foreach (var project in scopeProjects)
            rawEntries.AddRange(BuildRawEntries(project, cutoff, text));

        if (rawEntries.Count == 0)
        {
            return new TimelineHeatmapBuildResult
            {
                EmptyText = text.NoEvents,
            };
        }

        DateTime startDate;
        DateTime endDate;

        if (daysBack > 0)
        {
            endDate = DateTime.Today;
            startDate = DateTime.Today.AddDays(-(daysBack - 1));
        }
        else
        {
            startDate = rawEntries.Min(e => e.Date).Date;
            endDate = rawEntries.Max(e => e.Date).Date;
        }

        if (startDate > endDate)
            startDate = endDate;

        var bucketDates = new List<DateTime>();
        for (var d = startDate.Date; d <= endDate.Date; d = d.AddDays(1))
            bucketDates.Add(d);

        var buckets = bucketDates
            .Select((date, index) => new TimelineHeatmapBucketItem
            {
                Date = date,
                Label = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ShortLabel = BuildShortBucketLabel(date, index),
            })
            .ToList();

        // タイプ別集計
        var grouped = rawEntries
            .GroupBy(e => (e.ProjectHiddenKey, Date: e.Date.Date))
            .ToDictionary(g => g.Key, g => new
            {
                Total    = g.Count(),
                Focus    = g.Count(e => e.Type == "Focus"),
                Decision = g.Count(e => e.Type == "Decision"),
                Work     = g.Count(e => e.Type == "Work"),
                Pomodoro = g.Count(e => e.Type == "Pomodoro"),
            });

        int maxCount = grouped.Count > 0 ? grouped.Values.Max(v => v.Total) : 0;

        var rows = scopeProjects
            .Select(project =>
            {
                var row = new TimelineHeatmapRowItem
                {
                    ProjectName = project.DisplayName,
                    ProjectKey = project.HiddenKey,
                };

                foreach (var bucket in buckets)
                {
                    grouped.TryGetValue((project.HiddenKey, bucket.Date.Date), out var counts);
                    int count    = counts?.Total    ?? 0;
                    int focus    = counts?.Focus    ?? 0;
                    int decision = counts?.Decision ?? 0;
                    int work     = counts?.Work     ?? 0;
                    int pomodoro = counts?.Pomodoro ?? 0;

                    string dominantType = "";
                    if (count > 0)
                    {
                        if (focus + decision + work == 0)        dominantType = "Pomodoro";
                        else if (focus >= decision && focus >= work)  dominantType = "Focus";
                        else if (decision >= work)               dominantType = "Decision";
                        else                                     dominantType = "Work";
                    }

                    var day = text.FormatLongDate(bucket.Date);
                    row.Cells.Add(new TimelineHeatmapCellItem
                    {
                        ProjectHiddenKey = project.HiddenKey,
                        BucketLabel      = bucket.Label,
                        BucketDate       = bucket.Date,
                        Count            = count,
                        DominantType     = dominantType,
                        FocusCount       = focus,
                        DecisionCount    = decision,
                        WorkCount        = work,
                        ToolTipText      = count > 0
                            ? string.Format(text.CellEntriesFormat,
                                project.DisplayName,
                                day,
                                text.Count(count, text.EntryOneFormat, text.EntryManyFormat),
                                focus, decision, work, pomodoro,
                                focus + decision > 0 ? "\n" + text.SelectToOpen : "")
                            : string.Format(text.CellNoEntriesFormat, project.DisplayName, day),
                    });
                }

                return row;
            })
            .ToList();

        var entriesText = text.Count(rawEntries.Count, text.EntryOneFormat, text.EntryManyFormat);
        var projectsText = text.Count(rows.Count, text.ProjectOneFormat, text.ProjectManyFormat);
        var daysText = text.Count(buckets.Count, text.DayOneFormat, text.DayManyFormat);
        var stats = string.Format(text.GraphStatsFormat, entriesText, projectsText, daysText, maxCount);

        return new TimelineHeatmapBuildResult
        {
            Buckets = buckets,
            Rows = rows,
            Stats = stats,
            EmptyText = text.NoEvents,
        };
    }

    /// <summary>日付は5日おきに出す。</summary>
    private static string BuildShortBucketLabel(DateTime date, int index)
        => index % 5 == 0 ? date.ToString("M/d", CultureInfo.InvariantCulture) : "";

    private static List<TimelineRawEntry> BuildRawEntries(ProjectInfo project, DateTime cutoff, TimelineText text)
    {
        var histDir = Path.Combine(project.AiContextContentPath, "focus_history");
        var logDir = Path.Combine(project.AiContextContentPath, "decision_log");

        var rawEntries = new List<TimelineRawEntry>();

        // Focus History files
        if (Directory.Exists(histDir))
        {
            foreach (var file in Directory.EnumerateFiles(histDir, "*.md"))
            {
                var baseName = Path.GetFileNameWithoutExtension(file);
                if (DateTime.TryParseExact(baseName, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date)
                    && date >= cutoff)
                {
                    rawEntries.Add(new TimelineRawEntry
                    {
                        Date             = date,
                        Path             = file,
                        Type             = "Focus",
                        Topic            = "",
                        PreviewText      = GetFocusPreview(file),
                        ProjectName      = project.Name,
                        ProjectHiddenKey = project.HiddenKey,
                    });
                }
            }
        }

        // Decision Log files
        if (Directory.Exists(logDir))
        {
            foreach (var file in Directory.EnumerateFiles(logDir, "*.md"))
            {
                var baseName = Path.GetFileNameWithoutExtension(file);
                if (baseName == "TEMPLATE")
                    continue;

                var match = Regex.Match(baseName, @"^(\d{4}-\d{2}-\d{2})_(.+)$");
                if (!match.Success)
                    continue;

                if (DateTime.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date)
                    && date >= cutoff)
                {
                    rawEntries.Add(new TimelineRawEntry
                    {
                        Date             = date,
                        Path             = file,
                        Type             = "Decision",
                        Topic            = match.Groups[2].Value,
                        PreviewText      = "",
                        ProjectName      = project.Name,
                        ProjectHiddenKey = project.HiddenKey,
                    });
                }
            }
        }

        // Work folders under shared/_work/
        var workRoot = Path.Combine(project.Path, "shared", "_work");
        if (Directory.Exists(workRoot))
            ScanWorkFolders(workRoot, project, cutoff, rawEntries);

        // Pomodoro logs under focus_history/pomodoro/
        var pomodoroDir = Path.Combine(project.AiContextContentPath, "focus_history", "pomodoro");
        if (Directory.Exists(pomodoroDir))
        {
            foreach (var file in Directory.EnumerateFiles(pomodoroDir, "????-??-??.md"))
            {
                var baseName = Path.GetFileNameWithoutExtension(file);
                if (DateTime.TryParseExact(baseName, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var date)
                    && date >= cutoff)
                {
                    rawEntries.Add(new TimelineRawEntry
                    {
                        Date             = date,
                        Path             = file,
                        Type             = "Pomodoro",
                        Topic            = "",
                        PreviewText      = GetPomodoroPreview(file, text),
                        ProjectName      = project.Name,
                        ProjectHiddenKey = project.HiddenKey,
                    });
                }
            }
        }

        return rawEntries;
    }

    private static string GetPomodoroPreview(string filePath, TimelineText text)
    {
        try
        {
            var lines = File.ReadAllLines(filePath);
            int completed = lines.Count(l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains("completed"));
            int totalMin = 0;
            foreach (var line in lines.Where(l => l.StartsWith("- ", StringComparison.Ordinal) && l.Contains("min ")))
            {
                var m = Regex.Match(line, @"(\d+)min");
                if (m.Success) totalMin += int.Parse(m.Groups[1].Value);
            }
            return string.Format(text.PomodoroPreviewFormat, completed, totalMin);
        }
        catch
        {
            return text.NoPreview;
        }
    }

    /// <summary>
    /// shared/_work/ 以下の日付フォルダをスキャンして rawEntries に追加する。
    /// General:    _work/{year(4d)}/{yearMonth(6d)}/{yyyyMMdd}_{name}
    /// Workstream: _work/{workstreamId}/{yearMonth(6d)}/{yyyyMMdd}_{name}
    /// </summary>
    private static void ScanWorkFolders(string workRoot, ProjectInfo project, DateTime cutoff, List<TimelineRawEntry> rawEntries)
    {
        string[] l1Dirs;
        try { l1Dirs = Directory.GetDirectories(workRoot); }
        catch (Exception ex) { Debug.WriteLine($"[Timeline] _work L1 error: {ex.Message}"); return; }

        foreach (var l1 in l1Dirs)
        {
            string[] l2Dirs;
            try { l2Dirs = Directory.GetDirectories(l1); }
            catch { continue; }

            foreach (var l2 in l2Dirs)
            {
                if (!Regex.IsMatch(Path.GetFileName(l2)!, @"^\d{6}$"))
                    continue;

                string[] l3Dirs;
                try { l3Dirs = Directory.GetDirectories(l2); }
                catch { continue; }

                foreach (var l3 in l3Dirs)
                {
                    var name = Path.GetFileName(l3)!;
                    if (!Regex.IsMatch(name, @"^\d{8}_"))
                        continue;

                    if (!DateTime.TryParseExact(name[..8], "yyyyMMdd",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var date)
                        || date < cutoff)
                        continue;

                    rawEntries.Add(new TimelineRawEntry
                    {
                        Date             = date,
                        Path             = l3,
                        Type             = "Work",
                        Topic            = name[9..],
                        PreviewText      = "",
                        ProjectName      = project.Name,
                        ProjectHiddenKey = project.HiddenKey,
                    });
                }
            }
        }
    }

    /// <summary>focus_history ファイルから「今やってること」セクションの最初の箇条書きを取得。
    /// ファイルの LastWriteTimeUtc が変わっていなければキャッシュ値を返す。</summary>
    private static string GetFocusPreview(string filePath)
    {
        try
        {
            var lwt = File.GetLastWriteTimeUtc(filePath);
            lock (_previewCacheLock)
            {
                if (_previewCache.TryGetValue(filePath, out var cached) && cached.Lwt == lwt)
                    return cached.Preview;
            }

            var (content, _) = EncodingDetector.ReadFile(filePath);
            var lines = content.Split('\n');
            bool inSection = false;
            string result = "";

            foreach (var raw in lines)
            {
                var line = raw.TrimEnd('\r');
                if (Regex.IsMatch(line, @"^## (今やってること|Now doing)"))
                {
                    inSection = true;
                    continue;
                }

                if (inSection && Regex.IsMatch(line, @"^## "))
                    break;

                if (inSection && Regex.IsMatch(line, @"^\s*-\s+\S"))
                {
                    var preview = Regex.Replace(line, @"^\s*-\s+", "").Trim();
                    result = preview.Length > 80 ? preview[..77] + "..." : preview;
                    break;
                }
            }

            // fallback: first non-empty line
            if (result.Length == 0)
            {
                foreach (var raw in lines)
                {
                    var trimmed = raw.TrimEnd('\r').Trim();
                    if (trimmed.Length > 0
                        && !trimmed.StartsWith('#')
                        && !trimmed.StartsWith("<!--", StringComparison.Ordinal)
                        && !trimmed.StartsWith("---", StringComparison.Ordinal)
                        && trimmed != "-")
                    {
                        result = trimmed.Length > 80 ? trimmed[..77] + "..." : trimmed;
                        break;
                    }
                }
            }

            lock (_previewCacheLock)
                _previewCache[filePath] = (lwt, result);

            return result;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Timeline] Failed to read focus preview: {filePath}: {ex}");
        }

        return "";
    }

    private sealed class TimelineRawEntry
    {
        public DateTime Date { get; init; }
        public string Path { get; init; } = "";
        public string Type { get; init; } = "";
        public string Topic { get; init; } = "";
        public string PreviewText { get; init; } = "";
        public string ProjectName { get; init; } = "";
        public string ProjectHiddenKey { get; init; } = "";
    }

    private sealed class TimelineHeatmapBuildResult
    {
        public List<TimelineHeatmapBucketItem> Buckets { get; init; } = [];
        public List<TimelineHeatmapRowItem> Rows { get; init; } = [];
        public string Stats { get; init; } = "";
        public string EmptyText { get; init; } = "";
    }

    /// <summary>
    /// Strings captured on the UI thread before background work so that
    /// resource lookups never run off the dispatcher thread.
    /// </summary>
    private sealed class TimelineText
    {
        public string PomodoroPreviewFormat { get; init; } = "";
        public string NoPreview { get; init; } = "";
        public string EntryOneFormat { get; init; } = "";
        public string EntryManyFormat { get; init; } = "";
        public string ProjectOneFormat { get; init; } = "";
        public string ProjectManyFormat { get; init; } = "";
        public string DayOneFormat { get; init; } = "";
        public string DayManyFormat { get; init; } = "";
        public string GraphStatsFormat { get; init; } = "";
        public string CellEntriesFormat { get; init; } = "";
        public string CellNoEntriesFormat { get; init; } = "";
        public string SelectToOpen { get; init; } = "";
        public string NoProjectSelected { get; init; } = "";
        public string NoEvents { get; init; } = "";

        public static TimelineText Capture() => new()
        {
            PomodoroPreviewFormat = Loc.Get("Str_Timeline_PomodoroPreviewFormat"),
            NoPreview = Loc.Get("Str_Timeline_NoPreview"),
            EntryOneFormat = Loc.Get("Str_Timeline_EntryCountOneFormat"),
            EntryManyFormat = Loc.Get("Str_Timeline_EntryCountManyFormat"),
            ProjectOneFormat = Loc.Get("Str_Timeline_ProjectCountOneFormat"),
            ProjectManyFormat = Loc.Get("Str_Timeline_ProjectCountManyFormat"),
            DayOneFormat = Loc.Get("Str_Timeline_DayCountOneFormat"),
            DayManyFormat = Loc.Get("Str_Timeline_DayCountManyFormat"),
            GraphStatsFormat = Loc.Get("Str_Timeline_GraphStatsFormat"),
            CellEntriesFormat = Loc.Get("Str_Timeline_CellEntriesFormat"),
            CellNoEntriesFormat = Loc.Get("Str_Timeline_CellNoEntriesFormat"),
            SelectToOpen = Loc.Get("Str_Timeline_SelectToOpen"),
            NoProjectSelected = Loc.Get("Str_Timeline_NoProjectSelected"),
            NoEvents = Loc.Get("Str_Timeline_NoEventsForRange"),
        };

        public string Count(int count, string oneFormat, string manyFormat)
            => string.Format(count == 1 ? oneFormat : manyFormat, count);

        public string FormatLongDate(DateTime date)
            => Loc.CurrentLanguage == "ja"
                ? date.ToString("yyyy/M/d", CultureInfo.InvariantCulture)
                : date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
    }
}
