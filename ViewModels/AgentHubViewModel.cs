using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Models;
using Curia.Helpers;
using Curia.Services;

namespace Curia.ViewModels;

// ─── Tab Enum ────────────────────────────────────────────────────────────────

public enum LibraryTab { Agents, Rules, Skills }

// ─── Item ViewModels ──────────────────────────────────────────────────────────

public partial class DeployAgentItemViewModel : ObservableObject
{
    private bool _suppressCallback;

    public AgentDefinition Definition { get; }
    public string Name => Definition.Name;

    public Action<DeployAgentItemViewModel, CliTarget, bool>? OnCliToggled;

    [ObservableProperty] private bool isClaudeDeployed;
    [ObservableProperty] private bool isCodexDeployed;
    [ObservableProperty] private bool isCopilotDeployed;
    [ObservableProperty] private bool isAntigravityDeployed;

    public bool IsDeployed => IsClaudeDeployed || IsCodexDeployed || IsCopilotDeployed || IsAntigravityDeployed;
    public string IsDeployedLabel => IsDeployed ? "ON" : "--";

    public string ClaudeAutomationName => Loc.Format("Str_AgentHub_AutoNameForClaudeFormat", Name);
    public string CodexAutomationName => Loc.Format("Str_AgentHub_AutoNameForCodexFormat", Name);
    public string CopilotAutomationName => Loc.Format("Str_AgentHub_AutoNameForCopilotFormat", Name);
    public string AntigravityAutomationName => Loc.Format("Str_AgentHub_AutoNameForAntigravityFormat", Name);
    public string AllAutomationName => Loc.Format("Str_AgentHub_AutoNameForAllFormat", Name);

    public void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(ClaudeAutomationName));
        OnPropertyChanged(nameof(CodexAutomationName));
        OnPropertyChanged(nameof(CopilotAutomationName));
        OnPropertyChanged(nameof(AntigravityAutomationName));
        OnPropertyChanged(nameof(AllAutomationName));
    }

    public bool? IsAllDeployed
    {
        get => IsClaudeDeployed && IsCodexDeployed && IsCopilotDeployed && IsAntigravityDeployed ? true
             : !IsClaudeDeployed && !IsCodexDeployed && !IsCopilotDeployed && !IsAntigravityDeployed ? false
             : (bool?)null;
        set
        {
            var deploy = value == true;
            IsClaudeDeployed = deploy;
            IsCodexDeployed = deploy;
            IsCopilotDeployed = deploy;
            IsAntigravityDeployed = deploy;
            OnPropertyChanged();
        }
    }

    public DeployAgentItemViewModel(AgentDefinition definition)
    {
        Definition = definition;
    }

    public void SetDeployedState(CliTarget cli, bool deployed)
    {
        _suppressCallback = true;
        switch (cli)
        {
            case CliTarget.Claude: IsClaudeDeployed = deployed; break;
            case CliTarget.Codex: IsCodexDeployed = deployed; break;
            case CliTarget.Copilot: IsCopilotDeployed = deployed; break;
            case CliTarget.Antigravity: IsAntigravityDeployed = deployed; break;
        }
        _suppressCallback = false;
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsClaudeDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Claude, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsCodexDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Codex, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsCopilotDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Copilot, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsAntigravityDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Antigravity, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }
}

public partial class DeployRuleItemViewModel : ObservableObject
{
    private bool _suppressCallback;

    public ContextRuleDefinition Definition { get; }
    public string Name => Definition.Name;

    public Action<DeployRuleItemViewModel, CliTarget, bool>? OnCliToggled;

    [ObservableProperty] private bool isClaudeDeployed;
    [ObservableProperty] private bool isCodexDeployed;
    [ObservableProperty] private bool isCopilotDeployed;
    [ObservableProperty] private bool isAntigravityDeployed;

    public bool IsDeployed => IsClaudeDeployed || IsCodexDeployed || IsCopilotDeployed || IsAntigravityDeployed;
    public string IsDeployedLabel => IsDeployed ? "ON" : "--";

    public string ClaudeAutomationName => Loc.Format("Str_AgentHub_AutoNameForClaudeFormat", Name);
    public string CodexAutomationName => Loc.Format("Str_AgentHub_AutoNameForCodexFormat", Name);
    public string CopilotAutomationName => Loc.Format("Str_AgentHub_AutoNameForCopilotFormat", Name);
    public string AntigravityAutomationName => Loc.Format("Str_AgentHub_AutoNameForAntigravityFormat", Name);
    public string AllAutomationName => Loc.Format("Str_AgentHub_AutoNameForAllFormat", Name);

    public void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(ClaudeAutomationName));
        OnPropertyChanged(nameof(CodexAutomationName));
        OnPropertyChanged(nameof(CopilotAutomationName));
        OnPropertyChanged(nameof(AntigravityAutomationName));
        OnPropertyChanged(nameof(AllAutomationName));
    }

    public bool? IsAllDeployed
    {
        get => IsClaudeDeployed && IsCodexDeployed && IsCopilotDeployed && IsAntigravityDeployed ? true
             : !IsClaudeDeployed && !IsCodexDeployed && !IsCopilotDeployed && !IsAntigravityDeployed ? false
             : (bool?)null;
        set
        {
            var deploy = value == true;
            IsClaudeDeployed = deploy;
            IsCodexDeployed = deploy;
            IsCopilotDeployed = deploy;
            IsAntigravityDeployed = deploy;
            OnPropertyChanged();
        }
    }

    public DeployRuleItemViewModel(ContextRuleDefinition definition)
    {
        Definition = definition;
    }

    public void SetDeployedState(CliTarget cli, bool deployed)
    {
        _suppressCallback = true;
        switch (cli)
        {
            case CliTarget.Claude: IsClaudeDeployed = deployed; break;
            case CliTarget.Codex: IsCodexDeployed = deployed; break;
            case CliTarget.Copilot: IsCopilotDeployed = deployed; break;
            case CliTarget.Antigravity: IsAntigravityDeployed = deployed; break;
        }
        _suppressCallback = false;
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsClaudeDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Claude, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsCodexDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Codex, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsCopilotDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Copilot, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsAntigravityDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Antigravity, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }
}

public partial class DeploySkillItemViewModel : ObservableObject
{
    private bool _suppressCallback;

    public SkillDefinition Definition { get; }
    public string Name => Definition.Name;
    public bool IsBuiltIn => Definition.IsBuiltIn;

    public Action<DeploySkillItemViewModel, CliTarget, bool>? OnCliToggled;

    [ObservableProperty] private bool isClaudeDeployed;
    [ObservableProperty] private bool isCodexDeployed;
    [ObservableProperty] private bool isCopilotDeployed;
    [ObservableProperty] private bool isAntigravityDeployed;

    public bool IsDeployed => IsClaudeDeployed || IsCodexDeployed || IsCopilotDeployed || IsAntigravityDeployed;
    public string IsDeployedLabel => IsDeployed ? "ON" : "--";

    public string ClaudeAutomationName => Loc.Format("Str_AgentHub_AutoNameForClaudeFormat", Name);
    public string CodexAutomationName => Loc.Format("Str_AgentHub_AutoNameForAgentsFormat", Name);
    public string CopilotAutomationName => Loc.Format("Str_AgentHub_AutoNameForCopilotFormat", Name);
    public string AntigravityAutomationName => Loc.Format("Str_AgentHub_AutoNameForAntigravityFormat", Name);
    public string AllAutomationName => Loc.Format("Str_AgentHub_AutoNameForAllFormat", Name);

    public void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(ClaudeAutomationName));
        OnPropertyChanged(nameof(CodexAutomationName));
        OnPropertyChanged(nameof(CopilotAutomationName));
        OnPropertyChanged(nameof(AntigravityAutomationName));
        OnPropertyChanged(nameof(AllAutomationName));
    }

    public bool? IsAllDeployed
    {
        get => IsClaudeDeployed && IsCodexDeployed && IsCopilotDeployed && IsAntigravityDeployed ? true
             : !IsClaudeDeployed && !IsCodexDeployed && !IsCopilotDeployed && !IsAntigravityDeployed ? false
             : (bool?)null;
        set
        {
            var deploy = value == true;
            IsClaudeDeployed = deploy;
            IsCodexDeployed = deploy;
            IsCopilotDeployed = deploy;
            IsAntigravityDeployed = deploy;
            OnPropertyChanged();
        }
    }

    public DeploySkillItemViewModel(SkillDefinition definition)
    {
        Definition = definition;
    }

    public void SetDeployedState(CliTarget cli, bool deployed)
    {
        _suppressCallback = true;
        switch (cli)
        {
            case CliTarget.Claude: IsClaudeDeployed = deployed; break;
            case CliTarget.Codex: IsCodexDeployed = deployed; break;
            case CliTarget.Copilot: IsCopilotDeployed = deployed; break;
            case CliTarget.Antigravity: IsAntigravityDeployed = deployed; break;
        }
        _suppressCallback = false;
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsClaudeDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Claude, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsCodexDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Codex, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsCopilotDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Copilot, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }

    partial void OnIsAntigravityDeployedChanged(bool value)
    {
        if (!_suppressCallback) OnCliToggled?.Invoke(this, CliTarget.Antigravity, value);
        OnPropertyChanged(nameof(IsDeployed));
        OnPropertyChanged(nameof(IsDeployedLabel));
        OnPropertyChanged(nameof(IsAllDeployed));
    }
}

// ─── Main ViewModel ───────────────────────────────────────────────────────────

public partial class AgentHubViewModel : ObservableObject
{
    private readonly AgentHubService _agentHubService;
    private readonly AgentDeploymentService _deploymentService;
    private readonly ConfigService _configService;
    private readonly ProjectDiscoveryService _discoveryService;
    private CancellationTokenSource? _deploymentRefreshCts;
    private int _deploymentRefreshVersion;
    private CancellationTokenSource? _previewLoadCts;
    private int _previewLoadVersion;
    private readonly AsyncInitializationGate _initialization = new();
    private Exception? _initializationError;

    // ── Master Library ────────────────────────────────────────────────────

    [ObservableProperty] private ObservableCollection<AgentDefinition> agentDefinitions = [];
    [ObservableProperty] private ObservableCollection<ContextRuleDefinition> ruleDefinitions = [];
    [ObservableProperty] private ObservableCollection<SkillDefinition> skillDefinitions = [];

    [ObservableProperty] private AgentDefinition? selectedAgentDefinition;
    [ObservableProperty] private ContextRuleDefinition? selectedRuleDefinition;
    [ObservableProperty] private SkillDefinition? selectedSkillDefinition;
    [ObservableProperty] private string selectedPreviewContent = "";

    [ObservableProperty] private LibraryTab selectedLibraryTab = LibraryTab.Agents;

    public bool IsAgentSelected => SelectedAgentDefinition != null;
    public bool IsRuleSelected => SelectedRuleDefinition != null;
    public bool IsSkillSelected => SelectedSkillDefinition != null;
    public bool IsAnyDefinitionSelected => IsAgentSelected || IsRuleSelected || IsSkillSelected;
    public bool CanEditSelected => IsAnyDefinitionSelected;
    public bool CanDeleteSelected =>
        IsAgentSelected || IsRuleSelected ||
        (IsSkillSelected && !(SelectedSkillDefinition?.IsBuiltIn ?? false));

    public string SelectedDefinitionName =>
        SelectedAgentDefinition?.Name ?? SelectedRuleDefinition?.Name ?? SelectedSkillDefinition?.Name ?? "";
    public bool IsSelectedBuiltIn => SelectedSkillDefinition?.IsBuiltIn ?? false;
    public string NewItemLabel => SelectedLibraryTab switch
    {
        LibraryTab.Rules => Loc.Get("Str_AgentHub_NewRule"),
        LibraryTab.Skills => Loc.Get("Str_AgentHub_NewSkill"),
        _ => Loc.Get("Str_AgentHub_NewAgent"),
    };

    public string AgentsTabLabel => Loc.Format("Str_AgentHub_TabAgentsFormat", AgentDefinitions.Count);
    public string RulesTabLabel => Loc.Format("Str_AgentHub_TabRulesFormat", RuleDefinitions.Count);
    public string SkillsTabLabel => Loc.Format("Str_AgentHub_TabSkillsFormat", SkillDefinitions.Count);

    public bool IsAgentsTabSelected => SelectedLibraryTab == LibraryTab.Agents;
    public bool IsRulesTabSelected => SelectedLibraryTab == LibraryTab.Rules;
    public bool IsSkillsTabSelected => SelectedLibraryTab == LibraryTab.Skills;

    // ── Deployment Panel ──────────────────────────────────────────────────

    [ObservableProperty] private ObservableCollection<ProjectInfo> projects = [];
    [ObservableProperty] private ProjectInfo? selectedProject;
    [ObservableProperty] private string targetSubPath = "";
    [ObservableProperty] private ObservableCollection<string> targetSubPathCandidates = [];
    [ObservableProperty] private ObservableCollection<GlobalDeploymentProfile> globalProfiles = [];
    [ObservableProperty] private GlobalDeploymentProfile? selectedGlobalProfile;
    [ObservableProperty] private DeploymentScopeType selectedScopeType = DeploymentScopeType.Project;
    [ObservableProperty] private string folderPath = "";

    [ObservableProperty] private ObservableCollection<DeployAgentItemViewModel> agentDeployItems = [];
    [ObservableProperty] private ObservableCollection<DeployRuleItemViewModel> ruleDeployItems = [];
    [ObservableProperty] private ObservableCollection<DeploySkillItemViewModel> skillDeployItems = [];

    [ObservableProperty] private bool isAiEnabled;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopyToAllProjects))]
    private bool isRefreshing;
    [ObservableProperty] private string statusMessage = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeployHint))]
    private string scopeStatusLabel = "";

    public bool IsProjectScopeSelected => SelectedScopeType == DeploymentScopeType.Project;
    public bool IsGlobalScopeSelected => SelectedScopeType == DeploymentScopeType.Global;
    public bool IsFolderScopeSelected => SelectedScopeType == DeploymentScopeType.Folder;
    public bool CanCopyToAllProjects => IsProjectScopeSelected && !IsRefreshing;

    /// <summary>インストール表の下に常に出す、スキルの共有フォルダーの説明。表はどのタブでも全種類を表示するため、タブに関係なく出す。</summary>
    public string SkillSharingNote => SelectedScopeType == DeploymentScopeType.Global
        ? Loc.Get("Str_AgentHub_SkillSharedNoteGlobal")
        : Loc.Get("Str_AgentHub_SkillSharedNoteProject");

    /// <summary>表の下に出す、チェックの働きの説明。</summary>
    public string DeployHint
    {
        get
        {
            var place = SelectedScopeType switch
            {
                DeploymentScopeType.Global => Loc.Get("Str_AgentHub_PlaceUserFolder"),
                DeploymentScopeType.Folder => Directory.Exists(FolderPath) ? Loc.Get("Str_AgentHub_PlaceThisFolder") : null,
                _ => SelectedProject?.DisplayName,
            };
            if (place != null)
                return Loc.Format("Str_AgentHub_DeployHintInstallFormat", place);
            return IsFolderScopeSelected ? Loc.Get("Str_AgentHub_DeployHintChooseFolder")
                                         : Loc.Get("Str_AgentHub_DeployHintChooseProject");
        }
    }

    public AgentHubViewModel(
        AgentHubService agentHubService,
        AgentDeploymentService deploymentService,
        ConfigService configService,
        ProjectDiscoveryService discoveryService)
    {
        _agentHubService = agentHubService;
        _deploymentService = deploymentService;
        _configService = configService;
        _discoveryService = discoveryService;

        IsAiEnabled = configService.LoadSettings().AiEnabled;
        WeakReferenceMessenger.Default.Register<AiEnabledChangedMessage>(this,
            (_, msg) => IsAiEnabled = msg.Enabled);
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this,
            (_, _) => RefreshLocalizedTexts());

        AgentDefinitions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(AgentsTabLabel));
        RuleDefinitions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(RulesTabLabel));
        SkillDefinitions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(SkillsTabLabel));
    }

    private void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(NewItemLabel));
        OnPropertyChanged(nameof(AgentsTabLabel));
        OnPropertyChanged(nameof(RulesTabLabel));
        OnPropertyChanged(nameof(SkillsTabLabel));
        OnPropertyChanged(nameof(DeployHint));
        OnPropertyChanged(nameof(SkillSharingNote));
        var previousScope = ScopeStatusLabel;
        ScopeStatusLabel = BuildScopeStatusLabel();
        if (StatusMessage == previousScope) StatusMessage = ScopeStatusLabel;
        foreach (var item in AgentDeployItems) item.RefreshLocalizedTexts();
        foreach (var item in RuleDeployItems) item.RefreshLocalizedTexts();
        foreach (var item in SkillDeployItems) item.RefreshLocalizedTexts();
    }

    partial void OnAgentDefinitionsChanged(ObservableCollection<AgentDefinition> value)
    {
        value.CollectionChanged += (_, _) => OnPropertyChanged(nameof(AgentsTabLabel));
        OnPropertyChanged(nameof(AgentsTabLabel));
    }

    partial void OnRuleDefinitionsChanged(ObservableCollection<ContextRuleDefinition> value)
    {
        value.CollectionChanged += (_, _) => OnPropertyChanged(nameof(RulesTabLabel));
        OnPropertyChanged(nameof(RulesTabLabel));
    }

    partial void OnSkillDefinitionsChanged(ObservableCollection<SkillDefinition> value)
    {
        value.CollectionChanged += (_, _) => OnPropertyChanged(nameof(SkillsTabLabel));
        OnPropertyChanged(nameof(SkillsTabLabel));
    }

    // ── Property Change Handlers ──────────────────────────────────────────

    partial void OnSelectedAgentDefinitionChanged(AgentDefinition? value)
    {
        if (value != null)
        {
            SelectedRuleDefinition = null;
            SelectedSkillDefinition = null;
            QueuePreviewLoad(() => _agentHubService.GetAgentContent(value));
        }
        else if (SelectedRuleDefinition == null && SelectedSkillDefinition == null)
        {
            SelectedPreviewContent = "";
        }

        OnPropertyChanged(nameof(IsAgentSelected));
        OnPropertyChanged(nameof(IsRuleSelected));
        OnPropertyChanged(nameof(IsSkillSelected));
        OnPropertyChanged(nameof(IsAnyDefinitionSelected));
        OnPropertyChanged(nameof(CanEditSelected));
        OnPropertyChanged(nameof(CanDeleteSelected));
        OnPropertyChanged(nameof(SelectedDefinitionName));
        OnPropertyChanged(nameof(IsSelectedBuiltIn));
    }

    partial void OnSelectedRuleDefinitionChanged(ContextRuleDefinition? value)
    {
        if (value != null)
        {
            SelectedAgentDefinition = null;
            SelectedSkillDefinition = null;
            QueuePreviewLoad(() => _agentHubService.GetRuleContent(value));
        }
        else if (SelectedAgentDefinition == null && SelectedSkillDefinition == null)
        {
            SelectedPreviewContent = "";
        }

        OnPropertyChanged(nameof(IsAgentSelected));
        OnPropertyChanged(nameof(IsRuleSelected));
        OnPropertyChanged(nameof(IsSkillSelected));
        OnPropertyChanged(nameof(IsAnyDefinitionSelected));
        OnPropertyChanged(nameof(CanEditSelected));
        OnPropertyChanged(nameof(CanDeleteSelected));
        OnPropertyChanged(nameof(SelectedDefinitionName));
        OnPropertyChanged(nameof(IsSelectedBuiltIn));
    }

    partial void OnSelectedSkillDefinitionChanged(SkillDefinition? value)
    {
        if (value != null)
        {
            SelectedAgentDefinition = null;
            SelectedRuleDefinition = null;
            QueuePreviewLoad(() => _agentHubService.GetSkillContent(value));
        }
        else if (SelectedAgentDefinition == null && SelectedRuleDefinition == null)
        {
            SelectedPreviewContent = "";
        }

        OnPropertyChanged(nameof(IsAgentSelected));
        OnPropertyChanged(nameof(IsRuleSelected));
        OnPropertyChanged(nameof(IsSkillSelected));
        OnPropertyChanged(nameof(IsAnyDefinitionSelected));
        OnPropertyChanged(nameof(CanEditSelected));
        OnPropertyChanged(nameof(CanDeleteSelected));
        OnPropertyChanged(nameof(SelectedDefinitionName));
        OnPropertyChanged(nameof(IsSelectedBuiltIn));
    }

    partial void OnSelectedLibraryTabChanged(LibraryTab value)
    {
        OnPropertyChanged(nameof(IsAgentsTabSelected));
        OnPropertyChanged(nameof(IsRulesTabSelected));
        OnPropertyChanged(nameof(IsSkillsTabSelected));
        OnPropertyChanged(nameof(NewItemLabel));
    }

    partial void OnSelectedScopeTypeChanged(DeploymentScopeType value)
    {
        OnPropertyChanged(nameof(IsProjectScopeSelected));
        OnPropertyChanged(nameof(IsGlobalScopeSelected));
        OnPropertyChanged(nameof(IsFolderScopeSelected));
        OnPropertyChanged(nameof(CanCopyToAllProjects));
        OnPropertyChanged(nameof(SkillSharingNote));
        ScopeStatusLabel = BuildScopeStatusLabel();
        StatusMessage = ScopeStatusLabel;
        QueueDeploymentRefresh(includeTargetCandidates: true);
    }

    partial void OnFolderPathChanged(string value)
    {
        if (SelectedScopeType == DeploymentScopeType.Folder)
        {
            ScopeStatusLabel = BuildScopeStatusLabel();
            StatusMessage = ScopeStatusLabel;
            QueueDeploymentRefresh(includeTargetCandidates: false);
        }
    }

    partial void OnSelectedGlobalProfileChanged(GlobalDeploymentProfile? value)
    {
        ScopeStatusLabel = BuildScopeStatusLabel();
        StatusMessage = ScopeStatusLabel;
        if (SelectedScopeType == DeploymentScopeType.Global)
            QueueDeploymentRefresh(includeTargetCandidates: false);
    }

    partial void OnSelectedProjectChanged(ProjectInfo? value)
    {
        if (SelectedScopeType == DeploymentScopeType.Project)
        {
            ScopeStatusLabel = BuildScopeStatusLabel();
            StatusMessage = ScopeStatusLabel;
            QueueDeploymentRefresh(includeTargetCandidates: true);
        }
    }

    partial void OnTargetSubPathChanged(string value)
    {
        if (SelectedScopeType == DeploymentScopeType.Project)
            QueueDeploymentRefresh(includeTargetCandidates: false);
    }

    // ── Library Loading ───────────────────────────────────────────────────

    public async Task InitializeAsync()
    {
        _initializationError = null;
        IsRefreshing = true;
        StatusMessage = Loc.Get("Str_AgentHub_StatusLoading");
        try
        {
            await LoadLibraryAsync();
            LoadGlobalProfiles();
            await LoadProjectsAsync();
            ScopeStatusLabel = BuildScopeStatusLabel();
            StatusMessage = ScopeStatusLabel;
        }
        catch (Exception ex)
        {
            _initializationError = ex;
            StatusMessage = Loc.Format("Str_AgentHub_StatusInitErrorFormat", ex.Message);
            Debug.WriteLine($"[AgentHubVM] Initialize failed: {ex}");
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    public Task EnsureInitializedAsync() => _initialization.EnsureAsync(async () =>
    {
        await InitializeAsync();
        if (_initializationError != null)
            throw new InvalidOperationException("Agent Hub initialization failed.", _initializationError);
    });

    public async Task LoadLibraryAsync()
    {
        var snapshot = await Task.Run(() =>
        {
            _agentHubService.EnsureBuiltInSkills();
            return new LibrarySnapshot(
                _agentHubService.GetAgentDefinitions(),
                _agentHubService.GetRuleDefinitions(),
                _agentHubService.GetSkillDefinitions());
        });

        AgentDefinitions = new ObservableCollection<AgentDefinition>(snapshot.Agents);
        RuleDefinitions = new ObservableCollection<ContextRuleDefinition>(snapshot.Rules);
        SkillDefinitions = new ObservableCollection<SkillDefinition>(snapshot.Skills);
    }

    public void LoadLibrary()
    {
        _agentHubService.EnsureBuiltInSkills();

        AgentDefinitions.Clear();
        foreach (var def in _agentHubService.GetAgentDefinitions())
            AgentDefinitions.Add(def);

        RuleDefinitions.Clear();
        foreach (var def in _agentHubService.GetRuleDefinitions())
            RuleDefinitions.Add(def);

        SkillDefinitions.Clear();
        foreach (var def in _agentHubService.GetSkillDefinitions())
            SkillDefinitions.Add(def);
    }

    public void LoadGlobalProfiles()
    {
        var fixedProfile = BuildFixedGlobalProfile();
        GlobalProfiles = new ObservableCollection<GlobalDeploymentProfile>([fixedProfile]);
        SelectedGlobalProfile = fixedProfile;
    }

    public void SaveGlobalProfiles(IEnumerable<GlobalDeploymentProfile> profiles)
    {
        // Single fixed-profile mode: ignore external profile edits.
        LoadGlobalProfiles();
        ScopeStatusLabel = BuildScopeStatusLabel();
        QueueDeploymentRefresh(includeTargetCandidates: false);
    }

    public async Task LoadProjectsAsync()
    {
        try
        {
            var list = await _discoveryService.GetProjectInfoListAsync(force: false);
            var hiddenKeys = _configService.LoadHiddenProjects();
            var currentHiddenKey = SelectedProject?.HiddenKey;
            var visibleProjects = list
                .Where(p => !hiddenKeys.Contains(p.HiddenKey))
                .ToList();

            Projects = new ObservableCollection<ProjectInfo>(visibleProjects);

            if (Projects.Count == 0)
            {
                SelectedProject = null;
                TargetSubPathCandidates = new ObservableCollection<string>([""]);
                ClearDeploymentItems();
                ScopeStatusLabel = BuildScopeStatusLabel();
                return;
            }

            SelectedProject =
                Projects.FirstOrDefault(p => p.HiddenKey == currentHiddenKey)
                ?? Projects[0];
            ScopeStatusLabel = BuildScopeStatusLabel();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AgentHubVM] LoadProjects failed: {ex.Message}");
        }
    }

    public void LoadTargetSubPathCandidates()
    {
        if (SelectedScopeType == DeploymentScopeType.Global)
        {
            TargetSubPathCandidates = new ObservableCollection<string>([""]);
            return;
        }

        TargetSubPathCandidates = new ObservableCollection<string>(BuildTargetSubPathCandidates(SelectedProject));
    }

    // ── Deployment State ──────────────────────────────────────────────────

    public void LoadDeploymentState()
    {
        var target = BuildCurrentDeploymentTarget();
        if (target == null)
        {
            ClearDeploymentItems();
            return;
        }

        var snapshot = BuildDeploymentSnapshot(
            target,
            [.. AgentDefinitions],
            [.. RuleDefinitions],
            [.. SkillDefinitions]);

        ApplyDeploymentSnapshot(snapshot);
    }

    private void OnAgentCliToggled(DeployAgentItemViewModel item, CliTarget cli, bool enabled)
    {
        var target = BuildCurrentDeploymentTarget();
        if (target == null) return;
        try
        {
            if (enabled)
            {
                var content = _agentHubService.GetAgentContent(item.Definition);
                _deploymentService.DeployAgent(target, item.Definition, content, cli);
                StatusMessage = Loc.Format("Str_AgentHub_StatusInstalledAgentFormat", ScopeStatusLabel, item.Name, cli);
            }
            else
            {
                _deploymentService.UndeployAgent(target, item.Definition, cli);
                StatusMessage = Loc.Format("Str_AgentHub_StatusRemovedAgentFormat", ScopeStatusLabel, item.Name, cli);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Str_AgentHub_StatusErrorFormat", ex.Message);
            item.SetDeployedState(cli, !enabled);
        }
    }

    private void OnRuleCliToggled(DeployRuleItemViewModel item, CliTarget cli, bool enabled)
    {
        var target = BuildCurrentDeploymentTarget();
        if (target == null) return;
        try
        {
            if (enabled)
            {
                var content = _agentHubService.GetRuleContent(item.Definition);
                _deploymentService.DeployRule(target, item.Definition, content, cli);
                StatusMessage = Loc.Format("Str_AgentHub_StatusInstalledRuleFormat", ScopeStatusLabel, item.Name, cli);
            }
            else
            {
                _deploymentService.UndeployRule(target, item.Definition, cli);
                StatusMessage = Loc.Format("Str_AgentHub_StatusRemovedRuleFormat", ScopeStatusLabel, item.Name, cli);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Str_AgentHub_StatusErrorFormat", ex.Message);
            item.SetDeployedState(cli, !enabled);
        }
    }

    private void OnSkillCliToggled(DeploySkillItemViewModel item, CliTarget cli, bool enabled)
    {
        var target = BuildCurrentDeploymentTarget();
        if (target == null) return;
        try
        {
            if (enabled)
            {
                _deploymentService.DeploySkill(target, item.Definition, cli);
                StatusMessage = Loc.Format("Str_AgentHub_StatusInstalledSkillFormat", ScopeStatusLabel, item.Name, SkillTargetLabel(item, target, cli));
            }
            else
            {
                _deploymentService.UndeploySkill(target, item.Definition, cli);
                StatusMessage = Loc.Format("Str_AgentHub_StatusRemovedSkillFormat", ScopeStatusLabel, item.Name, SkillTargetLabel(item, target, cli));
            }
            // Shared directories (Codex and Antigravity) can change other boxes too, so read every CLI from disk.
            if (!TryRefreshSkillDeployedFlags(item, target)) item.SetDeployedState(cli, enabled);
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Str_AgentHub_StatusErrorFormat", ex.Message);
            if (!TryRefreshSkillDeployedFlags(item, target)) item.SetDeployedState(cli, !enabled);
        }
    }

    // Names the skill folder for the status line: ".agents (Codex, Antigravity)" when several CLIs share it,
    // ".agents" for the Codex folder at global scope, otherwise the CLI name.
    private string SkillTargetLabel(DeploySkillItemViewModel item, AgentDeploymentService.DeploymentTarget target, CliTarget cli)
    {
        var fallback = cli == CliTarget.Codex ? ".agents" : cli.ToString();
        try
        {
            var sharing = _deploymentService.GetSkillSharingClis(target, item.Definition, cli);
            return sharing.Count > 1 ? $".agents ({string.Join(", ", sharing)})" : fallback;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SkillSharing] Label fallback: {ex.Message}");
            return fallback;
        }
    }

    private bool TryRefreshSkillDeployedFlags(DeploySkillItemViewModel item, AgentDeploymentService.DeploymentTarget target)
    {
        try
        {
            var states = Enum.GetValues<CliTarget>()
                .Select(c => (Cli: c, Deployed: _deploymentService.IsSkillDeployed(target, item.Definition, c)))
                .ToList();
            foreach (var (c, deployed) in states)
                item.SetDeployedState(c, deployed);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SkillRefresh] Failed: {ex.Message}");
            return false;
        }
    }

    // ── Commands ──────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task ReloadLibrary()
    {
        IsRefreshing = true;
        StatusMessage = Loc.Get("Str_AgentHub_StatusReloading");
        try
        {
            await LoadLibraryAsync();
            StatusMessage = ScopeStatusLabel;
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Str_AgentHub_StatusReloadErrorFormat", ex.Message);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private async Task SyncStatus()
    {
        IsRefreshing = true;
        StatusMessage = Loc.Get("Str_AgentHub_StatusSyncing");
        try
        {
            await Task.Run(() => _deploymentService.SyncDeploymentState(
                [.. AgentDefinitions],
                [.. RuleDefinitions],
                [.. Projects],
                [.. SkillDefinitions]));
            QueueDeploymentRefresh(includeTargetCandidates: false);
            StatusMessage = Loc.Format("Str_AgentHub_StatusSyncCompleteFormat", ScopeStatusLabel);
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Str_AgentHub_StatusSyncErrorFormat", ex.Message);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private async Task SyncAllProjects()
    {
        IsRefreshing = true;
        StatusMessage = Loc.Get("Str_AgentHub_StatusSyncingAll");
        try
        {
            await Task.Run(() => _deploymentService.SyncDeploymentState(
                [.. AgentDefinitions],
                [.. RuleDefinitions],
                [.. Projects],
                [.. SkillDefinitions]));
            QueueDeploymentRefresh(includeTargetCandidates: false);
            StatusMessage = Loc.Get("Str_AgentHub_StatusAllSyncComplete");
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Str_AgentHub_StatusSyncErrorFormat", ex.Message);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>全プロジェクトへ写す内容。確認で見せたものと、実際に動かすものを同じにする。</summary>
    public sealed record CopyToAllPlan(
        IReadOnlyList<ProjectInfo> Projects,
        string TargetSubPath,
        IReadOnlyList<DeployAgentItemViewModel> Agents,
        IReadOnlyList<DeployRuleItemViewModel> Rules,
        IReadOnlyList<DeploySkillItemViewModel> Skills,
        IReadOnlyList<string> Installs,
        IReadOnlyList<string> Removes,
        int InstalledNow);

    /// <summary>入れる物、外す物、外す物のうち今入っている数を調べる。ファイルは変えない。</summary>
    public async Task<CopyToAllPlan?> BuildCopyToAllPlanAsync()
    {
        if (SelectedScopeType != DeploymentScopeType.Project)
        {
            StatusMessage = Loc.Get("Str_AgentHub_StatusCopyOnlyProject");
            return null;
        }

        List<ProjectInfo> projects = [.. Projects];
        List<DeployAgentItemViewModel> agents = [.. AgentDeployItems];
        List<DeployRuleItemViewModel> rules = [.. RuleDeployItems];
        List<DeploySkillItemViewModel> skills = [.. SkillDeployItems];
        if (projects.Count == 0 || agents.Count + rules.Count + skills.Count == 0)
        {
            StatusMessage = Loc.Get("Str_AgentHub_StatusNothingToCopy");
            return null;
        }

        var installs = new List<string>();
        var removes = new List<string>();
        void Describe(string kind, string name, bool claude, bool codex, bool copilot, bool antigravity, bool skill = false)
        {
            // Skills: the shared .agents folder comes first and stands for Codex and Antigravity, so Antigravity is not repeated.
            (string Label, bool On)[] targets = skill
                ? new[]
                {
                    (Loc.Get("Str_AgentHub_CliAgentsFolder"), codex),
                    (Loc.Get("Str_AgentHub_CliClaude"), claude),
                    (Loc.Get("Str_AgentHub_CliCopilot"), copilot),
                }
                : new[]
                {
                    (Loc.Get("Str_AgentHub_CliClaude"), claude),
                    (Loc.Get("Str_AgentHub_CliCodex"), codex),
                    (Loc.Get("Str_AgentHub_CliCopilot"), copilot),
                    (Loc.Get("Str_AgentHub_CliAntigravity"), antigravity),
                };
            var on = targets.Where(t => t.On).Select(t => t.Label).ToList();
            var off = targets.Where(t => !t.On).Select(t => t.Label).ToList();
            if (on.Count > 0) installs.Add(Loc.Format("Str_AgentHub_PlanLineFormat", name, kind, string.Join(", ", on)));
            if (off.Count > 0) removes.Add(Loc.Format("Str_AgentHub_PlanLineFormat", name, kind, string.Join(", ", off)));
        }
        foreach (var i in agents) Describe(Loc.Get("Str_AgentHub_KindAgent"), i.Name, i.IsClaudeDeployed, i.IsCodexDeployed, i.IsCopilotDeployed, i.IsAntigravityDeployed);
        foreach (var i in rules) Describe(Loc.Get("Str_AgentHub_KindRule"), i.Name, i.IsClaudeDeployed, i.IsCodexDeployed, i.IsCopilotDeployed, i.IsAntigravityDeployed);
        foreach (var i in skills) Describe(Loc.Get("Str_AgentHub_KindSkill"), i.Name, i.IsClaudeDeployed, i.IsCodexDeployed, i.IsCopilotDeployed, i.IsAntigravityDeployed, skill: true);

        var subPath = TargetSubPath;
        IsRefreshing = true;
        try
        {
            var installedNow = await Task.Run(() =>
            {
                var count = 0;
                foreach (var project in projects)
                {
                    var target = _deploymentService.CreateProjectTarget(project, subPath);
                    foreach (var cli in Enum.GetValues<CliTarget>())
                    {
                        count += agents.Count(i => !IsOn(i, cli) && _deploymentService.IsAgentDeployed(target, i.Definition, cli));
                        count += rules.Count(i => !IsOn(i, cli) && _deploymentService.IsRuleDeployed(target, i.Definition, cli));
                        count += skills.Count(i => !IsOn(i, cli) && _deploymentService.IsSkillDeployed(target, i.Definition, cli));
                    }
                }
                return count;
            });
            return new CopyToAllPlan(projects, subPath, agents, rules, skills, installs, removes, installedNow);
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Str_AgentHub_StatusCheckProjectsErrorFormat", ex.Message);
            return null;
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private static bool IsOn(DeployAgentItemViewModel i, CliTarget cli) => IsOn(cli, i.IsClaudeDeployed, i.IsCodexDeployed, i.IsCopilotDeployed, i.IsAntigravityDeployed);
    private static bool IsOn(DeployRuleItemViewModel i, CliTarget cli) => IsOn(cli, i.IsClaudeDeployed, i.IsCodexDeployed, i.IsCopilotDeployed, i.IsAntigravityDeployed);
    private static bool IsOn(DeploySkillItemViewModel i, CliTarget cli) => IsOn(cli, i.IsClaudeDeployed, i.IsCodexDeployed, i.IsCopilotDeployed, i.IsAntigravityDeployed);
    private static bool IsOn(CliTarget cli, bool claude, bool codex, bool copilot, bool antigravity) => cli switch
    {
        CliTarget.Claude => claude,
        CliTarget.Codex => codex,
        CliTarget.Copilot => copilot,
        _ => antigravity,
    };

    public async Task CopyToAllProjectsAsync(CopyToAllPlan plan)
    {
        IsRefreshing = true;
        StatusMessage = Loc.Format("Str_AgentHub_StatusCopyingProjectsFormat", plan.Projects.Count);
        try
        {
            await Task.Run(() =>
            {
                foreach (var project in plan.Projects)
                {
                    foreach (var cli in Enum.GetValues<CliTarget>())
                    {
                        foreach (var item in plan.Agents)
                            DeployOrUndeployAgent(project, plan.TargetSubPath, item, cli, IsOn(item, cli));
                        foreach (var item in plan.Rules)
                            DeployOrUndeployRule(project, plan.TargetSubPath, item, cli, IsOn(item, cli));
                        foreach (var item in plan.Skills)
                            DeployOrUndeploySkill(project, plan.TargetSubPath, item, cli, IsOn(item, cli));
                    }
                }
            });

            StatusMessage = Loc.Format("Str_AgentHub_StatusCopiedProjectsFormat", plan.Projects.Count);
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Str_AgentHub_StatusCopyErrorFormat", ex.Message);
        }
        finally
        {
            QueueDeploymentRefresh(includeTargetCandidates: false);
            IsRefreshing = false;
        }
    }

    [RelayCommand]
    private async Task RefreshProjects()
    {
        IsRefreshing = true;
        try
        {
            await LoadProjectsAsync();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    public void ExportLibraryZip(string outputZipPath)
    {
        _agentHubService.ExportLibraryZip(outputZipPath);
    }

    public void ImportLibraryZip(string sourceZipPath)
    {
        _agentHubService.ImportLibraryZip(sourceZipPath);
        LoadLibrary();
        QueueDeploymentRefresh(includeTargetCandidates: true);
    }

    public ImportDirectoryResult ImportFromDirectory(string dirPath)
    {
        var result = _agentHubService.ImportFromDirectory(dirPath, overwrite: false);
        LoadLibrary();
        QueueDeploymentRefresh(includeTargetCandidates: true);
        return result;
    }

    public ImportDirectoryResult ImportSkillsFromDirectories(IEnumerable<string> dirPaths)
    {
        var result = _agentHubService.ImportSkillsFromDirectories(dirPaths, overwrite: false);
        LoadLibrary();
        if (result.SkillsImported > 0) SelectedLibraryTab = LibraryTab.Skills;
        QueueDeploymentRefresh(includeTargetCandidates: true);
        return result;
    }

    // ── Agent CRUD ────────────────────────────────────────────────────────

    public (string Body, string ExtraFrontmatter) GetAgentContentForEdit(AgentDefinition def)
        => _agentHubService.GetAgentContentForEdit(def);

    public void SaveAgent(
        string? existingId,
        string name,
        string description,
        string content,
        string frontmatterClaude,
        string frontmatterCodex,
        string frontmatterCopilot,
        string frontmatterAntigravity)
    {
        var def = string.IsNullOrEmpty(existingId)
            ? new AgentDefinition { Name = name, Description = description }
            : AgentDefinitions.FirstOrDefault(a => a.Id == existingId)
              ?? new AgentDefinition { Id = existingId, Name = name };

        def.Name = name;
        def.Description = description;
        def.FrontmatterClaude = frontmatterClaude;
        def.FrontmatterCodex = frontmatterCodex;
        def.FrontmatterCopilot = frontmatterCopilot;
        def.FrontmatterAntigravity = frontmatterAntigravity;
        _agentHubService.SaveAgentDefinition(def, content);

        LoadLibrary();
        SelectedAgentDefinition = AgentDefinitions.FirstOrDefault(a => a.Id == def.Id);
        QueueDeploymentRefresh(includeTargetCandidates: false);
    }

    public void DeleteAgent(string agentId)
    {
        _agentHubService.DeleteAgentDefinition(agentId);
        LoadLibrary();
        SelectedAgentDefinition = null;
        SelectedPreviewContent = "";
        QueueDeploymentRefresh(includeTargetCandidates: false);
    }

    // ── Rule CRUD ─────────────────────────────────────────────────────────

    public void SaveRule(string? existingId, string name, string description, string content)
    {
        var def = string.IsNullOrEmpty(existingId)
            ? new ContextRuleDefinition { Name = name, Description = description }
            : RuleDefinitions.FirstOrDefault(r => r.Id == existingId)
              ?? new ContextRuleDefinition { Id = existingId, Name = name };

        def.Name = name;
        def.Description = description;
        _agentHubService.SaveRuleDefinition(def, content);

        LoadLibrary();
        SelectedRuleDefinition = RuleDefinitions.FirstOrDefault(r => r.Id == def.Id);
        QueueDeploymentRefresh(includeTargetCandidates: false);
    }

    public void DeleteRule(string ruleId)
    {
        _agentHubService.DeleteRuleDefinition(ruleId);
        LoadLibrary();
        SelectedRuleDefinition = null;
        SelectedPreviewContent = "";
        QueueDeploymentRefresh(includeTargetCandidates: false);
    }

    // ── Skill CRUD ────────────────────────────────────────────────────────

    public void SaveSkill(string? existingId, string name, string description, string content)
    {
        var def = string.IsNullOrEmpty(existingId)
            ? new SkillDefinition { Name = name, Description = description }
            : SkillDefinitions.FirstOrDefault(s => s.Id == existingId)
              ?? new SkillDefinition { Id = existingId, Name = name };

        def.Name = name;
        def.Description = description;
        _agentHubService.SaveSkillDefinition(def, content);

        LoadLibrary();
        SelectedSkillDefinition = SkillDefinitions.FirstOrDefault(s => s.Id == def.Id);
        QueueDeploymentRefresh(includeTargetCandidates: false);
    }

    public void DeleteSkill(string skillId)
    {
        _agentHubService.DeleteSkillDefinition(skillId);
        LoadLibrary();
        SelectedSkillDefinition = null;
        SelectedPreviewContent = "";
        QueueDeploymentRefresh(includeTargetCandidates: false);
    }

    public string GetSkillContentForEdit(SkillDefinition def)
        => _agentHubService.GetSkillContent(def);

    public string GetSkillFolderPath(SkillDefinition def)
        => def.ContentDirectory;

    private AgentDeploymentService.DeploymentTarget? BuildCurrentDeploymentTarget()
    {
        if (SelectedScopeType == DeploymentScopeType.Global)
        {
            if (SelectedGlobalProfile == null)
                return null;
            return _deploymentService.CreateGlobalTarget(SelectedGlobalProfile);
        }

        if (SelectedScopeType == DeploymentScopeType.Folder)
        {
            if (string.IsNullOrWhiteSpace(FolderPath) || !Directory.Exists(FolderPath))
                return null;
            return _deploymentService.CreateFolderTarget(FolderPath);
        }

        if (SelectedProject == null)
            return null;
        return _deploymentService.CreateProjectTarget(SelectedProject, TargetSubPath);
    }

    private string BuildScopeStatusLabel()
    {
        if (SelectedScopeType == DeploymentScopeType.Global)
            return Loc.Get("Str_AgentHub_ScopeGlobal");

        if (SelectedScopeType == DeploymentScopeType.Folder)
            return Loc.Format("Str_AgentHub_ScopeFolderFormat", string.IsNullOrWhiteSpace(FolderPath) ? "-" : FolderPath);

        return Loc.Format("Str_AgentHub_ScopeProjectFormat", SelectedProject?.DisplayName ?? "-");
    }

    private static GlobalDeploymentProfile BuildFixedGlobalProfile()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var githubDir = Path.Combine(userProfile, ".github");
        var claudeDir = Path.Combine(userProfile, ".claude");
        var codexDir = Path.Combine(userProfile, ".codex");
        var antigravityDir = Path.Combine(userProfile, ".gemini", "config");
        return new GlobalDeploymentProfile
        {
            Id = "personal",
            Name = Loc.Get("Str_AgentHub_PersonalFixed"),
            ClaudeBasePath = claudeDir,
            CodexBasePath = codexDir,
            CopilotBasePath = userProfile,
            AntigravityBasePath = antigravityDir,
            ClaudeRuleFilePath = Path.Combine(claudeDir, "CLAUDE.md"),
            CodexRuleFilePath = Path.Combine(codexDir, "AGENTS.md"),
            CopilotRuleFilePath = Path.Combine(githubDir, "copilot-instructions.md"),
            AntigravityRuleFilePath = Path.Combine(antigravityDir, "GEMINI.md"),
            UpdatedAt = DateTimeOffset.Now
        };
    }

    private void DeployOrUndeployAgent(ProjectInfo project, string targetSubPath, DeployAgentItemViewModel item, CliTarget cli, bool enabled)
    {
        var target = _deploymentService.CreateProjectTarget(project, targetSubPath);
        if (enabled)
        {
            var content = _agentHubService.GetAgentContent(item.Definition);
            _deploymentService.DeployAgent(target, item.Definition, content, cli);
        }
        else
        {
            _deploymentService.UndeployAgent(target, item.Definition, cli);
        }
    }

    private void DeployOrUndeployRule(ProjectInfo project, string targetSubPath, DeployRuleItemViewModel item, CliTarget cli, bool enabled)
    {
        var target = _deploymentService.CreateProjectTarget(project, targetSubPath);
        if (enabled)
        {
            var content = _agentHubService.GetRuleContent(item.Definition);
            _deploymentService.DeployRule(target, item.Definition, content, cli);
        }
        else
        {
            _deploymentService.UndeployRule(target, item.Definition, cli);
        }
    }

    private void DeployOrUndeploySkill(ProjectInfo project, string targetSubPath, DeploySkillItemViewModel item, CliTarget cli, bool enabled)
    {
        var target = _deploymentService.CreateProjectTarget(project, targetSubPath);
        if (enabled)
        {
            // 引き継ぎ用のスキルは、置いてあるものを上書きしない決まり。あるプロジェクトは飛ばして先へ進む
            if (item.Definition.Id is "curia-resume" or "curia-remember" or "curia-task" && _deploymentService.IsSkillDeployed(target, item.Definition, cli))
                return;
            _deploymentService.DeploySkill(target, item.Definition, cli);
        }
        else
            _deploymentService.UndeploySkill(target, item.Definition, cli);
    }

    private sealed record LibrarySnapshot(
        List<AgentDefinition> Agents,
        List<ContextRuleDefinition> Rules,
        List<SkillDefinition> Skills);

    private sealed record DeploymentSnapshot(
        List<DeployAgentItemViewModel> Agents,
        List<DeployRuleItemViewModel> Rules,
        List<DeploySkillItemViewModel> Skills);

    private void QueuePreviewLoad(Func<string> loader)
    {
        var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _previewLoadCts, cts);
        previous?.Cancel();
        previous?.Dispose();

        var version = Interlocked.Increment(ref _previewLoadVersion);
        SelectedPreviewContent = Loc.Get("Str_AgentHub_StatusLoadingPreview");
        _ = LoadPreviewAsync(loader, version, cts.Token);
    }

    private async Task LoadPreviewAsync(Func<string> loader, int version, CancellationToken ct)
    {
        try
        {
            var content = await Task.Run(loader, ct);
            if (ct.IsCancellationRequested || version != _previewLoadVersion)
                return;

            SelectedPreviewContent = content;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (version == _previewLoadVersion)
                SelectedPreviewContent = Loc.Format("Str_AgentHub_StatusPreviewErrorFormat", ex.Message);
        }
    }

    private void QueueDeploymentRefresh(bool includeTargetCandidates)
    {
        var cts = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _deploymentRefreshCts, cts);
        previous?.Cancel();
        previous?.Dispose();

        var version = Interlocked.Increment(ref _deploymentRefreshVersion);
        _ = RefreshDeploymentStateAsync(includeTargetCandidates, version, cts.Token);
    }

    private async Task RefreshDeploymentStateAsync(bool includeTargetCandidates, int version, CancellationToken ct)
    {
        try
        {
            var scopeType = SelectedScopeType;
            var project = SelectedProject;
            var profile = SelectedGlobalProfile;
            var folderPath = FolderPath;
            if (scopeType == DeploymentScopeType.Project && project == null)
            {
                if (version != _deploymentRefreshVersion)
                    return;

                TargetSubPathCandidates = new ObservableCollection<string>([""]);
                ClearDeploymentItems();
                return;
            }

            if (scopeType == DeploymentScopeType.Global && profile == null)
            {
                if (version != _deploymentRefreshVersion)
                    return;

                TargetSubPathCandidates = new ObservableCollection<string>([""]);
                ClearDeploymentItems();
                return;
            }

            if (scopeType == DeploymentScopeType.Folder && (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)))
            {
                if (version != _deploymentRefreshVersion)
                    return;

                TargetSubPathCandidates = new ObservableCollection<string>([""]);
                ClearDeploymentItems();
                return;
            }

            var targetSubPath = TargetSubPath;
            List<AgentDefinition> agentDefs = [.. AgentDefinitions];
            List<ContextRuleDefinition> ruleDefs = [.. RuleDefinitions];
            List<SkillDefinition> skillDefs = [.. SkillDefinitions];

            var result = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var candidates = includeTargetCandidates
                    ? (scopeType == DeploymentScopeType.Project
                        ? BuildTargetSubPathCandidates(project)
                        : new List<string> { "" })
                    : null;
                var target = scopeType switch
                {
                    DeploymentScopeType.Project => _deploymentService.CreateProjectTarget(project!, targetSubPath),
                    DeploymentScopeType.Folder => _deploymentService.CreateFolderTarget(folderPath),
                    _ => _deploymentService.CreateGlobalTarget(profile!)
                };
                var snapshot = BuildDeploymentSnapshot(target, agentDefs, ruleDefs, skillDefs);
                return (candidates, snapshot);
            }, ct);

            if (ct.IsCancellationRequested || version != _deploymentRefreshVersion)
                return;

            if (includeTargetCandidates && result.candidates != null)
                TargetSubPathCandidates = new ObservableCollection<string>(result.candidates);

            ApplyDeploymentSnapshot(result.snapshot);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AgentHubVM] Deployment refresh failed: {ex.Message}");
        }
    }

    private static List<string> BuildTargetSubPathCandidates(ProjectInfo? project)
    {
        var candidates = new List<string> { "" };
        if (project == null || !Directory.Exists(project.Path))
            return candidates;

        var projectRoot = project.Path;
        var commonRoots = new[]
        {
            "development",
            Path.Combine("development", "source"),
            "shared"
        };

        foreach (var relative in commonRoots)
        {
            var full = Path.Combine(projectRoot, relative);
            if (Directory.Exists(full))
                candidates.Add(relative.Replace('/', Path.DirectorySeparatorChar));
        }

        var scanRoots = new[]
        {
            projectRoot,
            Path.Combine(projectRoot, "development"),
            Path.Combine(projectRoot, "development", "source")
        };

        foreach (var root in scanRoots.Where(Directory.Exists))
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith(".", StringComparison.Ordinal))
                    continue;

                var relative = Path.GetRelativePath(projectRoot, dir);
                if (!candidates.Contains(relative, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(relative);
            }
        }

        return candidates;
    }

    private DeploymentSnapshot BuildDeploymentSnapshot(
        AgentDeploymentService.DeploymentTarget target,
        List<AgentDefinition> agentDefs,
        List<ContextRuleDefinition> ruleDefs,
        List<SkillDefinition> skillDefs)
    {
        var agentItems = new List<DeployAgentItemViewModel>(agentDefs.Count);
        foreach (var def in agentDefs)
        {
            var item = new DeployAgentItemViewModel(def);
            foreach (var cli in Enum.GetValues<CliTarget>())
                item.SetDeployedState(cli, _deploymentService.IsAgentDeployed(target, def, cli));
            item.OnCliToggled = OnAgentCliToggled;
            agentItems.Add(item);
        }

        var ruleItems = new List<DeployRuleItemViewModel>(ruleDefs.Count);
        foreach (var def in ruleDefs)
        {
            var item = new DeployRuleItemViewModel(def);
            foreach (var cli in Enum.GetValues<CliTarget>())
                item.SetDeployedState(cli, _deploymentService.IsRuleDeployed(target, def, cli));
            item.OnCliToggled = OnRuleCliToggled;
            ruleItems.Add(item);
        }

        var skillItems = new List<DeploySkillItemViewModel>(skillDefs.Count);
        foreach (var def in skillDefs)
        {
            var item = new DeploySkillItemViewModel(def);
            foreach (var cli in Enum.GetValues<CliTarget>())
                item.SetDeployedState(cli, _deploymentService.IsSkillDeployed(target, def, cli));
            item.OnCliToggled = OnSkillCliToggled;
            skillItems.Add(item);
        }

        return new DeploymentSnapshot(agentItems, ruleItems, skillItems);
    }

    private void ApplyDeploymentSnapshot(DeploymentSnapshot snapshot)
    {
        AgentDeployItems = new ObservableCollection<DeployAgentItemViewModel>(snapshot.Agents);
        RuleDeployItems = new ObservableCollection<DeployRuleItemViewModel>(snapshot.Rules);
        SkillDeployItems = new ObservableCollection<DeploySkillItemViewModel>(snapshot.Skills);
    }

    private void ClearDeploymentItems()
    {
        AgentDeployItems = new ObservableCollection<DeployAgentItemViewModel>();
        RuleDeployItems = new ObservableCollection<DeployRuleItemViewModel>();
        SkillDeployItems = new ObservableCollection<DeploySkillItemViewModel>();
    }
}
