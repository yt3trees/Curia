using System.Text.Json;
using System.Text.Json.Nodes;
using Curia.Models;

namespace Curia.Services.Agent;

/// <summary>Validates canonical JSON Schema descriptors and provider-independent tool arguments.</summary>
public static class AgentToolContract
{
    public static string NormalizeSchema(string schema)
    {
        var parsed = JsonNode.Parse(schema) as JsonObject
            ?? throw new InvalidOperationException("Agent tool parameters must be a JSON object.");
        if (parsed.Count == 0)
            return """{"type":"object","properties":{},"additionalProperties":false}""";
        if (!string.Equals(parsed["type"]?.GetValue<string>(), "object", StringComparison.Ordinal)
            || parsed["properties"] is not JsonObject)
            throw new InvalidOperationException("Agent tool parameters must be an object JSON Schema.");
        parsed["additionalProperties"] ??= false;
        return parsed.ToJsonString();
    }

    public static bool TryValidate(string normalizedSchema, JsonObject arguments, out string error)
    {
        error = "";
        var schema = JsonNode.Parse(normalizedSchema) as JsonObject;
        var properties = schema?["properties"] as JsonObject;
        if (schema == null || properties == null) { error = "Tool schema is invalid."; return false; }
        foreach (var required in schema["required"]?.AsArray().Select(value => value?.GetValue<string>()) ?? [])
            if (string.IsNullOrWhiteSpace(required) || arguments[required] == null) { error = $"{required} is required."; return false; }
        foreach (var (name, value) in arguments)
        {
            if (properties[name] is not JsonObject property) { error = $"Unsupported argument: {name}."; return false; }
            var type = property["type"]?.GetValue<string>();
            if (!MatchesType(value, type)) { error = $"{name} must be a {type}."; return false; }
            if (property["enum"] is JsonArray allowed && value is JsonValue enumValue
                && enumValue.TryGetValue<string>(out var supplied))
            {
                if (!allowed.Any(item => string.Equals(item?.GetValue<string>(), supplied, StringComparison.OrdinalIgnoreCase)))
                { error = $"{name} has an unsupported value."; return false; }
            }
            if (type == "array" && value is JsonArray itemsArray && property["items"] is JsonObject itemSchema)
            {
                var itemType = itemSchema["type"]?.GetValue<string>();
                var itemAllowed = itemSchema["enum"] as JsonArray;
                foreach (var item in itemsArray)
                {
                    if (!MatchesType(item, itemType)) { error = $"{name} items must be {itemType}."; return false; }
                    if (itemAllowed != null && item is JsonValue itemVal && itemVal.TryGetValue<string>(out var itemStr)
                        && !itemAllowed.Any(a => string.Equals(a?.GetValue<string>(), itemStr, StringComparison.OrdinalIgnoreCase)))
                    { error = $"{name} contains an unsupported value: {itemStr}."; return false; }
                }
            }
        }
        return true;
    }

    public static string ToEnvelope(AgentToolResult result, int maxChars)
    {
        var content = result.Content ?? "";
        var truncated = content.Length > maxChars;
        if (truncated) content = content[..maxChars];
        JsonNode? data;
        try { data = JsonNode.Parse(content); }
        catch (JsonException) { data = JsonValue.Create(content); }
        return new JsonObject
        {
            ["success"] = result.Success,
            ["code"] = result.Code,
            ["summary"] = result.DisplaySummary ?? (result.Success ? "Completed" : "Failed"),
            ["data"] = data,
            ["truncated"] = result.Truncated || truncated,
            ["next_cursor"] = result.NextCursor
        }.ToJsonString();
    }

    private static bool MatchesType(JsonNode? value, string? type) => type switch
    {
        "string" => value is JsonValue stringValue && stringValue.TryGetValue<string>(out _),
        "integer" => value is JsonValue numberValue && (numberValue.TryGetValue<int>(out _) || numberValue.TryGetValue<long>(out _)),
        "boolean" => value is JsonValue boolValue && boolValue.TryGetValue<bool>(out _),
        "array" => value is JsonArray,
        _ => true
    };
}