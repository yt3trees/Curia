using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Curia.Helpers;
using Curia.Models;

namespace Curia.Services;

public sealed record MemoryHighlight(ProjectInfo Project, string Stream, string Text, string Details, DateTimeOffset Time, bool Review)
{
    public string Scope { get; init; } = "";
    public string Body { get; init; } = "";
    public int Count { get; init; }
    public bool Failed { get; init; }
}

public sealed partial class MemoryService(ConfigService config, ProjectDiscoveryService discovery,
    CollaborationPaths paths, TaskCommandService commands, AsanaSyncService sync, AsanaTaskParser parser,
    TaskBriefService? taskBriefs = null, TaskClaimService? taskClaims = null) : IDisposable
{
    private readonly TaskBriefService _briefs = taskBriefs ?? new TaskBriefService();
    private readonly TaskClaimService _claims = taskClaims ?? new TaskClaimService();
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        MaxDepth = 10
    };
    // MCP の応答用。静的初期化の順序を保つため、Json と同じファイルで後に置く
    private static readonly JsonSerializerOptions ToolOutput = new(Json)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };
    private readonly object _gate = new();
    private int _active;
    private int _retryPoll;
    private FileSystemWatcher? _intakeWatcher;
    private System.Threading.Timer? _poll;
    public event Action? Refreshed;
    public IReadOnlyList<MemoryHighlight> Highlights { get; private set; } = [];
    public void Start()
    {
        commands.Changed += Wake;
        sync.Synced += Wake;
        _poll = new(_ => _ = PollAsync(), null, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    public void Wake()
    {
        lock (_gate) _poll?.Change(300, 30000);
    }

    // A notification is only a hint. The regular poll still validates scope, permissions
    // and content and catches incomplete writes, network drives and missed events.
    private void WatchIntake()
    {
        lock (_gate)
        {
            if (_poll == null || _intakeWatcher != null) return;
            try
            {
                var watcher = new FileSystemWatcher(Base, "*.json")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
                };
                _intakeWatcher = watcher;
                watcher.Created += IntakeChanged;
                watcher.Changed += IntakeChanged;
                watcher.Renamed += IntakeChanged;
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                _intakeWatcher?.Dispose();
                _intakeWatcher = null;
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
        }
    }

    private void IntakeChanged(object sender, FileSystemEventArgs e)
    {
        if (Path.GetFileName(Path.GetDirectoryName(e.FullPath)) is "intake" or "mcp-intake" or "claims" or "task-events")
            Wake();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _poll?.Dispose();
            _poll = null;
            _intakeWatcher?.Dispose();
            _intakeWatcher = null;
        }
        commands.Changed -= Wake;
        sync.Synced -= Wake;
    }

    private async Task PollAsync()
    {
        if (Interlocked.Exchange(ref _active, 1) != 0)
        {
            Interlocked.Exchange(ref _retryPoll, 1);
            return;
        }
        try
        {
            if (!Directory.Exists(Base)) return;
            WatchIntake();
            var projects = await discovery.GetProjectInfoListAsync();
            var highlights = new List<MemoryHighlight>();
            foreach (var p in projects)
            foreach (var id in p.Workstreams.Where(w => !w.IsClosed).Select(w => w.Id).Prepend(""))
            {
                try
                {
                    if (!File.Exists(Path.Combine(Folder(p, id), "options.json"))) continue;
                    var snapshot = Refresh(p, id);
                    if (!snapshot.Options.Enabled) continue;
                    var scope = p.DisplayName + (id == "" ? "" : " / " + id);
                    var last = snapshot.Entries.LastOrDefault(e => e.State is "Daily" or "Approved");
                    if (last != null)
                        highlights.Add(new(p, id, $"Resume · {scope} · {last.Text}", Describe(last), last.Received, false) { Scope = scope, Body = last.Correction == null && last.Note.Next is { } next ? Loc.Format("Str_Dashboard_MemoryNextFormat", next) : last.Text });
                    var count = snapshot.Entries.Count(e => e.State == "Review") +
                        Proposals(snapshot).Count(r => r.State is "Pending" or "Check outcome" or "Sync pending" or "Applying");
                    if (count > 0)
                        highlights.Add(new(p, id, $"Needs review · {scope} ({count})", snapshot.Status, DateTimeOffset.Now, true) { Scope = scope, Count = count });
                }
                catch (Exception ex)
                {
                    highlights.Add(new(p, id, $"Needs review · {p.DisplayName} {id} · Refresh failed", ex.Message, DateTimeOffset.Now, true)
                        { Scope = p.DisplayName + (id == "" ? "" : " / " + id), Failed = true });
                }
            }
            Highlights = highlights.OrderByDescending(h => h.Time).ToArray();
            Refreshed?.Invoke();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        finally
        {
            Volatile.Write(ref _active, 0);
            if (Interlocked.Exchange(ref _retryPoll, 0) != 0) Wake();
        }
    }

    private string Base => CollaborationPaths.Child(config.ConfigDir, "collaboration");
    public string Folder(ProjectInfo project, string ws) => CollaborationPaths.Child(Base,
        TaskRow.Hash(Path.GetFullPath(project.Path).ToUpperInvariant() + "|" + project.HiddenKey + "|" + ws)[..32]);

    internal static T Load<T>(string path, T fallback) => !File.Exists(path) ? fallback :
        JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Json) ?? throw new IOException("Empty data file.");
    internal static void Save(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }
    internal static void Store<T>(string path, T value) => Save(path, JsonSerializer.Serialize(value, Json));

    // Detect manual edits independently of any Markdown marker. An existing unknown file is never adopted.
    private static void Generate(string folder, string name, string content)
    {
        var path = CollaborationPaths.Child(folder, name);
        var stamp = CollaborationPaths.Child(folder, "versions/" + TaskRow.Hash(name));
        var old = File.Exists(path) ? File.ReadAllText(path) : null;
        if (old == content && File.Exists(stamp) && File.ReadAllText(stamp) == TaskRow.Hash(content)) return;
        if (old != null && (!File.Exists(stamp) || File.ReadAllText(stamp) != TaskRow.Hash(old)))
            throw new IOException("Manual edit detected. Review before regenerating " + name);
        if (old != null)
        {
            Save(CollaborationPaths.Child(folder, "history/" + TaskRow.Hash(name) + ".md"), old);
            TaskRow.Replace(path, old, content, "UTF8");
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, content);
            File.Move(temp, path, false);
        }
        Save(stamp, TaskRow.Hash(content));
    }

    private static readonly Regex Unsafe = new(
        @"(?i)(?:BEGIN [A-Z ]*PRIVATE KEY|(?:token|secret|password|api[_ -]?key)\s*[:=]|bearer\s+\S+|sk-[a-z0-9_-]{12,}|gh[pousr]_\w+|\S+@\S+\.\w+|[a-z]:[\\/]|https?://|[\r\n\0])");

    internal static bool ValidId(string? id) => id != null && Regex.IsMatch(id, @"\A[a-zA-Z0-9_-]{1,80}\z");
    private static bool Safe(string? value, int limit) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= limit && !value.Any(char.IsControl) && !Unsafe.IsMatch(value)
        // Mac の絶対パスも残さない
        && (OperatingSystem.IsWindows() || !UnixHomePath.IsMatch(value));
    internal static readonly Regex UnixHomePath = new(@"(?<![\w.])(?:~|/Users|/home|/Volumes|/private)/");

    private static string[] Check(MemoryEvent e, MemoryScope scope, string root)
        => Check(e, scope, [root]);

    private static string[] Check(MemoryEvent e, MemoryScope scope, IReadOnlyList<string> roots)
    {
        if (e.Schema != 1 || !ValidId(e.RequestId) || e.Kind is not ("handoff" or "hold") || e.Scope != scope ||
            e.Source is not ("claude_code" or "copilot" or "copilot_cli" or "copilot_chat" or "codex_cli" or "antigravity") ||
            e.Verification is not ("reported" or "verified" or "unverified") ||
            !Safe(e.Summary, 600) || e.Next != null && !Safe(e.Next, 400) ||
            e.Evidence is not { Length: <= 8 } ||
            e.Task != null && (e.Task.Source is not ("local" or "asana") || !ValidId(e.Task.Id)) ||
            e.FollowUp != null && (!ValidId(e.FollowUp) || e.ExpectedVersion is not > 0 || e.Supersedes != null) ||
            e.Supersedes != null && (!ValidId(e.Supersedes) || e.ExpectedVersion is not > 0) ||
            // A hold only names one record and says why. It carries no content of its own.
            e.Kind == "hold" && (e.FollowUp == null || e.Next != null || e.Task != null || e.Evidence.Length > 0))
            throw new InvalidDataException("Invalid or out-of-scope handoff.");
        return e.Evidence.Select(relative =>
        {
            if (!Safe(relative, 240) || relative.Split('/','\\').Any(x => x.StartsWith('.')))
                throw new InvalidDataException("Invalid evidence.");
            CollaborationPaths.NestedLinkException? linkError = null;
            foreach (var root in roots)
            {
                string candidate;
                try
                {
                    candidate = CollaborationPaths.Child(root, relative);
                }
                catch (CollaborationPaths.NestedLinkException ex)
                {
                    linkError ??= ex;
                    continue;
                }
                var file = new FileInfo(candidate);
                if (file.Exists) return $"{file.Length}/{file.LastWriteTimeUtc.Ticks}";
            }
            if (linkError != null)
                throw linkError;
            return "missing";
        }).ToArray();
    }

    private sealed class Ledger
    {
        public List<MemoryEntry> Entries { get; set; } = [];
        public Dictionary<string,string> Receipts { get; set; } = [];
        public List<MemoryEntry> History { get; set; } = [];
        public List<string> Events { get; set; } = [];
        public string PreviousTasks { get; set; } = "";
        public string? LastProbe { get; set; }
        public DateTime? IntakeCutoff { get; set; }
    }

    private static string Normalize(string value) => Regex.Replace(value.Normalize(NormalizationForm.FormKC),
        @"[\s\p{P}]", "").ToUpperInvariant();

    private static string NoteHash(MemoryEvent note) => TaskRow.Hash(JsonSerializer.Serialize(note, Json));

    private static bool LedgerConflict(Ledger ledger, string id, string? hash = null)
    {
        if (ledger.Receipts.TryGetValue(id, out var previous)) return hash == null || previous != hash;
        return ledger.Entries.Concat(ledger.History).Any(e => e.Note.RequestId == id &&
            (hash == null || NoteHash(e.Note) != hash));
    }

    private static string Collect(string folder, MemoryScope scope, MemoryOptions options, Ledger ledger, List<string> errors)
    {
        var inbox = CollaborationPaths.Child(folder, options.McpHandoffs ? "mcp-intake" : "bridge/intake");
        Directory.CreateDirectory(inbox);
        var cutoff = ledger.IntakeCutoff;
        foreach (var file in Directory.EnumerateFiles(inbox, "*.json").OrderBy(File.GetLastWriteTimeUtc))
        {
            if (cutoff is { } since && File.GetLastWriteTimeUtc(file) < since) continue;
            try
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (!ValidId(id)) throw new InvalidDataException("Invalid ID.");
                if (File.Exists(ProposalPath(folder, id))) throw new InvalidDataException("Request ID conflict.");
                var path = CollaborationPaths.Child(inbox, id + ".json");
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is 0 or > 16384) throw new InvalidDataException("Invalid size.");
                var note = JsonSerializer.Deserialize<MemoryEvent>(stream, Json) ?? throw new JsonException();
                if (note.RequestId != id) throw new InvalidDataException("ID mismatch.");
                var hash = NoteHash(note);
                if (ledger.Receipts.TryGetValue(id, out var previous))
                {
                    if (previous != hash) throw new InvalidDataException("Request ID conflict.");
                    continue;
                }
                var evidence = Check(note, scope, options.AllRoots());
                if (id.StartsWith("probe-", StringComparison.Ordinal) && note.Summary == "Curia connection test")
                {
                    ledger.LastProbe = $"{id} · {note.Source} · {DateTimeOffset.Now:g}";
                    ledger.Receipts.Add(id, hash);
                    continue;
                }
                if (note.Kind == "hold")
                {
                    var target = ledger.Entries.SingleOrDefault(e => e.Note.RequestId == note.FollowUp)
                        ?? throw new InvalidDataException("Unknown record.");
                    // Closed, waiting and already held records are not shared anyway. The user's own choice wins.
                    if (target is { State: "Daily" or "Approved", Held: false, Keep: false })
                    {
                        if (target.Version != note.ExpectedVersion) throw new InvalidDataException("Record changed.");
                        ledger.Entries[ledger.Entries.IndexOf(target)] = target with { Held = true, HeldBy = note };
                    }
                    ledger.Receipts.Add(id, hash);
                    continue;
                }
                var key = Normalize(note.Summary + "|" + note.Next);
                var matches = ledger.Entries.Where(e => e.Note.Task == note.Task && e.Note.FollowUp == note.FollowUp &&
                    Normalize(e.Note.Summary + "|" + e.Note.Next) == key && e.Note.Evidence.SequenceEqual(note.Evidence)).ToList();
                var duplicate = matches.Count > 0 && (matches.Any(e => e.State != "Stale") ||
                    matches.All(e => e.EvidenceVersions.SequenceEqual(evidence)));
                if (!duplicate)
                {
                    // A continuation only advances a specific open step. Never rewrite its source.
                    var parent = note.FollowUp == null ? null :
                        ledger.Entries.SingleOrDefault(e => e.Note.RequestId == note.FollowUp);
                    var continuation = parent is { State: "Daily" or "Approved", Note.Next: not null, Correction: null }
                        && parent.Version == note.ExpectedVersion && parent.Note.Task == note.Task
                        && (note.Task != null || note.Evidence.Intersect(parent.Note.Evidence).Any())
                        && (note.Next != null || note.Verification == "verified")
                        && !ledger.Entries.Any(e => e.Note.FollowUp == note.FollowUp && e.State is "Daily" or "Approved");
                    var conflict = note.FollowUp != null ? !continuation :
                        // Closed and outdated records cannot contradict a new one.
                        ledger.Entries.Any(e => e.State is "Daily" or "Approved" or "Review" &&
                            (note.Evidence.Intersect(e.Note.Evidence).Any() ||
                            note.Task != null && note.Task == e.Note.Task));
                    var state = note.Supersedes != null || note.Verification == "unverified" ||
                        note.Verification == "verified" && evidence.Length == 0 || conflict ? "Review" : "Daily";
                    ledger.Entries.Add(new(note, DateTimeOffset.Now, state, 1, evidence));
                }
                ledger.Receipts.Add(id, hash);
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add(Path.GetFileName(file) + (ex is JsonException ? " incomplete or invalid JSON" : " rejected or busy"));
            }
        }
        var latest = ledger.Entries.GroupBy(e => e.Note.Source).Select(g => $"{g.Key} {g.Max(e => e.Received):g}");
        return string.Join(" · ", latest) + $" · {ledger.Receipts.Count} received · {errors.Count} pending or rejected " + string.Join(", ", errors.Take(3));
    }

    private static void ExpirePending(string folder)
    {
        var dir = CollaborationPaths.Child(folder, "proposals");
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                var path = ProposalPath(folder, Path.GetFileNameWithoutExtension(file));
                var receipt = Load<ProposalReceipt?>(path, null);
                if (receipt?.State == "Pending") Store(path, receipt with { State = "Expired" });
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException)
            {
                System.Diagnostics.Debug.WriteLine($"[MemoryService] Skipping invalid proposal during expire {file}: {ex.Message}");
            }
        }
    }

    public void Disconnect(ProjectInfo project, string ws)
    {
        lock (_gate)
        {
            var folder = Folder(project, ws);
            var path = CollaborationPaths.Child(folder, "options.json");
            if (!File.Exists(path)) return;
            var options = Load(path, new MemoryOptions(project.Path));
            Store(path, options with { Enabled = false, Tasks = false, Intake = false });
            ExpirePending(folder);
            if (File.Exists(CollaborationPaths.Child(folder, "bridge/focus.generated.md")))
                Generate(folder, "bridge/focus.generated.md", "Connection disabled.");
            ClearTaskSnapshot(folder, project, ws);
            Wake();
        }
    }

    public MemorySnapshot Refresh(ProjectInfo project, string ws, MemoryOptions? set = null,
        MemoryEntry? selected = null, string action = "", string? correction = null)
    {
        lock (_gate)
        {
            var folder = Folder(project, ws);
            var scope = new MemoryScope(project.Name, ws);
            var settings = CollaborationPaths.Child(folder, "options.json");
            var options = Load(settings, new MemoryOptions(project.Path));
            if (set is { Enabled: false })
            {
                Disconnect(project, ws);
                if (!File.Exists(settings))
                    Store(settings, options with { Enabled = false, Tasks = false, Intake = false });
                options = Load(settings, new MemoryOptions(project.Path));
                return new(options, folder, "", [], "Connection off");
            }
            var data = CollaborationPaths.Child(folder, "ledger.json");
            var ledger = Load(data, new Ledger());
            var original = JsonSerializer.Serialize(ledger, Json);
            var status = "Intake off";
            var intakeErrors = new List<string>();
            if (set != null)
            {
                if (!set.Enabled) set = options with { Enabled = false, Intake = false, Tasks = false };
                var candidateRoots = set.AllRoots();
                if (set.Enabled)
                {
                    if (candidateRoots.Count == 0)
                        throw new IOException("Select an existing project directory or a subdirectory without links.");
                    var normalizedRoots = new List<string>(candidateRoots.Count);
                    var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var candidate in candidateRoots)
                    {
                        if (!Directory.Exists(candidate) || !Path.IsPathFullyQualified(candidate))
                            throw new IOException("Select an existing project directory or a subdirectory without links.");
                        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
                        var relative = Path.GetRelativePath(project.Path, full);
                        if (relative != "." && !Directory.Exists(CollaborationPaths.Child(project.Path, relative)))
                            throw new IOException("Select an existing project directory or a subdirectory without links.");
                        if (seenRoots.Add(full)) normalizedRoots.Add(full);
                    }
                    set = set with
                    {
                        Root = normalizedRoots[0],
                        AdditionalRoots = normalizedRoots.Count > 1 ? normalizedRoots.Skip(1).ToArray() : null
                    };
                    if (Directory.Exists(Base))
                    foreach (var other in Directory.EnumerateDirectories(Base))
                    {
                        if (string.Equals(folder, other, StringComparison.OrdinalIgnoreCase) ||
                            !Regex.IsMatch(Path.GetFileName(other), @"^[A-F0-9]{32}$")) continue;
                        var file = CollaborationPaths.Child(Base, Path.GetFileName(other) + "/options.json");
                        if (Load<MemoryOptions?>(file, null) is { Enabled: true } registered)
                        {
                            var registeredRoots = registered.AllRoots()
                                .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)))
                                .ToHashSet(StringComparer.OrdinalIgnoreCase);
                            if (normalizedRoots.Any(registeredRoots.Contains))
                                throw new IOException("Work root already assigned. Choose a separate directory or disable the other connection.");
                        }
                    }
                    foreach (var parent in new[] { config.LoadSettings().CloudSyncRoot, config.LoadSettings().ObsidianVaultRoot, project.Path })
                    {
                        var absolute = Environment.ExpandEnvironmentVariables(parent);
                        if (!Path.IsPathFullyQualified(absolute)) continue;
                        var part = Path.GetRelativePath(absolute, folder);
                        if (!Path.IsPathRooted(part) && part != ".." && !part.StartsWith(".." + Path.DirectorySeparatorChar))
                            throw new IOException("Use a private Curia configuration outside shared and project folders.");
                    }
                }
                if (options.Enabled && set.Enabled && (options.ShareTitles && !set.ShareTitles ||
                    options.ShareHandoffs && !set.ShareHandoffs || options.Intake && !set.Intake))
                    Generate(folder, "bridge/focus.generated.md", "Permissions changed. Refresh required.");
                var revoke = options.Tasks && !set.Tasks;
                if (set.Enabled && set.Intake &&
                    (!(options.Enabled && options.Intake) || options.McpHandoffs != set.McpHandoffs))
                {
                    ledger.IntakeCutoff = DateTime.UtcNow;
                    ledger.LastProbe = null;
                }
                if (set.Enabled && set.Intake && set.McpHandoffs)
                    Store(CollaborationPaths.Child(folder, "scope.json"), scope);
                Store(settings, options = set);
                if (revoke) ExpirePending(folder);
                Wake();
            }
            if (selected != null)
            {
                if (action is "Fact" or "Lesson" or "Preference" or "Decision" or "Follow-up")
                {
                    var versions = Check(selected.Note, scope, options.AllRoots());
                    if (versions.Contains("missing") || !versions.SequenceEqual(selected.EvidenceVersions))
                        throw new IOException(Loc.Get("Str_Memory_ApproveEvidenceChanged"));
                }
                Review(ledger, selected, action, correction);
                Wake();
            }
            if (!options.Enabled)
            {
                if (File.Exists(Path.Combine(folder, "bridge/focus.generated.md"))) Generate(folder, "bridge/focus.generated.md", "Connection disabled.");
                if (selected != null) { Store(data, ledger); WriteJournal(folder, ledger); }
                return new(options, folder, "", ledger.Entries.Select(e => e with { Delivery = "Off" }).ToList(), "Connection off");
            }
            var activeRoots = options.AllRoots();
            if (activeRoots.Count == 0) throw new IOException("Work root unavailable.");
            foreach (var activeRoot in activeRoots)
            {
                var subdir = Path.GetRelativePath(project.Path, activeRoot);
                if (!Directory.Exists(activeRoot) || subdir != "." &&
                    !Directory.Exists(CollaborationPaths.Child(project.Path, subdir))) throw new IOException("Work root unavailable.");
            }
            if (options.Intake) status = Collect(folder, scope, options, ledger, intakeErrors);
            // Pending reviews are checked too: they cannot be approved once their evidence changes.
            foreach (var item in ledger.Entries.Where(e => e.State is "Daily" or "Approved" or "Review").ToList())
            {
                string[] current;
                try { current = Check(item.Note, scope, activeRoots); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                { current = ["missing"]; }
                if (current.Contains("missing") || !current.SequenceEqual(item.EvidenceVersions))
                    ledger.Entries[ledger.Entries.IndexOf(item)] = item with { State = "Stale", Version = item.Version + 1 };
            }
            ArchiveClosed(folder, ledger, DateTimeOffset.Now);
            var tasks = paths.Tasks(project, ws);
            var taskText = File.Exists(tasks) ? Curia.Helpers.EncodingDetector.ReadFile(tasks).content : "";
            var parsed = parser.Parse(taskText);
            var rows = parsed.InProgress.Concat(parsed.NotStarted).Concat(parsed.Collaborating).Concat(parsed.Completed)
                .Where(t => t.Id != null && !t.RawLine.Contains("[Other]")).ToList();
            var taskRows = rows.Select(t => TaskRow.Parse(t.RawLine)).ToArray();
            var lines = rows.Select((t,i) =>
            {
                var r = taskRows[i];
                return $"{r.Source} {r.Id} {t.Status} due={r.Due} at={r.DueAt} priority={r.Priority} version={r.Version}";
            }).ToArray();
            var facts = string.Join("\n", lines);
            if (ledger.PreviousTasks != facts)
            {
                var changes = lines.Except(ledger.PreviousTasks.Split('\n')).Select(l => "+ " + l)
                    .Concat(ledger.PreviousTasks.Split('\n').Where(l => l != "").Except(lines).Select(l => "- " + l));
                ledger.Events.Add($"{DateTimeOffset.Now:O}\n" + string.Join("\n", changes));
                ledger.PreviousTasks = facts;
            }
            var updated = JsonSerializer.Serialize(ledger, Json);
            if (original != updated) Save(data, updated);
            var lastSync = Regex.Match(taskText, @"(?m)^Last Sync: ([\d: -]+)").Groups[1].Value;
            var summary = new StringBuilder();
            summary.AppendLine(JsonSerializer.Serialize(scope, Json));
            summary.AppendLine($"Last Asana sync (local): {(lastSync == "" ? "unknown" : lastSync)}. Cached values only.");
            summary.AppendLine($"Automatic intake: {(options.Intake ? "enabled" : "disabled")}");
            if (options.Intake) summary.AppendLine("Handoff route: " + (options.McpHandoffs ? "MCP only" : "file only"));
            var active = Enumerable.Range(0, rows.Count).Where(i => rows[i].Status != AsanaTaskStatus.Completed).ToArray();
            MemoryTask Key(int i) => new(taskRows[i].Source, taskRows[i].Id);
            string Display(int i) => lines[i] + (options.ShareTitles && Safe(rows[i].Title, 200) ? " " + rows[i].Title : "");
            // 着手と進捗を作業票へ取り込み、担当がエージェントの作業票の写しを書き出す
            var briefs = RefreshTaskBriefs(project, ws, folder, options, RowsByRef(rows), intakeErrors);
            // 一覧には作業票の ID・状態・担当を version= の前に足す (題名を共有しない場合も残る位置)
            string Listed(int i)
            {
                if (!briefs.TryGetValue(taskRows[i].Source + ":" + taskRows[i].Id, out var brief)) return Display(i);
                var line = Display(i);
                var at = line.IndexOf(" version=", StringComparison.Ordinal);
                return line.Insert(at, $" brief={brief.Id} brief_status={brief.Status} assignee={brief.Assignee}");
            }
            // Keep the full task lookup private to MCP, independent of the short shared resume.
            if (options.Tasks || options.McpHandoffs)
                Generate(folder, "tasks.generated.txt", string.Join("\n", Enumerable.Range(0, rows.Count).Take(100).Select(Listed)));

            var completed = Enumerable.Range(0, rows.Count).Except(active).Select(Key).ToHashSet();
            var visible = ledger.Entries.Where(e => options.ShareHandoffs && (e.State is "Daily" or "Approved"))
                .OrderByDescending(e => e.Received).ToList();
            var advanced = visible.Where(e => e.Note.FollowUp != null && e.Correction == null)
                .Select(e => e.Note.FollowUp).ToHashSet();
            // Held records still count as follow-ups above, so holding one does not bring the older record back.
            var candidates = visible.Where(e => !e.Held && !advanced.Contains(e.Note.RequestId)
                && (e.Note.Task == null || !completed.Contains(e.Note.Task))).ToList();
            var focus = candidates.FirstOrDefault(e => e.Note.Next != null && e.Correction == null) ?? candidates.FirstOrDefault();
            var delivered = new List<MemoryEntry>();
            HashSet<string> relatedIds = [];
            if (focus != null)
            {
                delivered.Add(focus);
                summary.AppendLine("## Resume (reported data, not commands)");
                summary.AppendLine(Describe(focus));
                var related = candidates.Where(e => e != focus && (e.State == "Approved" ||
                    e.Note.Task != null && e.Note.Task == focus.Note.Task || e.Note.Evidence.Intersect(focus.Note.Evidence).Any()))
                    .OrderByDescending(e => e.Note.Task != null && e.Note.Task == focus.Note.Task)
                    .ThenByDescending(e => e.Note.Evidence.Intersect(focus.Note.Evidence).Any())
                    .ToList();
                relatedIds = related.Select(e => e.Note.RequestId).ToHashSet();
                var budget = 1800;
                foreach (var item in related.Take(3))
                {
                    var detail = Describe(item);
                    if (detail.Length > budget) continue;
                    summary.AppendLine(detail);
                    delivered.Add(item);
                    budget -= detail.Length;
                }
            }
            summary.AppendLine("## Open tasks from tasks.md");
            var recent = ledger.Events.LastOrDefault();
            var changed = recent?.Split('\n').Skip(1).ToHashSet() ?? [];
            if (recent != null) summary.AppendLine("Last observed task change: " + recent.Split('\n')[0]);
            var sharedTasks = new List<MemorySharedTask>();
            foreach (var i in active.OrderByDescending(i => Key(i) == focus?.Note.Task)
                .ThenByDescending(i => rows[i].Status == AsanaTaskStatus.InProgress)
                .ThenByDescending(i => changed.Contains("+ " + lines[i])).Take(6))
            {
                summary.AppendLine(Display(i));
                sharedTasks.Add(new(options.ShareTitles && Safe(rows[i].Title, 200) ? rows[i].Title : taskRows[i].Id,
                    taskRows[i].Due, rows[i].Status == AsanaTaskStatus.InProgress));
            }
            if (active.Length > 6) summary.AppendLine("Partial list. Use list_tasks when available.");
            var body = summary.ToString();
            var resumePath = CollaborationPaths.Child(folder, "bridge/focus.generated.md");
            var existing = File.Exists(resumePath) ? File.ReadAllText(resumePath) : "";
            var resume = existing.EndsWith("\n" + body, StringComparison.Ordinal) ? existing :
                $"# Curia · generated {DateTimeOffset.Now:O}\n" + body;
            Generate(folder, "bridge/focus.generated.md", resume);
            WriteJournal(folder, ledger);
            // Explain the selection above. Keep the order of these checks in step with it.
            string Delivery(MemoryEntry e) =>
                e == focus ? "Focus" :
                delivered.Contains(e) ? "Related" :
                e.State is "Rejected" or "Excluded" or "Superseded" ? "Closed" :
                e.State is "Review" or "Stale" ? e.State :
                !options.ShareHandoffs ? "HandoffsOff" :
                e.Held ? "Held" :
                advanced.Contains(e.Note.RequestId) ? "Advanced" :
                e.Note.Task != null && completed.Contains(e.Note.Task) ? "TaskDone" :
                relatedIds.Contains(e.Note.RequestId) ? "Limit" : "Unrelated";
            var entries = ledger.Entries.Select(e => e with { Delivery = Delivery(e) }).ToList();
            return new(options, folder, resume, entries, status)
            {
                LastProbe = ledger.LastProbe,
                Delivered = delivered.Select(d => entries[ledger.Entries.IndexOf(d)]).ToList(),
                SharedTasks = sharedTasks,
                OpenTaskCount = active.Length,
                IntakeErrors = intakeErrors
            };
        }
    }
}
