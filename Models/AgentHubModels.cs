using System.Text.Json;
using System.Text.Json.Serialization;

namespace Curia.Models;

[JsonConverter(typeof(CliTargetJsonConverter))]
public enum CliTarget
{
    Claude,
    Codex,
    Copilot,
    Antigravity
}

// Reads legacy "Gemini" values as Antigravity while writing the new name.
public sealed class CliTargetJsonConverter : JsonConverter<CliTarget>
{
    public override CliTarget Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var value = reader.GetString();
            if (string.Equals(value, "Gemini", StringComparison.OrdinalIgnoreCase))
                return CliTarget.Antigravity;
            if (Enum.TryParse<CliTarget>(value, ignoreCase: true, out var parsed))
                return parsed;
        }
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var number) &&
            Enum.IsDefined(typeof(CliTarget), number))
            return (CliTarget)number;
        throw new JsonException("Invalid CliTarget value.");
    }

    public override void Write(Utf8JsonWriter writer, CliTarget value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

// Handles CliTarget aliases while keeping standard string serialization for other enums.
public sealed class CuriaEnumConverterFactory : JsonConverterFactory
{
    private readonly JsonStringEnumConverter _fallback = new();

    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        typeToConvert == typeof(CliTarget)
            ? new CliTargetJsonConverter()
            : _fallback.CreateConverter(typeToConvert, options);
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DeploymentScopeType
{
    Project,
    Global,
    Folder
}

public class AgentDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string FrontmatterYaml { get; set; } = "";
    public string FrontmatterClaude { get; set; } = "";
    public string FrontmatterCodex { get; set; } = "";
    public string FrontmatterCopilot { get; set; } = "";
    public string FrontmatterAntigravity { get; set; } = "";
    public string ContentFile { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    // Backward compatibility with saved definitions that used FrontmatterGemini.
    [JsonPropertyName("FrontmatterGemini")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyFrontmatterGemini
    {
        get => null;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(FrontmatterAntigravity))
                FrontmatterAntigravity = value;
        }
    }
}

public class ContextRuleDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string ContentFile { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public class AgentDeployment
{
    public string ProjectName { get; set; } = "";
    public string TargetSubPath { get; set; } = "";
    public DeploymentScopeType ScopeType { get; set; } = DeploymentScopeType.Project;
    public string ScopeId { get; set; } = "";
    public string AgentId { get; set; } = "";
    public List<CliTarget> CliTargets { get; set; } = [];
    public DateTimeOffset DeployedAt { get; set; } = DateTimeOffset.Now;
}

public class RuleDeployment
{
    public string ProjectName { get; set; } = "";
    public string TargetSubPath { get; set; } = "";
    public DeploymentScopeType ScopeType { get; set; } = DeploymentScopeType.Project;
    public string ScopeId { get; set; } = "";
    public string RuleId { get; set; } = "";
    public List<CliTarget> CliTargets { get; set; } = [];
    public DateTimeOffset DeployedAt { get; set; } = DateTimeOffset.Now;
}

public class SkillDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsBuiltIn { get; set; } = false;
    public string ContentDirectory { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public class SkillDeployment
{
    public string ProjectName { get; set; } = "";
    public string TargetSubPath { get; set; } = "";
    public DeploymentScopeType ScopeType { get; set; } = DeploymentScopeType.Project;
    public string ScopeId { get; set; } = "";
    public string SkillId { get; set; } = "";
    public List<CliTarget> CliTargets { get; set; } = [];
    public DateTimeOffset DeployedAt { get; set; } = DateTimeOffset.Now;
}

public class GlobalDeploymentProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";

    public string ClaudeBasePath { get; set; } = "";
    public string CodexBasePath { get; set; } = "";
    public string CopilotBasePath { get; set; } = "";
    public string AntigravityBasePath { get; set; } = "";

    public string ClaudeRuleFilePath { get; set; } = "";
    public string CodexRuleFilePath { get; set; } = "";
    public string CopilotRuleFilePath { get; set; } = "";
    public string AntigravityRuleFilePath { get; set; } = "";

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    // Backward compatibility with saved profiles that used GeminiBasePath / GeminiRuleFilePath.
    [JsonPropertyName("GeminiBasePath")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyGeminiBasePath
    {
        get => null;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(AntigravityBasePath))
                AntigravityBasePath = value;
        }
    }

    [JsonPropertyName("GeminiRuleFilePath")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyGeminiRuleFilePath
    {
        get => null;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(AntigravityRuleFilePath))
                AntigravityRuleFilePath = value;
        }
    }
}

public class GlobalDeploymentProfilesConfig
{
    public List<GlobalDeploymentProfile> Profiles { get; set; } = [];
}

public class AgentHubState
{
    public List<AgentDeployment> AgentDeployments { get; set; } = [];
    public List<RuleDeployment> RuleDeployments { get; set; } = [];
    public List<SkillDeployment> SkillDeployments { get; set; } = [];
}

public class ImportDirectoryResult
{
    public int AgentsImported { get; set; }
    public int AgentsSkipped  { get; set; }
    public int SkillsImported { get; set; }
    public int SkillsSkipped  { get; set; }
    public List<string> Errors { get; set; } = [];

    public string ToStatusMessage()
    {
        var parts = new List<string>();
        if (AgentsImported > 0) parts.Add($"{AgentsImported} agent(s) imported");
        if (AgentsSkipped  > 0) parts.Add($"{AgentsSkipped} skipped (already exist)");
        if (SkillsImported > 0) parts.Add($"{SkillsImported} skill(s) imported");
        if (SkillsSkipped  > 0) parts.Add($"{SkillsSkipped} skill(s) skipped (already exist)");
        if (Errors.Count   > 0) parts.Add($"{Errors.Count} error(s)");
        return parts.Count == 0 ? "Nothing found to import." : string.Join(", ", parts) + ".";
    }
}
