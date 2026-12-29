using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Models;
using Curia.Helpers;
using Curia.Services;
using Curia.Views;
using Curia.Views.Controls;

namespace Curia.ViewModels;

public enum WikiTab { Pages, Query, Lint, Prompts }

// ────────────────────────────────────────────────────
// カテゴリ表示用アイテム
// ────────────────────────────────────────────────────

public class WikiCategoryItem
{
    public string Name { get; set; } = "";
    public bool IsDeletable { get; set; }
}

// ────────────────────────────────────────────────────
// ページツリー用アイテム
// ────────────────────────────────────────────────────

public partial class WikiTreeItem : ObservableObject
{
    public string Title { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public bool IsCategory { get; set; }
    public ObservableCollection<WikiTreeItem> Children { get; } = [];

    [ObservableProperty] private bool isExpanded = true;
}

// ────────────────────────────────────────────────────
// Lint Issue 表示用
// ────────────────────────────────────────────────────

public class WikiLintIssueViewModel
{
    public string Category { get; set; } = "";
    public string Severity { get; set; } = "";
    public string Description { get; set; } = "";
    public string? PagePath { get; set; }
}

public sealed class WikiCardViewModel : ObservableObject
{
    public WikiCardViewModel(ProjectInfo project, string domain, string wikiRoot, int pageCount, DateTime? lastUpdated)
    {
        Project = project;
        Domain = domain;
        WikiRoot = wikiRoot;
        PageCount = pageCount;
        LastUpdated = lastUpdated;
    }

    public ProjectInfo Project { get; }
    public string Domain { get; }
    public string WikiRoot { get; }
    public int PageCount { get; }
    public DateTime? LastUpdated { get; }
    public string ProjectName => Project.DisplayName;
    public string CardTitle => $"{ProjectName} / {Domain}";
    public string UpdatedDateText => LastUpdated?.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) ?? "-";
    public string LastUpdatedText => LastUpdated.HasValue
        ? FormatLastUpdated(LastUpdated.Value)
        : Loc.Get("Str_Wiki_NoUpdates");

    public void RefreshLocalizedTexts() => OnPropertyChanged(nameof(LastUpdatedText));

    private static string FormatLastUpdated(DateTime lastUpdated)
    {
        var elapsed = DateTime.Now - lastUpdated;
        if (elapsed.TotalMinutes < 1) return Loc.Get("Str_Wiki_UpdatedJustNow");
        if (elapsed.TotalHours < 1) return Loc.Format("Str_Wiki_UpdatedMinutesAgoFormat", (int)elapsed.TotalMinutes);
        if (elapsed.TotalDays < 1) return Loc.Format("Str_Wiki_UpdatedHoursAgoFormat", (int)elapsed.TotalHours);
        if (elapsed.TotalDays < 7) return Loc.Format("Str_Wiki_UpdatedDaysAgoFormat", (int)elapsed.TotalDays);
        return Loc.Format("Str_Wiki_UpdatedDateFormat", lastUpdated.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }
}

// ────────────────────────────────────────────────────
// WikiViewModel
// ────────────────────────────────────────────────────

public partial class WikiViewModel : ObservableObject
{
    private readonly ProjectDiscoveryService _discovery;
    private readonly ConfigService _config;
    private readonly WikiService _wikiService;
    private readonly WikiIngestService _ingestService;
    private readonly WikiQueryService _queryService;
    private readonly WikiLintService _lintService;
    private readonly LlmClientService _llmClient;
    private readonly TrayService _trayService;

    private CancellationTokenSource? _ingestCts;
    private CancellationTokenSource? _queryCts;
    private CancellationTokenSource? _saveAnswerCts;
    private CancellationTokenSource? _lintCts;
    private CancellationTokenSource? _previewLoadCts;
    private CancellationTokenSource? _searchDebounceCts;
    private const int SearchDebounceMs = 250;
    private int _previewLoadVersion;
    private WikiTreeItem? _lastLoadedTreeItem;
    private bool _suppressTreeSelectionChange;
    private ProjectInfo? _lastProject;
    private string? _lastDomain;
    private bool _suppressProjectDomainChange;
    private bool _suppressDirtyTracking;
    private string _loadedPageContent = "";
    private readonly AsyncInitializationGate _initialization = new();
    private IReadOnlyList<WikiPageItem> _lastPages = [];
    private bool _lintHasRun;
    private DateTime? _lintLastRunAt;

    // ── プロジェクト選択 ──────────────────────────────
    [ObservableProperty] private ObservableCollection<ProjectInfo> projects = [];
    [ObservableProperty] private ObservableCollection<WikiCardViewModel> wikiCards = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowLanding), nameof(ShowDomainChoice), nameof(ShowCreateForm), nameof(ShowWiki), nameof(ShowSelectors))]
    private ProjectInfo? selectedProject;
    [ObservableProperty] private ObservableCollection<string> domains = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowLanding), nameof(ShowDomainChoice), nameof(ShowCreateForm), nameof(ShowWiki), nameof(ShowSelectors))]
    private string? selectedDomain;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowLanding), nameof(ShowDomainChoice), nameof(ShowCreateForm), nameof(ShowWiki), nameof(ShowSelectors))]
    private bool hasWiki;
    [ObservableProperty] private string wikiRoot = "";

    // ── タブ切替 ──────────────────────────────────────
    [ObservableProperty] private WikiTab activeTab = WikiTab.Pages;
    public bool IsPagesTab   => ActiveTab == WikiTab.Pages;
    public bool IsQueryTab   => ActiveTab == WikiTab.Query;
    public bool IsLintTab    => ActiveTab == WikiTab.Lint;
    public bool IsPromptsTab => ActiveTab == WikiTab.Prompts;

    // ── カテゴリ管理 ─────────────────────────────────
    private static readonly HashSet<string> DefaultCategoryNames =
        new(["sources", "entities", "concepts", "analysis"], StringComparer.OrdinalIgnoreCase);

    [ObservableProperty] private bool isWikiReadOnly;
    [ObservableProperty] private string wikiReadOnlyReason = "";
    [ObservableProperty] private ObservableCollection<WikiCategoryItem> definedCategories = [];
    [ObservableProperty] private ObservableCollection<string> undefinedCategories = [];
    [ObservableProperty] private string agentsMdCategoryWarning = "";
    [ObservableProperty] private bool hasAgentsMdWarning;
    [ObservableProperty] private string newCategoryName = "";
    private WikiCategoriesConfig _currentCategoriesConfig = new();

    // ── Prompt Settings ───────────────────────────────
    [ObservableProperty] private string promptImportSystemPrefix = "";
    [ObservableProperty] private string promptImportSystemSuffix = "";
    [ObservableProperty] private string promptImportUserSuffix = "";
    [ObservableProperty] private string promptQuerySystemPrefix = "";
    [ObservableProperty] private string promptQuerySystemSuffix = "";
    [ObservableProperty] private string promptQueryUserSuffix = "";
    [ObservableProperty] private string promptLintSystemPrefix = "";
    [ObservableProperty] private string promptLintSystemSuffix = "";
    [ObservableProperty] private string promptLintUserSuffix = "";
    [ObservableProperty] private bool isPromptReadOnly;
    [ObservableProperty] private string promptStatusText = "";
    [ObservableProperty] private string defaultImportSystemPrompt = "";
    [ObservableProperty] private string defaultQuerySystemPrompt = "";
    [ObservableProperty] private string defaultLintSystemPrompt = "";

    // ── Wiki Schema ───────────────────────────────────
    [ObservableProperty] private string wikiSchemaContent = "";
    [ObservableProperty] private bool isWikiSchemaDirty;
    [ObservableProperty] private string wikiSchemaStatusText = "";
    private bool _suppressWikiSchemaDirtyTracking;

    // ── Pages タブ ───────────────────────────────────
    [ObservableProperty] private ObservableCollection<WikiTreeItem> pageTree = [];
    [ObservableProperty] private WikiTreeItem? selectedTreeItem;
    [ObservableProperty] private string previewContent = "";
    [ObservableProperty] private string selectedPagePath = "";
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private bool isPageDirty;
    [ObservableProperty] private bool isEditMode;
    public bool IsRenderMode => !IsEditMode;

    // ── Query タブ ───────────────────────────────────
    [ObservableProperty] private string queryText = "";
    [ObservableProperty] private string queryAnswer = "";
    [ObservableProperty] private ObservableCollection<string> queryReferencedPages = [];
    [ObservableProperty] private ObservableCollection<WikiQueryRecord> queryHistory = [];
    [ObservableProperty] private ObservableCollection<WikiQueryRecord> conversationLog = [];
    [ObservableProperty] private ObservableCollection<WikiQueryRecord> sessionPreviewRecords = [];
    [ObservableProperty] private bool isQuerying;
    [ObservableProperty] private bool hasQueryAnswer;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSaveAnswer))] private WikiQueryRecord? lastQueryRecord;
    public bool CanSaveAnswer => LastQueryRecord != null;
    [ObservableProperty] private bool hasMoreHistory;
    [ObservableProperty] private WikiQueryRecord? selectedQueryRecord;

    private string _currentSessionId = "";
    private bool _currentSessionHistoryAdded;
    private List<string> _pastSessionFiles = [];
    private int _nextSessionIndex;

    // ── Lint タブ ─────────────────────────────────────
    [ObservableProperty] private ObservableCollection<WikiLintIssueViewModel> lintIssues = [];
    [ObservableProperty] private string lintLastRunText = Loc.Get("Str_Wiki_NotRunYet");
    [ObservableProperty] private bool isLinting;
    [ObservableProperty] private bool showLintHigh = true;
    [ObservableProperty] private bool showLintMedium = true;
    [ObservableProperty] private bool showLintLow = true;
    [ObservableProperty] private string lintEmptyText = Loc.Get("Str_Wiki_LintEmptyInitial");
    private readonly List<WikiLintIssueViewModel> _allLintIssues = [];
    [ObservableProperty] private int lintHighCount;
    [ObservableProperty] private int lintMediumCount;
    [ObservableProperty] private int lintLowCount;

    public string LintHighLabel => Loc.Format("Str_Wiki_HighCountFormat", LintHighCount);
    public string LintMediumLabel => Loc.Format("Str_Wiki_MediumCountFormat", LintMediumCount);
    public string LintLowLabel => Loc.Format("Str_Wiki_LowCountFormat", LintLowCount);

    partial void OnLintHighCountChanged(int value) => OnPropertyChanged(nameof(LintHighLabel));
    partial void OnLintMediumCountChanged(int value) => OnPropertyChanged(nameof(LintMediumLabel));
    partial void OnLintLowCountChanged(int value) => OnPropertyChanged(nameof(LintLowLabel));

    // ── 共通 ─────────────────────────────────────────
    [ObservableProperty] private bool isLoading;
    [ObservableProperty] private bool isImporting;
    [ObservableProperty] private bool isAiEnabled;
    [ObservableProperty] private string statusText = "";
    [ObservableProperty] private int editorFontSize = 14;
    [ObservableProperty] private int markdownRenderFontSize = 13;
    [ObservableProperty] private string editorTextColor = "";
    [ObservableProperty] private string markdownRenderTextColor = "";

    // ── Wiki 初期化 ───────────────────────────────────
    [ObservableProperty] private string newWikiDomain = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowLanding), nameof(ShowDomainChoice), nameof(ShowCreateForm), nameof(ShowWiki), nameof(ShowSelectors))]
    private bool isCreatingNewDomain;

    public bool IsProjectSelected => SelectedProject != null;
    public bool IsDomainSelected  => !string.IsNullOrEmpty(SelectedDomain);
    public bool IsLanding => SelectedProject == null;
    public bool HasWikiCards => WikiCards.Count > 0;

    // 画面の状態。同時に出るのは1つだけ
    public bool ShowLanding      => !IsProjectSelected && !IsCreatingNewDomain;
    public bool ShowDomainChoice => IsProjectSelected && !IsDomainSelected && !IsCreatingNewDomain;
    public bool ShowCreateForm   => IsCreatingNewDomain || (IsDomainSelected && !HasWiki);
    public bool ShowWiki         => HasWiki && !IsCreatingNewDomain;
    public bool ShowSelectors    => IsProjectSelected && !IsCreatingNewDomain;

    public WikiViewModel(
        ProjectDiscoveryService discovery,
        ConfigService config,
        WikiService wikiService,
        WikiIngestService ingestService,
        WikiQueryService queryService,
        WikiLintService lintService,
        LlmClientService llmClient,
        TrayService trayService)
    {
        _discovery    = discovery;
        _config       = config;
        _wikiService  = wikiService;
        _ingestService = ingestService;
        _queryService = queryService;
        _lintService  = lintService;
        _llmClient    = llmClient;
        _trayService  = trayService;

        var settings = _config.LoadSettings();
        IsAiEnabled              = settings.AiEnabled;
        EditorFontSize           = settings.EditorFontSize;
        MarkdownRenderFontSize   = settings.MarkdownRenderFontSize;
        EditorTextColor          = settings.EditorTextColor;
        MarkdownRenderTextColor  = settings.MarkdownRenderTextColor;
        WeakReferenceMessenger.Default.Register<AiEnabledChangedMessage>(this,
            (_, msg) => IsAiEnabled = msg.Enabled);
        WeakReferenceMessenger.Default.Register<FontSizeChangedMessage>(this, (_, msg) =>
        {
            EditorFontSize         = msg.EditorFontSize;
            MarkdownRenderFontSize = msg.MarkdownRenderFontSize;
        });
        WeakReferenceMessenger.Default.Register<TextColorChangedMessage>(this, (_, msg) =>
        {
            EditorTextColor         = msg.EditorTextColor;
            MarkdownRenderTextColor = msg.MarkdownRenderTextColor;
        });
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this,
            (_, _) => RefreshLocalizedTexts());
    }

    private void RefreshLocalizedTexts()
    {
        ApplyReadOnlyStateFromConfig();
        OnPropertyChanged(nameof(LintHighLabel));
        OnPropertyChanged(nameof(LintMediumLabel));
        OnPropertyChanged(nameof(LintLowLabel));
        if (_lintLastRunAt.HasValue)
            LintLastRunText = Loc.Format("Str_Wiki_LastRunFormat",
                _lintLastRunAt.Value.ToString("MMM d, yyyy, HH:mm", CultureInfo.InvariantCulture));
        else
            LintLastRunText = Loc.Get("Str_Wiki_NotRunYet");
        UpdateLintEmptyText();
        foreach (var card in WikiCards)
            card.RefreshLocalizedTexts();
        if (HasWiki && _lastPages.Count > 0)
            BuildPageTree(_lastPages);
        if (IsPromptReadOnly)
            PromptStatusText = Loc.Get("Str_Wiki_UnsupportedPromptsVersion");
    }

    private void ApplyReadOnlyStateFromConfig()
    {
        if (_currentCategoriesConfig.IsUnknownVersion)
        {
            IsWikiReadOnly = true;
            WikiReadOnlyReason = Loc.Get("Str_Wiki_UnsupportedCategoriesVersion");
        }
        else if (_currentCategoriesConfig.HasNamingConflict)
        {
            IsWikiReadOnly = true;
            WikiReadOnlyReason = Loc.Format("Str_Wiki_CategoryNamingConflictFormat", _currentCategoriesConfig.ConflictDetail);
        }
        else
        {
            IsWikiReadOnly = false;
            WikiReadOnlyReason = "";
        }
    }

    // ────────────────────────────────────────────────
    // 初期化
    // ────────────────────────────────────────────────

    public async Task InitAsync()
    {
        IsLoading = true;
        try
        {
            await LoadProjectsAndWikiCardsAsync(force: false);
        }
        finally { IsLoading = false; }
    }

    public Task EnsureInitializedAsync() => _initialization.EnsureAsync(InitAsync);

    /// <summary>ページを開くたびに呼ぶ。プロジェクトの増減があったときだけ一覧とカードを読み直す。</summary>
    public async Task RefreshProjectsAsync()
    {
        var all = await _discovery.GetProjectInfoListAsync();
        var hidden = _config.LoadHiddenProjects();
        var visible = all.Where(project => !hidden.Contains(project.HiddenKey)).ToList();
        if (visible.Select(project => project.HiddenKey).SequenceEqual(Projects.Select(project => project.HiddenKey)))
            return;

        // 一覧を作り直すと選択が外れ、編集中のページが閉じるため、差分だけを反映する
        Projects.SyncByKey(visible);
        await LoadWikiCardsAsync(visible);
    }

    private async Task LoadProjectsAndWikiCardsAsync(bool force)
    {
        var all = await _discovery.GetProjectInfoListAsync(force);
        var hidden = _config.LoadHiddenProjects();
        var visible = all.Where(project => !hidden.Contains(project.HiddenKey)).ToList();
        var selectedKey = SelectedProject?.HiddenKey;

        Projects.Clear();
        foreach (var project in visible)
            Projects.Add(project);

        if (selectedKey != null)
            SelectedProject = Projects.FirstOrDefault(project => project.HiddenKey == selectedKey);

        await LoadWikiCardsAsync(visible);
    }

    private async Task LoadWikiCardsAsync(IReadOnlyCollection<ProjectInfo> visibleProjects)
    {
        var cards = await Task.Run(() =>
        {
            var result = new List<WikiCardViewModel>();

            foreach (var project in visibleProjects)
            {
                string? contextPath;
                try
                {
                    contextPath = GetContextPath(project);
                    if (contextPath == null) continue;

                    var domains = WikiService.GetDomains(contextPath);
                    foreach (var domain in domains)
                    {
                        try
                        {
                            var wikiRoot = WikiService.GetWikiRoot(contextPath, domain);
                            var pages = _wikiService.GetAllPages(wikiRoot);
                            var pageCount = pages.Count(page => !page.IsRoot);
                            var lastUpdated = pages.Count > 0
                                ? pages.Max(page => page.LastModified)
                                : (DateTime?)null;

                            result.Add(new WikiCardViewModel(
                                project,
                                domain,
                                wikiRoot,
                                pageCount,
                                lastUpdated));
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"Wiki card scan skipped '{project.Name}/{domain}': {ex.Message}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Wiki card scan skipped project '{project.Name}': {ex.Message}");
                }
            }

            return result
                .OrderBy(card => card.ProjectName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(card => card.Domain, StringComparer.OrdinalIgnoreCase)
                .ToList();
        });

        WikiCards.Clear();
        foreach (var card in cards)
            WikiCards.Add(card);
        OnPropertyChanged(nameof(HasWikiCards));
    }

    [RelayCommand]
    private async Task RefreshWikiCards()
    {
        if (IsLoading) return;

        IsLoading = true;
        try
        {
            await LoadProjectsAndWikiCardsAsync(force: true);
        }
        finally { IsLoading = false; }
    }

    // ────────────────────────────────────────────────
    // プロジェクト変更
    // ────────────────────────────────────────────────

    partial void OnSelectedProjectChanged(ProjectInfo? value)
    {
        if (_suppressProjectDomainChange) return;

        if (!ReferenceEquals(value, _lastProject) && (IsPageDirty || IsWikiSchemaDirty) && !ConfirmDiscardDomainChanges())
        {
            _suppressProjectDomainChange = true;
            try { SelectedProject = _lastProject; }
            finally { _suppressProjectDomainChange = false; }
            return;
        }

        _lastProject = value;
        _lastDomain = null;
        ResetPageAndSchemaState();
        CancelPendingSearch();
        OnPropertyChanged(nameof(IsProjectSelected));
        OnPropertyChanged(nameof(IsLanding));

        _suppressProjectDomainChange = true;
        try
        {
            if (value == null)
            {
                HasWiki = false;
                WikiRoot = "";
                Domains.Clear();
                SelectedDomain = null;
                OnPropertyChanged(nameof(IsDomainSelected));
                return;
            }

            var contextPath = GetContextPath(value);
            if (contextPath == null)
            {
                HasWiki = false;
                WikiRoot = "";
                Domains.Clear();
                SelectedDomain = null;
                OnPropertyChanged(nameof(IsDomainSelected));
                return;
            }

            var domainList = WikiService.GetDomains(contextPath);
            Domains.Clear();
            foreach (var d in domainList) Domains.Add(d);

            // 常に SelectedDomain を null にして、ユーザーに選択させる (AC-68)
            SelectedDomain = null;
            OnPropertyChanged(nameof(IsDomainSelected));
            HasWiki = false;
            WikiRoot = "";
        }
        finally { _suppressProjectDomainChange = false; }
    }

    partial void OnSelectedDomainChanged(string? value)
    {
        if (_suppressProjectDomainChange) return;

        if (!string.Equals(value, _lastDomain, StringComparison.Ordinal) && (IsPageDirty || IsWikiSchemaDirty) && !ConfirmDiscardDomainChanges())
        {
            _suppressProjectDomainChange = true;
            try { SelectedDomain = _lastDomain; }
            finally { _suppressProjectDomainChange = false; }
            return;
        }

        _lastDomain = value;
        ResetPageAndSchemaState();
        CancelPendingSearch();
        OnPropertyChanged(nameof(IsDomainSelected));
        if (SelectedProject == null || string.IsNullOrEmpty(value))
        {
            HasWiki = false;
            WikiRoot = "";
            return;
        }

        var contextPath = GetContextPath(SelectedProject);
        if (contextPath == null) return;

        string root;
        try
        {
            root = WikiService.GetWikiRoot(contextPath, value);
        }
        catch (ArgumentException ex)
        {
            HasWiki = false;
            WikiRoot = "";
            StatusText = ex.Message;
            return;
        }

        WikiRoot = root;
        HasWiki = Directory.Exists(root);

        if (HasWiki)
        {
            _currentSessionId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            _queryService.StartNewSession(WikiRoot, _currentSessionId);
            QueryHistory.Clear();
            ConversationLog.Clear();
            SessionPreviewRecords.Clear();
            _currentSessionHistoryAdded = false;
            HasQueryAnswer = false;
            LastQueryRecord = null;
            QueryReferencedPages.Clear();
            HasMoreHistory = false;
            _ = LoadInitialHistoryAsync();
            _ = InitializeWikiDomainAsync();
        }
    }

    // ────────────────────────────────────────────────
    // タブ切替
    // ────────────────────────────────────────────────

    partial void OnActiveTabChanged(WikiTab value)
    {
        OnPropertyChanged(nameof(IsPagesTab));
        OnPropertyChanged(nameof(IsQueryTab));
        OnPropertyChanged(nameof(IsLintTab));
        OnPropertyChanged(nameof(IsPromptsTab));
    }

    partial void OnIsEditModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsRenderMode));
    }

    [RelayCommand] private void SwitchToPages()   => ActiveTab = WikiTab.Pages;
    [RelayCommand] private void SwitchToQuery()   => ActiveTab = WikiTab.Query;
    [RelayCommand] private void SwitchToLint()    => ActiveTab = WikiTab.Lint;
    [RelayCommand] private void SwitchToPrompts() => ActiveTab = WikiTab.Prompts;

    [RelayCommand] private void ShowCreateDomain() { StatusText = ""; IsCreatingNewDomain = true; }
    [RelayCommand] private void CancelCreateDomain() { StatusText = ""; IsCreatingNewDomain = false; }

    [RelayCommand]
    private void ReturnToWikiLanding()
    {
        ActiveTab = WikiTab.Pages;
        IsCreatingNewDomain = false;
        SelectedProject = null;
    }

    [RelayCommand]
    private void SelectWiki(WikiCardViewModel? card)
    {
        if (card == null) return;

        var targetProject = Projects.FirstOrDefault(project => project.HiddenKey == card.Project.HiddenKey);
        if (targetProject == null) return;

        var contextPath = GetContextPath(targetProject);
        if (contextPath == null) return;

        string? targetDomain;
        try
        {
            targetDomain = WikiService.GetDomains(contextPath)
                .FirstOrDefault(domain => string.Equals(domain, card.Domain, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Wiki card selection failed '{card.CardTitle}': {ex.Message}");
            return;
        }

        if (targetDomain == null) return;

        ActiveTab = WikiTab.Pages;
        IsCreatingNewDomain = false;
        SelectedProject = targetProject;
        if (ReferenceEquals(SelectedProject, targetProject))
            SelectedDomain = targetDomain;
    }

    // ────────────────────────────────────────────────
    // Pages タブ
    // ────────────────────────────────────────────────

    /// <summary>Wiki ドメイン切替時の初期化（リカバリ → カテゴリロード → ページロード）。</summary>
    private async Task InitializeWikiDomainAsync()
    {
        if (!HasWiki) return;

        // 起動時トランザクション復旧 (AC-28, AC-29, AC-38, AC-39)
        try { await Task.Run(() => _wikiService.RecoverPendingTransactionAsync(WikiRoot)); } catch { }
        try { await Task.Run(() => _wikiService.RecoverPendingRenameAsync(WikiRoot)); }      catch { }

        // カテゴリ設定ロード
        await LoadCategoriesAsync();

        // Prompt 設定ロード
        LoadPromptSettings();

        // Wiki Schema ロード
        await LoadWikiSchemaAsync();

        // AGENTS.md 整合チェック (AC-44)
        CheckAgentsMdConsistency();

        await LoadPagesAsync();
    }

    private async Task LoadCategoriesAsync()
    {
        _currentCategoriesConfig = await Task.Run(() => _wikiService.LoadCategories(WikiRoot));

        // 読み取り専用判定 (AC-51, AC-67)
        ApplyReadOnlyStateFromConfig();

        // カテゴリ表示リスト更新 (AC-1, AC-55)
        var (defined, undefined) = _wikiService.GetCategoryDisplayList(WikiRoot);
        DefinedCategories.Clear();
        foreach (var c in defined)
            DefinedCategories.Add(new WikiCategoryItem
            {
                Name = c,
                IsDeletable = !DefaultCategoryNames.Contains(c)
            });
        UndefinedCategories.Clear();
        foreach (var c in undefined) UndefinedCategories.Add(c);
    }

    [RelayCommand]
    private async Task ReloadCategories()
    {
        await LoadCategoriesAsync();
        CheckAgentsMdConsistency();
        await LoadPagesAsync();
        StatusText = Loc.Get("Str_Wiki_CategoriesReloaded");
    }

    private void CheckAgentsMdConsistency()
    {
        if (!HasWiki) return;
        var (isValid, issue) = _wikiService.CheckAgentsMdCategoryBlock(WikiRoot, _currentCategoriesConfig.Categories);
        if (!isValid && issue != null)
        {
            AgentsMdCategoryWarning = issue;
            HasAgentsMdWarning = true;
        }
        else
        {
            AgentsMdCategoryWarning = "";
            HasAgentsMdWarning = false;
        }
    }

    [RelayCommand]
    private async Task RepairAgentsMd()
    {
        if (!HasWiki) return;
        try
        {
            await _wikiService.UpdateAgentsMdCategoryBlockAsync(WikiRoot, _currentCategoriesConfig.Categories);
            CheckAgentsMdConsistency();
            StatusText = Loc.Get("Str_Wiki_AgentsRepaired");
        }
        catch (Exception ex) { StatusText = Loc.Format("Str_Wiki_RepairFailedFormat", ex.Message); }
    }

    private async Task LoadPagesAsync()
    {
        if (!HasWiki) return;
        var wikiRoot = WikiRoot;
        IsLoading = true;
        try
        {
            var pages = await Task.Run(() => _wikiService.GetAllPages(wikiRoot));
            if (!HasWiki || !string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal))
                return;
            BuildPageTree(pages);
        }
        finally { IsLoading = false; }
    }

    private void BuildPageTree(IReadOnlyList<WikiPageItem> pages)
    {
        _lastPages = pages;
        PageTree.Clear();

        // 1. ルートファイル (index.md / log.md)
        var rootItems = pages.Where(p => p.IsRoot).OrderBy(p => p.RelativePath).ToList();
        if (rootItems.Count > 0)
        {
            var rootNode = new WikiTreeItem { Title = Loc.Get("Str_Wiki_WikiFiles"), IsCategory = true, IsExpanded = true };
            foreach (var p in rootItems)
                rootNode.Children.Add(new WikiTreeItem { Title = p.Title, RelativePath = p.RelativePath });
            PageTree.Add(rootNode);
        }

        // 2. カテゴリ別のツリー構築
        // 表示順: sources 先頭 → 設定ファイル順（DefinedCategories） → 未定義（名前昇順）
        var definedNames = DefinedCategories.Select(x => x.Name).ToList();
        var allCategoryNames = definedNames.Concat(UndefinedCategories).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var catName in allCategoryNames)
        {
            var catLower = catName.ToLowerInvariant();
            var catPages = pages.Where(p => p.Category.Equals(catLower, StringComparison.OrdinalIgnoreCase))
                                .OrderBy(p => p.RelativePath).ToList();

            if (catPages.Count == 0 && !Directory.Exists(Path.Combine(WikiService.GetPagesDir(WikiRoot), catLower)))
                continue;

            // カテゴリのトップレベルノード
            var isUndefined = UndefinedCategories.Contains(catName, StringComparer.OrdinalIgnoreCase);
            var displayTitle = isUndefined ? Loc.Format("Str_Wiki_CategoryReadOnlyFormat", catLower) : catLower;
            
            // sources はデフォルトで閉じる (AC-68)
            bool isSources = string.Equals(catLower, "sources", StringComparison.OrdinalIgnoreCase);
            var categoryNode = new WikiTreeItem 
            { 
                Title = displayTitle, 
                IsCategory = true, 
                IsExpanded = !isSources 
            };

            // 階層構造の構築
            BuildRecursiveTree(categoryNode, catPages, $"pages/{catLower}/");

            if (categoryNode.Children.Count > 0)
            {
                PageTree.Add(categoryNode);
            }
        }
    }

    /// <summary>
    /// ファイルパスのリストから再帰的なツリー構造を構築する。
    /// </summary>
    private void BuildRecursiveTree(WikiTreeItem parent, List<WikiPageItem> pages, string basePrefix)
    {
        var folders = new Dictionary<string, WikiTreeItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var page in pages)
        {
            var relPath = page.RelativePath;
            if (!relPath.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase)) continue;

            var subPath = relPath[basePrefix.Length..];
            var segments = subPath.Split('/');

            var currentParent = parent;
            for (int i = 0; i < segments.Length - 1; i++)
            {
                var folderName = segments[i];
                if (!folders.TryGetValue(folderName, out var folderNode))
                {
                    folderNode = new WikiTreeItem { Title = folderName, IsCategory = true, IsExpanded = true };
                    currentParent.Children.Add(folderNode);
                    folders[folderName] = folderNode;
                }
                currentParent = folderNode;
            }

            // ファイルを追加
            currentParent.Children.Add(new WikiTreeItem 
            { 
                Title = page.Title, 
                RelativePath = page.RelativePath 
            });
        }
    }

    private static bool ConfirmDiscardUnsavedChanges(string targetName) =>
        AppDialog.Confirm(AppDialog.FindOwner(),
            Loc.Format("Str_Editor_DiscardChangesTitleFormat", targetName),
            Loc.Get("Str_Editor_DiscardChangesMessage"),
            Loc.Get("Str_Common_DiscardChangesAction"), isDelete: true,
            cancelLabel: Loc.Get("Str_Common_KeepEditing"));

    private bool ConfirmDiscardDomainChanges()
    {
        if (IsPageDirty)
        {
            var pageName = string.IsNullOrEmpty(SelectedPagePath) ? "page" : Path.GetFileName(SelectedPagePath);
            if (!ConfirmDiscardUnsavedChanges(pageName))
                return false;
        }
        if (IsWikiSchemaDirty && !ConfirmDiscardUnsavedChanges("wiki-schema.md"))
            return false;
        return true;
    }

    private void ResetPageAndSchemaState()
    {
        _previewLoadVersion++;
        _previewLoadCts?.Cancel();
        _suppressDirtyTracking = true;
        _suppressWikiSchemaDirtyTracking = true;
        try
        {
            SelectedPagePath = "";
            _lastLoadedTreeItem = null;
            PreviewContent = "";
            _loadedPageContent = "";
            IsPageDirty = false;
            IsEditMode = false;
            WikiSchemaContent = "";
            IsWikiSchemaDirty = false;
        }
        finally
        {
            _suppressDirtyTracking = false;
            _suppressWikiSchemaDirtyTracking = false;
        }
    }

    partial void OnSelectedTreeItemChanged(WikiTreeItem? value)
    {
        if (_suppressTreeSelectionChange) return;
        if (value == null || value.IsCategory || string.IsNullOrEmpty(value.RelativePath)) return;
        if (string.Equals(value.RelativePath, SelectedPagePath, StringComparison.Ordinal)) return;

        if (IsPageDirty)
        {
            var currentName = string.IsNullOrEmpty(SelectedPagePath) ? "page" : Path.GetFileName(SelectedPagePath);
            if (!ConfirmDiscardUnsavedChanges(currentName))
            {
                _suppressTreeSelectionChange = true;
                try { SelectedTreeItem = _lastLoadedTreeItem; }
                finally { _suppressTreeSelectionChange = false; }
                return;
            }
        }

        _ = LoadPreviewAsync(value.RelativePath, value);
    }

    private async Task LoadPreviewAsync(string relativePath, WikiTreeItem? treeItem = null)
    {
        var wikiRoot = WikiRoot;
        var version = ++_previewLoadVersion;
        var cts = new CancellationTokenSource();
        var prev = _previewLoadCts;
        _previewLoadCts = cts;
        prev?.Cancel();
        var ct = cts.Token;

        try
        {
            var page = await Task.Run(() => _wikiService.GetPage(wikiRoot, relativePath), ct);
            if (version != _previewLoadVersion || ct.IsCancellationRequested || !string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal))
                return;

            SelectedPagePath = relativePath;
            _lastLoadedTreeItem = treeItem;
            _suppressDirtyTracking = true;
            try
            {
                PreviewContent = page?.Content ?? "";
                _loadedPageContent = PreviewContent;
                IsPageDirty = false;
                IsEditMode = false;
            }
            finally { _suppressDirtyTracking = false; }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_previewLoadCts, cts))
                _previewLoadCts = null;
            cts.Dispose();
        }
    }

    partial void OnPreviewContentChanged(string value)
    {
        if (_suppressDirtyTracking || string.IsNullOrEmpty(SelectedPagePath))
            return;

        IsPageDirty = !string.Equals(value, _loadedPageContent, StringComparison.Ordinal);
    }

    private void CancelPendingSearch()
    {
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        _searchDebounceCts = null;
    }

    partial void OnSearchTextChanged(string value)
    {
        CancelPendingSearch();
        _searchDebounceCts = new CancellationTokenSource();
        var ct = _searchDebounceCts.Token;

        if (string.IsNullOrWhiteSpace(value))
        {
            _ = ReloadPagesAfterSearchClearAsync(ct);
            return;
        }
        _ = SearchPagesDebouncedAsync(value, ct);
    }

    private async Task ReloadPagesAfterSearchClearAsync(CancellationToken ct)
    {
        if (!HasWiki) return;
        var wikiRoot = WikiRoot;
        try
        {
            var pages = await Task.Run(() => _wikiService.GetAllPages(wikiRoot), ct);
            if (ct.IsCancellationRequested || !HasWiki || !string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal))
                return;
            BuildPageTree(pages);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Wiki] ReloadPagesAfterSearchClearAsync failed: {ex}");
        }
    }

    private async Task SearchPagesDebouncedAsync(string query, CancellationToken ct)
    {
        if (!HasWiki) return;
        var wikiRoot = WikiRoot;
        try
        {
            await Task.Delay(SearchDebounceMs, ct);
            if (ct.IsCancellationRequested || !HasWiki || !string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal))
                return;

            var pages = await Task.Run(() => _wikiService.GetAllPages(wikiRoot)
                .Where(p => p.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            p.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList(), ct);

            if (ct.IsCancellationRequested || !HasWiki || !string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal))
                return;
            BuildPageTree(pages);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Wiki] SearchPagesDebouncedAsync failed: {ex}");
        }
    }

    [RelayCommand]
    private async Task NavigateToPage(string pageTitle)
    {
        if (string.IsNullOrEmpty(pageTitle) || !HasWiki) return;

        if (PageTree.Count == 0)
            await LoadPagesAsync();

        WikiTreeItem? found = null;
        foreach (var category in PageTree)
        {
            found = category.Children.FirstOrDefault(c =>
                string.Equals(c.Title, pageTitle, StringComparison.OrdinalIgnoreCase));
            if (found != null) break;
        }
        if (found == null) return;

        ActiveTab = WikiTab.Pages;
        SelectedTreeItem = found;
    }

    [RelayCommand]
    private void OpenPageInEditor()
    {
        if (string.IsNullOrEmpty(SelectedPagePath) || SelectedProject == null) return;
        var full = Path.Combine(WikiRoot, SelectedPagePath.Replace('/', Path.DirectorySeparatorChar));
        OnOpenInEditor?.Invoke(SelectedProject, full);
    }

    [RelayCommand]
    private async Task SaveCurrentPage()
    {
        if (!HasWiki || string.IsNullOrEmpty(SelectedPagePath)) return;
        if (IsWikiReadOnly) { StatusText = Loc.Format("Str_Wiki_SaveRejectedFormat", WikiReadOnlyReason); return; }

        var wikiRoot = WikiRoot;
        var pagePath = SelectedPagePath;
        var contentToSave = PreviewContent;

        // ルートファイル (index.md / log.md) はバリデーションスキップ
        if (pagePath is not ("index.md" or "log.md"))
        {
            var cats = _currentCategoriesConfig.Categories;
            var vr = _wikiService.ValidatePagePath(wikiRoot, pagePath, cats);
            if (!vr.IsValid)
            {
                StatusText = Loc.Format("Str_Wiki_SaveRejectedFormat", vr.ErrorReason);
                return;
            }
        }

        try
        {
            await _wikiService.SavePage(wikiRoot, pagePath, contentToSave, _currentCategoriesConfig.Categories);
            if (string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal)
                && string.Equals(pagePath, SelectedPagePath, StringComparison.Ordinal))
            {
                _loadedPageContent = contentToSave;
                IsPageDirty = !string.Equals(PreviewContent, _loadedPageContent, StringComparison.Ordinal);
            }
            StatusText = Loc.Format("Str_Wiki_SavedFormat", pagePath);
        }
        catch (Exception ex) { StatusText = Loc.Format("Str_Wiki_SaveFailedFormat", ex.Message); }
    }

    [RelayCommand]
    private void SwitchToEditMode() => IsEditMode = true;

    [RelayCommand]
    private void SwitchToRenderMode() => IsEditMode = false;

    public Action<ProjectInfo, string>? OnOpenInEditor { get; set; }

    // ── Ingest ────────────────────────────────────

    [RelayCommand]
    private async Task IngestSource(object? parameter)
    {
        if (!HasWiki || parameter == null) return;
        if (!IsAiEnabled || !_config.LoadSettings().AiEnabled)
        {
            StatusText = Loc.Get("Str_Wiki_AiOff");
            return;
        }

        List<string> files;
        string supplementaryPrompt = "";

        switch (parameter)
        {
            case (string[] arr, string prompt):
                files = arr.ToList();
                supplementaryPrompt = prompt;
                break;
            case IEnumerable<string> e:
                files = e.ToList();
                break;
            case string s:
                files = [s];
                break;
            default:
                files = [];
                break;
        }

        if (files.Count == 0) return;

        var cts = new CancellationTokenSource();
        var prevCts = _ingestCts;
        _ingestCts = cts;
        prevCts?.Cancel();
        var ct = cts.Token;

        IsImporting = true;
        try
        {
            var wikiRoot = WikiRoot;
            var progress = new Progress<string>(msg =>
            {
                StatusText = msg;
                WikiIngestService.AppendLog(wikiRoot, msg);
            });
            int count = 0;

            foreach (var file in files)
            {
                count++;
                var statusMsg = Loc.Format("Str_Wiki_IngestingProgressFormat", count, files.Count, Path.GetFileName(file));
                StatusText = statusMsg;
                WikiIngestService.AppendLog(wikiRoot, $"--- Start: {file} ---");

                var result = await _ingestService.GenerateIngestProposal(wikiRoot, file, supplementaryPrompt, progress, ct);
                if (!result.Success)
                {
                    var errMsg = Loc.Format("Str_Wiki_IngestErrorFormat", Path.GetFileName(file), result.ErrorMessage);
                    StatusText = errMsg;
                    WikiIngestService.AppendLog(wikiRoot, $"[GenerateProposal] FAILED: {result.ErrorMessage}");
                    var lowerError = result.ErrorMessage?.ToLowerInvariant() ?? "";
                    if (lowerError.Contains("cancelled"))
                    {
                        _trayService.ShowBalloonTip(
                            Loc.Get("Str_Wiki_ImportCancelledTitle"),
                            Loc.Format("Str_Wiki_ImportCancelledMessageFormat", Path.GetFileName(file)));
                    }
                    else if (lowerError.Contains("timed out"))
                    {
                        _trayService.ShowBalloonTip(
                            Loc.Get("Str_Wiki_ImportTimeoutTitle"),
                            Loc.Format("Str_Wiki_ImportTimeoutMessageFormat", Path.GetFileName(file)));
                    }
                    // 1つ失敗しても次へ進む（必要に応じて break しても良い）
                    await Task.Delay(2000, ct); // エラーメッセージを見せるため少し待機
                    continue;
                }

                // LLM がページ変更不要と判断した場合はバルーン通知して index/log のみ更新
                if (result.NewPages.Count == 0 && result.UpdatedPages.Count == 0)
                {
                    var noChangeSummary = string.IsNullOrWhiteSpace(result.Summary)
                        ? Loc.Get("Str_Wiki_NoPageChangesNeeded")
                        : result.Summary;
                    StatusText = Loc.Format("Str_Wiki_NoPageChangesFormat", Path.GetFileName(file), noChangeSummary);
                    WikiIngestService.AppendLog(wikiRoot, $"[Review] No page changes needed: {noChangeSummary}");
                    _trayService.ShowBalloonTip(
                        Loc.Get("Str_Wiki_IngestNoChangesTitle"),
                        Loc.Format("Str_Wiki_IngestBalloonMessageFormat", Path.GetFileName(file), noChangeSummary));
                    // index.md / log.md だけ更新する
                    await _ingestService.ApplyIngestResult(wikiRoot, result, progress, ct);
                    await Task.Delay(3000, ct);
                    continue;
                }

                if (!await ReviewIngestChangesAsync(file, result, wikiRoot, ct))
                {
                    StatusText = Loc.Format("Str_Wiki_SkippedFormat", Path.GetFileName(file));
                    WikiIngestService.AppendLog(wikiRoot, $"[Review] Skipped by user: {file}");
                    continue;
                }

                WikiIngestService.AppendLog(wikiRoot, $"[Review] Approved by user: {file}");
                await _ingestService.ApplyIngestResult(wikiRoot, result, progress, ct);
                if (!result.Success)
                {
                    var errMsg = Loc.Format("Str_Wiki_ApplyErrorFormat", Path.GetFileName(file), result.ErrorMessage);
                    StatusText = errMsg;
                    WikiIngestService.AppendLog(wikiRoot, $"[ApplyIngest] FAILED: {result.ErrorMessage}");
                    await Task.Delay(3000, ct);
                    continue;
                }
                StatusText = Loc.Format("Str_Wiki_SavedFormat", Path.GetFileName(file));
                WikiIngestService.AppendLog(wikiRoot, $"--- Done: {file} ---");
            }

            StatusText = Loc.Format("Str_Wiki_IngestCompleteFormat", files.Count);
            if (HasWiki && string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal))
                await LoadPagesAsync();
            WikiIngestService.AppendLog(wikiRoot, $"[LoadPages] After ingest: pageTree count={PageTree.Count}, wikiRoot={wikiRoot}");
        }
        catch (OperationCanceledException)
        {
            StatusText = Loc.Get("Str_Wiki_IngestCancelledStatus");
            _trayService.ShowBalloonTip(Loc.Get("Str_Wiki_ImportCancelledTitle"), Loc.Get("Str_Wiki_ImportCancelledMessage"));
        }
        finally
        {
            if (ReferenceEquals(_ingestCts, cts))
            {
                _ingestCts = null;
                IsImporting = false;
            }
            cts.Dispose();
        }
    }

    private async Task<bool> ReviewIngestChangesAsync(string sourceFilePath, IngestResult result, string wikiRoot, CancellationToken cancellationToken)
    {
        var reviewItems = BuildIngestReviewItems(result, wikiRoot);
        if (reviewItems.Count == 0)
            return true;

        var owner = Application.Current?.MainWindow;
        if (owner == null)
            throw new InvalidOperationException(Loc.Get("Str_Wiki_MainWindowUnavailable"));

        _trayService.ShowBalloonTip(
            Loc.Get("Str_Wiki_IngestReviewBalloonTitle"),
            Loc.Format("Str_Wiki_IngestReviewBalloonFormat", Path.GetFileName(sourceFilePath), reviewItems.Count));

        for (int i = 0; i < reviewItems.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = reviewItems[i];
            var proposal = new FileUpdateProposal
            {
                CurrentContent = item.CurrentContent,
                ProposedContent = item.ProposedContent,
                Summary = item.Summary,
                DebugSystemPrompt = result.DebugSystemPrompt,
                DebugUserPrompt = result.DebugUserPrompt,
                DebugResponse = result.DebugResponse
            };

            var indexLabel = $"{i + 1}/{reviewItems.Count}";
            var extraInfo = string.Join("\n",
                Loc.Format("Str_Wiki_ReviewSourceLineFormat", Path.GetFileName(sourceFilePath)),
                Loc.Format("Str_Wiki_ReviewPathLineFormat", item.Path),
                Loc.Format("Str_Wiki_ReviewTypeLineFormat", item.IsNew ? Loc.Get("Str_Wiki_NewPage") : Loc.Get("Str_Wiki_UpdatePage")));
            var dialogTitle = item.IsNew
                ? Loc.Format("Str_Wiki_ReviewNewPageTitleFormat", indexLabel)
                : Loc.Format("Str_Wiki_ReviewUpdatedPageTitleFormat", indexLabel);

            var dialogTask = await owner.Dispatcher.InvokeAsync(() =>
                ProposalReviewDialog.ShowAsync(
                    owner,
                    proposal,
                    dialogTitle,
                    extraInfo: extraInfo));
            var (apply, _) = await dialogTask;

            if (!apply)
                return false;
        }

        return true;
    }

    private List<(string Path, bool IsNew, string CurrentContent, string ProposedContent, string Summary)> BuildIngestReviewItems(IngestResult result, string wikiRoot)
    {
        var items = new List<(string Path, bool IsNew, string CurrentContent, string ProposedContent, string Summary)>();

        foreach (var p in result.NewPages.Where(p => !string.IsNullOrWhiteSpace(p.Path)))
        {
            var path = NormalizeWikiPath(p.Path);
            var current = ReadWikiFileContent(path, wikiRoot);
            var summary = string.IsNullOrWhiteSpace(result.Summary)
                ? Loc.Format("Str_Wiki_CreateNewPageSummaryFormat", path)
                : result.Summary;
            items.Add((path, true, current, p.Content ?? "", summary));
        }

        foreach (var u in result.UpdatedPages.Where(u => !string.IsNullOrWhiteSpace(u.Path)))
        {
            var path = NormalizeWikiPath(u.Path);
            var current = ReadWikiFileContent(path, wikiRoot);
            var summary = string.IsNullOrWhiteSpace(result.Summary)
                ? Loc.Format("Str_Wiki_UpdateExistingPageSummaryFormat", path)
                : result.Summary;
            items.Add((path, false, current, u.Diff ?? "", summary));
        }

        return items
            .GroupBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Last())
            .OrderBy(x => x.IsNew ? 0 : 1)
            .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string ReadWikiFileContent(string relativePath, string wikiRoot)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(wikiRoot))
            return "";

        try
        {
            var rootFull = Path.GetFullPath(wikiRoot);
            if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
                rootFull += Path.DirectorySeparatorChar;
            var fullPath = Path.GetFullPath(Path.Combine(rootFull, relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                return "";

            return File.ReadAllText(fullPath);
        }
        catch
        {
            return "";
        }
    }

    private static string NormalizeWikiPath(string path)
        => path.Replace('\\', '/').Trim();

    // Wiki 初期化
    [RelayCommand]
    private async Task InitializeWiki()
    {
        if (SelectedProject == null) { StatusText = Loc.Get("Str_Wiki_ChooseProjectForWiki"); return; }
        var contextPath = GetContextPath(SelectedProject);
        if (contextPath == null) { StatusText = Loc.Get("Str_Wiki_NoAiContextFolder"); return; }

        if (string.IsNullOrWhiteSpace(NewWikiDomain)) { StatusText = Loc.Get("Str_Wiki_EnterDomainName"); return; }

        IsLoading = true;
        try
        {
            var name   = SelectedProject.Name;
            var domain = NewWikiDomain.Trim();
            await _wikiService.InitializeWiki(contextPath, name, domain);

            var domainList = WikiService.GetDomains(contextPath);
            Domains.Clear();
            foreach (var d in domainList) Domains.Add(d);
            
            SelectedDomain = domain;
            NewWikiDomain = "";
            IsCreatingNewDomain = false;
            await LoadWikiCardsAsync(Projects.ToList());
            StatusText = Loc.Format("Str_Wiki_DomainInitializedFormat", domain);
        }
        catch (Exception ex)
        {
            StatusText = Loc.Format("Str_Wiki_DomainCreateFailedFormat", ex.Message);
        }
        finally { IsLoading = false; }
    }

    // ────────────────────────────────────────────────
    // Query タブ
    // ────────────────────────────────────────────────

    public static string QueryErrorPrefix => Loc.Get("Str_Wiki_QueryErrorPrefix");

    [RelayCommand]
    private async Task RunQuery()
    {
        if (!HasWiki || string.IsNullOrWhiteSpace(QueryText) || !IsAiEnabled || !_config.LoadSettings().AiEnabled) return;

        var wikiRoot = WikiRoot;
        var cts = new CancellationTokenSource();
        var prevCts = _queryCts;
        _queryCts = cts;
        prevCts?.Cancel();
        var ct = cts.Token;

        IsQuerying = true;
        try
        {
            var record = await _queryService.Query(wikiRoot, QueryText, ct);
            if (!string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal))
                return;
            QueryText = "";
            ConversationLog.Add(record);
            if (!_currentSessionHistoryAdded)
            {
                QueryHistory.Insert(0, record); // SessionFilePath = null → 現セッションのエントリー
                _currentSessionHistoryAdded = true;
            }
            SelectedQueryRecord = null;
            SessionPreviewRecords.Clear();
            QueryReferencedPages.Clear();
            foreach (var p in record.ReferencedPages)
                QueryReferencedPages.Add(p);
            HasQueryAnswer = true;
            LastQueryRecord = record;
            _trayService.ShowBalloonTip(Loc.Get("Str_Wiki_QueryBalloonTitle"), Loc.Get("Str_Wiki_QueryBalloonMessage"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // エラーは一時的なレコードとして会話ログに追加
            ConversationLog.Add(new WikiQueryRecord
            {
                AskedAt = DateTime.Now,
                Question = QueryText,
                Answer = $"{QueryErrorPrefix} {ex.Message}",
                ReferencedPages = []
            });
            HasQueryAnswer = true;
        }
        finally
        {
            if (ReferenceEquals(_queryCts, cts))
            {
                _queryCts = null;
                IsQuerying = false;
            }
            cts.Dispose();
        }
    }

    private const int HistoryBatchSize = 15;

    private async Task LoadInitialHistoryAsync()
    {
        _pastSessionFiles = WikiQueryService.GetPastSessionFiles(WikiRoot, _currentSessionId);
        _nextSessionIndex = 0;
        await LoadHistoryBatchAsync();
    }

    /// <summary>セッションファイルの先頭レコードをHistoryに1エントリーとして追加する。</summary>
    private async Task LoadSessionSummaryAsync(string filePath)
    {
        var records = await WikiQueryService.LoadSessionFileAsync(filePath);
        if (records.Count == 0) return;
        var first = records[0];
        first.SessionFilePath = filePath; // 過去セッション識別用
        QueryHistory.Add(first);
    }

    [RelayCommand]
    private void ResetConversation()
    {
        _currentSessionId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        _queryService.StartNewSession(WikiRoot, _currentSessionId);
        _currentSessionHistoryAdded = false;
        ConversationLog.Clear();
        SessionPreviewRecords.Clear();
        QueryReferencedPages.Clear();
        HasQueryAnswer = false;
        LastQueryRecord = null;
        SelectedQueryRecord = null;
    }

    [RelayCommand]
    private async Task LoadMoreHistory()
    {
        if (_nextSessionIndex >= _pastSessionFiles.Count) return;
        await LoadHistoryBatchAsync();
    }

    private async Task LoadHistoryBatchAsync()
    {
        int end = Math.Min(_nextSessionIndex + HistoryBatchSize, _pastSessionFiles.Count);
        for (int i = _nextSessionIndex; i < end; i++)
            await LoadSessionSummaryAsync(_pastSessionFiles[i]);
        _nextSessionIndex = end;
        HasMoreHistory = _nextSessionIndex < _pastSessionFiles.Count;
    }

    partial void OnSelectedQueryRecordChanged(WikiQueryRecord? value)
    {
        if (value == null) { SessionPreviewRecords.Clear(); return; }

        if (value.SessionFilePath == null)
        {
            // 現セッションのエントリーをクリック → ConversationLogを表示
            SessionPreviewRecords.Clear();
            return;
        }

        // 過去セッション → 全レコードを非同期ロード
        QueryReferencedPages.Clear();
        foreach (var p in value.ReferencedPages)
            QueryReferencedPages.Add(p);
        HasQueryAnswer = true;
        LastQueryRecord = value;
        _ = LoadSessionPreviewAsync(value.SessionFilePath);
    }

    private async Task LoadSessionPreviewAsync(string filePath)
    {
        var records = await WikiQueryService.LoadSessionFileAsync(filePath);
        SessionPreviewRecords.Clear();
        foreach (var r in records)
            SessionPreviewRecords.Add(r);
    }

    [RelayCommand]
    private async Task DeleteQueryFromHistory(WikiQueryRecord? record)
    {
        if (record == null || string.IsNullOrEmpty(WikiRoot)) return;
        QueryHistory.Remove(record);
        await _queryService.DeleteRecordAsync(WikiRoot, record);
    }

    // ── Folder ────────────────────────────────────────────────────────────────

    [RelayCommand]
    private void OpenFolder()
    {
        var path = Directory.Exists(WikiRoot) ? WikiRoot : SelectedProject?.Path;
        if (path == null || !Directory.Exists(path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    // ── Terminal ──────────────────────────────────────────────────────────────

    [RelayCommand]
    private void OpenTerminal()
    {
        var path = Directory.Exists(WikiRoot) ? WikiRoot : SelectedProject?.Path;
        if (path == null || !Directory.Exists(path)) return;
        OpenTerminalAtPath(path);
    }

    public void OpenAgentTerminal(string agent)
    {
        var path = Directory.Exists(WikiRoot) ? WikiRoot : SelectedProject?.Path;
        if (path == null || !Directory.Exists(path)) return;
        OpenAgentAtPath(path, agent);
    }

    private static void OpenTerminalAtPath(string path)
    {
        if (TryStart("wt.exe", $"-d \"{path}\"")) return;
        if (TryStart("pwsh.exe", $"-NoExit -Command \"Set-Location '{path}'\"")) return;
        TryStart("powershell.exe", $"-NoExit -Command \"Set-Location '{path}'\"");
    }

    private static void OpenAgentAtPath(string path, string agent)
    {
        if (TryStart("wt.exe", $"-d \"{path}\" -- pwsh.exe -NoExit -Command \"{agent}\"")) return;
        if (TryStart("pwsh.exe", $"-NoExit -Command \"Set-Location '{path}'; {agent}\"")) return;
        TryStart("powershell.exe", $"-NoExit -Command \"Set-Location '{path}'; {agent}\"");
    }

    private static bool TryStart(string exe, string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
            return true;
        }
        catch { return false; }
    }

    [RelayCommand]
    private async Task SaveAnswerAsPage()
    {
        if (LastQueryRecord == null || !HasWiki) return;
        var wikiRoot = WikiRoot;
        var cts = new CancellationTokenSource();
        var prevCts = _saveAnswerCts;
        _saveAnswerCts = cts;
        prevCts?.Cancel();
        var ct = cts.Token;
        try
        {
            var path = await _queryService.SaveAnswerAsPage(wikiRoot, LastQueryRecord, ct);
            StatusText = Loc.Format("Str_Wiki_SavedFormat", path);
            if (HasWiki && string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal))
                await LoadPagesAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText = Loc.Format("Str_Wiki_ErrorSavingFormat", ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_saveAnswerCts, cts))
                _saveAnswerCts = null;
            cts.Dispose();
        }
    }

    // ────────────────────────────────────────────────
    // Lint タブ
    // ────────────────────────────────────────────────

    [RelayCommand]
    private async Task RunLint()
    {
        if (!HasWiki) return;

        var wikiRoot = WikiRoot;
        var cts = new CancellationTokenSource();
        var prevCts = _lintCts;
        _lintCts = cts;
        prevCts?.Cancel();
        var ct = cts.Token;

        IsLinting = true;
        _allLintIssues.Clear();
        ApplyLintFilter();
        StatusText = Loc.Get("Str_Wiki_RunningLint");
        try
        {
            var progress = new Progress<string>(msg => StatusText = msg);
            var result = await _lintService.RunLint(wikiRoot, IsAiEnabled, progress, ct);
            if (!string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal))
                return;

            _lintHasRun = true;
            _lintLastRunAt = result.RunAt;
            LintLastRunText = Loc.Format("Str_Wiki_LastRunFormat", result.RunAt.ToString("MMM d, yyyy, HH:mm", CultureInfo.InvariantCulture));
            LintHighCount   = result.Issues.Count(i => i.Severity == WikiLintSeverity.High);
            LintMediumCount = result.Issues.Count(i => i.Severity == WikiLintSeverity.Medium);
            LintLowCount    = result.Issues.Count(i => i.Severity == WikiLintSeverity.Low);

            foreach (var issue in result.Issues)
            {
                _allLintIssues.Add(new WikiLintIssueViewModel
                {
                    Category    = issue.Category,
                    Severity    = issue.Severity.ToString(),
                    Description = issue.Description,
                    PagePath    = issue.PagePath
                });
            }

            StatusText = result.IsEmpty
                ? Loc.Get("Str_Wiki_LintCompleteNoIssues")
                : Loc.Format(
                    result.Issues.Count == 1 ? "Str_Wiki_LintCompleteOneIssueFormat" : "Str_Wiki_LintCompleteIssuesFormat",
                    result.Issues.Count);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText = Loc.Format("Str_Wiki_LintStoppedFormat", ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_lintCts, cts))
            {
                _lintCts = null;
                IsLinting = false;
                ApplyLintFilter();
            }
            cts.Dispose();
        }
    }

    partial void OnShowLintHighChanged(bool value)   => ApplyLintFilter();
    partial void OnShowLintMediumChanged(bool value) => ApplyLintFilter();
    partial void OnShowLintLowChanged(bool value)    => ApplyLintFilter();

    /// <summary>選ばれた重さの指摘だけを表に出す。件数は全体のまま。</summary>
    private void ApplyLintFilter()
    {
        LintIssues.Clear();
        foreach (var issue in _allLintIssues)
            if (issue.Severity switch { "High" => ShowLintHigh, "Medium" => ShowLintMedium, _ => ShowLintLow })
                LintIssues.Add(issue);

        UpdateLintEmptyText();
    }

    private void UpdateLintEmptyText()
    {
        LintEmptyText = IsLinting ? Loc.Get("Str_Wiki_CheckingPages")
            : _allLintIssues.Count > 0 ? Loc.Get("Str_Wiki_NoIssuesMatchSeverity")
            : !_lintHasRun ? Loc.Get("Str_Wiki_LintEmptyInitial")
            : Loc.Get("Str_Wiki_NoIssuesFound");
    }

    // ────────────────────────────────────────────────
    // Prompt Settings タブ
    // ────────────────────────────────────────────────

    private void LoadPromptSettings()
    {
        if (!HasWiki) return;
        var cfg = _wikiService.LoadPrompts(WikiRoot);
        IsPromptReadOnly = cfg.IsUnknownVersion;
        PromptImportSystemPrefix = cfg.Import.SystemPrefix;
        PromptImportSystemSuffix = cfg.Import.SystemSuffix;
        PromptImportUserSuffix   = cfg.Import.UserSuffix;
        PromptQuerySystemPrefix  = cfg.Query.SystemPrefix;
        PromptQuerySystemSuffix  = cfg.Query.SystemSuffix;
        PromptQueryUserSuffix    = cfg.Query.UserSuffix;
        PromptLintSystemPrefix   = cfg.Lint.SystemPrefix;
        PromptLintSystemSuffix   = cfg.Lint.SystemSuffix;
        PromptLintUserSuffix     = cfg.Lint.UserSuffix;
        PromptStatusText = cfg.IsUnknownVersion
            ? Loc.Get("Str_Wiki_UnsupportedPromptsVersion")
            : "";

        var language = _config.LoadSettings().LlmLanguage;
        DefaultImportSystemPrompt = WikiIngestService.GetDefaultSystemPromptPreview(language);
        DefaultQuerySystemPrompt  = WikiQueryService.GetDefaultSystemPromptPreview(language);
        DefaultLintSystemPrompt   = WikiLintService.GetDefaultSystemPromptPreview(language);
    }

    [RelayCommand]
    private async Task SavePromptSettings()
    {
        if (!HasWiki) return;
        if (IsPromptReadOnly) { PromptStatusText = Loc.Get("Str_Wiki_CannotSaveUnsupportedVersion"); return; }

        const int MaxLength = 8000;
        var overLimit = new List<string>();
        if (PromptImportSystemPrefix.Length > MaxLength) overLimit.Add(Loc.Format("Str_Wiki_PromptFieldOverLimitFormat", "Import.SystemPrefix", PromptImportSystemPrefix.Length));
        if (PromptImportSystemSuffix.Length > MaxLength) overLimit.Add(Loc.Format("Str_Wiki_PromptFieldOverLimitFormat", "Import.SystemSuffix", PromptImportSystemSuffix.Length));
        if (PromptImportUserSuffix.Length   > MaxLength) overLimit.Add(Loc.Format("Str_Wiki_PromptFieldOverLimitFormat", "Import.UserSuffix", PromptImportUserSuffix.Length));
        if (PromptQuerySystemPrefix.Length  > MaxLength) overLimit.Add(Loc.Format("Str_Wiki_PromptFieldOverLimitFormat", "Query.SystemPrefix", PromptQuerySystemPrefix.Length));
        if (PromptQuerySystemSuffix.Length  > MaxLength) overLimit.Add(Loc.Format("Str_Wiki_PromptFieldOverLimitFormat", "Query.SystemSuffix", PromptQuerySystemSuffix.Length));
        if (PromptQueryUserSuffix.Length    > MaxLength) overLimit.Add(Loc.Format("Str_Wiki_PromptFieldOverLimitFormat", "Query.UserSuffix", PromptQueryUserSuffix.Length));
        if (PromptLintSystemPrefix.Length   > MaxLength) overLimit.Add(Loc.Format("Str_Wiki_PromptFieldOverLimitFormat", "Lint.SystemPrefix", PromptLintSystemPrefix.Length));
        if (PromptLintSystemSuffix.Length   > MaxLength) overLimit.Add(Loc.Format("Str_Wiki_PromptFieldOverLimitFormat", "Lint.SystemSuffix", PromptLintSystemSuffix.Length));
        if (PromptLintUserSuffix.Length     > MaxLength) overLimit.Add(Loc.Format("Str_Wiki_PromptFieldOverLimitFormat", "Lint.UserSuffix", PromptLintUserSuffix.Length));
        if (overLimit.Count > 0) { PromptStatusText = Loc.Format("Str_Wiki_PromptSaveRejectedFormat", string.Join(", ", overLimit)); return; }

        var cfg = new WikiPromptConfig
        {
            Import = new WikiPromptOverrides { SystemPrefix = PromptImportSystemPrefix, SystemSuffix = PromptImportSystemSuffix, UserSuffix = PromptImportUserSuffix },
            Query  = new WikiPromptOverrides { SystemPrefix = PromptQuerySystemPrefix,  SystemSuffix = PromptQuerySystemSuffix,  UserSuffix = PromptQueryUserSuffix },
            Lint   = new WikiPromptOverrides { SystemPrefix = PromptLintSystemPrefix,   SystemSuffix = PromptLintSystemSuffix,   UserSuffix = PromptLintUserSuffix },
        };

        try
        {
            await _wikiService.SavePromptsAtomicAsync(WikiRoot, cfg);
            PromptStatusText = Loc.Get("Str_Wiki_PromptSettingsSaved");
        }
        catch (Exception ex) { PromptStatusText = Loc.Format("Str_Wiki_SaveFailedFormat", ex.Message); }
    }

    [RelayCommand]
    private void ResetPromptSettings()
    {
        PromptImportSystemPrefix = PromptImportSystemSuffix = PromptImportUserSuffix = "";
        PromptQuerySystemPrefix  = PromptQuerySystemSuffix  = PromptQueryUserSuffix  = "";
        PromptLintSystemPrefix   = PromptLintSystemSuffix   = PromptLintUserSuffix   = "";
        PromptStatusText = Loc.Get("Str_Wiki_PromptResetMessage");
    }

    // ── Wiki Schema ───────────────────────────────────

    partial void OnWikiSchemaContentChanged(string value)
    {
        if (!_suppressWikiSchemaDirtyTracking)
            IsWikiSchemaDirty = true;
    }

    private async Task LoadWikiSchemaAsync()
    {
        if (!HasWiki) return;
        var path = WikiService.GetSchemaPath(WikiRoot);
        _suppressWikiSchemaDirtyTracking = true;
        try
        {
            WikiSchemaContent = File.Exists(path)
                ? await File.ReadAllTextAsync(path, System.Text.Encoding.UTF8)
                : "";
            IsWikiSchemaDirty = false;
            WikiSchemaStatusText = "";
        }
        catch (Exception ex) { WikiSchemaStatusText = Loc.Format("Str_Wiki_LoadFailedFormat", ex.Message); }
        finally { _suppressWikiSchemaDirtyTracking = false; }
    }

    [RelayCommand]
    private async Task SaveWikiSchema()
    {
        if (!HasWiki) return;
        var wikiRoot = WikiRoot;
        var contentToSave = WikiSchemaContent;
        try
        {
            await WikiService.WriteFileAtomicAsync(WikiService.GetSchemaPath(wikiRoot), contentToSave);
            if (string.Equals(wikiRoot, WikiRoot, StringComparison.Ordinal)
                && string.Equals(contentToSave, WikiSchemaContent, StringComparison.Ordinal))
                IsWikiSchemaDirty = false;
            WikiSchemaStatusText = Loc.Get("Str_Wiki_SavedShort");
        }
        catch (Exception ex) { WikiSchemaStatusText = Loc.Format("Str_Wiki_SaveFailedFormat", ex.Message); }
    }

    // ────────────────────────────────────────────────
    // カテゴリ管理
    // ────────────────────────────────────────────────

    [RelayCommand]
    private async Task AddCategory()
    {
        if (!HasWiki || string.IsNullOrWhiteSpace(NewCategoryName)) return;
        if (IsWikiReadOnly) { StatusText = Loc.Format("Str_Wiki_CannotModifyCategoriesFormat", WikiReadOnlyReason); return; }

        var (success, error) = await _wikiService.AddCategoryAsync(WikiRoot, NewCategoryName.Trim());
        if (success)
        {
            NewCategoryName = "";
            await LoadCategoriesAsync();
            StatusText = Loc.Get("Str_Wiki_CategoryAdded");
        }
        else { StatusText = Loc.Format("Str_Wiki_CannotAddCategoryFormat", error); }
    }

    [RelayCommand]
    private async Task DeleteCategory(string? name)
    {
        if (!HasWiki || string.IsNullOrWhiteSpace(name)) return;
        if (IsWikiReadOnly) { StatusText = Loc.Format("Str_Wiki_CannotModifyCategoriesFormat", WikiReadOnlyReason); return; }

        var (success, error) = await _wikiService.DeleteCategoryAsync(WikiRoot, name);
        if (success) { await LoadCategoriesAsync(); StatusText = Loc.Format("Str_Wiki_CategoryRemovedFormat", name); }
        else         { StatusText = Loc.Format("Str_Wiki_CannotRemoveCategoryFormat", error); }
    }

    // ────────────────────────────────────────────────
    // ヘルパー
    // ────────────────────────────────────────────────

    private static string? GetContextPath(ProjectInfo project)
    {
        // AiContextContentPath を最初に確認 (context/ junction)
        if (!string.IsNullOrEmpty(project.AiContextContentPath) && Directory.Exists(project.AiContextContentPath))
            return project.AiContextContentPath;

        // AiContextPath/_context フォールバック
        if (!string.IsNullOrEmpty(project.AiContextPath))
        {
            var candidate = Path.Combine(project.AiContextPath, "context");
            if (Directory.Exists(candidate)) return candidate;
        }

        // プロジェクトパスから推測
        if (!string.IsNullOrEmpty(project.Path))
        {
            var candidate = Path.Combine(project.Path, "_ai-context", "context");
            if (Directory.Exists(candidate)) return candidate;
        }

        return null;
    }
}
