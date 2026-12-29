using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Curia.Helpers;
using Curia.Models;

namespace Curia.Services;

public class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions JsonOptionsWithEnum = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new CuriaEnumConverterFactory() }
    };

    public string ConfigDir { get; }

    private readonly object _settingsCacheLock = new();
    private AppSettings? _cachedSettings;
    private bool _cachedSettingsExists;
    private DateTime _cachedSettingsWriteTimeUtc;
    private long _cachedSettingsLength = -1;

    public ConfigService()
    {
        ConfigDir = DetectConfigDir();
    }

    public ConfigService(string configDir)
    {
        ConfigDir = configDir;
    }

    private static string DetectConfigDir()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        // 1. 環境変数オーバーライド
        var envOverride = Environment.GetEnvironmentVariable("CURIA_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(envOverride) && Directory.Exists(envOverride))
            return envOverride;

        // 2. 新標準パス
        var newPath = Path.Combine(userProfile, ".curia");
        if (File.Exists(Path.Combine(newPath, "settings.json")))
            return newPath;

        // 3. 後方互換 (旧パス)
        var legacyPath = Path.Combine(userProfile, "Documents", "Projects", "_config");
        if (File.Exists(Path.Combine(legacyPath, "settings.json")))
            return legacyPath;

        // 4. 初回起動デフォルト
        return newPath;
    }

    // ---------- AppSettings ----------

    public AppSettings LoadSettings()
    {
        return GetCachedSettingsInternal().Clone();
    }

    public void SaveSettings(AppSettings settings)
    {
        EnsureConfigDir();
        var path = Path.Combine(ConfigDir, "settings.json");
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        lock (_settingsCacheLock)
        {
            try
            {
                WriteTextAtomic(path, json);
                var fi = new FileInfo(path);
                if (fi.Exists)
                {
                    _cachedSettings = NormalizeSettings(settings.Clone());
                    _cachedSettingsExists = true;
                    _cachedSettingsWriteTimeUtc = fi.LastWriteTimeUtc;
                    _cachedSettingsLength = fi.Length;
                }
                else
                {
                    InvalidateSettingsCacheLocked();
                }
            }
            catch
            {
                InvalidateSettingsCacheLocked();
                throw;
            }
        }
    }

    // ---------- Asana モード判定 ----------

    public bool IsAsanaConfigured()
    {
        var envToken = Environment.GetEnvironmentVariable("ASANA_TOKEN");
        if (!string.IsNullOrWhiteSpace(envToken)) return true;
        var global = LoadAsanaGlobalConfig();
        return !string.IsNullOrWhiteSpace(global.AsanaToken);
    }

    // ---------- AsanaGlobalConfig ----------

    public AsanaGlobalConfig LoadAsanaGlobalConfig()
    {
        var path = Path.Combine(ConfigDir, "asana_global.json");
        if (!File.Exists(path))
            return new AsanaGlobalConfig();

        try
        {
            var (content, _) = EncodingDetector.ReadFile(path);
            return JsonSerializer.Deserialize<AsanaGlobalConfig>(content, JsonOptions) ?? new AsanaGlobalConfig();
        }
        catch (JsonException ex)
        {
            Debug.WriteLine($"[ConfigService] LoadAsanaGlobalConfig corrupt JSON: {ex}");
            BackupCorruptedFile(path);
            return new AsanaGlobalConfig();
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"[ConfigService] LoadAsanaGlobalConfig I/O error: {ex}");
            return new AsanaGlobalConfig();
        }
    }

    public void SaveAsanaGlobalConfig(AsanaGlobalConfig config)
    {
        EnsureConfigDir();
        var path = Path.Combine(ConfigDir, "asana_global.json");
        var json = JsonSerializer.Serialize(config, JsonOptions);
        WriteTextAtomic(path, json);
    }

    // ---------- HiddenProjects ----------

    public List<string> LoadHiddenProjects()
    {
        var path = Path.Combine(ConfigDir, "hidden_projects.json");
        if (!File.Exists(path))
            return [];

        try
        {
            var content = File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return JsonSerializer.Deserialize<List<string>>(content, JsonOptions) ?? [];
        }
        catch (JsonException ex)
        {
            Debug.WriteLine($"[ConfigService] LoadHiddenProjects corrupt JSON: {ex}");
            BackupCorruptedFile(path);
            return [];
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"[ConfigService] LoadHiddenProjects I/O error: {ex}");
            return [];
        }
    }

    public void SaveHiddenProjects(List<string> hidden)
    {
        EnsureConfigDir();
        var path = Path.Combine(ConfigDir, "hidden_projects.json");
        var json = JsonSerializer.Serialize(hidden, JsonOptions);
        WriteTextAtomic(path, json);
    }

    // ---------- ProjectOrder ----------

    public List<string> LoadProjectOrder()
    {
        var path = Path.Combine(ConfigDir, "project_order.json");
        if (!File.Exists(path))
            return [];

        try
        {
            var content = File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return JsonSerializer.Deserialize<List<string>>(content, JsonOptions) ?? [];
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ConfigService] LoadProjectOrder error: {ex}");
            return [];
        }
    }

    public void SaveProjectOrder(List<string> order)
    {
        EnsureConfigDir();
        var path = Path.Combine(ConfigDir, "project_order.json");
        var json = JsonSerializer.Serialize(order, JsonOptions);
        WriteTextAtomic(path, json);
    }

    // ---------- PinnedFolders ----------

    public List<PinnedFolder> LoadPinnedFolders()
    {
        var path = Path.Combine(ConfigDir, "pinned_folders.json");
        if (!File.Exists(path))
            return [];

        try
        {
            var content = File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return JsonSerializer.Deserialize<List<PinnedFolder>>(content, JsonOptions) ?? [];
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ConfigService] LoadPinnedFolders error: {ex}");
            return [];
        }
    }

    public void SavePinnedFolders(List<PinnedFolder> pinned)
    {
        EnsureConfigDir();
        var path = Path.Combine(ConfigDir, "pinned_folders.json");
        var json = JsonSerializer.Serialize(pinned, JsonOptions);
        WriteTextAtomic(path, json);
    }

    // ---------- WindowPlacement ----------

    public WindowPlacement? LoadWindowPlacement()
    {
        var path = Path.Combine(ConfigDir, "window_state.json");
        if (!File.Exists(path))
            return null;
        try
        {
            var content = File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return JsonSerializer.Deserialize<WindowPlacement>(content, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void SaveWindowPlacement(WindowPlacement placement)
    {
        EnsureConfigDir();
        var path = Path.Combine(ConfigDir, "window_state.json");
        var json = JsonSerializer.Serialize(placement, JsonOptions);
        WriteTextAtomic(path, json);
    }

    // ---------- AgentHubState ----------

    public AgentHubState LoadAgentHubState()
    {
        var path = Path.Combine(ConfigDir, "agent_hub_state.json");
        if (!File.Exists(path))
            return new AgentHubState();
        try
        {
            var content = File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return JsonSerializer.Deserialize<AgentHubState>(content, JsonOptionsWithEnum) ?? new AgentHubState();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ConfigService] LoadAgentHubState error: {ex}");
            return new AgentHubState();
        }
    }

    public void SaveAgentHubState(AgentHubState state)
    {
        EnsureConfigDir();
        var path = Path.Combine(ConfigDir, "agent_hub_state.json");
        var json = JsonSerializer.Serialize(state, JsonOptionsWithEnum);
        WriteTextAtomic(path, json);
    }

    // ---------- GlobalAgentHubProfiles ----------

    public List<GlobalDeploymentProfile> LoadGlobalAgentHubProfiles()
    {
        var path = Path.Combine(ConfigDir, "global_agent_hub_profiles.json");
        if (!File.Exists(path))
        {
            var defaults = CreateDefaultGlobalProfiles();
            SaveGlobalAgentHubProfiles(defaults);
            ExpandGlobalProfilePaths(defaults);
            return defaults;
        }

        try
        {
            var content = File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            var parsed = JsonSerializer.Deserialize<GlobalDeploymentProfilesConfig>(content, JsonOptionsWithEnum);
            var profiles = parsed?.Profiles ?? [];
            if (profiles.Count == 0)
            {
                profiles = CreateDefaultGlobalProfiles();
                SaveGlobalAgentHubProfiles(profiles);
            }

            ExpandGlobalProfilePaths(profiles);
            return profiles;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ConfigService] LoadGlobalAgentHubProfiles error: {ex}");
            var fallback = CreateDefaultGlobalProfiles();
            ExpandGlobalProfilePaths(fallback);
            return fallback;
        }
    }

    public void SaveGlobalAgentHubProfiles(List<GlobalDeploymentProfile> profiles)
    {
        EnsureConfigDir();
        var normalized = profiles
            .Where(p => p != null)
            .Select(p =>
            {
                p.UpdatedAt = DateTimeOffset.Now;
                return p;
            })
            .ToList();
        var payload = new GlobalDeploymentProfilesConfig
        {
            Profiles = normalized
        };
        var path = Path.Combine(ConfigDir, "global_agent_hub_profiles.json");
        var json = JsonSerializer.Serialize(payload, JsonOptionsWithEnum);
        WriteTextAtomic(path, json);
    }

    // ---------- AsanaProjectConfig (per project) ----------

    public Models.AsanaProjectConfig? LoadAsanaProjectConfig(Models.ProjectInfo project)
    {
        var configPath = ResolveAsanaConfigPath(project);
        if (!File.Exists(configPath)) return null;
        try
        {
            var (content, _) = Helpers.EncodingDetector.ReadFile(configPath);
            return JsonSerializer.Deserialize<Models.AsanaProjectConfig>(content, JsonOptions);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ConfigService] LoadAsanaProjectConfig error: {ex}");
            return null;
        }
    }

    public void SaveAsanaProjectConfig(Models.ProjectInfo project, Models.AsanaProjectConfig config)
    {
        var configPath = ResolveAsanaConfigPath(project);
        var dir = Path.GetDirectoryName(configPath)!;
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(config, JsonOptions);
        WriteTextAtomic(configPath, json);
    }

    public string ResolveAsanaConfigPath(Models.ProjectInfo project)
    {
        var settings = GetCachedSettingsInternal();
        var syncRoot = settings.CloudSyncRoot.TrimEnd('\\', '/');
        return project.Category == "domain"
            ? project.Tier == "mini"
                ? Path.Combine(syncRoot, "_domains", "_mini", project.Name, "asana_config.json")
                : Path.Combine(syncRoot, "_domains", project.Name, "asana_config.json")
            : project.Tier == "mini"
                ? Path.Combine(syncRoot, "_mini", project.Name, "asana_config.json")
                : Path.Combine(syncRoot, project.Name, "asana_config.json");
    }

    public string GetObsidianProjectPath(Models.ProjectInfo project)
    {
        var settings = GetCachedSettingsInternal();
        var obsRoot = settings.ObsidianVaultRoot.TrimEnd('\\', '/');
        var relPath = GetObsidianRelativePath(project);
        return Path.Combine(obsRoot, relPath);
    }

    public static string GetObsidianRelativePath(Models.ProjectInfo project)
    {
        if (project.Name == "_INHOUSE") return "_INHOUSE";
        return (project.Category, project.Tier) switch
        {
            ("domain", "mini") => Path.Combine("Projects", "_domains", "_mini", project.Name),
            ("domain", _)      => Path.Combine("Projects", "_domains", project.Name),
            (_, "mini")        => Path.Combine("Projects", "_mini", project.Name),
            _                  => Path.Combine("Projects", project.Name)
        };
    }

    // ---------- private ----------

    private void EnsureConfigDir()
    {
        if (!Directory.Exists(ConfigDir))
            Directory.CreateDirectory(ConfigDir);
    }

    private static void WriteTextAtomic(string path, string content)
        => EncodingDetector.WriteTextAtomic(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    private static void BackupCorruptedFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var backupPath = $"{path}.corrupt-{DateTime.Now:yyyyMMddHHmmss}.bak";
            File.Move(path, backupPath, overwrite: true);
            Debug.WriteLine($"[ConfigService] Backed up corrupted config to {backupPath}");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ConfigService] Failed to back up corrupted config {path}: {ex}");
        }
    }

    private AppSettings GetCachedSettingsInternal()
    {
        var path = Path.Combine(ConfigDir, "settings.json");
        lock (_settingsCacheLock)
        {
            var fi = new FileInfo(path);
            var exists = fi.Exists;
            var writeTimeUtc = exists ? fi.LastWriteTimeUtc : DateTime.MinValue;
            var length = exists ? fi.Length : -1L;

            if (_cachedSettings != null
                && _cachedSettingsExists == exists
                && _cachedSettingsWriteTimeUtc == writeTimeUtc
                && _cachedSettingsLength == length)
            {
                return _cachedSettings;
            }

            var loaded = NormalizeSettings(LoadSettingsCore(path, exists, out var cacheable));
            if (cacheable)
            {
                _cachedSettings = loaded;
                _cachedSettingsExists = exists;
                _cachedSettingsWriteTimeUtc = writeTimeUtc;
                _cachedSettingsLength = length;
            }
            else if (_cachedSettings != null)
            {
                return _cachedSettings;
            }
            return loaded;
        }
    }

    private void InvalidateSettingsCacheLocked()
    {
        _cachedSettings = null;
        _cachedSettingsExists = false;
        _cachedSettingsWriteTimeUtc = DateTime.MinValue;
        _cachedSettingsLength = -1L;
    }

    private static AppSettings NormalizeSettings(AppSettings settings)
    {
        // EnvironmentVariables 展開
        settings.LocalProjectsRoot = Environment.ExpandEnvironmentVariables(settings.LocalProjectsRoot ?? "");
        settings.CloudSyncRoot = Environment.ExpandEnvironmentVariables(settings.CloudSyncRoot ?? "");
        settings.ObsidianVaultRoot = Environment.ExpandEnvironmentVariables(settings.ObsidianVaultRoot ?? "");

        // デフォルト補正
        settings.Hotkey ??= new HotkeyConfig();
        settings.CaptureHotkey ??= new HotkeyConfig { Modifiers = "Ctrl+Shift", Key = "C" };
        settings.AsanaSync ??= new AsanaSyncConfig();
        settings.LlmParameters ??= [];
        if (string.Equals(settings.LlmProvider, "gemini_cli", StringComparison.OrdinalIgnoreCase))
            settings.LlmProvider = "antigravity";
        return settings;
    }

    private static AppSettings LoadSettingsCore(string path, bool exists, out bool cacheable)
    {
        cacheable = true;
        if (!exists)
            return new AppSettings();

        const int maxAttempts = 3;
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, encoding);
                var content = reader.ReadToEnd();
                return JsonSerializer.Deserialize<AppSettings>(content, JsonOptions) ?? new AppSettings();
            }
            catch (FileNotFoundException)
            {
                cacheable = false;
                return new AppSettings();
            }
            catch (IOException ex) when (attempt < maxAttempts)
            {
                Debug.WriteLine($"[ConfigService] LoadSettingsCore transient I/O error (attempt {attempt}): {ex.Message}");
                System.Threading.Thread.Sleep(25 * attempt);
            }
            catch (IOException ex)
            {
                Debug.WriteLine($"[ConfigService] LoadSettingsCore I/O error: {ex.Message}");
                cacheable = false;
                return new AppSettings();
            }
            catch (JsonException)
            {
                return new AppSettings();
            }
        }

        cacheable = false;
        return new AppSettings();
    }

    private static List<GlobalDeploymentProfile> CreateDefaultGlobalProfiles()
    {
        return
        [
            new GlobalDeploymentProfile
            {
                Id = "personal",
                Name = "Personal",
                ClaudeBasePath = "%USERPROFILE%\\.claude",
                CodexBasePath = "%USERPROFILE%\\.codex",
                CopilotBasePath = "%USERPROFILE%",
                AntigravityBasePath = "%USERPROFILE%\\.gemini\\config",
                ClaudeRuleFilePath = "%USERPROFILE%\\CLAUDE.md",
                CodexRuleFilePath = "%USERPROFILE%\\AGENTS.md",
                CopilotRuleFilePath = "%USERPROFILE%\\.github\\copilot-instructions.md",
                AntigravityRuleFilePath = "%USERPROFILE%\\.gemini\\config\\GEMINI.md",
                UpdatedAt = DateTimeOffset.Now
            }
        ];
    }

    private static void ExpandGlobalProfilePaths(IEnumerable<GlobalDeploymentProfile> profiles)
    {
        foreach (var profile in profiles)
        {
            profile.ClaudeBasePath = Environment.ExpandEnvironmentVariables(profile.ClaudeBasePath ?? "");
            profile.CodexBasePath = Environment.ExpandEnvironmentVariables(profile.CodexBasePath ?? "");
            profile.CopilotBasePath = Environment.ExpandEnvironmentVariables(profile.CopilotBasePath ?? "");
            profile.AntigravityBasePath = Environment.ExpandEnvironmentVariables(profile.AntigravityBasePath ?? "");
            profile.ClaudeRuleFilePath = Environment.ExpandEnvironmentVariables(profile.ClaudeRuleFilePath ?? "");
            profile.CodexRuleFilePath = Environment.ExpandEnvironmentVariables(profile.CodexRuleFilePath ?? "");
            profile.CopilotRuleFilePath = Environment.ExpandEnvironmentVariables(profile.CopilotRuleFilePath ?? "");
            profile.AntigravityRuleFilePath = Environment.ExpandEnvironmentVariables(profile.AntigravityRuleFilePath ?? "");
        }
    }
}
