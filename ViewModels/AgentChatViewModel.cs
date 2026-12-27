using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Curia.Models;
using Curia.Helpers;
using Curia.Services;
using Curia.Services.Agent;
using Curia.Views.Controls;

namespace Curia.ViewModels;

public partial class AgentChatViewModel : ObservableObject
{
    private readonly AgentOrchestratorService _orchestrator;
    private readonly ConfigService _config;
    private readonly AgentToolRegistry _toolRegistry;
    private readonly AgentChatHistoryService _historyService;
    private CancellationTokenSource? _runCts;
    private TaskCompletionSource<bool>? _approvalTcs;
    private readonly HashSet<string> _autoApprovedTools = new(StringComparer.OrdinalIgnoreCase);
    private readonly AsyncInitializationGate _initialization = new();

    public ObservableCollection<AgentChatMessage> Messages { get; } = [];
    public ObservableCollection<AgentChatSessionSummary> Sessions { get; } = [];
    public ObservableCollection<AgentToolDescriptor> Tools { get; } = [];

    [ObservableProperty] private string inputText = "";
    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private bool isAiEnabled;
    [ObservableProperty] private string statusMessage = "";
    [ObservableProperty] private bool isToolsPanelVisible;
    [ObservableProperty] private bool isHistoryPanelVisible;
    [ObservableProperty] private AgentChatSessionSummary? selectedSession;
    [ObservableProperty] private AgentChatMessage? pendingApproval;

    public bool CanUseAgent
    {
        get
        {
            var settings = _config.LoadSettings();
            return IsAiEnabled && settings.AgentCompatibilityOk
                && settings.AgentCompatibilityCheckedFor == $"{settings.LlmProvider}|{settings.LlmModel}";
        }
    }

    public int ToolCount => Tools.Count;
    public string ToolsHeader => Loc.Format("Str_AgentChat_ToolsCountFormat", ToolCount);

    private string? _statusKey;
    private object[] _statusArgs = [];

    private void SetStatus(string key, params object[] args)
    {
        _statusKey = key.Length == 0 ? null : key;
        _statusArgs = args;
        StatusMessage = _statusKey == null ? "" : Loc.Format(_statusKey, args);
    }

    public AgentChatViewModel(AgentOrchestratorService orchestrator, ConfigService config, AgentToolRegistry toolRegistry,
        AgentChatHistoryService historyService)
    {
        _orchestrator = orchestrator;
        _config = config;
        _toolRegistry = toolRegistry;
        _historyService = historyService;
        Messages.CollectionChanged += (_, e) =>
        {
            foreach (var added in e.NewItems?.OfType<AgentChatMessage>() ?? []) MergeToolResult(added);
            OnPropertyChanged(nameof(IsEmptyChat));
        };
        RefreshTools();
        IsAiEnabled = config.LoadSettings().AiEnabled;
        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(this, (_, _) =>
        {
            OnPropertyChanged(nameof(ToolsHeader));
            if (_statusKey != null) StatusMessage = Loc.Format(_statusKey, _statusArgs);
        });
        WeakReferenceMessenger.Default.Register<AiEnabledChangedMessage>(this,
            (_, message) =>
            {
                IsAiEnabled = message.Enabled;
                if (!message.Enabled)
                {
                    ResolvePendingApproval(false);
                    _runCts?.Cancel();
                }
            });
        WeakReferenceMessenger.Default.Register<AgentCompatibilityChangedMessage>(this,
            (_, _) => RefreshAvailability());
    }

    partial void OnIsAiEnabledChanged(bool value) => OnCanUseAgentChanged();

    private void OnCanUseAgentChanged()
    {
        OnPropertyChanged(nameof(CanUseAgent));
        OnPropertyChanged(nameof(IsEmptyChat));
    }

    public bool IsEmptyChat => Messages.Count == 0 && CanUseAgent;

    /// <summary>結果を、同じ道具のまだ結果のない呼び出しの行にまとめる。</summary>
    private void MergeToolResult(AgentChatMessage result)
    {
        if (!result.IsToolResult) return;
        var call = Messages.LastOrDefault(m => m.IsToolCall && m.ToolResult == null && m.ToolCall?.Tool == result.ToolCall?.Tool);
        if (call == null) return;
        call.ToolResult = result;
        result.IsMergedResult = true;
    }

    /// <summary>タスクの番号に当たる題名を、この会話で読んだ一覧から探す。なければ null。</summary>
    private string? FindTaskTitle(AgentToolCall call)
    {
        var id = call.Arguments["task_id"]?.ToString();
        if (string.IsNullOrWhiteSpace(id)) return null;
        var row = new Regex(@"\{[^{}]*""task_?id""\s*:\s*""" + Regex.Escape(id) + @"""[^{}]*\}", RegexOptions.IgnoreCase);
        foreach (var message in Messages.Where(m => m.IsToolResult).Reverse())
        {
            if (row.Match(message.ToolResultContent) is not { Success: true } match) continue;
            try
            {
                return JsonNode.Parse(match.Value)?.AsObject()
                    .FirstOrDefault(p => p.Key.Equals("title", StringComparison.OrdinalIgnoreCase)).Value?.ToString();
            }
            catch (JsonException) { }
        }
        return null;
    }

    public void RefreshAvailability()
    {
        IsAiEnabled = _config.LoadSettings().AiEnabled;
        OnCanUseAgentChanged();
    }

    public void RefreshTools()
    {
        Tools.Clear();
        foreach (var tool in _toolRegistry.GetDescriptors()) Tools.Add(tool);
        OnPropertyChanged(nameof(ToolCount));
        OnPropertyChanged(nameof(ToolsHeader));
    }

    public async Task InitializeAsync()
    {
        await EnsureInitializedAsync();
    }

    public Task EnsureInitializedAsync() => _initialization.EnsureAsync(InitializeCoreAsync);

    private async Task InitializeCoreAsync()
    {
        RefreshAvailability();
        var messages = await _historyService.LoadLatestSessionAsync();
        foreach (var message in messages) Messages.Add(message);
        if (messages.Count > 0) SetStatus("Str_AgentChat_StatusRestoredLatest");
        await RefreshSessionsAsync();
    }

    [RelayCommand]
    private async Task SendAsync()
        => await SubmitAsync(InputText);

    public async Task SubmitAsync(string text)
    {
        await InitializeAsync();
        RefreshAvailability();
        var input = text.Trim();
        if (input.Length == 0 || IsRunning) return;
        if (!CanUseAgent)
        {
            SetStatus("Str_AgentChat_StatusEnableAi");
            return;
        }

        var userMessage = new AgentChatMessage { Kind = AgentMessageKind.User, Text = input, Timestamp = DateTime.Now };
        Messages.Add(userMessage);
        await SaveHistoryAsync();
        InputText = "";
        IsRunning = true;
        SetStatus("Str_AgentChat_StatusWorking");
        _runCts = new CancellationTokenSource();
        try
        {
            var answer = await _orchestrator.RunTurnAsync(Messages.Take(Messages.Count - 1).ToList(), input,
                RequestApprovalAsync, AddProgressMessage, _runCts.Token);
            Messages.Add(answer);
            SetStatus("");
        }
        catch (OperationCanceledException)
        {
            Messages.Add(new AgentChatMessage { Kind = AgentMessageKind.Error, Text = Loc.Get("Str_AgentChat_Cancelled"), Timestamp = DateTime.Now });
            SetStatus("Str_AgentChat_Cancelled");
        }
        catch (Exception ex)
        {
            Messages.Add(new AgentChatMessage { Kind = AgentMessageKind.Error, Text = ex.Message, Timestamp = DateTime.Now });
            SetStatus("Str_AgentChat_Error");
        }
        finally
        {
            ResolvePendingApproval(false);
            _runCts?.Dispose();
            _runCts = null;
            IsRunning = false;
            await SaveHistoryAsync();
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        ResolvePendingApproval(false);
        _runCts?.Cancel();
    }

    [RelayCommand]
    private void NewSession()
    {
        if (IsRunning) return;
        Messages.Clear();
        _autoApprovedTools.Clear();
        PendingApproval = null;
        _historyService.StartNewSession();
        SetStatus("");
        SelectedSession = null;
    }

    [RelayCommand]
    private void ToggleToolsPanel()
    {
        if (!IsToolsPanelVisible) RefreshTools();
        IsToolsPanelVisible = !IsToolsPanelVisible;
        if (IsToolsPanelVisible) IsHistoryPanelVisible = false;
    }

    [RelayCommand]
    private async Task ToggleHistoryPanelAsync()
    {
        IsHistoryPanelVisible = !IsHistoryPanelVisible;
        if (!IsHistoryPanelVisible) return;
        IsToolsPanelVisible = false;
        await RefreshSessionsAsync();
    }

    [RelayCommand]
    private async Task LoadSessionAsync(AgentChatSessionSummary? session)
    {
        if (session == null || IsRunning) return;
        var messages = await _historyService.LoadSessionAsync(session.Path);
        Messages.Clear();
        foreach (var message in messages) Messages.Add(message);
        _autoApprovedTools.Clear();
        SelectedSession = session;
        IsHistoryPanelVisible = false;
        SetStatus("Str_AgentChat_StatusRestoredFromFormat", session.UpdatedLabel);
    }

    [RelayCommand]
    private async Task DeleteSessionAsync(AgentChatSessionSummary? session)
    {
        if (session == null || IsRunning) return;
        if (!AppDialog.Confirm(AppDialog.FindOwner(), Loc.Get("Str_AgentChat_DeleteConfirmTitle"),
                Loc.Format("Str_AgentChat_DeleteConfirmMessageFormat", session.Title),
                Loc.Get("Str_AgentChat_DeleteChatAction"), isDelete: true)) return;
        await _historyService.DeleteSessionAsync(session.Path);
        // 一覧は開くたびに作り直されるので、同じ会話かどうかはファイルで見る
        if (string.Equals(SelectedSession?.Path, session.Path, StringComparison.OrdinalIgnoreCase))
        {
            Messages.Clear();
            _autoApprovedTools.Clear();
            PendingApproval = null;
            _historyService.StartNewSession();
            SelectedSession = null;
            SetStatus("Str_AgentChat_StatusDeleted");
        }
        await RefreshSessionsAsync();
    }

    [RelayCommand]
    private async Task RunMorningPreparationAsync()
        => await SubmitAsync("Prepare my morning briefing. Check today's schedule and my today task queue. Summarize priorities and any conflicts.");

    private async Task RefreshSessionsAsync()
    {
        var sessions = await _historyService.ListSessionsAsync();
        Sessions.Clear();
        foreach (var session in sessions) Sessions.Add(session);
    }

    private void AddProgressMessage(AgentChatMessage message)
    {
        if (Application.Current.Dispatcher.CheckAccess())
        {
            Messages.Add(message);
        }
        else Application.Current.Dispatcher.Invoke(() =>
        {
            Messages.Add(message);
        });
    }

    [RelayCommand]
    private void Approve(AgentChatMessage? message) => ResolvePendingApproval(true, message);

    [RelayCommand]
    private void Reject(AgentChatMessage? message) => ResolvePendingApproval(false, message);

    private Task<bool> RequestApprovalAsync(AgentToolCall toolCall)
    {
        if (_autoApprovedTools.Contains(toolCall.Tool)) return Task.FromResult(true);
        return Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var message = new AgentChatMessage
            {
                Kind = AgentMessageKind.Approval,
                ToolCall = toolCall,
                TaskTitle = FindTaskTitle(toolCall),
                Text = Loc.Get("Str_AgentChat_ApprovalRequired"),
                Timestamp = DateTime.Now
            };
            _approvalTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            PendingApproval = message;
            Messages.Add(message);
            return _approvalTcs.Task;
        }).Task.Unwrap();
    }

    private void ResolvePendingApproval(bool approved, AgentChatMessage? message = null)
    {
        if (_approvalTcs == null || PendingApproval == null || (message != null && message != PendingApproval)) return;
        if (approved && PendingApproval.AutoApproveForSession && PendingApproval.ToolCall != null)
            _autoApprovedTools.Add(PendingApproval.ToolCall.Tool);
        PendingApproval.IsApprovalResolved = true;
        PendingApproval.Text = approved ? Loc.Get("Str_AgentChat_Approved") : Loc.Get("Str_AgentChat_Rejected");
        _approvalTcs.TrySetResult(approved);
        _approvalTcs = null;
        PendingApproval = null;
    }

    private async Task SaveHistoryAsync()
    {
        try { await _historyService.SaveAsync(Messages); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}