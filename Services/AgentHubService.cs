using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Curia.Models;

namespace Curia.Services;

public class AgentHubService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new CuriaEnumConverterFactory() }
    };

    private static readonly string[] BuiltInSkillNames = ["curia-resume", "curia-remember", "curia-task"];
    private static readonly string[] RetiredBuiltInSkillNames = ["project-context"];
    // Allows ASCII letters (including uppercase), digits, '_', '-', and internal '.',
    // up to 200 chars, so legacy IDs keep loading while blocking traversal, leading/trailing
    // dots, '..', path separators, Windows invalid chars, control chars, and non-ASCII.
    private static readonly Regex ValidIdRegex = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,199}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };
    private static readonly Assembly _assembly = typeof(AgentHubService).Assembly;

    internal static bool IsValidId(string? id)
    {
        if (string.IsNullOrEmpty(id)
            || !ValidIdRegex.IsMatch(id)
            || id.EndsWith('.')
            || id.Contains("..", StringComparison.Ordinal))
            return false;

        var dotIndex = id.IndexOf('.');
        var baseName = dotIndex >= 0 ? id[..dotIndex] : id;
        return !ReservedWindowsNames.Contains(baseName);
    }

    internal static string GenerateSafeId(string? rawName, string fallbackPrefix)
    {
        var slug = Regex.Replace((rawName ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9_-]+", "-");
        slug = Regex.Replace(slug, "-{2,}", "-").Trim('-', '_');
        if (slug.Length > 64)
            slug = slug[..64].TrimEnd('-', '_');

        if (string.IsNullOrEmpty(slug))
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawName ?? ""))).ToLowerInvariant()[..8];
            slug = $"{fallbackPrefix}-{hash}";
        }
        else if (ReservedWindowsNames.Contains(slug))
        {
            slug = $"{fallbackPrefix}-{slug}";
        }

        if (!IsValidId(slug))
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawName ?? ""))).ToLowerInvariant()[..8];
            slug = $"{fallbackPrefix}-{hash}";
        }
        return slug;
    }

    internal static bool IsStrictlyWithinDirectory(string baseDir, string candidatePath)
    {
        var fullBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir));
        var fullCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath));
        return fullCandidate.StartsWith(fullBase + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsDirectChildPath(string baseDir, string candidatePath)
    {
        var fullBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir));
        var fullCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath));
        var parent = Path.GetDirectoryName(fullCandidate);
        return parent != null
               && string.Equals(Path.TrimEndingDirectorySeparator(parent), fullBase, StringComparison.OrdinalIgnoreCase)
               && IsStrictlyWithinDirectory(fullBase, fullCandidate);
    }

    private static string ResolveDirectChildPath(string baseDir, string childName, string label)
    {
        if (string.IsNullOrWhiteSpace(childName)
            || childName is "." or ".."
            || childName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || childName.Contains(Path.DirectorySeparatorChar)
            || childName.Contains(Path.AltDirectorySeparatorChar))
        {
            throw new ArgumentException($"Invalid {label} name: '{childName}'.");
        }

        var fullPath = Path.GetFullPath(Path.Combine(baseDir, childName));
        if (!IsDirectChildPath(baseDir, fullPath))
            throw new ArgumentException($"Resolved {label} path escapes base directory: '{childName}'.");
        return fullPath;
    }

    private static bool TryResolveDirectChildFilePath(string baseDir, string? fileName, string requiredExtension, out string resolvedPath)
    {
        resolvedPath = "";
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName is "." or ".."
            || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || fileName.Contains(Path.DirectorySeparatorChar)
            || fileName.Contains(Path.AltDirectorySeparatorChar)
            || !fileName.EndsWith(requiredExtension, StringComparison.OrdinalIgnoreCase))
            return false;

        var stem = fileName[..^requiredExtension.Length];
        if (!IsValidId(stem)) return false;

        var fullPath = Path.GetFullPath(Path.Combine(baseDir, fileName));
        if (!IsDirectChildPath(baseDir, fullPath)) return false;

        resolvedPath = fullPath;
        return true;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.Exists(path) || Directory.Exists(path))
                   && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    private readonly ConfigService _configService;

    internal string CollaborationCliRoot(ProjectInfo project, string root, string cli)
    {
        var dir = new DirectoryInfo(Path.Combine(root, cli));
        if (dir.LinkTarget == null || cli is not (".claude" or ".github" or ".agents") ||
            !Path.GetFullPath(project.Path).Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
            return CollaborationPaths.Child(root, cli);

        var cloud = Environment.ExpandEnvironmentVariables(_configService.LoadSettings().CloudSyncRoot);
        var expected = CollaborationPaths.Child(cloud,
            (project.Category == "domain" ? "_domains/" : "") +
            (project.Tier == "mini" ? "_mini/" : "") + project.Name + "/" + cli);
        if (!Directory.Exists(expected) ||
            !string.Equals(dir.ResolveLinkTarget(false)?.FullName, expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Unexpected shared CLI junction. Check project setup.");
        return expected;
    }

    public string AgentHubDir => Path.Combine(ResolveAgentHubConfigDir(), "agent_hub");
    public string AgentsDir => Path.Combine(AgentHubDir, "agents");
    public string RulesDir => Path.Combine(AgentHubDir, "rules");
    public string SkillsDir => Path.Combine(AgentHubDir, "skills");

    public AgentHubService(ConfigService configService)
    {
        _configService = configService;
    }

    // ─── Agents ───────────────────────────────────────────────────────────

    public List<AgentDefinition> GetAgentDefinitions()
    {
        if (!Directory.Exists(AgentsDir)) return [];

        var result = new List<AgentDefinition>();
        foreach (var jsonFile in Directory.GetFiles(AgentsDir, "*.json"))
        {
            try
            {
                var content = File.ReadAllText(jsonFile, new UTF8Encoding(false));
                var def = JsonSerializer.Deserialize<AgentDefinition>(content, JsonOptions);
                if (def == null) continue;
                if (!IsValidId(def.Id) || (!string.IsNullOrEmpty(def.ContentFile) && !TryResolveDirectChildFilePath(AgentsDir, def.ContentFile, ".md", out _)))
                {
                    Debug.WriteLine($"[AgentHubService] Skipping agent with invalid ID/ContentFile: {jsonFile}");
                    continue;
                }
                result.Add(def);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AgentHubService] Failed to load agent {jsonFile}: {ex.Message}");
            }
        }
        return [.. result.OrderBy(d => d.Name)];
    }

    public string GetAgentContent(AgentDefinition def)
    {
        if (!TryResolveDirectChildFilePath(AgentsDir, def.ContentFile, ".md", out var path)) return "";
        return File.Exists(path) ? File.ReadAllText(path, new UTF8Encoding(false)) : "";
    }

    // Returns body-only and extracted extra frontmatter for the Edit dialog.
    public (string Body, string ExtraFrontmatter) GetAgentContentForEdit(AgentDefinition def)
    {
        var raw = GetAgentContent(def);
        var trimmed = raw.TrimStart();
        if (!trimmed.StartsWith("---\n", StringComparison.Ordinal) &&
            !trimmed.StartsWith("---\r\n", StringComparison.Ordinal))
            return (raw, def.FrontmatterClaude);

        var match = Regex.Match(trimmed, @"\A---\r?\n([\s\S]*?)\r?\n---\r?\n?", RegexOptions.CultureInvariant);
        if (!match.Success)
            return (raw, def.FrontmatterClaude);

        var fmBlock = match.Groups[1].Value;
        var body = trimmed[match.Length..];
        var extraLines = fmBlock.Replace("\r\n", "\n")
            .Split('\n')
            .Where(l => !string.IsNullOrWhiteSpace(l) &&
                        !Regex.IsMatch(l, @"^(name|description)\s*:", RegexOptions.IgnoreCase));
        var extra = string.Join("\n", extraLines);
        return (body.TrimStart('\r', '\n'), !string.IsNullOrWhiteSpace(extra) ? extra : def.FrontmatterClaude);
    }

    public void SaveAgentDefinition(AgentDefinition def, string content)
    {
        EnsureDir(AgentsDir);
        if (string.IsNullOrEmpty(def.Id))
        {
            def.Id = GenerateSafeId(def.Name, "agent");
            def.CreatedAt = DateTimeOffset.Now;
        }
        else if (!IsValidId(def.Id))
        {
            throw new ArgumentException($"Invalid agent ID: '{def.Id}'.", nameof(def));
        }
        def.ContentFile = def.Id + ".md";
        def.UpdatedAt = DateTimeOffset.Now;

        var jsonPath = ResolveDirectChildPath(AgentsDir, def.Id + ".json", "agent");
        var mdPath = ResolveDirectChildPath(AgentsDir, def.ContentFile, "agent");

        File.WriteAllText(jsonPath, JsonSerializer.Serialize(def, JsonOptions), new UTF8Encoding(false));
        File.WriteAllText(mdPath, EmbedFrontmatter(def, content), new UTF8Encoding(false));
    }

    public void DeleteAgentDefinition(string agentId)
    {
        if (!IsValidId(agentId))
            throw new ArgumentException($"Invalid agent ID: '{agentId}'.", nameof(agentId));
        TryDelete(ResolveDirectChildPath(AgentsDir, agentId + ".json", "agent"));
        TryDelete(ResolveDirectChildPath(AgentsDir, agentId + ".md", "agent"));
    }

    // ─── Rules ────────────────────────────────────────────────────────────

    public List<ContextRuleDefinition> GetRuleDefinitions()
    {
        if (!Directory.Exists(RulesDir)) return [];

        var result = new List<ContextRuleDefinition>();
        foreach (var jsonFile in Directory.GetFiles(RulesDir, "*.json"))
        {
            try
            {
                var content = File.ReadAllText(jsonFile, new UTF8Encoding(false));
                var def = JsonSerializer.Deserialize<ContextRuleDefinition>(content, JsonOptions);
                if (def == null) continue;
                if (!IsValidId(def.Id) || (!string.IsNullOrEmpty(def.ContentFile) && !TryResolveDirectChildFilePath(RulesDir, def.ContentFile, ".md", out _)))
                {
                    Debug.WriteLine($"[AgentHubService] Skipping rule with invalid ID/ContentFile: {jsonFile}");
                    continue;
                }
                result.Add(def);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AgentHubService] Failed to load rule {jsonFile}: {ex.Message}");
            }
        }
        return [.. result.OrderBy(d => d.Name)];
    }

    public string GetRuleContent(ContextRuleDefinition def)
    {
        if (!TryResolveDirectChildFilePath(RulesDir, def.ContentFile, ".md", out var path)) return "";
        return File.Exists(path) ? File.ReadAllText(path, new UTF8Encoding(false)) : "";
    }

    public void SaveRuleDefinition(ContextRuleDefinition def, string content)
    {
        EnsureDir(RulesDir);
        if (string.IsNullOrEmpty(def.Id))
        {
            def.Id = GenerateSafeId(def.Name, "rule");
            def.CreatedAt = DateTimeOffset.Now;
        }
        else if (!IsValidId(def.Id))
        {
            throw new ArgumentException($"Invalid rule ID: '{def.Id}'.", nameof(def));
        }
        def.ContentFile = def.Id + ".md";
        def.UpdatedAt = DateTimeOffset.Now;

        var jsonPath = ResolveDirectChildPath(RulesDir, def.Id + ".json", "rule");
        var mdPath = ResolveDirectChildPath(RulesDir, def.ContentFile, "rule");

        File.WriteAllText(jsonPath, JsonSerializer.Serialize(def, JsonOptions), new UTF8Encoding(false));
        File.WriteAllText(mdPath, content, new UTF8Encoding(false));
    }

    public void DeleteRuleDefinition(string ruleId)
    {
        if (!IsValidId(ruleId))
            throw new ArgumentException($"Invalid rule ID: '{ruleId}'.", nameof(ruleId));
        TryDelete(ResolveDirectChildPath(RulesDir, ruleId + ".json", "rule"));
        TryDelete(ResolveDirectChildPath(RulesDir, ruleId + ".md", "rule"));
    }

    // ─── Skills ───────────────────────────────────────────────────────────

    public List<SkillDefinition> GetSkillDefinitions()
    {
        if (!Directory.Exists(SkillsDir)) return [];

        var result = new List<SkillDefinition>();
        foreach (var skillDir in Directory.GetDirectories(SkillsDir))
        {
            var dirName = Path.GetFileName(skillDir);
            if (!IsValidId(dirName) || !IsDirectChildPath(SkillsDir, skillDir) || IsReparsePoint(skillDir))
            {
                Debug.WriteLine($"[AgentHubService] Skipping invalid skill directory: {skillDir}");
                continue;
            }
            var metaPath = Path.Combine(skillDir, "meta.json");
            if (!File.Exists(metaPath)) continue;
            try
            {
                var json = File.ReadAllText(metaPath, new UTF8Encoding(false));
                var def = JsonSerializer.Deserialize<SkillDefinition>(json, JsonOptions);
                if (def == null) continue;
                if (!IsValidId(def.Id) || !string.Equals(def.Id, dirName, StringComparison.OrdinalIgnoreCase))
                {
                    Debug.WriteLine($"[AgentHubService] Skipping skill with invalid or mismatched ID '{def.Id}' in {skillDir}");
                    continue;
                }
                def.ContentDirectory = Path.GetFullPath(skillDir);
                result.Add(def);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AgentHubService] Failed to load skill {skillDir}: {ex.Message}");
            }
        }
        return [.. result.OrderBy(d => d.IsBuiltIn ? 0 : 1).ThenBy(d => d.Name)];
    }

    public string GetSkillContent(SkillDefinition def)
    {
        if (!IsValidId(def.Id) || string.IsNullOrWhiteSpace(def.ContentDirectory)
            || !IsDirectChildPath(SkillsDir, def.ContentDirectory))
            return "";
        var skillMdPath = Path.GetFullPath(Path.Combine(def.ContentDirectory, "SKILL.md"));
        if (!IsStrictlyWithinDirectory(def.ContentDirectory, skillMdPath)) return "";
        return File.Exists(skillMdPath) ? File.ReadAllText(skillMdPath, new UTF8Encoding(false)) : "";
    }

    public void SaveSkillDefinition(SkillDefinition def, string skillMdContent)
    {
        if (def.IsBuiltIn)
            throw new InvalidOperationException("Cannot modify a built-in skill.");

        EnsureDir(SkillsDir);
        if (string.IsNullOrEmpty(def.Id))
        {
            def.Id = GenerateSafeId(def.Name, "skill");
            def.CreatedAt = DateTimeOffset.Now;
        }
        else if (!IsValidId(def.Id))
        {
            throw new ArgumentException($"Invalid skill ID: '{def.Id}'.", nameof(def));
        }

        var skillDir = ResolveDirectChildPath(SkillsDir, def.Id, "skill");
        if (IsReparsePoint(skillDir))
            throw new IOException($"Refusing to write to reparse point skill directory: '{skillDir}'.");
        EnsureDir(skillDir);
        def.ContentDirectory = skillDir;
        def.UpdatedAt = DateTimeOffset.Now;

        File.WriteAllText(Path.Combine(skillDir, "meta.json"),
            JsonSerializer.Serialize(def, JsonOptions), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"),
            skillMdContent, new UTF8Encoding(false));
    }

    public void DeleteSkillDefinition(string skillId)
    {
        if (!IsValidId(skillId))
            throw new ArgumentException($"Invalid skill ID: '{skillId}'.", nameof(skillId));
        var skillDir = ResolveDirectChildPath(SkillsDir, skillId, "skill");
        if (IsReparsePoint(skillDir))
            throw new IOException($"Refusing to delete reparse point skill directory: '{skillDir}'.");
        var metaPath = Path.Combine(skillDir, "meta.json");
        if (File.Exists(metaPath))
        {
            try
            {
                var json = File.ReadAllText(metaPath, new UTF8Encoding(false));
                var def = JsonSerializer.Deserialize<SkillDefinition>(json, JsonOptions);
                if (def?.IsBuiltIn == true)
                    throw new InvalidOperationException("Cannot delete a built-in skill.");
            }
            catch (InvalidOperationException) { throw; }
            catch { }
        }
        TryDeleteDirectory(skillDir, SkillsDir);
    }

    public void EnsureBuiltInSkills(bool collaborationOnly = false)
    {
        EnsureDir(SkillsDir);
        CleanupRetiredBuiltInSkills();
        foreach (var skillName in BuiltInSkillNames)
        {
            if (collaborationOnly && !skillName.StartsWith("curia-")) continue;
            var skillDir = Path.Combine(SkillsDir, skillName);
            EnsureDir(skillDir);

            var skillFiles = ReadEmbeddedSkillFiles(skillName);
            var existingSkill = Path.Combine(skillDir, "SKILL.md");
            if (skillName.StartsWith("curia-") && File.Exists(existingSkill) &&
                !MemoryService.IsEarlierSkill(File.ReadAllText(existingSkill)))
                continue; // Never replace an edited local copy without review.
            foreach (var (relativePath, content) in skillFiles)
            {
                var targetPath = Path.Combine(skillDir,
                    relativePath.Replace('/', Path.DirectorySeparatorChar));
                var targetParent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrWhiteSpace(targetParent)) EnsureDir(targetParent);
                File.WriteAllText(targetPath, content, new UTF8Encoding(false));
            }

            var metaPath = Path.Combine(skillDir, "meta.json");
            SkillDefinition meta;
            if (File.Exists(metaPath))
            {
                try
                {
                    meta = JsonSerializer.Deserialize<SkillDefinition>(
                        File.ReadAllText(metaPath, new UTF8Encoding(false)), JsonOptions)
                        ?? new SkillDefinition();
                }
                catch { meta = new SkillDefinition(); }
            }
            else
            {
                meta = new SkillDefinition { CreatedAt = DateTimeOffset.Now };
            }

            meta.Id = skillName;
            meta.Name = SkillIdToDisplayName(skillName);
            meta.IsBuiltIn = true;
            meta.ContentDirectory = skillDir;
            meta.UpdatedAt = DateTimeOffset.Now;
            if (string.IsNullOrWhiteSpace(meta.Description))
                meta.Description = "Built-in skill provided by Curia.";

            File.WriteAllText(metaPath,
                JsonSerializer.Serialize(meta, JsonOptions), new UTF8Encoding(false));
        }
    }

    private void CleanupRetiredBuiltInSkills()
    {
        foreach (var skillName in RetiredBuiltInSkillNames)
        {
            var skillDir = Path.Combine(SkillsDir, skillName);
            var metaPath = Path.Combine(skillDir, "meta.json");
            if (!File.Exists(metaPath)) continue;
            try
            {
                var meta = JsonSerializer.Deserialize<SkillDefinition>(
                    File.ReadAllText(metaPath, new UTF8Encoding(false)), JsonOptions);
                if (meta?.IsBuiltIn == true)
                    TryDeleteDirectory(skillDir, SkillsDir);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AgentHubService] Failed to clean up retired skill {skillName}: {ex.Message}");
            }
        }
    }

    // ─── Phase 5 helpers ──────────────────────────────────────────────────

    public void ExportLibraryZip(string outputZipPath)
    {
        EnsureDir(AgentHubDir);
        var outDir = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrWhiteSpace(outDir))
            EnsureDir(outDir);

        if (File.Exists(outputZipPath))
            File.Delete(outputZipPath);

        using var zip = ZipFile.Open(outputZipPath, ZipArchiveMode.Create);
        AddDirectoryToZip(zip, AgentsDir, "agents");
        AddDirectoryToZip(zip, RulesDir, "rules");
        AddDirectoryToZip(zip, SkillsDir, "skills");
    }

    public void ImportLibraryZip(string sourceZipPath)
    {
        if (!File.Exists(sourceZipPath))
            throw new FileNotFoundException("ZIP file not found.", sourceZipPath);

        EnsureDir(AgentHubDir);
        EnsureDir(AgentsDir);
        EnsureDir(RulesDir);
        EnsureDir(SkillsDir);

        var tempDir = Path.Combine(Path.GetTempPath(), $"projectcurator_agenthub_import_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            ZipFile.ExtractToDirectory(sourceZipPath, tempDir, overwriteFiles: true);

            var extractedAgentsDir = FindFirstExistingDirectory(
                Path.Combine(tempDir, "agents"),
                Path.Combine(tempDir, "agent_hub", "agents"));

            var extractedRulesDir = FindFirstExistingDirectory(
                Path.Combine(tempDir, "rules"),
                Path.Combine(tempDir, "agent_hub", "rules"));

            var extractedSkillsDir = FindFirstExistingDirectory(
                Path.Combine(tempDir, "skills"),
                Path.Combine(tempDir, "agent_hub", "skills"));

            if (extractedAgentsDir == null && extractedRulesDir == null && extractedSkillsDir == null)
                throw new InvalidDataException("Invalid library ZIP. Expected 'agents/', 'rules/', or 'skills/' folder.");

            if (extractedAgentsDir != null)
                CopyDirectoryContents(extractedAgentsDir, AgentsDir, validateRootDefinitionFiles: true);
            if (extractedRulesDir != null)
                CopyDirectoryContents(extractedRulesDir, RulesDir, validateRootDefinitionFiles: true);
            if (extractedSkillsDir != null)
            {
                // Import skills but always enforce IsBuiltIn for known built-in skill names.
                foreach (var srcSkillDir in Directory.GetDirectories(extractedSkillsDir))
                {
                    var skillId = Path.GetFileName(srcSkillDir);
                    if (!IsValidId(skillId))
                    {
                        Debug.WriteLine($"[AgentHubService] Skipping imported skill with invalid ID: '{skillId}'");
                        continue;
                    }
                    var dstSkillDir = ResolveDirectChildPath(SkillsDir, skillId, "skill");
                    if (IsReparsePoint(dstSkillDir))
                    {
                        Debug.WriteLine($"[AgentHubService] Skipping reparse point skill directory: '{dstSkillDir}'");
                        continue;
                    }
                    CopyDirectoryContents(srcSkillDir, dstSkillDir);

                    var metaPath = Path.Combine(dstSkillDir, "meta.json");
                    if (File.Exists(metaPath))
                    {
                        try
                        {
                            var meta = JsonSerializer.Deserialize<SkillDefinition>(
                                File.ReadAllText(metaPath, new UTF8Encoding(false)), JsonOptions);
                            if (meta != null)
                            {
                                meta.Id = skillId;
                                meta.ContentDirectory = dstSkillDir;
                                if (Array.Exists(BuiltInSkillNames, n => string.Equals(n, skillId, StringComparison.OrdinalIgnoreCase)))
                                    meta.IsBuiltIn = true;
                                File.WriteAllText(metaPath,
                                    JsonSerializer.Serialize(meta, JsonOptions), new UTF8Encoding(false));
                            }
                        }
                        catch { }
                    }
                }
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir, Path.GetTempPath());
        }
    }


    public ImportDirectoryResult ImportFromDirectory(string dirPath, bool overwrite)
    {
        if (!Directory.Exists(dirPath))
            throw new DirectoryNotFoundException($"Directory not found: {dirPath}");

        EnsureDir(AgentHubDir);
        EnsureDir(AgentsDir);
        EnsureDir(SkillsDir);

        var result = new ImportDirectoryResult();

        // A folder that is itself a skill: import only that skill.
        if (File.Exists(Path.Combine(dirPath, "SKILL.md")))
        {
            ImportSkillSafely(dirPath, overwrite, result);
            return result;
        }

        // Agents
        var agentsMdDir = Directory.Exists(Path.Combine(dirPath, "agents"))
            ? Path.Combine(dirPath, "agents")
            : dirPath;
        foreach (var mdFile in Directory.GetFiles(agentsMdDir, "*.md", SearchOption.TopDirectoryOnly))
        {
            if (Path.GetFileName(mdFile).Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
                continue;
            try   { ImportAgentFromMd(mdFile, overwrite, result); }
            catch (Exception ex) { result.Errors.Add($"Agent '{Path.GetFileName(mdFile)}': {ex.Message}"); }
        }

        // Skills
        foreach (var skillSrcDir in EnumerateSkillSourceDirs(dirPath))
            ImportSkillSafely(skillSrcDir, overwrite, result);

        return result;
    }

    /// <summary>
    /// Imports skills only (never agents) from each picked folder. A folder that holds SKILL.md is one skill;
    /// otherwise its skill subfolders are imported, looked up in &lt;folder&gt;/skills first, then directly under it.
    /// </summary>
    public ImportDirectoryResult ImportSkillsFromDirectories(IEnumerable<string> dirPaths, bool overwrite)
    {
        EnsureDir(AgentHubDir);
        EnsureDir(SkillsDir);

        var result = new ImportDirectoryResult();
        foreach (var dirPath in dirPaths)
        {
            if (File.Exists(Path.Combine(dirPath, "SKILL.md")))
            {
                ImportSkillSafely(dirPath, overwrite, result);
                continue;
            }

            var skillSrcDirs = Directory.Exists(dirPath) ? EnumerateSkillSourceDirs(dirPath).ToList() : [];
            if (skillSrcDirs.Count == 0)
            {
                result.Errors.Add($"'{dirPath}': no SKILL.md was found in this folder or its subfolders.");
                continue;
            }
            foreach (var skillSrcDir in skillSrcDirs)
                ImportSkillSafely(skillSrcDir, overwrite, result);
        }

        return result;
    }

    private static IEnumerable<string> EnumerateSkillSourceDirs(string dirPath)
    {
        IEnumerable<string> skillDirs = Directory.Exists(Path.Combine(dirPath, "skills"))
            ? Directory.GetDirectories(Path.Combine(dirPath, "skills"))
            : Directory.GetDirectories(dirPath);
        return skillDirs.Where(d => File.Exists(Path.Combine(d, "SKILL.md")));
    }

    private void ImportSkillSafely(string skillSrcDir, bool overwrite, ImportDirectoryResult result)
    {
        try   { ImportSkillFromDirectory(skillSrcDir, overwrite, result); }
        catch (Exception ex) { result.Errors.Add($"Skill '{Path.GetFileName(Path.TrimEndingDirectorySeparator(skillSrcDir))}': {ex.Message}"); }
    }

    private void ImportAgentFromMd(string mdPath, bool overwrite, ImportDirectoryResult result)
    {
        var raw = File.ReadAllText(mdPath, new UTF8Encoding(false));
        string name = "", description = "";

        var match = Regex.Match(raw.TrimStart(),
            @"\A---\r?\n([\s\S]*?)\r?\n---\r?\n?", RegexOptions.CultureInvariant);
        if (match.Success)
        {
            foreach (var line in match.Groups[1].Value.Replace("\r\n", "\n").Split('\n'))
            {
                var idx = line.IndexOf(':');
                if (idx <= 0) continue;
                var key = line[..idx].Trim();
                var val = line[(idx + 1)..].Trim().Trim('"', '\'');
                if (key.Equals("name",        StringComparison.OrdinalIgnoreCase)) name        = val;
                if (key.Equals("description", StringComparison.OrdinalIgnoreCase)) description = val;
            }
        }
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileNameWithoutExtension(mdPath);

        var id = GenerateSafeId(name, "agent");

        if (!overwrite && File.Exists(ResolveDirectChildPath(AgentsDir, id + ".json", "agent")))
        { result.AgentsSkipped++; return; }

        var now = DateTimeOffset.Now;
        var existingJsonPath = ResolveDirectChildPath(AgentsDir, id + ".json", "agent");
        var mdOutPath = ResolveDirectChildPath(AgentsDir, id + ".md", "agent");
        AgentDefinition? existing = null;
        if (File.Exists(existingJsonPath))
        {
            try { existing = JsonSerializer.Deserialize<AgentDefinition>(
                      File.ReadAllText(existingJsonPath, new UTF8Encoding(false)), JsonOptions); }
            catch { }
        }

        var def = new AgentDefinition
        {
            Id          = id,
            Name        = name,
            Description = description,
            ContentFile = id + ".md",
            CreatedAt   = existing?.CreatedAt ?? now,
            UpdatedAt   = now
        };

        File.WriteAllText(existingJsonPath,
            JsonSerializer.Serialize(def, JsonOptions), new UTF8Encoding(false));
        File.WriteAllText(mdOutPath, raw, new UTF8Encoding(false));

        result.AgentsImported++;
    }

    private void ImportSkillFromDirectory(string skillSrcDir, bool overwrite, ImportDirectoryResult result)
    {
        var skillMdPath = Path.Combine(skillSrcDir, "SKILL.md");
        var raw = File.ReadAllText(skillMdPath, new UTF8Encoding(false));
        string name = "", description = "";

        var match = Regex.Match(raw.TrimStart(),
            @"\A---\r?\n([\s\S]*?)\r?\n---\r?\n?", RegexOptions.CultureInvariant);
        if (match.Success)
        {
            foreach (var line in match.Groups[1].Value.Replace("\r\n", "\n").Split('\n'))
            {
                var idx = line.IndexOf(':');
                if (idx <= 0) continue;
                var key = line[..idx].Trim();
                var val = line[(idx + 1)..].Trim().Trim('"', '\'');
                if (key.Equals("name",        StringComparison.OrdinalIgnoreCase)) name        = val;
                if (key.Equals("description", StringComparison.OrdinalIgnoreCase)) description = val;
            }
        }
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileName(skillSrcDir);

        var id = GenerateSafeId(name, "skill");

        if (Array.Exists(BuiltInSkillNames, n => string.Equals(n, id, StringComparison.OrdinalIgnoreCase)))
        {
            result.Errors.Add($"'{id}' is a built-in skill and cannot be overwritten.");
            return;
        }

        var dstSkillDir = ResolveDirectChildPath(SkillsDir, id, "skill");
        if (IsReparsePoint(dstSkillDir))
        {
            result.Errors.Add($"'{id}' target directory is a reparse point and cannot be overwritten.");
            return;
        }
        if (!overwrite && Directory.Exists(dstSkillDir))
        { result.SkillsSkipped++; return; }

        CopyDirectoryContents(skillSrcDir, dstSkillDir);

        var metaPath = Path.Combine(dstSkillDir, "meta.json");
        SkillDefinition meta;
        if (File.Exists(metaPath))
        {
            try { meta = JsonSerializer.Deserialize<SkillDefinition>(
                      File.ReadAllText(metaPath, new UTF8Encoding(false)), JsonOptions)
                      ?? new SkillDefinition { CreatedAt = DateTimeOffset.Now }; }
            catch { meta = new SkillDefinition { CreatedAt = DateTimeOffset.Now }; }
        }
        else
        {
            meta = new SkillDefinition { CreatedAt = DateTimeOffset.Now };
        }

        if (string.IsNullOrWhiteSpace(meta.Name))        meta.Name        = name;
        if (string.IsNullOrWhiteSpace(meta.Description)) meta.Description = description;
        meta.Id               = id;
        meta.IsBuiltIn        = false;
        meta.ContentDirectory = dstSkillDir;
        meta.UpdatedAt        = DateTimeOffset.Now;

        File.WriteAllText(metaPath,
            JsonSerializer.Serialize(meta, JsonOptions), new UTF8Encoding(false));

        result.SkillsImported++;
    }


    private static string EmbedFrontmatter(AgentDefinition def, string content)
    {
        var trimmed = content.TrimStart();
        if (trimmed.StartsWith("---\n", StringComparison.Ordinal) ||
            trimmed.StartsWith("---\r\n", StringComparison.Ordinal))
            return content; // already has frontmatter

        var name = (string.IsNullOrWhiteSpace(def.Id) ? def.Name : def.Id)
            .Replace("\\", "\\\\").Replace("\"", "\\\"");
        var description = def.Description.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var extraLines = (def.FrontmatterClaude ?? "")
            .Replace("\r\n", "\n").Split('\n')
            .Select(l => l.TrimEnd())
            .Where(l => !string.IsNullOrWhiteSpace(l) && l.Trim() != "---")
            .ToList();
        var extraBlock = extraLines.Count > 0 ? "\n" + string.Join("\n", extraLines) : "";
        return $"---\nname: \"{name}\"\ndescription: \"{description}\"{extraBlock}\n---\n\n{trimmed}";
    }


    // ─── Helpers ──────────────────────────────────────────────────────────

    private static void EnsureDir(string dir)
    {
        if (!Directory.Exists(dir))
            Directory.CreateDirectory(dir);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AgentHubService] Delete failed: {path} - {ex.Message}");
        }
    }

    private static void AddDirectoryToZip(ZipArchive zip, string sourceDir, string zipPrefix)
    {
        if (!Directory.Exists(sourceDir))
            return;

        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, file).Replace("\\", "/");
            zip.CreateEntryFromFile(file, $"{zipPrefix}/{relative}");
        }
    }

    private static string? FindFirstExistingDirectory(params string[] candidates)
    {
        foreach (var dir in candidates)
        {
            if (Directory.Exists(dir))
                return dir;
        }
        return null;
    }

    private static void CopyDirectoryContents(string sourceDir, string targetDir, bool validateRootDefinitionFiles = false)
    {
        EnsureDir(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, file);
            if (validateRootDefinitionFiles)
            {
                if (relative.Contains(Path.DirectorySeparatorChar) || relative.Contains(Path.AltDirectorySeparatorChar))
                {
                    Debug.WriteLine($"[AgentHubService] Skipping nested definition file on import: '{relative}'");
                    continue;
                }
                var ext = Path.GetExtension(relative);
                if (!ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
                    && !ext.Equals(".md", StringComparison.OrdinalIgnoreCase))
                {
                    Debug.WriteLine($"[AgentHubService] Skipping unsupported definition file on import: '{relative}'");
                    continue;
                }
                var stem = Path.GetFileNameWithoutExtension(relative);
                if (!IsValidId(stem))
                {
                    Debug.WriteLine($"[AgentHubService] Skipping definition file with invalid ID on import: '{relative}'");
                    continue;
                }
            }

            var targetPath = Path.GetFullPath(Path.Combine(targetDir, relative));
            if (!IsStrictlyWithinDirectory(targetDir, targetPath))
            {
                Debug.WriteLine($"[AgentHubService] Skipping file escaping target directory: '{relative}'");
                continue;
            }
            var targetParent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetParent))
                EnsureDir(targetParent);
            if (IsReparsePoint(targetPath))
            {
                Debug.WriteLine($"[AgentHubService] Skipping reparse point target file: '{targetPath}'");
                continue;
            }
            File.Copy(file, targetPath, overwrite: true);
        }
    }

    private static void TryDeleteDirectory(string dirPath, string expectedBaseDir)
    {
        try
        {
            var fullPath = Path.GetFullPath(dirPath);
            if (!IsStrictlyWithinDirectory(expectedBaseDir, fullPath))
            {
                Debug.WriteLine($"[AgentHubService] Refusing to delete path outside base dir: {fullPath}");
                return;
            }
            if (!Directory.Exists(fullPath)) return;
            if (IsReparsePoint(fullPath))
            {
                Debug.WriteLine($"[AgentHubService] Refusing recursive delete on reparse point: {fullPath}");
                return;
            }
            Directory.Delete(fullPath, recursive: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AgentHubService] Directory cleanup failed: {dirPath} - {ex.Message}");
        }
    }

    private string ResolveAgentHubConfigDir()
    {
        var settings = _configService.LoadSettings();
        if (!string.IsNullOrWhiteSpace(settings.CloudSyncRoot))
        {
            var cloudRoot = Environment.ExpandEnvironmentVariables(settings.CloudSyncRoot).Trim();
            return Path.Combine(cloudRoot, "_config");
        }

        return _configService.ConfigDir;
    }

    // ─── Embedded skill helpers ───────────────────────────────────────────

    private static List<(string RelativePath, string Content)> ReadEmbeddedSkillFiles(string skillName)
    {
        var manifest = ReadCclAssetText($"skills/{skillName}/MANIFEST");
        if (manifest != null)
        {
            var results = new List<(string, string)>();
            foreach (var line in manifest.Split('\n'))
            {
                var relativePath = line.Trim();
                if (string.IsNullOrEmpty(relativePath)) continue;
                var content = ReadCclAssetText($"skills/{skillName}/{relativePath}");
                if (content != null) results.Add((relativePath, content));
            }
            return results;
        }

        var skillContent = ReadCclAssetText($"skills/{skillName}/SKILL.md");
        if (skillContent != null)
            return [("SKILL.md", skillContent)];

        return [];
    }

    internal static string? ReadCclAssetText(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var suffix = $"Assets.ContextCompressionLayer.{normalized.Replace('/', '.')}";
        var resourceNames = _assembly.GetManifestResourceNames();
        var resourceName = Array.Find(resourceNames,
            n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        if (resourceName == null)
        {
            var normalizedSuffix = NormalizeResourceKey(suffix);
            resourceName = Array.Find(resourceNames,
                n => NormalizeResourceKey(n).EndsWith(normalizedSuffix, StringComparison.Ordinal));
        }

        if (resourceName == null) return null;

        using var stream = _assembly.GetManifestResourceStream(resourceName);
        if (stream == null) return null;
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        return reader.ReadToEnd();
    }

    private static string NormalizeResourceKey(string key)
        => key.Replace('-', '_').Replace(' ', '_').ToLowerInvariant();

    private static string SkillIdToDisplayName(string id)
    {
        var parts = id.Split('-');
        return string.Join(" ", parts.Select(p =>
            p.Length > 0 ? char.ToUpperInvariant(p[0]) + p[1..] : p));
    }
}
