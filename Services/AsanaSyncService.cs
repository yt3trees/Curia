using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Curia.Helpers;
using Curia.Models;

namespace Curia.Services;

public class AsanaSyncService
{
    private readonly ConfigService _configService;
    private static readonly HttpClient Http = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly Regex MemoStartRx = new(@"<!-- Memo area for (\w+) -->", RegexOptions.Compiled);
    private static readonly Regex TaskLineRx = new(@"^\s*- \[[ x]\]", RegexOptions.Compiled);
    private static readonly Regex HeadingRx = new(@"^#", RegexOptions.Compiled);
    private static readonly Regex ProjectTagSuffixRx = new(@"\s*(?:\[Domain\]|\[Mini\])+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex WorkstreamIdRx = new(@"^[a-z0-9][a-z0-9-]*$", RegexOptions.Compiled);

    public event Action? Synced;
    public AsanaSyncService(ConfigService configService)
    {
        _configService = configService;
    }

    public async Task RunAsync(Action<string>? log = null, bool skipHiddenProjects = true, CancellationToken ct = default)
    {
        void Log(string line) => log?.Invoke(line + Environment.NewLine);

        var asanaGlobal = _configService.LoadAsanaGlobalConfig();
        var paths = _configService.LoadSettings();

        var token = Environment.GetEnvironmentVariable("ASANA_TOKEN");
        if (string.IsNullOrWhiteSpace(token))
            token = asanaGlobal.AsanaToken;
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("The Asana token is missing. Set it in Settings > Asana, or in ASANA_TOKEN.");

        var userGid = Environment.GetEnvironmentVariable("ASANA_USER_GID");
        if (string.IsNullOrWhiteSpace(userGid))
            userGid = asanaGlobal.UserGid;
        if (string.IsNullOrWhiteSpace(userGid))
            throw new InvalidOperationException("The Asana user GID is missing. Set it in Settings > Asana, or in ASANA_USER_GID.");

        var syncRoot = paths.CloudSyncRoot.Trim();
        var obsidianRoot = paths.ObsidianVaultRoot.Trim();
        if (string.IsNullOrWhiteSpace(syncRoot) || string.IsNullOrWhiteSpace(obsidianRoot))
            throw new InvalidOperationException("The Cloud Sync Root or the Obsidian Vault Root is missing. Set both in Settings.");

        var personalProjectGids = asanaGlobal.PersonalProjectGids ?? [];

        var outputFile = Path.Combine(obsidianRoot, "asana-tasks-view.md");

        // 非表示プロジェクトのフィルタリング
        HashSet<string>? hiddenSet = null;
        if (skipHiddenProjects)
        {
            var hidden = _configService.LoadHiddenProjects();
            if (hidden.Count > 0)
            {
                hiddenSet = new HashSet<string>(hidden, StringComparer.OrdinalIgnoreCase);
                Log($"[Skip hidden] {hidden.Count} hidden projects will be excluded from sync.");
            }
        }

        Log("[1/5] Discovering projects with asana_config.json...");
        var discovered = DiscoverProjects(syncRoot, Log);

        // 非表示プロジェクトを除外
        if (hiddenSet != null && hiddenSet.Count > 0)
        {
            var before = discovered.Count;
            discovered = discovered.Where(p => !hiddenSet.Contains(p.HiddenKey) && !hiddenSet.Contains(p.Name)).ToList();
            var skipped = before - discovered.Count;
            if (skipped > 0)
                Log($"  Skipped {skipped} hidden project(s).");
        }

        if (discovered.Count == 0 && personalProjectGids.Count == 0)
        {
            Log("No projects with asana_config.json found and no personal projects configured.");
            return;
        }

        Log("");
        Log("[2/5] Fetching tasks for each project...");
        var allProjectData = new List<ProjectData>();

        foreach (var proj in discovered)
        {
            ct.ThrowIfCancellationRequested();
            Log("");
            Log($"  --- {proj.Name} ---");

            var sections = new List<ProjectSection>();
            if (proj.AsanaProjectGids.Count == 0)
                Log("    (no Asana GIDs configured)");
            foreach (var gid in proj.AsanaProjectGids)
            {
                var asanaProjectName = await FetchProjectNameAsync(gid, token, Log, ct);
                Log($"    Fetching: {asanaProjectName} ({gid})");

                var tasks = await FetchTasksForProjectAsync(gid, token, Log, ct);
                tasks = tasks.Where(t => IsOwnedOrCollaborating(t, userGid)).ToList();
                foreach (var task in tasks)
                    task.SourceProjectGid = gid;
                Log($"    -> {tasks.Count} tasks (assignee/collaborator only)");

                foreach (var task in tasks.Where(t => t.NumSubtasks > 0))
                    task.SubtasksData = await FetchSubtasksAsync(task.Gid, token, Log, ct);

                sections.Add(new ProjectSection(asanaProjectName, gid, tasks));
            }

            allProjectData.Add(new ProjectData(proj, sections, []));
        }

        Log("");
        Log("[3/5] Fetching personal project tasks...");
        var unmatchedPersonal = new List<AsanaTask>();

        foreach (var gid in personalProjectGids)
        {
            ct.ThrowIfCancellationRequested();
            var asanaProjectName = await FetchProjectNameAsync(gid, token, Log, ct);
            Log($"  Fetching: {asanaProjectName} ({gid})");

            var tasks = await FetchTasksForProjectAsync(gid, token, Log, ct);
            tasks = tasks.Where(t => IsOwnedOrCollaborating(t, userGid)).ToList();
            foreach (var task in tasks)
                task.SourceProjectGid = gid;
            Log($"  -> {tasks.Count} tasks (assignee/collaborator only)");

            foreach (var task in tasks)
            {
                if (task.NumSubtasks > 0)
                    task.SubtasksData = await FetchSubtasksAsync(task.Gid, token, Log, ct);

                var anken = GetCustomFieldValue(task, "Project");
                var matched = false;

                if (!string.IsNullOrWhiteSpace(anken))
                {
                    foreach (var projData in allProjectData)
                    {
                        var projName = projData.Project.Name;
                        var baseName = ProjectTagSuffixRx.Replace(projName, "");
                        if (anken == projName || anken == baseName || projData.Project.AnkenAliases.Contains(anken))
                        {
                            projData.PersonalTasks.Add(task);
                            matched = true;
                            break;
                        }
                    }
                }

                if (!matched)
                    unmatchedPersonal.Add(task);
            }
        }

        var distributed = allProjectData.Sum(p => p.PersonalTasks.Count);
        Log($"  Distributed {distributed} to projects, {unmatchedPersonal.Count} unmatched");

        Log("");
        Log("[4/5] Writing per-project files...");
        var summaryData = new List<SummaryProjectData>();

        foreach (var projData in allProjectData)
        {
            ct.ThrowIfCancellationRequested();
            var proj = projData.Project;
            var obsidianPath = proj.Name == "_INHOUSE"
                ? Path.Combine(obsidianRoot, "_INHOUSE")
                : Path.Combine(obsidianRoot, proj.RelativePath);

            var outputPath = Path.Combine(obsidianPath, "tasks.md");
            var hasTasks = projData.Sections.Count > 0 || projData.PersonalTasks.Count > 0;
            var hasConfig = proj.HasAsanaConfigFile;

            if (!(hasTasks || hasConfig))
                continue;

            var split = SplitWorkstreamTasks(projData);
            WriteProjectFile(outputPath, proj.Name, split.RootSections, split.RootPersonalTasks, userGid);
            Log($"  Output: {outputPath}");

            foreach (var (workstreamId, wsTasks) in split.WorkstreamTasks.OrderBy(kv => kv.Key))
            {
                var wsOutput = Path.Combine(obsidianPath, "workstreams", workstreamId, "tasks.md");
                WriteWorkstreamFile(wsOutput, proj.Name, workstreamId, wsTasks, userGid);
                Log($"  Output: {wsOutput}");
            }

            summaryData.Add(new SummaryProjectData(proj.Name, projData.Sections, projData.PersonalTasks));
        }

        if (unmatchedPersonal.Count > 0)
        {
            var personalOutput = Path.Combine(obsidianRoot, "asana-tasks-personal.md");
            WritePersonalFile(personalOutput, unmatchedPersonal, userGid);
            Log($"  Output: {personalOutput}");
        }

        Log("");
        Log("[5/5] Writing global summary...");
        WriteGlobalSummary(outputFile, summaryData, unmatchedPersonal, userGid);
        Log($"  Output: {outputFile}");
        Log("");
        Synced?.Invoke();
        Log($"Sync complete! ({allProjectData.Count} projects processed)");
    }

    private static List<DiscoveredProject> DiscoverProjects(string boxRoot, Action<string> log)
    {
        var projects = new List<DiscoveredProject>();
        var scanDirs = new (string dir, string prefix, string tier, string category)[]
        {
            (boxRoot, "Projects", "full", "project"),
            (Path.Combine(boxRoot, "_mini"), "Projects/_mini", "mini", "project"),
            (Path.Combine(boxRoot, "_domains"), "Projects/_domains", "full", "domain"),
            (Path.Combine(boxRoot, "_domains", "_mini"), "Projects/_domains/_mini", "mini", "domain"),
        };

        foreach (var (scanDir, prefix, tier, category) in scanDirs)
        {
            if (!Directory.Exists(scanDir))
                continue;

            foreach (var entry in Directory.EnumerateDirectories(scanDir))
            {
                var name = Path.GetFileName(entry);
                if (name.StartsWith('_') && name != "_INHOUSE")
                    continue;

                var configPath = Path.Combine(entry, "asana_config.json");
                var hasConfigFile = File.Exists(configPath);
                var cfg = hasConfigFile ? LoadAsanaProjectConfig(configPath) : new Models.AsanaProjectConfig();

                var aliasesInfo = cfg.AnkenAliases.Count > 0
                    ? $", aliases: [{string.Join(", ", cfg.AnkenAliases)}]"
                    : "";
                var wsMapInfo = cfg.WorkstreamProjectMap.Count > 0
                    ? $", ws-map: {cfg.WorkstreamProjectMap.Count}"
                    : "";
                log($"  Found: {prefix}/{name} ({cfg.AsanaProjectGids.Count} Asana projects{aliasesInfo}{wsMapInfo})");

                projects.Add(new DiscoveredProject(
                    Name: name,
                    Tier: tier,
                    Category: category,
                    BoxPath: entry,
                    RelativePath: $"{prefix}/{name}",
                    AsanaProjectGids: cfg.AsanaProjectGids,
                    AnkenAliases: cfg.AnkenAliases,
                    WorkstreamProjectMap: cfg.WorkstreamProjectMap,
                    WorkstreamFieldName: string.IsNullOrWhiteSpace(cfg.WorkstreamFieldName) ? "workstream-id" : cfg.WorkstreamFieldName.Trim(),
                    HasAsanaConfigFile: hasConfigFile));
            }
        }

        return projects;
    }

    private static Models.AsanaProjectConfig LoadAsanaProjectConfig(string path)
    {
        try
        {
            var (content, _) = EncodingDetector.ReadFile(path);
            return JsonSerializer.Deserialize<Models.AsanaProjectConfig>(content, JsonOptions) ?? new Models.AsanaProjectConfig();
        }
        catch
        {
            return new Models.AsanaProjectConfig();
        }
    }

    private static async Task<string> FetchProjectNameAsync(
        string projectGid,
        string token,
        Action<string> log,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var uri = $"https://app.asana.com/api/1.0/projects/{projectGid}?opt_fields=name";
                var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                using var resp = await Http.SendAsync(req, ct);
                if ((int)resp.StatusCode == 429)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct);
                    continue;
                }

                if (!resp.IsSuccessStatusCode)
                {
                    log($"  WARNING: Failed to fetch project name for {projectGid}: {(int)resp.StatusCode}");
                    return projectGid;
                }

                var raw = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("data", out var data) &&
                    data.TryGetProperty("name", out var name))
                {
                    return name.GetString() ?? projectGid;
                }
                return projectGid;
            }
            catch (Exception ex)
            {
                log($"  WARNING: Failed to fetch project name for {projectGid}: {ex.Message}");
                return projectGid;
            }
        }
        return projectGid;
    }

    private static async Task<List<AsanaTask>> FetchTasksForProjectAsync(
        string projectGid,
        string token,
        Action<string> log,
        CancellationToken ct)
    {
        var completedSince = DateTimeOffset.UtcNow.AddDays(-7).ToString("O");
        var query = new Dictionary<string, string>
        {
            ["project"] = projectGid,
            ["opt_fields"] =
                "name,completed,completed_at,due_on,due_at,assignee,assignee.name,assignee.gid," +
                "notes,gid,projects,projects.name,followers,followers.gid,followers.name," +
                "custom_fields,custom_fields.name,custom_fields.text_value,custom_fields.enum_value,custom_fields.number_value," +
                "num_subtasks",
            ["completed_since"] = completedSince
        };
        return await FetchPagedTasksAsync("https://app.asana.com/api/1.0/tasks", query, token, log, ct);
    }

    private static async Task<List<AsanaTask>> FetchSubtasksAsync(
        string taskGid,
        string token,
        Action<string> log,
        CancellationToken ct)
    {
        var query = new Dictionary<string, string>
        {
            ["opt_fields"] = "name,completed,due_on,due_at,assignee,assignee.name,assignee.gid,gid"
        };
        return await FetchPagedTasksAsync($"https://app.asana.com/api/1.0/tasks/{taskGid}/subtasks", query, token, log, ct);
    }

    private static async Task<List<AsanaTask>> FetchPagedTasksAsync(
        string baseUrl,
        Dictionary<string, string> query,
        string token,
        Action<string> log,
        CancellationToken ct)
    {
        var all = new List<AsanaTask>();
        string? offset = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var url = BuildUrl(baseUrl, query, offset);
            var success = false;
            string? raw = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var resp = await Http.SendAsync(req, ct);

                    if ((int)resp.StatusCode == 429)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2 * (attempt + 1)), ct);
                        continue;
                    }

                    raw = await resp.Content.ReadAsStringAsync(ct);
                    if (resp.IsSuccessStatusCode)
                    {
                        success = true;
                        break;
                    }

                    throw new HttpRequestException($"Asana returned {(int)resp.StatusCode}.");
                }
                catch (Exception ex) when (attempt < 2 && !ct.IsCancellationRequested)
                {
                    log($"Retrying incomplete Asana read ({ex.GetType().Name}).");
                }
            }

            if (!success || string.IsNullOrWhiteSpace(raw))
                throw new IOException("Incomplete Asana response. Previous task files were kept.");

            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Missing task data. Previous task files were kept.");
            foreach (var item in data.EnumerateArray())
            {
                var task = item.Deserialize<AsanaTask>(JsonOptions);
                if (task == null || string.IsNullOrWhiteSpace(task.Gid))
                    throw new InvalidDataException("Missing Asana task ID. Previous task files were kept.");
                all.Add(task);
            }

            offset = null;
            if (doc.RootElement.TryGetProperty("next_page", out var nextPage) &&
                nextPage.ValueKind == JsonValueKind.Object &&
                nextPage.TryGetProperty("offset", out var offsetEl))
            {
                offset = offsetEl.GetString();
            }

            if (string.IsNullOrWhiteSpace(offset))
                break;
        }

        return all;
    }

    private static string BuildUrl(string baseUrl, Dictionary<string, string> query, string? offset)
    {
        var q = new List<string>(query.Count + 1);
        foreach (var (k, v) in query)
            q.Add($"{Uri.EscapeDataString(k)}={Uri.EscapeDataString(v)}");
        if (!string.IsNullOrWhiteSpace(offset))
            q.Add($"offset={Uri.EscapeDataString(offset)}");
        return $"{baseUrl}?{string.Join("&", q)}";
    }

    private static bool IsOwnedOrCollaborating(AsanaTask task, string userGid)
        => ClassifyTaskRole(task, userGid) is "Owner" or "Collab";

    private static string ClassifyTaskRole(AsanaTask task, string userGid)
    {
        if (task.Assignee?.Gid == userGid)
            return "Owner";

        foreach (var follower in task.Followers)
        {
            if (follower.Gid == userGid)
                return "Collab";
        }
        return "Other";
    }

    private static string? GetCustomFieldValue(AsanaTask task, string fieldName)
    {
        foreach (var field in task.CustomFields)
        {
            if (field.Name != fieldName)
                continue;
            if (!string.IsNullOrWhiteSpace(field.TextValue))
                return field.TextValue;
            if (!string.IsNullOrWhiteSpace(field.EnumValue?.Name))
                return field.EnumValue.Name;
            if (field.NumberValue.HasValue)
                return field.NumberValue.Value.ToString();
        }
        return null;
    }

    private static Dictionary<string, string> LoadExistingMemos(string filePath)
    {
        var memos = new Dictionary<string, string>();
        if (!File.Exists(filePath))
            return memos;

        string[] lines;
        lines = Regex.Split(Curia.Helpers.EncodingDetector.ReadFile(filePath).content, @"\r\n|\r|\n");

        string? currentGid = null;
        var current = new StringBuilder();

        void Flush()
        {
            if (string.IsNullOrWhiteSpace(currentGid))
                return;
            memos[currentGid] = current.ToString();
            currentGid = null;
            current.Clear();
        }

        foreach (var line in lines)
        {
            if (line == "<!-- Curia: preserved local content -->") { Flush(); break; }
            var start = MemoStartRx.Match(line);
            if (start.Success)
            {
                Flush();
                currentGid = start.Groups[1].Value;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(currentGid))
            {
                if (TaskLineRx.IsMatch(line) || HeadingRx.IsMatch(line))
                {
                    Flush();
                    continue;
                }
                current.AppendLine(line);
            }
        }
        Flush();
        return memos;
    }

    private static List<AsanaTask> DeduplicateTasks(List<AsanaTask> tasks)
    {
        var seen = new Dictionary<string, AsanaTask>();
        foreach (var task in tasks)
        {
            if (string.IsNullOrWhiteSpace(task.Gid))
                continue;
            if (!seen.TryGetValue(task.Gid, out var existing))
            {
                seen[task.Gid] = task;
                continue;
            }

            var existingDue = existing.DueOn ?? "";
            var newDue = task.DueOn ?? "";
            if (string.CompareOrdinal(newDue, existingDue) > 0)
                seen[task.Gid] = task;
        }
        return seen.Values.ToList();
    }

    private static void WriteSnapshot(string path, Action<StreamWriter, Dictionary<string, string>> render)
    {
        lock (TaskRow.Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bool exists = File.Exists(path);
            var (original, encoding) = exists ? Curia.Helpers.EncodingDetector.ReadFile(path) : ("", "UTF8");
            var nl = original.Contains("\r\n") || !exists ? "\r\n" : "\n";
            var memos = LoadExistingMemos(path);
            using var bytes = new MemoryStream();
            using (var writer = new StreamWriter(bytes, new UTF8Encoding(false), leaveOpen: true))
                render(writer, memos);
            var output = Encoding.UTF8.GetString(bytes.ToArray()).ReplaceLineEndings(nl);
            if (!exists)
            {
                using var stream = new FileStream(path, FileMode.CreateNew);
                stream.Write(Encoding.UTF8.GetBytes(output));
                return;
            }

            // Local tasks and handwritten children survive every regeneration. Never infer
            // that a malformed synchronized row is a new local task.
            const string marker = "<!-- Curia: preserved local content -->";
            var split = original.IndexOf(marker, StringComparison.Ordinal);
            var prefix = split < 0 ? original : original[..split];
            var retained = split < 0 ? "" : original[(split + marker.Length)..];
            if (!prefix.StartsWith("# Asana Tasks: ", StringComparison.Ordinal))
            {
                if (Regex.Split(prefix, @"\r\n|\n|\r").Any(l => TaskLineRx.IsMatch(l) && TaskRow.Parse(l).Source == "asana"))
                    throw new IOException("Unrecognized mixed task document. Review before syncing: " + path);
                retained = nl + prefix + retained;
            }
            else
            {
                var local = new StringBuilder();
                bool keep = false;
                foreach (var line in Regex.Split(prefix, @"\r\n|\n|\r"))
                {
                    if (HeadingRx.IsMatch(line) || MemoStartRx.IsMatch(line)) keep = false;
                    if (TaskLineRx.IsMatch(line))
                    {
                        var row = TaskRow.Parse(line);
                        if (!line.StartsWith(' ') || row.Source != "local") keep = row.Source != "asana";
                        else if (!keep) throw new IOException("Review mixed subtask before syncing: " + path);
                    }
                    if (keep && !string.IsNullOrWhiteSpace(line)) local.Append(line).Append(nl);
                }
                if (local.Length > 0) retained = nl + "## In Progress (local)" + nl + local + retained;
            }
            foreach (var (gid, memo) in memos)
                if (!string.IsNullOrWhiteSpace(memo) && !output.Contains($"<!-- Memo area for {gid} -->"))
                    output += nl + $"    - <!-- Memo area for {gid} -->" + nl + memo.ReplaceLineEndings(nl);
            if (!string.IsNullOrWhiteSpace(retained)) output += nl + marker + retained;
            var backup = path + ".before-curia-sync.bak";
            if (!File.Exists(backup)) File.Copy(path, backup);
            TaskRow.Replace(path, original, output, encoding);
        }
    }

    private static void WriteProjectFile(
        string outputPath,
        string projectName,
        List<ProjectSection> sections,
        List<AsanaTask> personalTasks,
        string userGid)
    {
        WriteSnapshot(outputPath, (w, memos) =>
        {
            w.WriteLine($"# Asana Tasks: {projectName}");
            w.WriteLine($"Last Sync: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            w.WriteLine();
            w.WriteLine("> このファイルは C# 実装により自動生成されます。");
            w.WriteLine("> 'Memo area' 以下の記述は保持されます。");
            w.WriteLine();

            foreach (var sec in sections)
                WriteProjectSection(w, sec.ProjectName, sec.ProjectGid, sec.Tasks, userGid, memos);

            if (personalTasks.Count > 0)
                WriteProjectSection(w, "From personal tasks", null, personalTasks, userGid, memos);
        });
    }

    private static void WritePersonalFile(string outputPath, List<AsanaTask> tasks, string userGid)
    {
        WriteSnapshot(outputPath, (w, memos) =>
        {
            w.WriteLine("# Asana Tasks: Personal / Uncategorized");
            w.WriteLine($"Last Sync: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            w.WriteLine();
            w.WriteLine("> このファイルは C# 実装により自動生成されます。");
            w.WriteLine("> 'Memo area' 以下の記述は保持されます。");
            w.WriteLine();

            tasks = DeduplicateTasks(tasks);
            var inProgress = tasks.Where(t => !t.Completed).OrderBy(t => TaskSortKey(t, userGid)).ToList();
            var completed = tasks.Where(t => t.Completed).ToList();

            w.WriteLine("## In Progress");
            w.WriteLine();
            if (inProgress.Count > 0)
            {
                foreach (var task in inProgress)
                    WriteTaskLine(w, task, ClassifyTaskRole(task, userGid), memos, userGid);
            }
            else
            {
                w.WriteLine("(no tasks)");
                w.WriteLine();
            }

            w.WriteLine("## Completed (recent)");
            w.WriteLine();
            if (completed.Count > 0)
            {
                foreach (var task in completed)
                    WriteTaskLine(w, task, ClassifyTaskRole(task, userGid), memos, userGid);
            }
            else
            {
                w.WriteLine("(no tasks)");
            }
        });
    }

    private static void WriteWorkstreamFile(
        string outputPath,
        string projectName,
        string workstreamId,
        List<AsanaTask> tasks,
        string userGid)
    {
        WriteSnapshot(outputPath, (w, memos) =>
        {
            w.WriteLine($"# Asana Tasks: {projectName} / {workstreamId}");
            w.WriteLine($"Last Sync: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            w.WriteLine();
            w.WriteLine("> This file is auto-generated by Asana Sync.");
            w.WriteLine("> Memo areas are preserved.");
            w.WriteLine();

            tasks = DeduplicateTasks(tasks);
            var inProgress = tasks.Where(t => !t.Completed).OrderBy(t => TaskSortKey(t, userGid)).ToList();
            var completed = tasks.Where(t => t.Completed).ToList();

            w.WriteLine("## In Progress");
            w.WriteLine();
            if (inProgress.Count > 0)
            {
                foreach (var task in inProgress)
                    WriteTaskLine(w, task, ClassifyTaskRole(task, userGid), memos, userGid);
            }
            else
            {
                w.WriteLine("(no tasks)");
                w.WriteLine();
            }

            w.WriteLine("## Completed (recent)");
            w.WriteLine();
            if (completed.Count > 0)
            {
                foreach (var task in completed)
                    WriteTaskLine(w, task, ClassifyTaskRole(task, userGid), memos, userGid);
            }
            else
            {
                w.WriteLine("(no tasks)");
            }
        });
    }

    private static SplitResult SplitWorkstreamTasks(ProjectData projData)
    {
        var rootSections = new List<ProjectSection>();
        var rootPersonal = new List<AsanaTask>();
        var wsTasks = new Dictionary<string, List<AsanaTask>>(StringComparer.OrdinalIgnoreCase);

        foreach (var sec in projData.Sections)
        {
            var rootTasks = new List<AsanaTask>();
            foreach (var task in sec.Tasks)
            {
                var wsId = ResolveWorkstreamId(task, projData.Project);
                if (string.IsNullOrWhiteSpace(wsId))
                {
                    rootTasks.Add(task);
                    continue;
                }

                if (!wsTasks.TryGetValue(wsId, out var list))
                {
                    list = [];
                    wsTasks[wsId] = list;
                }
                list.Add(task);
            }

            if (rootTasks.Count > 0)
                rootSections.Add(new ProjectSection(sec.ProjectName, sec.ProjectGid, rootTasks));
        }

        foreach (var task in projData.PersonalTasks)
        {
            var wsId = ResolveWorkstreamId(task, projData.Project);
            if (string.IsNullOrWhiteSpace(wsId))
            {
                rootPersonal.Add(task);
                continue;
            }

            if (!wsTasks.TryGetValue(wsId, out var list))
            {
                list = [];
                wsTasks[wsId] = list;
            }
            list.Add(task);
        }

        return new SplitResult(rootSections, rootPersonal, wsTasks);
    }

    private static string? ResolveWorkstreamId(AsanaTask task, DiscoveredProject project)
    {
        // 1) タスク側 custom field (例: workstream-id) を優先
        var fromField = GetCustomFieldValue(task, project.WorkstreamFieldName);
        var normalizedFromField = NormalizeWorkstreamId(fromField);
        if (!string.IsNullOrWhiteSpace(normalizedFromField))
            return normalizedFromField;

        // 2) Asana project gid -> workstream-id マッピング
        if (!string.IsNullOrWhiteSpace(task.SourceProjectGid)
            && project.WorkstreamProjectMap.TryGetValue(task.SourceProjectGid, out var mapped))
        {
            return NormalizeWorkstreamId(mapped);
        }

        return null;
    }

    internal static string? NormalizeWorkstreamId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
        s = Regex.Replace(s, "-{2,}", "-").Trim('-');
        return WorkstreamIdRx.IsMatch(s) ? s : null;
    }

    private static void WriteGlobalSummary(
        string outputPath,
        List<SummaryProjectData> allProjects,
        List<AsanaTask> personalTasks,
        string userGid)
    {
        var memos = LoadExistingMemos(outputPath);
        var outputDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(outputDir))
            Directory.CreateDirectory(outputDir);

        using var w = new StreamWriter(outputPath, false, new UTF8Encoding(false));
        w.WriteLine("# Asana Tasks View (All Projects)");
        w.WriteLine($"Last Sync: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        w.WriteLine("> このファイルは C# 実装により自動生成されます。");
        w.WriteLine("> 各案件の詳細は個別の tasks.md を参照してください。");
        w.WriteLine("> 'Memo area' 以下の記述は保持されます。");
        w.WriteLine();

        w.WriteLine("## 目次");
        w.WriteLine();
        foreach (var p in allProjects)
        {
            var inProgressCount = p.Sections.Sum(s => s.Tasks.Count(t => !t.Completed))
                + p.PersonalTasks.Count(t => !t.Completed);
            var anchor = p.ProjectName.Replace(" ", "-")
                .Replace("(", "").Replace(")", "")
                .Replace("[", "").Replace("]", "");
            w.WriteLine($"- [{p.ProjectName}](#{anchor}) (In Progress: {inProgressCount})");
        }
        if (personalTasks.Count > 0)
            w.WriteLine($"- [Personal / Uncategorized](#personal--uncategorized) (In Progress: {personalTasks.Count(t => !t.Completed)})");

        w.WriteLine();
        w.WriteLine("---");
        w.WriteLine();

        foreach (var p in allProjects)
        {
            w.WriteLine($"## {p.ProjectName}");
            w.WriteLine();

            var allTasks = new List<AsanaTask>();
            foreach (var sec in p.Sections) allTasks.AddRange(sec.Tasks);
            allTasks.AddRange(p.PersonalTasks);
            allTasks = DeduplicateTasks(allTasks);

            var inProgress = allTasks.Where(t => !t.Completed).OrderBy(t => TaskSortKey(t, userGid)).ToList();
            if (inProgress.Count > 0)
            {
                foreach (var task in inProgress)
                    WriteTaskLine(w, task, ClassifyTaskRole(task, userGid), memos, userGid);
            }
            else
            {
                w.WriteLine("(タスクなし)");
                w.WriteLine();
            }

            w.WriteLine();
        }

        if (personalTasks.Count > 0)
        {
            w.WriteLine("## Personal / Uncategorized");
            w.WriteLine();
            var inProgress = personalTasks.Where(t => !t.Completed)
                .OrderBy(t => TaskSortKey(t, userGid))
                .ToList();
            if (inProgress.Count > 0)
            {
                foreach (var task in inProgress)
                    WriteTaskLine(w, task, ClassifyTaskRole(task, userGid), memos, userGid);
            }
            else
            {
                w.WriteLine("(タスクなし)");
            }
            w.WriteLine();
        }
    }

    private static void WriteProjectSection(
        StreamWriter w,
        string projectName,
        string? projectGid,
        List<AsanaTask> tasks,
        string userGid,
        Dictionary<string, string> memos)
    {
        if (!string.IsNullOrWhiteSpace(projectGid))
            w.WriteLine($"## [{projectName}](https://app.asana.com/0/{projectGid}/list)");
        else
            w.WriteLine($"## {projectName}");
        w.WriteLine();

        tasks = DeduplicateTasks(tasks);
        var inProgress = tasks.Where(t => !t.Completed).OrderBy(t => TaskSortKey(t, userGid)).ToList();
        var completed = tasks.Where(t => t.Completed).ToList();

        w.WriteLine("### In Progress");
        w.WriteLine();
        if (inProgress.Count > 0)
        {
            foreach (var task in inProgress)
                WriteTaskLine(w, task, ClassifyTaskRole(task, userGid), memos, userGid);
        }
        else
        {
            w.WriteLine("(no tasks)");
            w.WriteLine();
        }

        w.WriteLine("### Completed (recent)");
        w.WriteLine();
        if (completed.Count > 0)
        {
            foreach (var task in completed)
                WriteTaskLine(w, task, ClassifyTaskRole(task, userGid), memos, userGid);
        }
        else
        {
            w.WriteLine("(no tasks)");
        }
        w.WriteLine();
    }

    private static void WriteTaskLine(
        StreamWriter w,
        AsanaTask task,
        string role,
        Dictionary<string, string> existingMemos,
        string userGid = "")
    {
        var gid = task.Gid;
        var check = task.Completed ? "x" : " ";
        var due = string.IsNullOrWhiteSpace(task.DueOn) ? "" : $" (Due: {task.DueOn})";
        if (!string.IsNullOrEmpty(task.DueAt)) due += $" <!-- due_at:{task.DueAt} -->";
        var roleTag = string.IsNullOrWhiteSpace(role) ? "" : $"[{role}] ";
        var anken = GetCustomFieldValue(task, "Project");
        var ankenTag = string.IsNullOrWhiteSpace(anken) ? "" : $"[{anken}] ";
        var priority = !task.Completed ? GetCustomFieldValue(task, "Priority") : null;
        var priorityTag = string.IsNullOrWhiteSpace(priority) ? "" : $" [{priority}]";
        var completedTag = "";
        if (task.Completed && !string.IsNullOrWhiteSpace(task.CompletedAt)
            && DateTime.TryParse(task.CompletedAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var completedDt))
        {
            completedTag = $" <!-- completed: {completedDt.ToLocalTime():yyyy-MM-dd} -->";
        }
        w.WriteLine($"- [{check}] {roleTag}{ankenTag}{task.Name}{due}{priorityTag} [[Asana](https://app.asana.com/0/0/{gid})]{completedTag}");

        var notes = (task.Notes ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(notes))
        {
            var lines = notes.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var maxLines = task.Completed ? 3 : 10;
            if (lines.Length > maxLines)
                lines = [.. lines.Take(maxLines), "..."];

            foreach (var line in lines)
                w.WriteLine(string.IsNullOrEmpty(line) ? "    >" : $"    > {line}");
        }

        if (task.SubtasksData.Count > 0)
        {
            foreach (var sub in task.SubtasksData)
            {
                var subCheck = sub.Completed ? "x" : " ";
                var subDue = string.IsNullOrWhiteSpace(sub.DueOn) ? "" : $" (Due: {sub.DueOn})";
                if (!string.IsNullOrEmpty(sub.DueAt)) subDue += $" <!-- due_at:{sub.DueAt} -->";
                var subRole = string.IsNullOrWhiteSpace(userGid) ? "" : ClassifyTaskRole(sub, userGid);
                var subRoleTag = string.IsNullOrWhiteSpace(subRole) ? "" : $"[{subRole}] ";
                w.WriteLine($"    - [{subCheck}] {subRoleTag}{sub.Name}{subDue} [[Asana](https://app.asana.com/0/0/{sub.Gid})]");
            }
        }

        if (!task.Completed)
        {
            w.WriteLine($"    - <!-- Memo area for {gid} -->");
            if (existingMemos.TryGetValue(gid, out var memo) && !string.IsNullOrWhiteSpace(memo))
            {
                w.Write(memo);
                if (!memo.EndsWith('\n'))
                    w.WriteLine();
            }
            else
            {
                w.WriteLine();
            }
        }
    }

    private static (int roleOrder, string due) TaskSortKey(AsanaTask task, string userGid)
    {
        var roleOrder = ClassifyTaskRole(task, userGid) switch
        {
            "Owner" => 0,
            "Collab" => 1,
            _ => 2
        };
        var due = string.IsNullOrWhiteSpace(task.DueOn) ? "9999-99-99" : task.DueOn;
        return (roleOrder, due);
    }

    private sealed class AsanaTask
    {
        [JsonPropertyName("gid")]
        public string Gid { get; set; } = "";

        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("completed")]
        public bool Completed { get; set; }

        [JsonPropertyName("completed_at")]
        public string? CompletedAt { get; set; }  // "2026-03-20T12:00:00.000Z" or null

        [JsonPropertyName("due_at")]
        public string? DueAt { get; set; }
        [JsonPropertyName("due_on")]
        public string? DueOn { get; set; }

        [JsonPropertyName("assignee")]
        public AsanaUser? Assignee { get; set; }

        [JsonPropertyName("followers")]
        public List<AsanaUser> Followers { get; set; } = [];

        [JsonPropertyName("notes")]
        public string? Notes { get; set; }

        [JsonPropertyName("custom_fields")]
        public List<AsanaCustomField> CustomFields { get; set; } = [];

        [JsonPropertyName("num_subtasks")]
        public int NumSubtasks { get; set; }

        public string? SourceProjectGid { get; set; }
        public List<AsanaTask> SubtasksData { get; set; } = [];
    }

    private sealed class AsanaUser
    {
        [JsonPropertyName("gid")]
        public string Gid { get; set; } = "";

        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private sealed class AsanaCustomField
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("text_value")]
        public string? TextValue { get; set; }

        [JsonPropertyName("enum_value")]
        public AsanaEnumValue? EnumValue { get; set; }

        [JsonPropertyName("number_value")]
        public decimal? NumberValue { get; set; }
    }

    private sealed class AsanaEnumValue
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private sealed record DiscoveredProject(
        string Name,
        string Tier,
        string Category,
        string BoxPath,
        string RelativePath,
        List<string> AsanaProjectGids,
        List<string> AnkenAliases,
        Dictionary<string, string> WorkstreamProjectMap,
        string WorkstreamFieldName,
        bool HasAsanaConfigFile)
    {
        public string HiddenKey => $"{Name}|{Tier}|{Category}";
    }
    // ===== Team Sync =====

    /// <summary>
    /// Manager View 用チームタスク同期。team-tasks.md をプロジェクトディレクトリに出力する。
    /// </summary>
    public async Task RunTeamSyncAsync(
        string obsidianProjectPath,
        string projectName,
        Models.TeamViewConfig teamView,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        void Log(string line) => log?.Invoke(line + Environment.NewLine);

        var asanaGlobal = _configService.LoadAsanaGlobalConfig();

        var token = Environment.GetEnvironmentVariable("ASANA_TOKEN");
        if (string.IsNullOrWhiteSpace(token)) token = asanaGlobal.AsanaToken;
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("ASANA_TOKEN required.");

        var userGid = Environment.GetEnvironmentVariable("ASANA_USER_GID");
        if (string.IsNullOrWhiteSpace(userGid)) userGid = asanaGlobal.UserGid;
        if (string.IsNullOrWhiteSpace(userGid))
            throw new InvalidOperationException("user_gid required in asana_global.json.");

        // 全対象 GID を収集
        var allGids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in teamView.ProjectGids.Where(g => !string.IsNullOrWhiteSpace(g))) allGids.Add(g);
        foreach (var gids in teamView.WorkstreamProjectGids.Values)
            foreach (var g in gids.Where(g => !string.IsNullOrWhiteSpace(g))) allGids.Add(g);

        if (allGids.Count == 0)
        {
            Log("No team_view project GIDs configured.");
            return;
        }

        // Membership チェック (キャッシュ付き)
        Log("[1/3] Checking project memberships...");
        var cachePath = Path.Combine(obsidianProjectPath, "team_membership_cache.json");
        var (cache, cacheValid) = LoadMembershipCache(cachePath);
        var accessible = new List<string>();
        var cacheUpdated = false;
        foreach (var gid in allGids)
        {
            ct.ThrowIfCancellationRequested();
            if (cacheValid && cache.TryGetValue(gid, out bool cached))
            {
                Log($"  {gid}: {(cached ? "member (cached)" : "not member (cached)")}");
                if (cached) accessible.Add(gid);
            }
            else
            {
                var isMember = await CheckMembershipAsync(gid, userGid, token, Log, ct);
                cache[gid] = isMember;
                cacheUpdated = true;
                Log($"  {gid}: {(isMember ? "member" : "not member")}");
                if (isMember) accessible.Add(gid);
            }
        }
        if (cacheUpdated)
            SaveMembershipCache(cachePath, cache);

        if (accessible.Count == 0)
        {
            Log("No accessible projects (membership check failed for all GIDs).");
            return;
        }

        // タスク取得
        Log($"[2/3] Fetching tasks from {accessible.Count} project(s)...");
        var projectDataMap = new Dictionary<string, (string Name, List<AsanaTask> Tasks)>(StringComparer.OrdinalIgnoreCase);
        foreach (var gid in accessible)
        {
            ct.ThrowIfCancellationRequested();
            var name = await FetchProjectNameAsync(gid, token, Log, ct);
            Log($"  {name} ({gid})");
            var tasks = await FetchIncompleteTeamTasksAsync(gid, token, Log, ct);
            Log($"    -> {tasks.Count} incomplete tasks");
            projectDataMap[gid] = (name, tasks);
        }

        // team-tasks.md 出力
        Log("[3/3] Writing team-tasks.md...");
        var outputPath = Path.Combine(obsidianProjectPath, "team-tasks.md");
        Directory.CreateDirectory(obsidianProjectPath);
        WriteTeamTasksFile(outputPath, projectName, projectDataMap, teamView, userGid);
        Log($"  Output: {outputPath}");
        Log("Team sync complete!");
    }

    private static async Task<bool> CheckMembershipAsync(
        string projectGid,
        string userGid,
        string token,
        Action<string> log,
        CancellationToken ct)
    {
        try
        {
            var url = $"https://app.asana.com/api/1.0/projects/{projectGid}/project_memberships?opt_fields=user.gid&limit=100";
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return false;
            var raw = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("data", out var data)) return false;
            foreach (var member in data.EnumerateArray())
            {
                if (member.TryGetProperty("user", out var user) &&
                    user.TryGetProperty("gid", out var gid) &&
                    gid.GetString() == userGid)
                    return true;
            }
        }
        catch (Exception ex)
        {
            log($"  WARNING: membership check failed for {projectGid}: {ex.Message}");
        }
        return false;
    }

    private sealed class MembershipCache
    {
        [JsonPropertyName("checked_at")]
        public string CheckedAt { get; set; } = "";

        [JsonPropertyName("memberships")]
        public Dictionary<string, bool> Memberships { get; set; } = [];
    }

    private static (Dictionary<string, bool> cache, bool valid) LoadMembershipCache(string path)
    {
        if (!File.Exists(path)) return ([], false);
        try
        {
            var content = File.ReadAllText(path, Encoding.UTF8);
            var obj = JsonSerializer.Deserialize<MembershipCache>(content, JsonOptions);
            if (obj == null) return ([], false);
            if (!DateTime.TryParse(obj.CheckedAt, out var checkedAt)) return ([], false);
            var valid = (DateTime.UtcNow - checkedAt.ToUniversalTime()).TotalHours < 24;
            return (obj.Memberships, valid);
        }
        catch { return ([], false); }
    }

    private static void SaveMembershipCache(string path, Dictionary<string, bool> cache)
    {
        try
        {
            var obj = new MembershipCache
            {
                CheckedAt = DateTime.UtcNow.ToString("O"),
                Memberships = cache
            };
            var dir = Path.GetDirectoryName(path)!;
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(obj, JsonOptions), new UTF8Encoding(false));
        }
        catch { /* ignore cache write errors */ }
    }

    private static async Task<List<AsanaTask>> FetchIncompleteTeamTasksAsync(
        string projectGid,
        string token,
        Action<string> log,
        CancellationToken ct)
    {
        var query = new Dictionary<string, string>
        {
            ["project"] = projectGid,
            ["opt_fields"] =
                "name,completed,due_on,due_at,assignee,assignee.name,assignee.gid,gid," +
                "projects,projects.name,followers,followers.gid",
            ["completed_since"] = "now"
        };
        return await FetchPagedTasksAsync("https://app.asana.com/api/1.0/tasks", query, token, log, ct);
    }

    private static void WriteTeamTasksFile(
        string outputPath,
        string projectName,
        Dictionary<string, (string Name, List<AsanaTask> Tasks)> projectDataMap,
        Models.TeamViewConfig teamView,
        string selfUserGid)
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");

        // 全タスクを担当者別にグループ化 (自分は除外)
        var memberTasks = new Dictionary<string, List<(AsanaTask task, string projectName)>>(StringComparer.Ordinal);
        var unassigned = new List<(AsanaTask task, string projectName)>();

        foreach (var (gid, (projName, tasks)) in projectDataMap)
        {
            foreach (var task in tasks.Where(t => !t.Completed))
            {
                // 自分のタスクは除外
                if (!string.IsNullOrWhiteSpace(selfUserGid) && task.Assignee?.Gid == selfUserGid)
                    continue;

                // 自分がコラボレーター(フォロワー)に含まれていないタスクは除外
                if (!string.IsNullOrWhiteSpace(selfUserGid) &&
                    !task.Followers.Any(f => f.Gid == selfUserGid))
                    continue;

                var assignee = task.Assignee?.Name;
                if (string.IsNullOrWhiteSpace(assignee))
                {
                    unassigned.Add((task, projName));
                }
                else
                {
                    if (!memberTasks.TryGetValue(assignee, out var list))
                    {
                        list = [];
                        memberTasks[assignee] = list;
                    }
                    list.Add((task, projName));
                }
            }
        }

        using var w = new StreamWriter(outputPath, false, new UTF8Encoding(false));
        w.WriteLine($"# Team Tasks: {projectName}");
        w.WriteLine($"Last Sync: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        w.WriteLine();

        // 担当者をタスク数の多い順に並べる
        var sortedMembers = memberTasks
            .OrderByDescending(kv => kv.Value.Count)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var (member, taskList) in sortedMembers)
        {
            w.WriteLine($"## {member}");
            var sorted = taskList
                .OrderBy(x => string.IsNullOrWhiteSpace(x.task.DueOn) ? "9999-99-99" : x.task.DueOn)
                .ToList();
            foreach (var (task, projName) in sorted)
            {
                WriteTeamTaskLine(w, task, projName, today);
            }
            w.WriteLine();
        }

        if (unassigned.Count > 0)
        {
            w.WriteLine("## Unassigned");
            var sorted = unassigned
                .OrderBy(x => string.IsNullOrWhiteSpace(x.task.DueOn) ? "9999-99-99" : x.task.DueOn)
                .ToList();
            foreach (var (task, projName) in sorted)
            {
                WriteTeamTaskLine(w, task, projName, today);
            }
            w.WriteLine();
        }
    }

    private static void WriteTeamTaskLine(StreamWriter w, AsanaTask task, string projName, string today)
    {
        var gid = task.Gid;
        var due = string.IsNullOrWhiteSpace(task.DueOn) ? "" : $" (Due: {task.DueOn})";
        var overdue = !string.IsNullOrWhiteSpace(task.DueOn) && string.CompareOrdinal(task.DueOn, today) < 0
            ? " ⚠" : "";
        w.WriteLine($"- [ ] {task.Name}{due}{overdue} [{projName}] [[Asana](https://app.asana.com/0/0/{gid})]");
    }

    private sealed record SplitResult(
        List<ProjectSection> RootSections,
        List<AsanaTask> RootPersonalTasks,
        Dictionary<string, List<AsanaTask>> WorkstreamTasks);

    private sealed class ProjectData
    {
        public DiscoveredProject Project { get; }
        public List<ProjectSection> Sections { get; }
        public List<AsanaTask> PersonalTasks { get; }

        public ProjectData(DiscoveredProject project, List<ProjectSection> sections, List<AsanaTask> personalTasks)
        {
            Project = project;
            Sections = sections;
            PersonalTasks = personalTasks;
        }
    }

    private sealed record ProjectSection(string ProjectName, string ProjectGid, List<AsanaTask> Tasks);
    private sealed record SummaryProjectData(string ProjectName, List<ProjectSection> Sections, List<AsanaTask> PersonalTasks);
}
