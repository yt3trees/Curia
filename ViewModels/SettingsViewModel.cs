using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Helpers;
using Curia.Models;
using Curia.Services;
using Curia.Services.Agent;

namespace Curia.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ConfigService _configService;
    private readonly HotkeyService _hotkeyService;
    private readonly TrayService _trayService;
    private readonly LlmClientService _llmClientService;
    private readonly AgentCompatibilityService _agentCompatibilityService;
    private readonly OutlookCalendarService _outlookCalendarService;
    private readonly IcsCalendarService _icsCalendarService;
    private readonly LocalizationService _localizationService;
    private readonly UpdateService _updateService;
    private bool _loading;
    private bool _syncingUpdateState;
    private readonly AsyncInitializationGate _initialization = new();

    // ショートカット (表示・キャプチャ・コマンドパレット)
    public IReadOnlyList<ShortcutSetting> Shortcuts { get; }

    // スタートアップ
    [ObservableProperty]
    private bool startupEnabled;

    // 表示言語 ("en" | "ja")
    [ObservableProperty]
    private string language = "en";

    // Dashboard
    [ObservableProperty]
    private int todayQueueLimit = 5;

    [ObservableProperty]
    private int autoRefreshMinutes;

    // Workspace paths
    [ObservableProperty]
    private string localProjectsRoot = "";

    [ObservableProperty]
    private string cloudSyncRoot = "";

    [ObservableProperty]
    private string obsidianVaultRoot = "";

    [ObservableProperty]
    private string workspacePathsWarning = "";

    // Asana global config (_config/asana_global.json)
    [ObservableProperty]
    private string asanaToken = "";

    [ObservableProperty]
    private string asanaWorkspaceGid = "";

    [ObservableProperty]
    private string asanaUserGid = "";

    [ObservableProperty]
    private string asanaPersonalProjectGids = "";

    [ObservableProperty]
    private string asanaGlobalStatus = "";

    // LLM API settings
    [ObservableProperty]
    private string llmProvider = "openai";

    [ObservableProperty]
    private string llmApiKey = "";

    [ObservableProperty]
    private string llmModel = "gpt-4o";

    [ObservableProperty]
    private string llmEndpoint = "";

    [ObservableProperty]
    private string llmApiVersion = "2024-12-01-preview";

    // LLM 追加パラメータ (key = value 形式、1行1パラメータ)
    [ObservableProperty]
    private string llmParametersText = "";

    // LLM ユーザープロフィール (全 LLM 呼び出しのシステムプロンプトに付与)
    [ObservableProperty]
    private string llmUserProfile = "";

    // LLM レスポンス言語
    [ObservableProperty]
    private string llmLanguage = "English";

    [ObservableProperty]
    private string llmStatus = "";

    [ObservableProperty]
    private bool llmIsAzure;

    [ObservableProperty]
    private bool isCliProvider;

    [ObservableProperty]
    private bool aiEnabled;

    // Test Connection が成功するまでトグルを有効化できない
    [ObservableProperty]
    private bool aiToggleCanEnable;

    // Focus Auto-Update (行動シグナルからの current_focus 自動更新)
    [ObservableProperty]
    private bool focusAutoUpdateBadgeEnabled;

    [ObservableProperty]
    private int focusSignalLookbackDays;

    // Proposal Inbox (バックグラウンドの Focus 更新提案生成)
    [ObservableProperty]
    private bool proposalInboxEnabled;

    [ObservableProperty]
    private int proposalScanIntervalHours = 4;

    [ObservableProperty]
    private int proposalMaxPerDay = 3;

    [ObservableProperty]
    private bool proposalBalloonEnabled = true;

    [ObservableProperty]
    private string agentCompatibilityStatus = "";

    // Capture
    [ObservableProperty]
    private bool captureTaskLogEnabled;

    // Silence Alert
    [ObservableProperty]
    private bool silenceAlertEnabled;

    // Schedule / Outlook 連携
    [ObservableProperty]
    private bool outlookCalendarEnabled;

    [ObservableProperty]
    private bool outlookAvailable;

    // Schedule / ICS 連携
    [ObservableProperty]
    private bool icsCalendarEnabled;

    [ObservableProperty]
    private string icsCalendarUrl = "";

    // Editor / Wiki フォントサイズ
    [ObservableProperty]
    private int editorFontSize = 14;

    [ObservableProperty]
    private int markdownRenderFontSize = 13;

    // Editor / Wiki 文字色 (RGB 各チャンネル 0-255)
    [ObservableProperty] private int editorColorR = 201;
    [ObservableProperty] private int editorColorG = 209;
    [ObservableProperty] private int editorColorB = 217;

    [ObservableProperty] private int markdownColorR = 201;
    [ObservableProperty] private int markdownColorG = 209;
    [ObservableProperty] private int markdownColorB = 217;

    // RGB から派生する hex 文字列 (保存・メッセージ送信用)
    public string EditorTextColor => $"#{EditorColorR:X2}{EditorColorG:X2}{EditorColorB:X2}";
    public string MarkdownRenderTextColor => $"#{MarkdownColorR:X2}{MarkdownColorG:X2}{MarkdownColorB:X2}";

    // About / Updates
    public string AppVersion
    {
        get
        {
            var version = _updateService.Enabled
                ? _updateService.CurrentVersion
                : System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
            return version.Length > 0 && char.IsDigit(version[0]) ? "v" + version : version;
        }
    }

    public System.Windows.Media.Imaging.BitmapSource? AppIcon => _trayService.DiamondBitmapSource;

    // ホットキー表示更新コールバック (TrayService.UpdateHotkeyDisplay を呼ぶ)
    public Action<string>? OnHotkeyDisplayChanged;

    // 更新適用のための再起動リクエスト (MainWindow.RequestRestartForUpdate を呼ぶ)
    public Func<string?>? OnRequestRestartForUpdate { get; set; }

    [ObservableProperty]
    private string updateChannel = "off";

    [ObservableProperty]
    private bool updateAutoDownload = true;

    [ObservableProperty]
    private bool updateApplyOnExit;

    public bool UpdatesEnabled => _updateService.Enabled;
    public bool CanChangeUpdateChannel => _updateService.Enabled && !_updateService.IsChecking;
    public bool CanToggleAutoDownload => CanChangeUpdateChannel && UpdateChannel != "off";
    public bool CanToggleApplyOnExit => CanToggleAutoDownload && UpdateAutoDownload;
    public bool CanCheckForUpdates => _updateService.Enabled && !_updateService.IsChecking;
    public bool CanOpenReleaseNotes => _updateService.AvailableUpdate != null;
    public bool CanRestartToUpdate => _updateService.AvailableUpdate != null && !_updateService.IsChecking;
    public string UpdateRestartButtonText => _updateService.DownloadedPackagePath == null
        ? Loc.Get("Str_Update_DownloadAndRestart")
        : Loc.Get("Str_Update_RestartToUpdate");
    public string UpdateStatusText => _updateService.StatusText;
    public bool IsUpdateProgressVisible => _updateService.DownloadPercent != null;
    public int UpdateDownloadPercent => _updateService.DownloadPercent ?? 0;

    public SettingsViewModel(
        ConfigService configService,
        HotkeyService hotkeyService,
        TrayService trayService,
        LlmClientService llmClientService,
        AgentCompatibilityService agentCompatibilityService,
        OutlookCalendarService outlookCalendarService,
        IcsCalendarService icsCalendarService,
        LocalizationService localizationService,
        UpdateService updateService)
    {
        _configService = configService;
        _hotkeyService = hotkeyService;
        _trayService = trayService;
        _llmClientService = llmClientService;
        _agentCompatibilityService = agentCompatibilityService;
        _outlookCalendarService = outlookCalendarService;
        _icsCalendarService = icsCalendarService;
        _localizationService = localizationService;
        _updateService = updateService;

        _syncingUpdateState = true;
        try
        {
            updateChannel = _updateService.Channel;
            updateAutoDownload = _updateService.AutoDownload;
            updateApplyOnExit = _updateService.ApplyOnExit;
        }
        finally
        {
            _syncingUpdateState = false;
        }

        _updateService.StateChanged += () =>
            Application.Current?.Dispatcher.BeginInvoke(new Action(RefreshUpdateState));

        Shortcuts =
        [
            new(Loc.Get("Str_Settings_ShortcutShowName"), Loc.Get("Str_Settings_ShortcutShowDesc"), hotkeyService.ReRegister, () => hotkeyService.HotkeyRegistered,
                s => s.Hotkey ?? new HotkeyConfig(), (s, c) => s.Hotkey = c),
            new(Loc.Get("Str_Settings_ShortcutCaptureName"), Loc.Get("Str_Settings_ShortcutCaptureDesc"), hotkeyService.ReRegisterCapture, () => hotkeyService.CaptureHotkeyRegistered,
                s => s.CaptureHotkey ?? new HotkeyConfig { Modifiers = "Ctrl+Shift", Key = "C" }, (s, c) => s.CaptureHotkey = c),
            new(Loc.Get("Str_Settings_ShortcutPaletteName"), Loc.Get("Str_Settings_ShortcutPaletteDesc"), hotkeyService.ReRegisterCommandPalette, () => hotkeyService.CommandPaletteHotkeyRegistered,
                s => s.CommandPaletteHotkey ?? new HotkeyConfig { Modifiers = "Ctrl+Shift", Key = "K" }, (s, c) => s.CommandPaletteHotkey = c),
        ];
        foreach (var shortcut in Shortcuts)
            shortcut.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ShortcutSetting.Combo) && !_loading) CheckShortcut(shortcut, _configService.LoadSettings());
            };

        // Dashboard で間隔を変えたら、こちらの表示も合わせる (古い値で上書き保存しないため)
        WeakReferenceMessenger.Default.Register<AutoRefreshChangedMessage>(this,
            (_, msg) => AutoRefreshMinutes = msg.Minutes);
        // 言語切り替え時に C# 側のキャッシュ文字列を更新する
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this,
            (_, _) => RefreshLocalizedTexts());
    }

    /// <summary>ディスクから設定を読み込む。ページ表示時に呼ぶ。</summary>
    public void Load()
    {
        _loading = true;
        try
        {
            var settings = _configService.LoadSettings();
            Language = LocalizationService.NormalizeLanguage(settings.Language);
            TodayQueueLimit = settings.DashboardTodayQueueLimit;
            AutoRefreshMinutes = settings.DashboardAutoRefreshMinutes;
            LocalProjectsRoot = settings.LocalProjectsRoot;
            CloudSyncRoot = settings.CloudSyncRoot;
            ObsidianVaultRoot = settings.ObsidianVaultRoot;
            UpdateWorkspacePathsWarning();

            foreach (var shortcut in Shortcuts)
            {
                shortcut.Combo = ShortcutSetting.Join(shortcut.Read(settings));
                if (_hotkeyService.IsAttached && !shortcut.IsRegistered())
                    shortcut.SetLocalizedNote(() => Loc.Format("Str_Settings_ShortcutUnavailableFormat", shortcut.Combo), isError: true);
            }

            StartupEnabled = File.Exists(GetStartupShortcutPath());

            var asana = _configService.LoadAsanaGlobalConfig();
            AsanaToken = asana.AsanaToken;
            AsanaWorkspaceGid = asana.WorkspaceGid;
            AsanaUserGid = asana.UserGid;
            AsanaPersonalProjectGids = string.Join("\n", asana.PersonalProjectGids);
            AsanaGlobalStatus = "";

            // LLM
            LlmProvider    = settings.LlmProvider;
            LlmApiKey      = settings.LlmApiKey;
            LlmModel       = settings.LlmModel;
            LlmEndpoint    = settings.LlmEndpoint;
            LlmApiVersion  = settings.LlmApiVersion;
            LlmParametersText = string.Join("\n",
                settings.LlmParameters.Select(kv => $"{kv.Key} = {kv.Value}"));
            LlmUserProfile     = settings.LlmUserProfile;
            LlmLanguage        = string.IsNullOrWhiteSpace(settings.LlmLanguage) ? "English" : settings.LlmLanguage;
            LlmIsAzure         = settings.LlmProvider.Equals("azure_openai", StringComparison.OrdinalIgnoreCase);
            IsCliProvider      = LlmClientService.IsCliProvider(settings.LlmProvider);
            LlmStatus          = "";
            AiEnabled          = settings.AiEnabled;
            AiToggleCanEnable  = settings.AiEnabled; // 既にオンなら再テスト不要
            FocusAutoUpdateBadgeEnabled = settings.FocusAutoUpdateBadgeEnabled;
            FocusSignalLookbackDays     = settings.FocusSignalLookbackDays;
            ProposalInboxEnabled        = settings.ProposalInboxEnabled;
            ProposalScanIntervalHours   = settings.ProposalScanIntervalHours;
            ProposalMaxPerDay           = settings.ProposalMaxPerDay;
            ProposalBalloonEnabled      = settings.ProposalBalloonEnabled;
            AgentCompatibilityStatus = GetAgentCompatibilityStatus(settings);
            SilenceAlertEnabled    = settings.SilenceAlertEnabled;
            CaptureTaskLogEnabled  = settings.CaptureTaskLogEnabled;
            OutlookCalendarEnabled = settings.OutlookCalendarEnabled;
            OutlookAvailable       = _outlookCalendarService.IsOutlookAvailable();
            IcsCalendarEnabled     = settings.IcsCalendarEnabled;
            IcsCalendarUrl         = settings.IcsCalendarUrl;
            EditorFontSize         = settings.EditorFontSize;
            MarkdownRenderFontSize = settings.MarkdownRenderFontSize;
            if (TryParseHex(settings.EditorTextColor, out var er, out var eg, out var eb))
                { EditorColorR = er; EditorColorG = eg; EditorColorB = eb; }
            if (TryParseHex(settings.MarkdownRenderTextColor, out var mr, out var mg, out var mb))
                { MarkdownColorR = mr; MarkdownColorG = mg; MarkdownColorB = mb; }
        }
        finally
        {
            _loading = false;
        }
    }

    public Task EnsureInitializedAsync()
        => _initialization.EnsureAsync(() =>
        {
            Load();
            return Task.CompletedTask;
        });

    partial void OnStartupEnabledChanged(bool value)
    {
        if (_loading) return;
        var shortcutPath = GetStartupShortcutPath();
        if (value) CreateStartupShortcut(shortcutPath);
        else RemoveStartupShortcut(shortcutPath);
    }

    public void SetHotkeyRecorder(Func<string, bool>? recorder) => _hotkeyService.Recorder = recorder;

    /// <summary>ほかの2つの、今使っているショートカットと重ならないかを見る。</summary>
    private bool CheckShortcut(ShortcutSetting shortcut, AppSettings settings)
    {
        var same = Shortcuts.FirstOrDefault(other => other != shortcut
            && string.Equals(ShortcutSetting.Join(other.Read(settings)), shortcut.Combo, StringComparison.OrdinalIgnoreCase));
        if (same == null) shortcut.SetNote("", isError: false);
        else shortcut.SetLocalizedNote(() => Loc.Format("Str_Settings_ShortcutConflictFormat", same.Name), isError: true);
        return same == null;
    }

    [RelayCommand]
    public void ApplyShortcut(ShortcutSetting shortcut)
    {
        var config = ShortcutSetting.Split(shortcut.Combo);
        if (config.Key.Length == 0) return;

        var settings = _configService.LoadSettings();
        if (!CheckShortcut(shortcut, settings)) return;

        var before = shortcut.Read(settings);
        shortcut.Register(config.Modifiers, config.Key);
        if (_hotkeyService.IsAttached && !shortcut.IsRegistered())
        {
            // 使えないキーは保存せず、今までのキーに戻す
            shortcut.Register(before.Modifiers, before.Key);
            shortcut.SetLocalizedNote(() =>
            {
                var stillWorks = shortcut.IsRegistered()
                    ? Loc.Format("Str_Settings_ShortcutStillWorksFormat", ShortcutSetting.Join(before))
                    : "";
                return Loc.Format("Str_Settings_ShortcutInUseFormat", shortcut.Combo, stillWorks);
            }, isError: true);
            return;
        }

        shortcut.Write(settings, config);
        _configService.SaveSettings(settings);
        if (shortcut == Shortcuts[0]) OnHotkeyDisplayChanged?.Invoke(_hotkeyService.HotkeyDisplayText);
        shortcut.SetLocalizedNote(() => Loc.Get("Str_Settings_ShortcutApplied"), isError: false);
    }

    [ObservableProperty]
    private string saveStatus = "";

    [RelayCommand]
    public void Save()
    {
        var settings = _configService.LoadSettings();
        settings.DashboardTodayQueueLimit = TodayQueueLimit;
        settings.DashboardAutoRefreshMinutes = AutoRefreshMinutes;
        settings.LocalProjectsRoot = LocalProjectsRoot.Trim();
        settings.CloudSyncRoot = CloudSyncRoot.Trim();
        settings.ObsidianVaultRoot = ObsidianVaultRoot.Trim();
        // LLM 設定も同時に保存 (どちらの Save ボタンを押してもすべて反映される)
        var llmConnectionChanged = IsLlmConnectionChanged(settings);
        settings.LlmProvider    = LlmProvider.Trim();
        settings.LlmApiKey      = LlmApiKey.Trim();
        settings.LlmModel       = LlmModel.Trim();
        settings.LlmEndpoint    = LlmEndpoint.Trim();
        settings.LlmApiVersion  = LlmApiVersion.Trim();
        settings.LlmParameters  = ParseLlmParametersText(LlmParametersText);
        settings.LlmUserProfile = LlmUserProfile;
        settings.LlmLanguage    = LlmLanguage.Trim();
        settings.AiEnabled      = llmConnectionChanged ? false : AiEnabled;
        settings.FocusAutoUpdateBadgeEnabled = FocusAutoUpdateBadgeEnabled;
        settings.FocusSignalLookbackDays     = FocusSignalLookbackDays > 0 ? FocusSignalLookbackDays : 14;
        settings.ProposalInboxEnabled        = ProposalInboxEnabled;
        settings.ProposalScanIntervalHours   = ProposalScanIntervalHours > 0 ? ProposalScanIntervalHours : 4;
        settings.ProposalMaxPerDay           = ProposalMaxPerDay > 0 ? ProposalMaxPerDay : 3;
        settings.ProposalBalloonEnabled      = ProposalBalloonEnabled;
        var agentCompatibilityInvalidated = InvalidateAgentCompatibilityIfProviderChanged(settings);
        settings.SilenceAlertEnabled   = SilenceAlertEnabled;
        settings.CaptureTaskLogEnabled = CaptureTaskLogEnabled;
        settings.OutlookCalendarEnabled  = OutlookCalendarEnabled;
        settings.IcsCalendarEnabled      = IcsCalendarEnabled;
        settings.IcsCalendarUrl          = IcsCalendarUrl.Trim();
        settings.EditorFontSize          = EditorFontSize;
        settings.MarkdownRenderFontSize  = MarkdownRenderFontSize;
        settings.EditorTextColor         = EditorTextColor.Trim();
        settings.MarkdownRenderTextColor = MarkdownRenderTextColor.Trim();
        _configService.SaveSettings(settings);
        if (llmConnectionChanged)
            ResetAiVerification();
        if (agentCompatibilityInvalidated)
            WeakReferenceMessenger.Default.Send(new AgentCompatibilityChangedMessage(false));
        UpdateWorkspacePathsWarning();
        WeakReferenceMessenger.Default.Send(new AutoRefreshChangedMessage(AutoRefreshMinutes));
        WeakReferenceMessenger.Default.Send(new FontSizeChangedMessage(EditorFontSize, MarkdownRenderFontSize));
        WeakReferenceMessenger.Default.Send(new TextColorChangedMessage(EditorTextColor.Trim(), MarkdownRenderTextColor.Trim()));
        SaveStatus = Loc.Format("Str_Settings_StatusSavedFormat", DateTime.Now.ToString("HH:mm:ss"));
    }

    [RelayCommand]
    public void SaveLlm()
    {
        var settings = _configService.LoadSettings();
        var llmConnectionChanged = IsLlmConnectionChanged(settings);
        settings.LlmProvider    = LlmProvider.Trim();
        settings.LlmApiKey      = LlmApiKey.Trim();
        settings.LlmModel       = LlmModel.Trim();
        settings.LlmEndpoint    = LlmEndpoint.Trim();
        settings.LlmApiVersion  = LlmApiVersion.Trim();
        settings.LlmParameters  = ParseLlmParametersText(LlmParametersText);
        settings.LlmUserProfile = LlmUserProfile;
        settings.LlmLanguage    = LlmLanguage.Trim();
        settings.AiEnabled      = llmConnectionChanged ? false : AiEnabled;
        var agentCompatibilityInvalidated = InvalidateAgentCompatibilityIfProviderChanged(settings);
        _configService.SaveSettings(settings);
        if (llmConnectionChanged)
            ResetAiVerification();
        if (agentCompatibilityInvalidated)
            WeakReferenceMessenger.Default.Send(new AgentCompatibilityChangedMessage(false));
        LlmStatus = Loc.Format("Str_Settings_StatusSavedFormat", DateTime.Now.ToString("HH:mm:ss"));
    }

    private bool IsLlmConnectionChanged(AppSettings saved)
        => !string.Equals(saved.LlmProvider, LlmProvider.Trim(), StringComparison.OrdinalIgnoreCase)
           || !string.Equals(saved.LlmApiKey, LlmApiKey.Trim(), StringComparison.Ordinal)
           || !string.Equals(saved.LlmModel, LlmModel.Trim(), StringComparison.Ordinal)
           || !string.Equals(saved.LlmEndpoint, LlmEndpoint.Trim(), StringComparison.Ordinal)
           || !string.Equals(saved.LlmApiVersion, LlmApiVersion.Trim(), StringComparison.Ordinal);

    private void ResetAiVerification()
    {
        AiToggleCanEnable = false;
        AiEnabled = false;
    }

    private bool InvalidateAgentCompatibilityIfProviderChanged(AppSettings settings)
    {
        var current = $"{settings.LlmProvider}|{settings.LlmModel}";
        if (!string.Equals(settings.AgentCompatibilityCheckedFor, current, StringComparison.OrdinalIgnoreCase))
        {
            settings.AgentCompatibilityOk = false;
            settings.AgentCompatibilityCheckedFor = "";
            AgentCompatibilityStatus = Loc.Get("Str_Settings_AgentNotChecked");
            return true;
        }
        return false;
    }

    [RelayCommand]
    public async Task TestLlmConnectionAsync()
    {
        LlmStatus = Loc.Get("Str_Settings_StatusTesting");
        try
        {
            var reply = await _llmClientService.TestConnectionAsync(CancellationToken.None);
            LlmStatus = Loc.Format("Str_Settings_StatusOkFormat", reply.Trim(), DateTime.Now.ToString("HH:mm:ss"));
            AiToggleCanEnable = true;
        }
        catch (Exception ex)
        {
            LlmStatus = Loc.Format("Str_Settings_StatusErrorFormat", ex.Message);
            AiToggleCanEnable = false;
            AiEnabled = false;
        }
    }

    [RelayCommand]
    public async Task TestAgentCompatibilityAsync()
    {
        LlmStatus = Loc.Get("Str_Settings_StatusTestingAgent");
        try
        {
            var passed = await _agentCompatibilityService.TestAsync(CancellationToken.None);
            AgentCompatibilityStatus = passed ? Loc.Get("Str_Settings_AgentCompatible") : Loc.Get("Str_Settings_AgentNotCompatible");
            LlmStatus = passed ? Loc.Get("Str_Settings_StatusAgentPassed") : Loc.Get("Str_Settings_StatusAgentFailed");
        }
        catch (Exception ex)
        {
            AgentCompatibilityStatus = Loc.Get("Str_Settings_AgentCheckFailed");
            LlmStatus = Loc.Format("Str_Settings_StatusAgentErrorFormat", ex.Message);
        }
    }

    partial void OnAiEnabledChanged(bool value)
    {
        if (_loading) return;
        var settings = _configService.LoadSettings();
        settings.AiEnabled = value;
        _configService.SaveSettings(settings);
        WeakReferenceMessenger.Default.Send(new AiEnabledChangedMessage(value));
    }

    partial void OnSilenceAlertEnabledChanged(bool value)
    {
        if (_loading) return;
        var settings = _configService.LoadSettings();
        settings.SilenceAlertEnabled = value;
        _configService.SaveSettings(settings);
        WeakReferenceMessenger.Default.Send(new SilenceAlertEnabledChangedMessage(value));
    }

    partial void OnProposalInboxEnabledChanged(bool value)
    {
        if (_loading) return;
        var settings = _configService.LoadSettings();
        settings.ProposalInboxEnabled = value;
        _configService.SaveSettings(settings);
        WeakReferenceMessenger.Default.Send(new ProposalInboxSettingsChangedMessage());
    }

    partial void OnProposalBalloonEnabledChanged(bool value)
    {
        if (_loading) return;
        var settings = _configService.LoadSettings();
        settings.ProposalBalloonEnabled = value;
        _configService.SaveSettings(settings);
    }

    partial void OnProposalScanIntervalHoursChanged(int value)
    {
        if (_loading) return;
        var settings = _configService.LoadSettings();
        settings.ProposalScanIntervalHours = value > 0 ? value : 4;
        _configService.SaveSettings(settings);
        WeakReferenceMessenger.Default.Send(new ProposalInboxSettingsChangedMessage());
    }

    partial void OnProposalMaxPerDayChanged(int value)
    {
        if (_loading) return;
        var settings = _configService.LoadSettings();
        settings.ProposalMaxPerDay = value > 0 ? value : 3;
        _configService.SaveSettings(settings);
    }

    partial void OnIcsCalendarEnabledChanged(bool value)
    {
        if (_loading) return;
        var settings = _configService.LoadSettings();
        settings.IcsCalendarEnabled = value;
        settings.IcsCalendarUrl     = IcsCalendarUrl.Trim();
        _configService.SaveSettings(settings);
    }

    [ObservableProperty]
    private string icsStatus = "";

    [RelayCommand]
    private async Task TestIcsAsync()
    {
        var url = IcsCalendarUrl.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            IcsStatus = Loc.Get("Str_Settings_IcsEnterUrl");
            return;
        }
        // URL を保存してからテスト
        var settings = _configService.LoadSettings();
        settings.IcsCalendarUrl = url;
        _configService.SaveSettings(settings);

        IcsStatus = Loc.Get("Str_Settings_IcsFetching");
        try
        {
            var weekStart = ViewModels.WeeklyScheduleViewModel.GetMondayOf(DateTime.Today);
            var events = await _icsCalendarService.GetEventsForWeekAsync(url, weekStart);
            IcsStatus = events.Count > 0
                ? Loc.Format("Str_Settings_IcsOkEventsFormat", events.Count)
                : Loc.Get("Str_Settings_IcsOkNoEvents");
        }
        catch (Exception ex)
        {
            IcsStatus = Loc.Format("Str_Settings_StatusErrorFormat", ex.Message);
        }
    }

    partial void OnLlmProviderChanged(string value)
    {
        if (_loading) return;
        LlmIsAzure    = value.Equals("azure_openai", StringComparison.OrdinalIgnoreCase);
        IsCliProvider  = LlmClientService.IsCliProvider(value);
        ResetAiVerification();
    }

    partial void OnLlmApiKeyChanged(string value)
    {
        if (_loading) return;
        ResetAiVerification();
    }

    partial void OnLlmModelChanged(string value)
    {
        if (_loading) return;
        ResetAiVerification();
    }

    partial void OnLlmEndpointChanged(string value)
    {
        if (_loading) return;
        ResetAiVerification();
    }

    partial void OnLlmApiVersionChanged(string value)
    {
        if (_loading) return;
        ResetAiVerification();
    }

    [RelayCommand]
    public void SaveAsanaGlobal()
    {
        try
        {
            var gids = AsanaPersonalProjectGids
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToList();

            var config = new AsanaGlobalConfig
            {
                AsanaToken = AsanaToken.Trim(),
                WorkspaceGid = AsanaWorkspaceGid.Trim(),
                UserGid = AsanaUserGid.Trim(),
                PersonalProjectGids = gids,
            };

            _configService.SaveAsanaGlobalConfig(config);
            AsanaGlobalStatus = Loc.Format("Str_Settings_StatusSavedFormat", DateTime.Now.ToString("HH:mm:ss"));
        }
        catch (Exception ex)
        {
            AsanaGlobalStatus = Loc.Format("Str_Settings_StatusErrorFormat", ex.Message);
        }
    }

    private static string GetStartupShortcutPath()
    {
        var startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        return Path.Combine(startupFolder, "Curia.lnk");
    }

    private static void CreateStartupShortcut(string shortcutPath)
    {
        try
        {
            var exePath = Process.GetCurrentProcess().MainModule!.FileName;
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            var shell = (dynamic)Activator.CreateInstance(shellType)!;
            var shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = exePath;
            shortcut.WorkingDirectory = Path.GetDirectoryName(exePath) ?? "";
            shortcut.Save();
        }
        catch { }
    }

    private static void RemoveStartupShortcut(string shortcutPath)
    {
        try { File.Delete(shortcutPath); }
        catch { }
    }

    partial void OnLocalProjectsRootChanged(string value)
    {
        if (_loading) return;
        UpdateWorkspacePathsWarning();
    }

    partial void OnCloudSyncRootChanged(string value)
    {
        if (_loading) return;
        UpdateWorkspacePathsWarning();
    }

    partial void OnObsidianVaultRootChanged(string value)
    {
        if (_loading) return;
        UpdateWorkspacePathsWarning();
    }

    partial void OnEditorColorRChanged(int value) => OnPropertyChanged(nameof(EditorTextColor));
    partial void OnEditorColorGChanged(int value) => OnPropertyChanged(nameof(EditorTextColor));
    partial void OnEditorColorBChanged(int value) => OnPropertyChanged(nameof(EditorTextColor));
    partial void OnMarkdownColorRChanged(int value) => OnPropertyChanged(nameof(MarkdownRenderTextColor));
    partial void OnMarkdownColorGChanged(int value) => OnPropertyChanged(nameof(MarkdownRenderTextColor));
    partial void OnMarkdownColorBChanged(int value) => OnPropertyChanged(nameof(MarkdownRenderTextColor));

    private const int DefaultColorR = 201;
    private const int DefaultColorG = 209;
    private const int DefaultColorB = 217;

    [RelayCommand]
    void AdjustEditorColor(string param)
    {
        var delta = param == "+" ? 5 : -5;
        EditorColorR = Math.Clamp(EditorColorR + delta, 0, 255);
        EditorColorG = Math.Clamp(EditorColorG + delta, 0, 255);
        EditorColorB = Math.Clamp(EditorColorB + delta, 0, 255);
    }

    [RelayCommand]
    void ResetEditorColor()
    {
        EditorColorR = DefaultColorR;
        EditorColorG = DefaultColorG;
        EditorColorB = DefaultColorB;
    }

    [RelayCommand]
    void AdjustMarkdownColor(string param)
    {
        var delta = param == "+" ? 5 : -5;
        MarkdownColorR = Math.Clamp(MarkdownColorR + delta, 0, 255);
        MarkdownColorG = Math.Clamp(MarkdownColorG + delta, 0, 255);
        MarkdownColorB = Math.Clamp(MarkdownColorB + delta, 0, 255);
    }

    [RelayCommand]
    void ResetMarkdownColor()
    {
        MarkdownColorR = DefaultColorR;
        MarkdownColorG = DefaultColorG;
        MarkdownColorB = DefaultColorB;
    }

    private static bool TryParseHex(string? hex, out int r, out int g, out int b)
    {
        r = g = b = 0;
        var s = hex?.TrimStart('#');
        if (s?.Length != 6) return false;
        try
        {
            r = Convert.ToInt32(s[0..2], 16);
            g = Convert.ToInt32(s[2..4], 16);
            b = Convert.ToInt32(s[4..6], 16);
            return true;
        }
        catch { return false; }
    }

    private static Dictionary<string, string> ParseLlmParametersText(string text)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = line.IndexOf('=');
            if (idx <= 0) continue;
            var key = line[..idx].Trim();
            var val = line[(idx + 1)..].Trim();
            if (key.Length > 0)
                dict[key] = val;
        }
        return dict;
    }

    private void UpdateWorkspacePathsWarning()
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(LocalProjectsRoot)) missing.Add(Loc.Get("Str_Settings_LocalProjectsRoot"));
        if (string.IsNullOrWhiteSpace(CloudSyncRoot)) missing.Add(Loc.Get("Str_Settings_CloudSyncRoot"));
        if (string.IsNullOrWhiteSpace(ObsidianVaultRoot)) missing.Add(Loc.Get("Str_Settings_ObsidianVaultRoot"));

        WorkspacePathsWarning = missing.Count == 0
            ? ""
            : Loc.Format("Str_Settings_MissingPathsFormat", string.Join(", ", missing));
    }

    private static string GetAgentCompatibilityStatus(AppSettings settings)
        => settings.AgentCompatibilityCheckedFor == $"{settings.LlmProvider}|{settings.LlmModel}"
            ? (settings.AgentCompatibilityOk ? Loc.Get("Str_Settings_AgentCompatible") : Loc.Get("Str_Settings_AgentNotCompatible"))
            : Loc.Get("Str_Settings_AgentNotChecked");

    public string AgentCompatibilityDisplay
        => Loc.Format("Str_Settings_AgentTestFormat", AgentCompatibilityStatus);

    partial void OnAgentCompatibilityStatusChanged(string value)
        => OnPropertyChanged(nameof(AgentCompatibilityDisplay));

    partial void OnLanguageChanged(string value)
    {
        if (_loading) return;
        var normalized = LocalizationService.NormalizeLanguage(value);
        if (!string.Equals(normalized, value, StringComparison.Ordinal))
        {
            Language = normalized;
            return;
        }
        var settings = _configService.LoadSettings();
        if (!string.Equals(settings.Language, normalized, StringComparison.Ordinal))
        {
            settings.Language = normalized;
            _configService.SaveSettings(settings);
        }
        _localizationService.ApplyLanguage(normalized);
    }

    partial void OnUpdateChannelChanged(string value)
    {
        if (_loading || _syncingUpdateState) return;
        _updateService.SaveUpdateSettings(value, UpdateAutoDownload, UpdateApplyOnExit);
    }

    partial void OnUpdateAutoDownloadChanged(bool value)
    {
        if (_loading || _syncingUpdateState) return;
        _updateService.SaveUpdateSettings(UpdateChannel, value, UpdateApplyOnExit);
    }

    partial void OnUpdateApplyOnExitChanged(bool value)
    {
        if (_loading || _syncingUpdateState) return;
        _updateService.SaveUpdateSettings(UpdateChannel, UpdateAutoDownload, value);
    }

    private void RefreshUpdateState()
    {
        _syncingUpdateState = true;
        try
        {
            UpdateChannel = _updateService.Channel;
            UpdateAutoDownload = _updateService.AutoDownload;
            UpdateApplyOnExit = _updateService.ApplyOnExit;
        }
        finally
        {
            _syncingUpdateState = false;
        }

        OnPropertyChanged(nameof(AppVersion));
        OnPropertyChanged(nameof(UpdatesEnabled));
        OnPropertyChanged(nameof(CanChangeUpdateChannel));
        OnPropertyChanged(nameof(CanToggleAutoDownload));
        OnPropertyChanged(nameof(CanToggleApplyOnExit));
        OnPropertyChanged(nameof(CanCheckForUpdates));
        OnPropertyChanged(nameof(CanOpenReleaseNotes));
        OnPropertyChanged(nameof(CanRestartToUpdate));
        OnPropertyChanged(nameof(UpdateRestartButtonText));
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(IsUpdateProgressVisible));
        OnPropertyChanged(nameof(UpdateDownloadPercent));
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
        => await _updateService.CheckForUpdatesAsync(manual: true);

    [RelayCommand]
    private void OpenReleaseNotes()
    {
        var url = _updateService.AvailableUpdate?.ReleaseNotesUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    }

    [RelayCommand]
    private async Task DownloadAndRestartAsync()
    {
        if (_updateService.DownloadedPackagePath == null)
            await _updateService.CheckForUpdatesAsync(manual: true, downloadCurrent: true);
        if (_updateService.DownloadedPackagePath == null) return;

        var error = OnRequestRestartForUpdate?.Invoke();
        if (!string.IsNullOrEmpty(error))
            MessageBox.Show(error, "Curia", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void RefreshLocalizedTexts()
    {
        if (Shortcuts.Count >= 3)
        {
            Shortcuts[0].RefreshLocalizedText(Loc.Get("Str_Settings_ShortcutShowName"), Loc.Get("Str_Settings_ShortcutShowDesc"));
            Shortcuts[1].RefreshLocalizedText(Loc.Get("Str_Settings_ShortcutCaptureName"), Loc.Get("Str_Settings_ShortcutCaptureDesc"));
            Shortcuts[2].RefreshLocalizedText(Loc.Get("Str_Settings_ShortcutPaletteName"), Loc.Get("Str_Settings_ShortcutPaletteDesc"));
        }
        foreach (var shortcut in Shortcuts)
            shortcut.RefreshLocalizedNote();

        UpdateWorkspacePathsWarning();
        AgentCompatibilityStatus = GetAgentCompatibilityStatus(_configService.LoadSettings());
        OnPropertyChanged(nameof(AgentCompatibilityDisplay));
        RefreshUpdateState();
    }
}
