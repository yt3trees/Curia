using System.IO;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Curia.Models;

namespace Curia.Services;

public record BoxOnlyProjectCandidate(
    string Name,
    string Tier,
    string Category,
    string BoxPath,
    List<string> ExternalSharedPaths)
{
    public string DisplayName => Category == "domain"
        ? (Tier == "mini" ? $"{Name} [Domain][Mini]" : $"{Name} [Domain]")
        : (Tier == "mini" ? $"{Name} [Mini]" : Name);
}

public class ProjectDiscoveryService
{
    private readonly ConfigService _configService;

    private readonly object _cacheLock = new();
    private List<ProjectInfo>? _cache;
    private long _cacheTimestampMs;
    private long _cacheGeneration;
    private long _scanIdCounter;
    private Task<List<ProjectInfo>>? _inFlightTask;
    private long _inFlightGeneration;
    private long _inFlightScanId;
    private bool _inFlightIsForce;
    private const int CacheTtlSeconds = 300; // 5 minutes
    private const long CacheTtlMilliseconds = CacheTtlSeconds * 1000L;
    internal const int DefaultMaxGitScanDepth = 6;

    private static readonly HashSet<string> ExcludedGitScanDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "node_modules",
        "bin",
        "obj",
        ".vs",
        "packages",
        "TestResults",
        ".venv",
        "venv",
        "__pycache__",
        ".idea",
        ".next",
        ".nuxt",
        ".cache",
        ".gradle",
        ".pytest_cache",
        ".mypy_cache",
        ".ruff_cache",
        ".tox",
        ".terraform",
        "bower_components",
        ".nuget",
    };

    public ProjectDiscoveryService(ConfigService configService)
    {
        _configService = configService;
    }

    public Task<List<ProjectInfo>> GetProjectInfoListAsync(bool force = false, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<List<ProjectInfo>>(ct);

        Task<List<ProjectInfo>> scanTask;
        lock (_cacheLock)
        {
            if (!force && IsCacheValidLocked())
                return Task.FromResult(_cache!);

            scanTask = GetOrStartScanTaskLocked(force);
        }

        return ct.CanBeCanceled ? scanTask.WaitAsync(ct) : scanTask;
    }

    public List<ProjectInfo> GetProjectInfoList(bool force = false)
    {
        Task<List<ProjectInfo>> scanTask;
        lock (_cacheLock)
        {
            if (!force && IsCacheValidLocked())
                return _cache!;

            scanTask = GetOrStartScanTaskLocked(force);
        }

        return scanTask.GetAwaiter().GetResult();
    }

    public void InvalidateCache()
    {
        lock (_cacheLock)
        {
            _cache = null;
            _cacheTimestampMs = 0;
            _cacheGeneration++;
        }
    }

    private bool IsCacheValidLocked()
        => _cache != null && (Environment.TickCount64 - _cacheTimestampMs) < CacheTtlMilliseconds;

    private Task<List<ProjectInfo>> GetOrStartScanTaskLocked(bool force)
    {
        if (_inFlightTask != null && _inFlightGeneration == _cacheGeneration)
        {
            if (!force || _inFlightIsForce)
                return _inFlightTask;
        }

        if (force)
            _cacheGeneration++;

        var previousTask = _inFlightTask;
        var generation = _cacheGeneration;
        var scanId = ++_scanIdCounter;

        var task = Task.Run(() => ExecuteScanAsync(previousTask, generation, scanId));
        _inFlightTask = task;
        _inFlightGeneration = generation;
        _inFlightScanId = scanId;
        _inFlightIsForce = force;
        return task;
    }

    private async Task<List<ProjectInfo>> ExecuteScanAsync(
        Task<List<ProjectInfo>>? previousTask,
        long generation,
        long scanId)
    {
        try
        {
            if (previousTask != null)
            {
                try
                {
                    await previousTask.ConfigureAwait(false);
                }
                catch
                {
                    // 先行スキャンの例外は先行呼び出し元へ返るため、後続スキャンを継続する
                }
            }

            var result = await ScanProjectsAsync().ConfigureAwait(false);

            lock (_cacheLock)
            {
                if (generation == _cacheGeneration)
                {
                    _cache = result;
                    _cacheTimestampMs = Environment.TickCount64;
                }
            }

            return result;
        }
        finally
        {
            lock (_cacheLock)
            {
                if (_inFlightScanId == scanId)
                {
                    _inFlightTask = null;
                    _inFlightIsForce = false;
                }
            }
        }
    }

    // =====================================================================
    // Phase 5: PowerShell スクリプトのネイティブ移植
    // =====================================================================

    /// <summary>
    /// 指定されたプロジェクトの整合性チェックを行う (check_project.ps1 移植)
    /// </summary>
    public async Task<ProjectCheckResult> CheckProjectAsync(ProjectInfo project)
    {
        return await Task.Run(() =>
        {
            var result = new ProjectCheckResult { ProjectName = project.Name, ProjectPath = project.Path };
            CheckDir(result, "Root Directory", project.Path, true);
            CheckDir(result, "AI Context Directory (_ai-context)", project.AiContextPath, true);
            CheckJunction(result, "shared", Path.Combine(project.Path, "shared"), true);
            CheckJunction(result, "obsidian_notes", Path.Combine(project.AiContextPath, "obsidian_notes"), false);
            CheckJunction(result, "context (Junction to Obsidian)", project.AiContextContentPath, true);
            CheckFile(result, "current_focus.md", Path.Combine(project.AiContextContentPath, "current_focus.md"), true);
            CheckFile(result, "project_summary.md", Path.Combine(project.AiContextContentPath, "project_summary.md"), true);
            CheckFile(result, "file_map.md", Path.Combine(project.AiContextContentPath, "file_map.md"), false);
            CheckFile(result, "CLAUDE.md", Path.Combine(project.Path, "CLAUDE.md"), false);
            CheckFile(result, "AGENTS.md", Path.Combine(project.Path, "AGENTS.md"), false);
            var mapping = Path.Combine(project.AiContextPath, "curia.local.md");
            if (File.Exists(mapping))
            {
                CheckFile(result, "Curia local mapping", mapping, true);
                CheckFile(result, "Copilot instructions", Path.Combine(project.Path, ".github", "copilot-instructions.md"), false);
                foreach (var name in new[] { "curia-resume", "curia-remember" })
                    CheckFile(result, name, Path.Combine(project.Path, ".claude", "skills", name, "SKILL.md"), false);
            }
            return result;
        });
    }

    /// <summary>
    /// 指定されたプロジェクトをアーカイブフォルダへ移動する (archive_project.ps1 移植)
    /// </summary>
    /// <summary>アーカイブ (toTier が null) かTierの変換で動くフォルダーを、元と先の組で返す。何も動かさない。</summary>
    public IReadOnlyList<(string From, string To)> GetProjectMoves(ProjectInfo project, string? toTier)
    {
        var paths = _configService.LoadSettings();
        var category = project.Category == "domain" ? "_domains" : "";
        var from = project.Tier == "mini" ? Path.Combine(category, "_mini", project.Name) : Path.Combine(category, project.Name);
        var to = toTier == null ? Path.Combine("_archive", from)
            : toTier == "mini" ? Path.Combine(category, "_mini", project.Name)
            : Path.Combine(category, project.Name);
        var obsidian = Environment.ExpandEnvironmentVariables(paths.ObsidianVaultRoot);
        var moves = new List<(string From, string To)>();
        foreach (var root in new[] { Environment.ExpandEnvironmentVariables(paths.LocalProjectsRoot), Environment.ExpandEnvironmentVariables(paths.CloudSyncRoot) })
            moves.Add((Path.Combine(root, from), Path.Combine(root, to)));
        if (project.Name != "_INHOUSE")
            moves.Add((Path.Combine(obsidian, "Projects", from), Path.Combine(obsidian, "Projects", to)));
        else if (toTier == null)
            moves.Add((Path.Combine(obsidian, "_INHOUSE"), Path.Combine(obsidian, "_archive", "_INHOUSE")));
        return moves.Where(m => Directory.Exists(m.From)).ToList();
    }

    public async Task<ProjectArchiveResult> ArchiveProjectAsync(ProjectInfo project, bool dryRun)
    {
        return await Task.Run(() =>
        {
            var result = new ProjectArchiveResult { Success = true };
            var paths = _configService.LoadSettings();
            var localRoot = Environment.ExpandEnvironmentVariables(paths.LocalProjectsRoot);
            var syncRoot = Environment.ExpandEnvironmentVariables(paths.CloudSyncRoot);
            var obsidianRoot = Environment.ExpandEnvironmentVariables(paths.ObsidianVaultRoot);

            string categoryPrefix = project.Category == "domain" ? "_domains" : "";
            string projectSubPath = project.Tier == "mini" ? Path.Combine(categoryPrefix, "_mini", project.Name) : Path.Combine(categoryPrefix, project.Name);
            string archiveSubPath = project.Tier == "mini" ? Path.Combine("_archive", categoryPrefix, "_mini", project.Name) : Path.Combine("_archive", categoryPrefix, project.Name);

            string docRoot = Path.Combine(localRoot, projectSubPath);
            string boxShared = Path.Combine(syncRoot, projectSubPath);
            string obsidianProject = project.Name == "_INHOUSE" ? Path.Combine(obsidianRoot, "_INHOUSE") : Path.Combine(obsidianRoot, "Projects", projectSubPath);

            string localArchive = Path.Combine(localRoot, archiveSubPath);
            string boxArchive = Path.Combine(syncRoot, archiveSubPath);
            string obsidianArchive = project.Name == "_INHOUSE" ? Path.Combine(obsidianRoot, "_archive", "_INHOUSE") : Path.Combine(obsidianRoot, "Projects", archiveSubPath);

            if (Directory.Exists(localArchive) || Directory.Exists(boxArchive) || Directory.Exists(obsidianArchive))
            {
                result.Success = false;
                result.Message = "Archive destination already exists.";
                return result;
            }

            if (!dryRun)
            {
                RemoveJunctionInternal(Path.Combine(docRoot, "shared"));
                RemoveJunctionInternal(Path.Combine(project.AiContextPath, "obsidian_notes"));
                RemoveJunctionInternal(project.AiContextContentPath);
                
                MoveFolderInternal(boxShared, boxArchive, result.Logs);
                MoveFolderInternal(obsidianProject, obsidianArchive, result.Logs);
                MoveFolderInternal(docRoot, localArchive, result.Logs);
                result.Logs.Add("Archive complete.");
            }
            else
            {
                result.Logs.Add("[DRY RUN] Would move folders to _archive/");
            }
            return result;
        });
    }

    /// <summary>
    /// プロジェクトの Tier を変換する (convert_tier.ps1 移植)
    /// </summary>
    public async Task<ProjectConvertResult> ConvertProjectTierAsync(ProjectInfo project, string toTier, bool dryRun)
    {
        return await Task.Run(() =>
        {
            var result = new ProjectConvertResult { Success = true };

            if (string.Equals(project.Name, "_INHOUSE", StringComparison.OrdinalIgnoreCase))
            {
                result.Success = false;
                result.Message = "Tier conversion is not supported for _INHOUSE.";
                return result;
            }

            if (string.Equals(project.Tier, toTier, StringComparison.OrdinalIgnoreCase))
            {
                result.Success = false;
                result.Message = $"Project is already in '{toTier}' tier.";
                return result;
            }

            var paths = _configService.LoadSettings();
            var localRoot = Environment.ExpandEnvironmentVariables(paths.LocalProjectsRoot);
            var syncRoot = Environment.ExpandEnvironmentVariables(paths.CloudSyncRoot);
            var obsidianRoot = Environment.ExpandEnvironmentVariables(paths.ObsidianVaultRoot);

            string categoryPrefix = project.Category == "domain" ? "_domains" : "";
            string srcSubPath = project.Tier == "mini" ? Path.Combine(categoryPrefix, "_mini", project.Name) : Path.Combine(categoryPrefix, project.Name);
            string dstSubPath = toTier == "mini" ? Path.Combine(categoryPrefix, "_mini", project.Name) : Path.Combine(categoryPrefix, project.Name);

            string srcLocal = Path.Combine(localRoot, srcSubPath);
            string dstLocal = Path.Combine(localRoot, dstSubPath);
            string srcBox = Path.Combine(syncRoot, srcSubPath);
            string dstBox = Path.Combine(syncRoot, dstSubPath);
            string srcObsidian = Path.Combine(obsidianRoot, "Projects", srcSubPath);
            string dstObsidian = Path.Combine(obsidianRoot, "Projects", dstSubPath);

            static string NormalizePath(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            static bool SamePath(string a, string b) => string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);

            if (SamePath(srcLocal, dstLocal) || SamePath(srcBox, dstBox) || SamePath(srcObsidian, dstObsidian))
            {
                result.Success = false;
                result.Message = "Source and destination paths are identical.";
                return result;
            }

            if (Directory.Exists(dstLocal) || File.Exists(dstLocal))
            {
                result.Success = false;
                result.Message = $"Local destination already exists: {dstLocal}";
                return result;
            }
            if (Directory.Exists(dstBox) || File.Exists(dstBox))
            {
                result.Success = false;
                result.Message = $"Box destination already exists: {dstBox}";
                return result;
            }
            if (Directory.Exists(dstObsidian) || File.Exists(dstObsidian))
            {
                result.Success = false;
                result.Message = $"Obsidian destination already exists: {dstObsidian}";
                return result;
            }

            if (!dryRun)
            {
                var junctionSpecs = new (string RelLink, string SrcTarget, string DstTarget)[]
                {
                    ("shared", srcBox, dstBox),
                    (Path.Combine("_ai-context", "obsidian_notes"), srcObsidian, dstObsidian),
                    (Path.Combine("_ai-context", "context"), Path.Combine(srcObsidian, "ai-context"), Path.Combine(dstObsidian, "ai-context")),
                    (".claude", Path.Combine(srcBox, ".claude"), Path.Combine(dstBox, ".claude")),
                    (".codex", Path.Combine(srcBox, ".codex"), Path.Combine(dstBox, ".codex")),
                    (".agents", Path.Combine(srcBox, ".agents"), Path.Combine(dstBox, ".agents")),
                    (".github", Path.Combine(srcBox, ".github"), Path.Combine(dstBox, ".github")),
                };

                var removedJunctions = new List<(string LinkPath, string TargetPath)>();
                var movedFolders = new List<(string Src, string Dst)>();

                try
                {
                    foreach (var spec in junctionSpecs)
                    {
                        var linkPath = Path.Combine(srcLocal, spec.RelLink);
                        if (Directory.Exists(linkPath) && (new DirectoryInfo(linkPath).Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            RemoveJunctionInternal(linkPath);
                            removedJunctions.Add((linkPath, spec.SrcTarget));
                        }
                    }

                    foreach (var (src, dst) in new[] { (srcBox, dstBox), (srcObsidian, dstObsidian), (srcLocal, dstLocal) })
                    {
                        if (Directory.Exists(src))
                        {
                            MoveFolderInternal(src, dst, result.Logs);
                            movedFolders.Add((src, dst));
                        }
                    }

                    if (toTier == "full") Directory.CreateDirectory(Path.Combine(dstLocal, "_ai-workspace"));

                    foreach (var spec in junctionSpecs)
                        CreateJunctionInternal(Path.Combine(dstLocal, spec.RelLink), spec.DstTarget);

                    result.Logs.Add($"Converted to {toTier}.");
                }
                catch (Exception ex)
                {
                    result.Success = false;
                    result.Message = ex.Message;
                    result.Logs.Add($"[ERROR] Conversion failed: {ex.Message}");
                    result.Logs.Add("Attempting rollback...");

                    for (int i = movedFolders.Count - 1; i >= 0; i--)
                    {
                        var (src, dst) = movedFolders[i];
                        try
                        {
                            if (Directory.Exists(dst) && !Directory.Exists(src))
                            {
                                Directory.Move(dst, src);
                                result.Logs.Add($"  Rolled back: {Path.GetFileName(src)}");
                            }
                        }
                        catch (Exception rbEx)
                        {
                            result.Logs.Add($"  [WARN] Rollback move failed for {src}: {rbEx.Message}");
                        }
                    }

                    foreach (var (linkPath, targetPath) in removedJunctions)
                    {
                        try
                        {
                            CreateJunctionInternal(linkPath, targetPath);
                        }
                        catch (Exception rbEx)
                        {
                            result.Logs.Add($"  [WARN] Rollback junction failed for {linkPath}: {rbEx.Message}");
                        }
                    }
                }
            }
            return result;
        });
    }

    /// <summary>
    /// 新規プロジェクトのセットアップ (setup_project.ps1 移植)
    /// </summary>
    public async Task<ProjectSetupResult> SetupProjectAsync(string projectName, string tier, string category, string[] externalSharedPaths)
    {
        return await Task.Run(() =>
        {
            var result = new ProjectSetupResult { Success = true };
            var paths = _configService.LoadSettings();
            var localRoot = Environment.ExpandEnvironmentVariables(paths.LocalProjectsRoot);
            var syncRoot = Environment.ExpandEnvironmentVariables(paths.CloudSyncRoot);
            var obsidianRoot = Environment.ExpandEnvironmentVariables(paths.ObsidianVaultRoot);

            string categoryPrefix = category == "domain" ? "_domains" : "";
            string subPath = tier == "mini" ? Path.Combine(categoryPrefix, "_mini", projectName) : Path.Combine(categoryPrefix, projectName);

            string docRoot = Path.Combine(localRoot, subPath);
            string boxShared = Path.Combine(syncRoot, subPath);
            string obsidianProject = projectName == "_INHOUSE" ? Path.Combine(obsidianRoot, "_INHOUSE") : Path.Combine(obsidianRoot, "Projects", subPath);

            Directory.CreateDirectory(docRoot);
            Directory.CreateDirectory(Path.Combine(docRoot, "_ai-context"));
            if (tier == "full") Directory.CreateDirectory(Path.Combine(docRoot, "_ai-workspace"));
            Directory.CreateDirectory(Path.Combine(docRoot, "development", "source"));

            Directory.CreateDirectory(boxShared);
            Directory.CreateDirectory(Path.Combine(boxShared, "docs"));
            Directory.CreateDirectory(Path.Combine(boxShared, "_work"));

            Directory.CreateDirectory(obsidianProject);
            var obsidianAiContext = Path.Combine(obsidianProject, "ai-context");
            Directory.CreateDirectory(obsidianAiContext);
            foreach (var folder in new[] { "troubleshooting", "daily", "meetings", "notes" })
            {
                Directory.CreateDirectory(Path.Combine(obsidianProject, folder));
            }

            EnsureAiContextCoreFiles(obsidianAiContext, projectName, tier, result.Logs);

            EnsureJunctionWithLog(Path.Combine(docRoot, "shared"), boxShared, "shared", result.Logs);
            SetupExternalSharedPaths(docRoot, boxShared, externalSharedPaths, result.Logs);
            EnsureJunctionWithLog(Path.Combine(docRoot, "_ai-context", "obsidian_notes"), obsidianProject, "_ai-context/obsidian_notes", result.Logs);
            EnsureJunctionWithLog(Path.Combine(docRoot, "_ai-context", "context"), Path.Combine(obsidianProject, "ai-context"), "_ai-context/context", result.Logs);

            // AGENTS.md / CLAUDE.md
            CreateAiInstructionFiles(projectName, docRoot, boxShared, result.Logs);

            // .git/forCodex (Codex CLI AGENTS.md discovery marker)
            CreateForCodexMarker(boxShared, result.Logs);

            result.Logs.Add("Setup complete.");
            return result;
        });
    }

    // =====================================================================
    // Private Helpers
    // =====================================================================

    private static void SetupExternalSharedPaths(string docRoot, string boxShared, string[] newPaths, List<string> logs)
    {
        var configFile = Path.Combine(boxShared, "external_shared_paths");
        var oldConfigFile = Path.Combine(boxShared, ".external_shared_paths");
        var externalSharedDir = Path.Combine(docRoot, "external_shared");

        // .external_shared_paths → external_shared_paths マイグレーション
        if (File.Exists(oldConfigFile))
        {
            if (!File.Exists(configFile))
            {
                File.Move(oldConfigFile, configFile);
                logs.Add("  Migrated: .external_shared_paths -> external_shared_paths");
            }
            else
            {
                File.Delete(oldConfigFile);
                logs.Add("  Removed old .external_shared_paths (new file already exists)");
            }
        }

        // 既存設定を読み込む
        var existingPaths = File.Exists(configFile)
            ? File.ReadAllLines(configFile).Where(l => !string.IsNullOrWhiteSpace(l)).ToList()
            : [];

        // 新規パスを正規化して既存パスとマージ
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var normalizedNew = newPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim().Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase))
            .ToList();

        List<string> pathsToProcess;
        if (normalizedNew.Count > 0)
        {
            pathsToProcess = existingPaths.Concat(normalizedNew).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            File.WriteAllLines(configFile, pathsToProcess, new System.Text.UTF8Encoding(false));
            logs.Add($"  Saved External Shared Paths to: external_shared_paths");
            if (existingPaths.Count > 0)
                logs.Add($"    (Merged with {existingPaths.Count} existing path(s))");
        }
        else
        {
            pathsToProcess = existingPaths;
        }

        if (pathsToProcess.Count == 0) return;

        // external_shared/ ディレクトリ作成
        if (!Directory.Exists(externalSharedDir))
        {
            Directory.CreateDirectory(externalSharedDir);
            logs.Add("  Created: external_shared/ (Directory)");
        }

        // 各パスのジャンクション作成
        foreach (var savedPath in pathsToProcess)
        {
            var expandedPath = Environment.ExpandEnvironmentVariables(savedPath.Trim());
            var folderName = Path.GetFileName(expandedPath.TrimEnd(Path.DirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(folderName))
            {
                logs.Add($"  [WARN] Could not determine folder name for: {expandedPath}");
                continue;
            }

            var linkPath = Path.Combine(externalSharedDir, folderName);
            if (Directory.Exists(linkPath))
            {
                var info = new DirectoryInfo(linkPath);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    logs.Add($"  OK: external_shared/{folderName}/ -> {expandedPath}");
                else
                    logs.Add($"  [WARN] external_shared/{folderName}/ exists but is not a junction");
            }
            else if (Directory.Exists(expandedPath))
            {
                var created = TryCreateJunction(linkPath, expandedPath);
                if (created.Success)
                    logs.Add($"  Created: external_shared/{folderName}/ -> {expandedPath}");
                else
                    logs.Add($"  [WARN] Failed to create external_shared/{folderName}/ ({created.Reason})");
            }
            else
            {
                logs.Add($"  [WARN] External Shared Folder not found: {expandedPath}");
            }
        }
    }

    private void CreateAiInstructionFiles(string projectName, string docRoot, string boxShared, List<string> logs)
    {
        var boxAgents = Path.Combine(boxShared, "AGENTS.md");
        var boxClaude = Path.Combine(boxShared, "CLAUDE.md");
        var localAgents = Path.Combine(docRoot, "AGENTS.md");
        var localClaude = Path.Combine(docRoot, "CLAUDE.md");

        // BOX: AGENTS.md (アプリ内テンプレートから生成、既存は上書きしない)
        if (!File.Exists(boxAgents))
        {
            var content = ContextCompressionLayerService.BuildAgentsTemplate(projectName);
            File.WriteAllText(boxAgents, content, new System.Text.UTF8Encoding(false));
            logs.Add($"  Created: {boxAgents}");
        }
        else
        {
            logs.Add($"  Exists: {boxAgents}");
        }

        // BOX: CLAUDE.md (@AGENTS.md reference)
        if (!File.Exists(boxClaude))
        {
            File.WriteAllText(boxClaude, "@AGENTS.md", new System.Text.UTF8Encoding(false));
            logs.Add($"  Created: {boxClaude} (@AGENTS.md reference)");
        }
        else
        {
            logs.Add($"  Exists: {boxClaude}");
        }

        foreach (var (source, target) in new[] { (boxAgents, localAgents), (boxClaude, localClaude) })
        {
            if (File.Exists(target)) logs.Add($"  Preserved: {target}");
            else
            {
                if (source == boxAgents) File.Copy(source, target, overwrite: false);
                else File.WriteAllText(target, "@AGENTS.md", new System.Text.UTF8Encoding(false));
                logs.Add($"  Created: {target}");
            }
        }
    }

    private static void CreateForCodexMarker(string boxShared, List<string> logs)
    {
        var gitDir = Path.Combine(boxShared, ".git");
        var forCodexFile = Path.Combine(gitDir, "forCodex");
        if (!Directory.Exists(gitDir))
        {
            Directory.CreateDirectory(gitDir);
            logs.Add("  Created: .git/");
        }
        if (!File.Exists(forCodexFile))
        {
            File.WriteAllText(forCodexFile,
                "This marker lets Codex CLI treat this directory as a repo root so that AGENTS.md is discoverable from _work/.",
                new System.Text.UTF8Encoding(false));
            logs.Add("  Created: .git/forCodex");
        }
    }

    private static void EnsureAiContextCoreFiles(
        string obsidianAiContext,
        string projectName,
        string tier,
        List<string> logs)
    {
        WriteIfMissing(
            Path.Combine(obsidianAiContext, "project_summary.md"),
            ContextCompressionLayerService.ProjectSummaryTemplate,
            logs);

        WriteIfMissing(
            Path.Combine(obsidianAiContext, "current_focus.md"),
            ContextCompressionLayerService.CurrentFocusTemplate,
            logs);

        WriteIfMissing(
            Path.Combine(obsidianAiContext, "open_issues.md"),
            """
            # Open Issues

            ## Open questions

            -

            ## Risks and concerns

            -

            ---
            Last Update: YYYY-MM-DD
            """,
            logs);

        WriteIfMissing(
            Path.Combine(obsidianAiContext, "file_map.md"),
            BuildInitialFileMap(projectName, tier),
            logs);
    }

    private static void WriteIfMissing(string path, string content, List<string> logs)
    {
        if (File.Exists(path))
        {
            logs.Add($"  Exists: {path}");
            return;
        }

        File.WriteAllText(path, content, new UTF8Encoding(false));
        logs.Add($"  Created: {path}");
    }

    private static string BuildInitialFileMap(string projectName, string tier)
        => $"""
        # File Map

        ## Project

        - Name: {projectName}
        - Tier: {tier}

        ## Core context files

        | File | Purpose |
        |------|---------|
        | `project_summary.md` | Project overview and goals |
        | `current_focus.md` | Current focus and near-term tasks |
        | `open_issues.md` | Open issues, trade-offs, and risks |
        | `_ai-context/obsidian_notes/tasks.md` | Tasks, or workstreams/<id>/tasks.md under obsidian_notes |
        | `_ai-context/curia.local.md` | Optional local connection. Read first when present. |
        | `file_map.md` | This map |

        ## Notes

        - Add project-specific entries as needed.
        """;

    private void RemoveJunctionInternal(string path)
    {
        if (!Directory.Exists(path)) return;
        var info = new DirectoryInfo(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) info.Delete();
    }

    private void CreateJunctionInternal(string linkPath, string targetPath)
    {
        if (!Directory.Exists(targetPath) || Directory.Exists(linkPath)) return;
        _ = TryCreateJunction(linkPath, targetPath);
    }

    private static void EnsureJunctionWithLog(string linkPath, string targetPath, string label, List<string> logs)
    {
        if (!Directory.Exists(targetPath))
        {
            logs.Add($"  [WARN] {label} junction target is missing: {targetPath}");
            return;
        }

        if (Directory.Exists(linkPath))
        {
            var existing = new DirectoryInfo(linkPath);
            if ((existing.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                logs.Add($"  [SKIP] {label} junction already exists.");
            }
            else
            {
                logs.Add($"  [WARN] {label} exists but is not a junction: {linkPath}");
            }
            return;
        }

        var creation = TryCreateJunction(linkPath, targetPath);
        if (creation.Success)
        {
            logs.Add($"  Created junction: {label} -> {targetPath}");
            return;
        }

        var reason = string.IsNullOrWhiteSpace(creation.Reason) ? "unknown error" : creation.Reason;
        logs.Add($"  [ERROR] Failed to create junction: {label} -> {targetPath} ({reason})");
    }

    private static (bool Success, string Reason) TryCreateJunction(string linkPath, string targetPath)
    {
        static string EscapeSingleQuotes(string value) => value.Replace("'", "''");

        var psCommand = $"New-Item -ItemType Junction -Path '{EscapeSingleQuotes(linkPath)}' -Target '{EscapeSingleQuotes(targetPath)}' -Force | Out-Null";
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(psCommand));

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NonInteractive -NoProfile -EncodedCommand {encoded}",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        var stderrBuilder = new StringBuilder();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                if (stderrBuilder.Length > 0) stderrBuilder.AppendLine();
                stderrBuilder.Append(e.Data);
            }
        };

        if (!process.Start())
        {
            return (false, "failed to start PowerShell process");
        }

        process.BeginErrorReadLine();
        var stdout = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        var stderr = stderrBuilder.ToString().Trim();
        var created = Directory.Exists(linkPath) && (new DirectoryInfo(linkPath).Attributes & FileAttributes.ReparsePoint) != 0;

        if (process.ExitCode == 0 && created)
        {
            return (true, "");
        }

        var reason = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        return (false, reason);
    }

    private void MoveFolderInternal(string src, string dst, List<string> logs)
    {
        if (!Directory.Exists(src)) return;
        var fullSrc = Path.GetFullPath(src).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullDst = Path.GetFullPath(dst).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(fullSrc, fullDst, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Source and destination are identical: {src}");
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        Directory.Move(src, dst);
        logs.Add($"Moved: {Path.GetFileName(src)}");
    }

    private static void CheckDir(ProjectCheckResult result, string name, string path, bool mandatory)
    {
        bool exists = Directory.Exists(path);
        result.Items.Add(new CheckItem { Name = name, Status = exists ? "OK" : (mandatory ? "Error" : "Warning"), Message = exists ? "Exists" : "Missing" });
    }

    private static void CheckFile(ProjectCheckResult result, string name, string path, bool mandatory)
    {
        bool exists = File.Exists(path);
        result.Items.Add(new CheckItem { Name = name, Status = exists ? "OK" : (mandatory ? "Error" : "Warning"), Message = exists ? "Exists" : "Missing" });
    }

    private static void CheckJunction(ProjectCheckResult result, string name, string path, bool mandatory)
    {
        var status = GetJunctionStatus(path);
        result.Items.Add(new CheckItem { Name = name, Status = status == "OK" ? "OK" : (mandatory ? "Error" : "Warning"), Message = status });
    }

    private static string GetJunctionStatus(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists) return "Missing";
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            var target = info.LinkTarget;
            return (string.IsNullOrEmpty(target) || !Directory.Exists(target)) ? "Broken" : "OK";
        }
        return "Not a Junction";
    }

    public Task<List<BoxOnlyProjectCandidate>> ScanBoxOnlyProjectsAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var settings  = _configService.LoadSettings();
            var localRoot = settings.LocalProjectsRoot;
            var syncRoot   = settings.CloudSyncRoot;

            if (!Directory.Exists(syncRoot)) return [];

            var results = new List<BoxOnlyProjectCandidate>();

            // tier=full, category=project (root 直下, ScanProjects と同ルール)
            foreach (var dir in SafeEnumerateDirectories(syncRoot))
            {
                var name = Path.GetFileName(dir);
                if (name != "_INHOUSE" && (name.StartsWith('_') || name.StartsWith('.'))) continue;
                if (!Directory.Exists(Path.Combine(localRoot, name)))
                    results.Add(MakeBoxCandidate(name, "full", "project", dir));
            }

            // tier=mini, category=project
            var boxMini = Path.Combine(syncRoot, "_mini");
            if (Directory.Exists(boxMini))
            {
                foreach (var dir in SafeEnumerateDirectories(boxMini))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith('_') || name.StartsWith('.')) continue;
                    if (!Directory.Exists(Path.Combine(localRoot, "_mini", name)))
                        results.Add(MakeBoxCandidate(name, "mini", "project", dir));
                }
            }

            // tier=full, category=domain
            var boxDomains = Path.Combine(syncRoot, "_domains");
            if (Directory.Exists(boxDomains))
            {
                foreach (var dir in SafeEnumerateDirectories(boxDomains))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith('_') || name.StartsWith('.')) continue;
                    if (!Directory.Exists(Path.Combine(localRoot, "_domains", name)))
                        results.Add(MakeBoxCandidate(name, "full", "domain", dir));
                }
            }

            // tier=mini, category=domain
            var boxDomainsMini = Path.Combine(syncRoot, "_domains", "_mini");
            if (Directory.Exists(boxDomainsMini))
            {
                foreach (var dir in SafeEnumerateDirectories(boxDomainsMini))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith('_') || name.StartsWith('.')) continue;
                    if (!Directory.Exists(Path.Combine(localRoot, "_domains", "_mini", name)))
                        results.Add(MakeBoxCandidate(name, "mini", "domain", dir));
                }
            }

            return results
                .OrderBy(c => c.Name == "_INHOUSE" ? 0 : c.Category == "domain" ? 1 : 2)
                .ThenBy(c => c.Name)
                .ToList();
        }, ct);
    }

    private static BoxOnlyProjectCandidate MakeBoxCandidate(
        string name, string tier, string category, string boxPath) =>
        new(name, tier, category, boxPath, ReadExternalSharedPathsFromBox(boxPath));

    private static List<string> ReadExternalSharedPathsFromBox(string boxProjectPath)
    {
        var candidates = new[]
        {
            Path.Combine(boxProjectPath, "external_shared_paths"),
            Path.Combine(boxProjectPath, ".external_shared_paths")
        };
        try
        {
            foreach (var file in candidates)
                if (File.Exists(file))
                    return File.ReadAllLines(file)
                               .Where(l => !string.IsNullOrWhiteSpace(l))
                               .ToList();
        }
        catch (Exception ex) { Debug.WriteLine($"[ReadExternalSharedPathsFromBox] {ex.Message}"); }
        return [];
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string path)
    {
        try { return Directory.EnumerateDirectories(path); }
        catch (Exception ex)
        {
            Debug.WriteLine($"[SafeEnumerateDirectories] {path}: {ex.Message}");
            return [];
        }
    }

    /// <summary>
    /// 指定ルート配下の .git ディレクトリを持つリポジトリルートパスを枝刈り付きで探索する。
    /// node_modules / bin / obj / .git 内部などの不要ディレクトリへ降りず、深さ上限で打ち切る。
    /// </summary>
    internal static List<string> FindGitRepositoryPaths(string rootDir, int maxDepth = DefaultMaxGitScanDepth)
    {
        var repos = new List<string>();
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
            return repos;

        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootDir, 0));

        while (queue.Count > 0)
        {
            var (currentDir, depth) = queue.Dequeue();

            if (depth >= maxDepth)
            {
                try
                {
                    if (Directory.Exists(Path.Combine(currentDir, ".git")))
                        repos.Add(currentDir);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[FindGitRepositoryPaths] {currentDir}: {ex.Message}");
                }
                continue;
            }

            try
            {
                var foundGit = false;
                foreach (var subDir in Directory.EnumerateDirectories(currentDir))
                {
                    var name = Path.GetFileName(subDir);
                    if (string.IsNullOrEmpty(name)) continue;

                    if (string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!foundGit)
                        {
                            foundGit = true;
                            repos.Add(currentDir);
                        }
                        continue;
                    }

                    if (ExcludedGitScanDirNames.Contains(name))
                        continue;

                    queue.Enqueue((subDir, depth + 1));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FindGitRepositoryPaths] {currentDir}: {ex.Message}");
            }
        }

        return repos;
    }

    private async Task<List<ProjectInfo>> ScanProjectsAsync()
    {
        var root = _configService.LoadSettings().LocalProjectsRoot;
        var projects = new List<ProjectInfo>();
        if (string.IsNullOrWhiteSpace(root)) return projects;
        var now = DateTime.Now;

        if (Directory.Exists(root))
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(dir);
                if (name == "_INHOUSE" || (!name.StartsWith('_') && !name.StartsWith('.')))
                    projects.Add(BuildProjectInfo(name, dir, "full", "project", now));
            }
        }

        var miniDir = Path.Combine(root, "_mini");
        if (Directory.Exists(miniDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(miniDir))
            {
                var name = Path.GetFileName(dir);
                if (!name.StartsWith('_') && !name.StartsWith('.'))
                    projects.Add(BuildProjectInfo(name, dir, "mini", "project", now));
            }
        }

        var domainsDir = Path.Combine(root, "_domains");
        if (Directory.Exists(domainsDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(domainsDir))
            {
                var name = Path.GetFileName(dir);
                if (!name.StartsWith('_') && !name.StartsWith('.'))
                    projects.Add(BuildProjectInfo(name, dir, "full", "domain", now));
            }
        }

        var domainsMiniDir = Path.Combine(root, "_domains", "_mini");
        if (Directory.Exists(domainsMiniDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(domainsMiniDir))
            {
                var name = Path.GetFileName(dir);
                if (!name.StartsWith('_') && !name.StartsWith('.'))
                    projects.Add(BuildProjectInfo(name, dir, "mini", "domain", now));
            }
        }

        // 並び順: _INHOUSE → domain-full → domain-mini → regular (full+mini混在, alphabetical)
        var ordered = projects
            .OrderBy(p => p.Name == "_INHOUSE" ? 0 :
                          p.Category == "domain" && p.Tier == "full" ? 1 :
                          p.Category == "domain" && p.Tier == "mini" ? 2 : 3)
            .ThenBy(p => p.Name)
            .ToList();

        await PopulateUncommittedReposAsync(ordered).ConfigureAwait(false);
        return ordered;
    }

    private static ProjectInfo BuildProjectInfo(string name, string path, string tier, string category, DateTime now)
    {
        var aiCtx = Path.Combine(path, "_ai-context");
        var aiCtxContent = Path.Combine(aiCtx, "context");
        var focusFile = Path.Combine(aiCtxContent, "current_focus.md");
        var summaryFile = Path.Combine(aiCtxContent, "project_summary.md");

        int? focusAge = null;
        if (File.Exists(focusFile))
        {
            var fi = new FileInfo(focusFile);
            focusAge = (int)(now - fi.LastWriteTime).TotalDays;
        }

        int? summaryAge = null;
        if (File.Exists(summaryFile))
        {
            var fi = new FileInfo(summaryFile);
            summaryAge = (int)(now - fi.LastWriteTime).TotalDays;
        }

        return new ProjectInfo
        {
            Name = name, Tier = tier, Category = category, Path = path,
            AiContextPath = aiCtx, AiContextContentPath = aiCtxContent,
            JunctionShared = GetJunctionStatus(Path.Combine(path, "shared")),
            JunctionObsidian = GetJunctionStatus(Path.Combine(aiCtx, "obsidian_notes")),
            JunctionContext = GetJunctionStatus(aiCtxContent),
            FocusFile = File.Exists(focusFile) ? focusFile : null,
            SummaryFile = File.Exists(summaryFile) ? summaryFile : null,
            FocusAge = focusAge,
            SummaryAge = summaryAge,
            DecisionLogCount = Directory.Exists(Path.Combine(aiCtxContent, "decision_log")) ? Directory.GetFiles(Path.Combine(aiCtxContent, "decision_log"), "*.md").Length : 0,
            FocusHistoryDates = GetFileDates(Path.Combine(aiCtxContent, "focus_history")),
            DecisionLogDates = GetFileDates(Path.Combine(aiCtxContent, "decision_log")),
            ExternalSharedPaths = ReadExternalSharedPaths(path),
            Workstreams = BuildWorkstreams(aiCtxContent, now)
        };
    }

    private static async Task PopulateUncommittedReposAsync(List<ProjectInfo> projects)
    {
        var targets = new List<(int ProjectIndex, string RepoPath, string RelativePath)>();

        for (int i = 0; i < projects.Count; i++)
        {
            var devSource = Path.Combine(projects[i].Path, "development", "source");
            if (!Directory.Exists(devSource)) continue;

            foreach (var repoPath in FindGitRepositoryPaths(devSource))
            {
                var relative = repoPath.Length > devSource.Length
                    ? repoPath[devSource.Length..].TrimStart('\\', '/')
                    : ".";
                targets.Add((i, repoPath, relative.Replace('\\', '/')));
            }
        }

        if (targets.Count == 0)
            return;

        var isDirtyResults = new bool[targets.Count];
        var maxConcurrency = Math.Clamp(Environment.ProcessorCount, 4, 8);

        await Parallel.ForEachAsync(
            Enumerable.Range(0, targets.Count),
            new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency },
            async (index, _) =>
            {
                isDirtyResults[index] = await IsGitRepositoryDirtyAsync(targets[index].RepoPath).ConfigureAwait(false);
            }).ConfigureAwait(false);

        var dirtyByProject = new List<string>?[projects.Count];
        for (int i = 0; i < targets.Count; i++)
        {
            if (!isDirtyResults[i]) continue;
            var projectIndex = targets[i].ProjectIndex;
            dirtyByProject[projectIndex] ??= [];
            dirtyByProject[projectIndex]!.Add(targets[i].RelativePath);
        }

        for (int i = 0; i < projects.Count; i++)
        {
            var raw = dirtyByProject[i];
            if (raw == null || raw.Count == 0) continue;

            var dirtyPaths = raw
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p)
                .ToList();
            projects[i].UncommittedRepoPaths = dirtyPaths;
            projects[i].HasUncommittedChanges = dirtyPaths.Count > 0;
        }
    }

    private static async Task<bool> IsGitRepositoryDirtyAsync(string repoPath)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "git",
                    Arguments = $"-C \"{repoPath}\" status --porcelain --untracked-files=normal",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                }
            };

            if (!process.Start())
                return false;

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            await process.WaitForExitAsync().ConfigureAwait(false);

            var stdout = stdoutTask.Result;
            var stderr = stderrTask.Result;

            if (process.ExitCode != 0)
            {
                Debug.WriteLine($"[IsGitRepositoryDirty] git status failed ({repoPath}): {stderr}");
                return false;
            }

            return !string.IsNullOrWhiteSpace(stdout);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[IsGitRepositoryDirty] {repoPath}: {ex.Message}");
            return false;
        }
    }

    private static List<WorkstreamInfo> BuildWorkstreams(string aiCtxContent, DateTime now)
    {
        var workstreamsDir = Path.Combine(aiCtxContent, "workstreams");
        if (!Directory.Exists(workstreamsDir)) return [];

        var labelMap = ReadWorkstreamLabels(workstreamsDir);
        var result = new List<WorkstreamInfo>();

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(workstreamsDir))
            {
                var id = Path.GetFileName(dir);
                if (id.StartsWith('_') || id.StartsWith('.')) continue;

                var focusFile = Path.Combine(dir, "current_focus.md");
                int? focusAge = null;
                if (File.Exists(focusFile))
                {
                    var fi = new FileInfo(focusFile);
                    focusAge = (int)(now - fi.LastWriteTime).TotalDays;
                }

                labelMap.TryGetValue(id, out var label);

                result.Add(new WorkstreamInfo
                {
                    Id = id,
                    Label = label ?? id,
                    Path = dir,
                    IsClosed = File.Exists(Path.Combine(dir, "_closed")),
                    FocusFile = File.Exists(focusFile) ? focusFile : null,
                    FocusAge = focusAge,
                    DecisionLogCount = Directory.Exists(Path.Combine(dir, "decision_log"))
                        ? Directory.GetFiles(Path.Combine(dir, "decision_log"), "*.md").Length : 0,
                    FocusHistoryDates = GetFileDates(Path.Combine(dir, "focus_history")),
                    DecisionLogDates = GetFileDates(Path.Combine(dir, "decision_log")),
                });
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[BuildWorkstreams] {ex.Message}");
        }

        return result;
    }

    private static Dictionary<string, string> ReadWorkstreamLabels(string workstreamsDir)
    {
        var jsonFile = Path.Combine(workstreamsDir, "workstream.json");
        if (!File.Exists(jsonFile)) return [];

        try
        {
            var json = File.ReadAllText(jsonFile);
            using var doc = JsonDocument.Parse(json);
            var map = new Dictionary<string, string>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.TryGetProperty("label", out var labelEl)
                    || prop.Value.TryGetProperty("Label", out labelEl))
                    map[prop.Name] = labelEl.GetString() ?? prop.Name;
            }
            return map;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ReadWorkstreamLabels] {ex.Message}");
            return [];
        }
    }

    private static List<DateTime> GetFileDates(string dir)
    {
        var dates = new List<DateTime>();
        if (!Directory.Exists(dir)) return dates;
        try
        {
            foreach (var f in Directory.GetFiles(dir, "*.md"))
            {
                var fi = new FileInfo(f);
                dates.Add(fi.LastWriteTime);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[GetFileDates] {ex.Message}");
        }
        return dates;
    }

    /// <summary>shared/ ジャンクション経由で external_shared_paths ファイルを読み込む。</summary>
    private static List<string> ReadExternalSharedPaths(string projectPath)
    {
        var sharedDir = Path.Combine(projectPath, "shared");
        // 新形式 → 旧形式の順で探す
        var candidates = new[]
        {
            Path.Combine(sharedDir, "external_shared_paths"),
            Path.Combine(sharedDir, ".external_shared_paths")
        };
        try
        {
            foreach (var file in candidates)
            {
                if (File.Exists(file))
                    return File.ReadAllLines(file)
                               .Where(l => !string.IsNullOrWhiteSpace(l))
                               .ToList();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ReadExternalSharedPaths] {ex.Message}");
        }
        return [];
    }
}
