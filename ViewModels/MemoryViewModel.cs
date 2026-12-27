using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curia.Models;
using Curia.Services;

namespace Curia.ViewModels;

public partial class MemoryViewModel(ProjectDiscoveryService discovery, MemoryService service,
    MemoryCatalogService catalog, AgentHubService hub, ConfigService config, CaptureService capture) : ObservableObject
{
    [ObservableProperty] private List<ProjectInfo> projects = [];
    [ObservableProperty] private ProjectInfo? project;
    [ObservableProperty] private string[] streams = [];
    [ObservableProperty] private string stream = "(Project)";
    [ObservableProperty] private string query = "";
    [ObservableProperty] private string kind = "All";
    [ObservableProperty] private List<MemoryFile> files = [];
    [ObservableProperty] private MemoryFile? file;
    [ObservableProperty] private string status = "";
    [ObservableProperty] private string root = "";
    [ObservableProperty] private bool enabled;
    [ObservableProperty] private bool intake;
    [ObservableProperty] private bool shareTitles;
    [ObservableProperty] private bool shareHandoffs;
    [ObservableProperty] private bool tasks;
    [ObservableProperty] private bool mcpHandoffs;
    [ObservableProperty] private MemoryEntry? entry;
    [ObservableProperty] private string correction = "";
    [ObservableProperty] private MemorySnapshot? snapshot;
    [ObservableProperty] private bool ready;
    [ObservableProperty] private List<ProposalReceipt> proposals = [];
    [ObservableProperty] private ProposalReceipt? proposal;
    [RelayCommand]
    private async Task DecideAsync(string action)
    {
        var current = Project;
        var id = Id;
        if (current == null || Proposal == null) return;
        try
        {
            var outcome = await service.DecideAsync(current, id, Proposal, action == "Approve", capture);
            if (Project != current || Id != id) return;
            await ReloadAsync(false);
            if (Project == current && Id == id) Status = outcome;
        }
        catch (Exception ex) { if (Project == current && Id == id) Status = ex.Message; }
    }
    public string[] Kinds { get; } = ["All","Preview","Activity","Setup","Focus","Summary","Issues","Tasks","Index","Daily","Memory","Decision","History"];
    private List<MemoryFile> _all = [];
    private CancellationTokenSource? _read;
    private bool _switching;
    private int _generation;
    private string Id => Stream == "(Project)" ? "" : Stream;
    public Action<ProjectInfo,string>? OpenEditor;
    public Action<ProjectInfo>? OpenWiki;

    public async Task OpenAsync(ProjectInfo? target = null, string? ws = null)
    {
        var request = ++_generation;
        try
        {
            var all = await discovery.GetProjectInfoListAsync();
            if (request != _generation) return;
            var hidden = config.LoadHiddenProjects();
            var key = target?.Path ?? Project?.Path;
            _switching = true;
            Projects = all.Where(p => !hidden.Contains(p.HiddenKey)).ToList();
            Project = Projects.FirstOrDefault(p => p.Path == key) ?? (target == null ? Projects.FirstOrDefault() : null);
            _switching = false;
            SelectProject(ws);
        }
        catch (Exception ex) { if (request == _generation) Status = ex.Message; }
    }

    partial void OnProjectChanged(ProjectInfo? value) { if (!_switching) SelectProject(); }
    private void SelectProject(string? ws = null)
    {
        _switching = true;
        Streams = ["(Project)", .. Project?.Workstreams.Where(w => !w.IsClosed).Select(w => w.Id) ?? []];
        if (!string.IsNullOrEmpty(ws) && !Streams.Contains(ws))
        {
            Project = null;
            Streams = ["(Project)"];
        }
        Stream = Streams.Contains(ws) ? ws! : Streams[0];
        _switching = false;
        _ = ReloadAsync(true);
    }
    partial void OnStreamChanged(string value) { if (!_switching && value != null) _ = ReloadAsync(true); }
    partial void OnQueryChanged(string value) => Filter();
    partial void OnKindChanged(string value) => Filter();
    partial void OnEntryChanged(MemoryEntry? value) => Correction = value?.Text ?? "";

    private void Filter()
    {
        var current = File;
        Files = _all.Where(f => (Kind == "All" || f.Kind == Kind) &&
            (f.Name.Contains(Query, StringComparison.OrdinalIgnoreCase) || f.Body.Contains(Query, StringComparison.OrdinalIgnoreCase))).ToList();
        File = Files.FirstOrDefault(f => f.Label == current?.Label) ?? Files.FirstOrDefault();
    }

    [RelayCommand] private Task RefreshAsync() => ReloadAsync(false);
    [RelayCommand] private Task SaveAsync() => ReloadAsync(false, new(Root, Enabled, Intake, ShareTitles, ShareHandoffs, Tasks, Intake && McpHandoffs));
    [RelayCommand] private Task ReviewAsync(string action) => Entry == null ? Task.CompletedTask : ReloadAsync(false, action: action);
    [RelayCommand] private void Editor() { if (Project != null && File?.Editable != null) OpenEditor?.Invoke(Project, File.Editable); }
    [RelayCommand] private void Wiki() { if (Project != null) OpenWiki?.Invoke(Project); }
    [RelayCommand] private void Install()
    {
        if (Project == null || Snapshot == null || !Ready) return;
        try { Status = MemoryService.Install(Project, Id, Snapshot, hub); }
        catch (Exception ex) { Status = ex.Message; }
    }

    public void AutoRefresh()
    {
        if (Ready && Entry == null && Proposal == null && Snapshot?.Options.Enabled == true) _ = ReloadAsync(false, passive: true);
    }

    private async Task ReloadAsync(bool changed, MemoryOptions? save = null, string action = "", bool passive = false)
    {
        _read?.Cancel();
        var request = ++_generation;
        using var source = new CancellationTokenSource();
        _read = source;
        var ct = source.Token;
        var p = Project;
        var id = Id;
        var selected = Entry;
        var text = Correction;
        Ready = false;
        if (changed)
        {
            _all = []; Files = []; File = null; Entry = null; Snapshot = null; Proposals = []; Proposal = null;
            Query = ""; Kind = "All"; Root = "";
            Enabled = Intake = ShareTitles = ShareHandoffs = Tasks = McpHandoffs = false;
        }
        try
        {
            if (p == null) { Status = "No visible project."; return; }
            if (!passive) Status = "Reading memory…";
            var data = await Task.Run(() => service.Refresh(p, id, save, action == "" ? null : selected, action, text), ct);
            if (request != _generation) return;
            Snapshot = data;
            var pending = await Task.Run(() => MemoryService.Proposals(data), ct);
            if (request != _generation) return;
            Proposals = pending;
            if (!passive)
            {
                var o = data.Options;
                Root = o.Root; Enabled = o.Enabled; Intake = o.Intake; ShareTitles = o.ShareTitles;
                ShareHandoffs = o.ShareHandoffs; Tasks = o.Tasks; McpHandoffs = o.McpHandoffs;
            }
            var items = await Task.Run(() => catalog.ReadAsync(p, id, data, ct), ct);
            if (request != _generation) return;
            _all = items;
            Filter();
            Entry = null;
            Status = data.Status + (items.Count == 0 ? " · No memory files created yet." : "");
            Ready = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (request == _generation) Status = ex.Message; }
        finally { if (_read == source) _read = null; }
    }
}
