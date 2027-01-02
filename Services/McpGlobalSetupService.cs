using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Curia.Helpers;
using Curia.Platform;

namespace Curia.Services;

public enum McpClientState
{
    NotConfigured,
    Configured,
    Outdated,
    InvalidConfig
}

public sealed record McpClientStatus(
    string Key,
    string Name,
    string ConfigPath,
    McpClientState State,
    string? ConfiguredCommand,
    string[] ConfiguredArgs,
    string? Detail);

/// <summary>
/// Claude Code / Codex / GitHub Copilot CLI / Antigravity のグローバル MCP 設定を検出し、
/// 既存のユーザー設定を壊さずに Curia MCP (curia) の登録・更新・解除を行う。
/// </summary>
public sealed class McpGlobalSetupService
{
    private const string ServerKey = "curia";
    private const string GlobalFlag = "--curia-mcp";

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonDocumentOptions ReadJsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly string _homeDirectory;
    private readonly Func<string?> _resolveExecutablePath;
    private readonly string? _codexHomeOverride;

    public McpGlobalSetupService()
        : this(null, null, null)
    {
    }

    internal McpGlobalSetupService(string? homeDirectory, Func<string?>? resolveExecutablePath, string? codexHomeOverride = null)
    {
        _homeDirectory = string.IsNullOrWhiteSpace(homeDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : homeDirectory;
        _resolveExecutablePath = resolveExecutablePath ?? ResolveDefaultExecutablePath;
        _codexHomeOverride = codexHomeOverride;
    }

    public static IReadOnlyList<(string Key, string Name)> SupportedClients { get; } =
    [
        ("claude", "Claude Code"),
        ("codex", "Codex"),
        ("copilot", "GitHub Copilot CLI"),
        ("antigravity", "Antigravity")
    ];

    public string? GetExecutablePath() => _resolveExecutablePath();

    public string GetConfigPath(string clientKey) => clientKey switch
    {
        "claude" => Path.Combine(_homeDirectory, ".claude.json"),
        "codex" => ResolveCodexConfigPath(),
        "copilot" => Path.Combine(_homeDirectory, ".copilot", "mcp-config.json"),
        "antigravity" => Path.Combine(_homeDirectory, ".gemini", "antigravity", "mcp_config.json"),
        _ => throw new ArgumentOutOfRangeException(nameof(clientKey), $"Unknown MCP client: {clientKey}")
    };

    private string ResolveCodexConfigPath()
    {
        var codexHome = _codexHomeOverride ?? Environment.GetEnvironmentVariable("CODEX_HOME");
        var baseDir = !string.IsNullOrWhiteSpace(codexHome)
            ? OsShell.ExpandPath(codexHome)
            : Path.Combine(_homeDirectory, ".codex");
        return Path.Combine(baseDir, "config.toml");
    }

    public static string? ResolveDefaultExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var name = Path.GetFileNameWithoutExtension(processPath);
            if (!string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                try { return Path.GetFullPath(processPath); }
                catch { return processPath; }
            }
        }

        // dotnet run などの開発実行時は出力フォルダーのネイティブ実行ファイルを探す
        var candidate = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Curia.exe" : "Curia.Mac");
        if (File.Exists(candidate))
        {
            try { return Path.GetFullPath(candidate); }
            catch { return candidate; }
        }
        return null;
    }

    public IReadOnlyList<McpClientStatus> GetAllStatuses()
        => SupportedClients.Select(c => GetStatus(c.Key)).ToList();

    public McpClientStatus GetStatus(string clientKey)
    {
        var client = SupportedClients.FirstOrDefault(c => c.Key == clientKey);
        if (client.Key == null)
            throw new ArgumentOutOfRangeException(nameof(clientKey), $"Unknown MCP client: {clientKey}");

        var configPath = GetConfigPath(clientKey);
        var expectedExe = GetExecutablePath();

        return clientKey == "codex"
            ? InspectToml(client.Key, client.Name, configPath, expectedExe)
            : InspectJson(client.Key, client.Name, configPath, expectedExe);
    }

    public McpClientStatus Register(string clientKey)
    {
        var exe = GetExecutablePath();
        if (string.IsNullOrWhiteSpace(exe))
            throw new InvalidOperationException(Loc.Get("Str_Memory_McpNoExecutable"));

        var configPath = GetConfigPath(clientKey);
        if (clientKey == "codex")
            UpsertToml(configPath, exe);
        else
            UpsertJson(clientKey, configPath, exe);

        return GetStatus(clientKey);
    }

    public McpClientStatus Unregister(string clientKey)
    {
        var configPath = GetConfigPath(clientKey);
        if (clientKey == "codex")
            RemoveToml(configPath);
        else
            RemoveJson(configPath);

        return GetStatus(clientKey);
    }

    /// <summary>画面表示・クリップボードコピー用の設定スニペットを返す。</summary>
    public string BuildSnippet(string clientKey)
    {
        var exe = GetExecutablePath() ?? (OperatingSystem.IsWindows() ? @"C:\path\to\Curia.exe" : "/Applications/Curia.app/Contents/MacOS/Curia.Mac");
        return clientKey switch
        {
            "claude" => BuildClaudeSnippet(exe),
            "codex" => BuildCodexSnippet(exe),
            "copilot" => BuildCopilotSnippet(exe),
            "antigravity" => BuildAntigravitySnippet(exe),
            "vscode" => BuildVsCodeSnippet(exe),
            _ => throw new ArgumentOutOfRangeException(nameof(clientKey), $"Unknown MCP client: {clientKey}")
        };
    }

    public string BuildManualGuide(string? connectionId = null)
    {
        var exe = GetExecutablePath() ?? (OperatingSystem.IsWindows() ? @"C:\path\to\Curia.exe" : "/Applications/Curia.app/Contents/MacOS/Curia.Mac");
        var sb = new StringBuilder();
        sb.AppendLine("# Curia MCP Setup");
        sb.AppendLine();
        sb.AppendLine($"Executable: {exe}");
        sb.AppendLine($"Global arguments: [\"{GlobalFlag}\"]");
        if (!string.IsNullOrWhiteSpace(connectionId))
            sb.AppendLine($"This scope connection ID (optional fixed mode): {connectionId}");
        sb.AppendLine();
        sb.AppendLine("## Claude Code (CLI / ~/.claude.json)");
        sb.AppendLine(BuildClaudeSnippet(exe));
        sb.AppendLine();
        sb.AppendLine("## Codex (~/.codex/config.toml)");
        sb.AppendLine(BuildCodexSnippet(exe));
        sb.AppendLine();
        sb.AppendLine("## GitHub Copilot CLI (~/.copilot/mcp-config.json)");
        sb.AppendLine(BuildCopilotSnippet(exe));
        sb.AppendLine();
        sb.AppendLine("## Antigravity (~/.gemini/antigravity/mcp_config.json)");
        sb.AppendLine(BuildAntigravitySnippet(exe));
        sb.AppendLine();
        sb.AppendLine("## VS Code (.vscode/mcp.json)");
        sb.AppendLine(BuildVsCodeSnippet(exe));
        return sb.ToString().TrimEnd();
    }

    private static string BuildClaudeSnippet(string exe)
    {
        var json = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                [ServerKey] = BuildJsonServerNode("claude", exe)
            }
        }.ToJsonString(WriteJsonOptions);
        return $"claude mcp add --scope user {ServerKey} -- \"{exe}\" {GlobalFlag}\n\n{json}";
    }

    private static string BuildCodexSnippet(string exe)
        => $"[mcp_servers.{ServerKey}]\ncommand = \"{EscapeTomlBasicString(exe)}\"\nargs = [\"{GlobalFlag}\"]";

    private static string BuildCopilotSnippet(string exe) => new JsonObject
    {
        ["mcpServers"] = new JsonObject
        {
            [ServerKey] = BuildJsonServerNode("copilot", exe)
        }
    }.ToJsonString(WriteJsonOptions);

    private static string BuildAntigravitySnippet(string exe) => new JsonObject
    {
        ["mcpServers"] = new JsonObject
        {
            [ServerKey] = BuildJsonServerNode("antigravity", exe)
        }
    }.ToJsonString(WriteJsonOptions);

    private static string BuildVsCodeSnippet(string exe) => new JsonObject
    {
        ["servers"] = new JsonObject
        {
            [ServerKey] = new JsonObject
            {
                ["type"] = "stdio",
                ["command"] = exe,
                ["args"] = new JsonArray(GlobalFlag),
                ["cwd"] = "${workspaceFolder}"
            }
        }
    }.ToJsonString(WriteJsonOptions);

    private static JsonObject BuildJsonServerNode(string clientKey, string exe)
    {
        var obj = new JsonObject();
        if (clientKey == "claude")
            obj["type"] = "stdio";
        else if (clientKey == "copilot")
            obj["type"] = "local";

        obj["command"] = exe;
        obj["args"] = new JsonArray(GlobalFlag);

        if (clientKey == "copilot")
            obj["tools"] = new JsonArray("*");

        return obj;
    }

    // ───────────── JSON 設定ファイル ─────────────

    private static McpClientStatus InspectJson(string key, string name, string configPath, string? expectedExe)
    {
        if (!File.Exists(configPath))
            return new(key, name, configPath, McpClientState.NotConfigured, null, [], null);

        string text;
        try { text = File.ReadAllText(configPath, Encoding.UTF8); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(key, name, configPath, McpClientState.InvalidConfig, null, [], ex.Message);
        }

        if (string.IsNullOrWhiteSpace(text))
            return new(key, name, configPath, McpClientState.NotConfigured, null, [], null);

        JsonObject root;
        try
        {
            if (JsonNode.Parse(text, null, ReadJsonOptions) is not JsonObject parsed)
                return new(key, name, configPath, McpClientState.InvalidConfig, null, [], "JSON root must be an object.");
            root = parsed;
        }
        catch (JsonException ex)
        {
            return new(key, name, configPath, McpClientState.InvalidConfig, null, [], ex.Message);
        }

        if (!root.TryGetPropertyValue("mcpServers", out var serversNode) || serversNode == null)
            return new(key, name, configPath, McpClientState.NotConfigured, null, [], null);

        if (serversNode is not JsonObject servers)
            return new(key, name, configPath, McpClientState.InvalidConfig, null, [], "\"mcpServers\" must be an object.");

        if (!servers.TryGetPropertyValue(ServerKey, out var curiaNode) || curiaNode == null)
            return new(key, name, configPath, McpClientState.NotConfigured, null, [], null);

        if (curiaNode is not JsonObject curiaObj)
            return new(key, name, configPath, McpClientState.Outdated, null, [], "Invalid \"curia\" entry.");

        var cmd = curiaObj["command"] is JsonValue cmdVal && cmdVal.TryGetValue<string>(out var cmdStr) ? cmdStr : null;
        var args = curiaObj["args"] is JsonArray arr
            ? arr.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                 .Where(s => s != null)
                 .Cast<string>()
                 .ToArray()
            : [];

        return EvaluateConfiguredEntry(key, name, configPath, cmd, args, expectedExe);
    }

    private static void UpsertJson(string clientKey, string configPath, string exe)
    {
        JsonObject root;
        if (File.Exists(configPath))
        {
            var text = File.ReadAllText(configPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text))
            {
                root = new JsonObject();
            }
            else
            {
                JsonNode? parsed;
                try { parsed = JsonNode.Parse(text, null, ReadJsonOptions); }
                catch (JsonException ex)
                {
                    throw new IOException($"Existing JSON config could not be parsed ({configPath}): {ex.Message}", ex);
                }
                if (parsed is not JsonObject obj)
                    throw new IOException($"Existing JSON config root is not an object ({configPath}).");
                root = obj;
            }
        }
        else
        {
            root = new JsonObject();
        }

        JsonObject servers;
        if (root.TryGetPropertyValue("mcpServers", out var existingServers) && existingServers != null)
        {
            if (existingServers is not JsonObject existingObj)
                throw new IOException($"Existing \"mcpServers\" entry is not an object ({configPath}).");
            servers = existingObj;
        }
        else
        {
            servers = new JsonObject();
            root["mcpServers"] = servers;
        }

        servers[ServerKey] = BuildJsonServerNode(clientKey, exe);
        WriteAtomic(configPath, root.ToJsonString(WriteJsonOptions) + "\n");
    }

    private static void RemoveJson(string configPath)
    {
        if (!File.Exists(configPath)) return;
        var text = File.ReadAllText(configPath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(text)) return;

        JsonObject root;
        try
        {
            if (JsonNode.Parse(text, null, ReadJsonOptions) is not JsonObject obj)
                throw new IOException($"Existing JSON config root is not an object ({configPath}).");
            root = obj;
        }
        catch (JsonException ex)
        {
            throw new IOException($"Existing JSON config could not be parsed ({configPath}): {ex.Message}", ex);
        }

        if (root["mcpServers"] is not JsonObject servers || !servers.Remove(ServerKey))
            return;

        WriteAtomic(configPath, root.ToJsonString(WriteJsonOptions) + "\n");
    }

    // ───────────── Codex TOML 設定ファイル ─────────────

    private static McpClientStatus InspectToml(string key, string name, string configPath, string? expectedExe)
    {
        if (!File.Exists(configPath))
            return new(key, name, configPath, McpClientState.NotConfigured, null, [], null);

        string text;
        try { text = File.ReadAllText(configPath, Encoding.UTF8); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(key, name, configPath, McpClientState.InvalidConfig, null, [], ex.Message);
        }

        var lines = SplitLines(text, out _);
        var sections = FindTomlSections(lines);
        var target = sections.FirstOrDefault(s => IsExactCuriaMcpHeader(s.Path));
        if (target == null)
            return new(key, name, configPath, McpClientState.NotConfigured, null, [], null);

        var (cmd, args) = ParseTomlCommandAndArgs(lines, target.StartLine + 1, target.EndLineExclusive);
        return EvaluateConfiguredEntry(key, name, configPath, cmd, args, expectedExe);
    }

    private static void UpsertToml(string configPath, string exe)
    {
        var existing = File.Exists(configPath) ? File.ReadAllText(configPath, Encoding.UTF8) : "";
        var lines = SplitLines(existing, out var newline);
        var sections = FindTomlSections(lines);
        var target = sections.FirstOrDefault(s => IsExactCuriaMcpHeader(s.Path));

        var commandLine = $"command = \"{EscapeTomlBasicString(exe)}\"";
        var argsLine = $"args = [\"{GlobalFlag}\"]";

        if (target == null)
        {
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
                lines.RemoveAt(lines.Count - 1);
            if (lines.Count > 0)
                lines.Add("");
            lines.Add($"[mcp_servers.{ServerKey}]");
            lines.Add(commandLine);
            lines.Add(argsLine);
        }
        else
        {
            var bodyStart = target.StartLine + 1;
            var bodyEnd = target.EndLineExclusive;
            var preserved = new List<string>();
            var i = bodyStart;
            while (i < bodyEnd)
            {
                if (TryGetTomlAssignmentKey(lines[i], out var assignKey) &&
                    assignKey is "command" or "args")
                {
                    i = AdvancePastTomlValue(lines, i, bodyEnd);
                    continue;
                }
                preserved.Add(lines[i]);
                i++;
            }

            // 末尾の空行はセクション区切りとして後ろに残す
            var trailingBlanks = new List<string>();
            while (preserved.Count > 0 && string.IsNullOrWhiteSpace(preserved[^1]))
            {
                trailingBlanks.Add(preserved[^1]);
                preserved.RemoveAt(preserved.Count - 1);
            }

            var replacement = new List<string> { commandLine, argsLine };
            replacement.AddRange(preserved);
            replacement.AddRange(trailingBlanks);

            lines.RemoveRange(bodyStart, bodyEnd - bodyStart);
            lines.InsertRange(bodyStart, replacement);
        }

        var output = string.Join(newline, lines);
        if (!output.EndsWith(newline, StringComparison.Ordinal))
            output += newline;
        WriteAtomic(configPath, output);
    }

    private static void RemoveToml(string configPath)
    {
        if (!File.Exists(configPath)) return;
        var existing = File.ReadAllText(configPath, Encoding.UTF8);
        var lines = SplitLines(existing, out var newline);
        var sections = FindTomlSections(lines)
            .Where(s => IsExactCuriaMcpHeader(s.Path) || IsCuriaMcpSubtableHeader(s.Path))
            .OrderByDescending(s => s.StartLine)
            .ToList();

        if (sections.Count == 0) return;

        foreach (var sec in sections)
        {
            lines.RemoveRange(sec.StartLine, sec.EndLineExclusive - sec.StartLine);
            // 直前の余分な空行が 2 行以上連続しないように整える
            while (sec.StartLine > 0 && sec.StartLine < lines.Count &&
                   string.IsNullOrWhiteSpace(lines[sec.StartLine - 1]) &&
                   string.IsNullOrWhiteSpace(lines[sec.StartLine]))
            {
                lines.RemoveAt(sec.StartLine);
            }
        }

        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            lines.RemoveAt(lines.Count - 1);

        var output = lines.Count == 0 ? "" : string.Join(newline, lines) + newline;
        WriteAtomic(configPath, output);
    }

    private sealed record TomlSection(string[] Path, int StartLine, int EndLineExclusive);

    private static List<string> SplitLines(string text, out string newline)
    {
        newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (text.Length == 0) return [];
        var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
        var arr = normalized.Split('\n').ToList();
        if (arr.Count > 0 && arr[^1] == "")
            arr.RemoveAt(arr.Count - 1);
        return arr;
    }

    private static List<TomlSection> FindTomlSections(List<string> lines)
    {
        var headers = new List<(string[] Path, int Line)>();
        string? multilineDelim = null;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (multilineDelim != null)
            {
                multilineDelim = AdvanceMultilineState(line, multilineDelim);
                continue;
            }

            if (TryParseTomlTableHeader(line, out var path))
            {
                headers.Add((path, i));
                continue;
            }

            multilineDelim = AdvanceMultilineState(line, null);
        }

        var result = new List<TomlSection>(headers.Count);
        for (var idx = 0; idx < headers.Count; idx++)
        {
            var start = headers[idx].Line;
            var end = idx + 1 < headers.Count ? headers[idx + 1].Line : lines.Count;
            result.Add(new TomlSection(headers[idx].Path, start, end));
        }
        return result;
    }

    private static string? AdvanceMultilineState(string line, string? currentDelim)
    {
        var i = 0;
        var inBasic = false;
        var inLiteral = false;
        while (i < line.Length)
        {
            if (currentDelim != null)
            {
                if (currentDelim == "\"\"\"" && line[i] == '\\') { i += 2; continue; }
                if (i + 3 <= line.Length && line.AsSpan(i, 3).SequenceEqual(currentDelim))
                {
                    currentDelim = null;
                    i += 3;
                    continue;
                }
                i++;
                continue;
            }

            var c = line[i];
            if (!inBasic && !inLiteral && c == '#') break;
            if (!inBasic && !inLiteral && i + 3 <= line.Length)
            {
                if (line.AsSpan(i, 3).SequenceEqual("\"\"\"")) { currentDelim = "\"\"\""; i += 3; continue; }
                if (line.AsSpan(i, 3).SequenceEqual("'''")) { currentDelim = "'''"; i += 3; continue; }
            }
            if (inBasic)
            {
                if (c == '\\') { i += 2; continue; }
                if (c == '"') inBasic = false;
            }
            else if (inLiteral)
            {
                if (c == '\'') inLiteral = false;
            }
            else
            {
                if (c == '"') inBasic = true;
                else if (c == '\'') inLiteral = true;
            }
            i++;
        }
        return currentDelim;
    }

    private static bool TryParseTomlTableHeader(string line, out string[] path)
    {
        path = [];
        var stripped = StripTomlComment(line).Trim();
        if (stripped.Length < 3 || stripped[0] != '[') return false;

        string inner;
        if (stripped.StartsWith("[[", StringComparison.Ordinal) && stripped.EndsWith("]]", StringComparison.Ordinal))
        {
            // 配列テーブルもセクション境界として認識する (ただし mcp_servers.curia とは一致しない名前にする)
            inner = stripped[2..^2].Trim();
            path = ["__array__", .. ParseTomlDottedKey(inner)];
            return true;
        }

        if (!stripped.EndsWith(']')) return false;
        inner = stripped[1..^1].Trim();
        if (inner.Length == 0) return false;

        path = ParseTomlDottedKey(inner);
        return path.Length > 0;
    }

    private static string[] ParseTomlDottedKey(string input)
    {
        var parts = new List<string>();
        var i = 0;
        while (i < input.Length)
        {
            while (i < input.Length && char.IsWhiteSpace(input[i])) i++;
            if (i >= input.Length) break;

            if (input[i] == '"')
            {
                var sb = new StringBuilder();
                i++;
                while (i < input.Length && input[i] != '"')
                {
                    if (input[i] == '\\' && i + 1 < input.Length) { sb.Append(UnescapeTomlChar(input[++i])); i++; }
                    else sb.Append(input[i++]);
                }
                if (i < input.Length && input[i] == '"') i++;
                parts.Add(sb.ToString());
            }
            else if (input[i] == '\'')
            {
                var start = ++i;
                while (i < input.Length && input[i] != '\'') i++;
                parts.Add(input[start..i]);
                if (i < input.Length && input[i] == '\'') i++;
            }
            else
            {
                var start = i;
                while (i < input.Length && input[i] != '.' && !char.IsWhiteSpace(input[i])) i++;
                parts.Add(input[start..i]);
            }

            while (i < input.Length && char.IsWhiteSpace(input[i])) i++;
            if (i < input.Length && input[i] == '.') i++;
        }
        return parts.ToArray();
    }

    private static bool IsExactCuriaMcpHeader(string[] path)
        => path.Length == 2 && path[0] == "mcp_servers" && path[1] == ServerKey;

    private static bool IsCuriaMcpSubtableHeader(string[] path)
        => path.Length > 2 && path[0] == "mcp_servers" && path[1] == ServerKey;

    private static bool TryGetTomlAssignmentKey(string line, out string key)
    {
        key = "";
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == '[') return false;
        var eq = trimmed.IndexOf('=');
        if (eq <= 0) return false;
        var rawKey = trimmed[..eq].Trim();
        var parts = ParseTomlDottedKey(rawKey);
        if (parts.Length != 1) return false;
        key = parts[0];
        return true;
    }

    private static int AdvancePastTomlValue(List<string> lines, int startLine, int endLineExclusive)
    {
        var line = StripTomlComment(lines[startLine]);
        var eq = line.IndexOf('=');
        var rhs = eq >= 0 ? line[(eq + 1)..].Trim() : "";
        if (!rhs.StartsWith('['))
            return startLine + 1;

        var depth = CountBracketsOutsideStrings(rhs);
        var idx = startLine + 1;
        while (depth > 0 && idx < endLineExclusive)
        {
            depth += CountBracketsOutsideStrings(StripTomlComment(lines[idx]));
            idx++;
        }
        return idx;
    }

    private static int CountBracketsOutsideStrings(string text)
    {
        var depth = 0;
        var inBasic = false;
        var inLiteral = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inBasic)
            {
                if (c == '\\') { i++; continue; }
                if (c == '"') inBasic = false;
            }
            else if (inLiteral)
            {
                if (c == '\'') inLiteral = false;
            }
            else
            {
                if (c == '"') inBasic = true;
                else if (c == '\'') inLiteral = true;
                else if (c == '[') depth++;
                else if (c == ']') depth--;
            }
        }
        return depth;
    }

    private static (string? Command, string[] Args) ParseTomlCommandAndArgs(List<string> lines, int startLine, int endLineExclusive)
    {
        string? command = null;
        string[] args = [];

        var i = startLine;
        while (i < endLineExclusive)
        {
            if (TryGetTomlAssignmentKey(lines[i], out var assignKey))
            {
                var next = AdvancePastTomlValue(lines, i, endLineExclusive);
                var rawBlock = string.Join("\n", lines.Skip(i).Take(next - i).Select(StripTomlComment));
                var eq = rawBlock.IndexOf('=');
                var rhs = eq >= 0 ? rawBlock[(eq + 1)..].Trim() : "";

                if (assignKey == "command")
                    command = ParseTomlString(rhs);
                else if (assignKey == "args")
                    args = ParseTomlStringArray(rhs);

                i = next;
                continue;
            }
            i++;
        }

        return (command, args);
    }

    private static string StripTomlComment(string line)
    {
        var inBasic = false;
        var inLiteral = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inBasic)
            {
                if (c == '\\') { i++; continue; }
                if (c == '"') inBasic = false;
            }
            else if (inLiteral)
            {
                if (c == '\'') inLiteral = false;
            }
            else
            {
                if (c == '"') inBasic = true;
                else if (c == '\'') inLiteral = true;
                else if (c == '#') return line[..i];
            }
        }
        return line;
    }

    private static string? ParseTomlString(string rhs)
    {
        var trimmed = rhs.Trim();
        if (trimmed.Length < 2) return null;
        if (trimmed[0] == '"' && trimmed[^1] == '"')
        {
            var sb = new StringBuilder();
            for (var i = 1; i < trimmed.Length - 1; i++)
            {
                if (trimmed[i] == '\\' && i + 1 < trimmed.Length - 1)
                    sb.Append(UnescapeTomlChar(trimmed[++i]));
                else
                    sb.Append(trimmed[i]);
            }
            return sb.ToString();
        }
        if (trimmed[0] == '\'' && trimmed[^1] == '\'')
            return trimmed[1..^1];
        return null;
    }

    private static string[] ParseTomlStringArray(string rhs)
    {
        var trimmed = rhs.Trim();
        if (!trimmed.StartsWith('[') || !trimmed.EndsWith(']')) return [];
        var inner = trimmed[1..^1];
        var result = new List<string>();
        var i = 0;
        while (i < inner.Length)
        {
            while (i < inner.Length && (char.IsWhiteSpace(inner[i]) || inner[i] == ',')) i++;
            if (i >= inner.Length) break;
            if (inner[i] == '"')
            {
                var sb = new StringBuilder();
                i++;
                while (i < inner.Length && inner[i] != '"')
                {
                    if (inner[i] == '\\' && i + 1 < inner.Length) sb.Append(UnescapeTomlChar(inner[++i]));
                    else sb.Append(inner[i]);
                    i++;
                }
                if (i < inner.Length && inner[i] == '"') i++;
                result.Add(sb.ToString());
            }
            else if (inner[i] == '\'')
            {
                var start = ++i;
                while (i < inner.Length && inner[i] != '\'') i++;
                result.Add(inner[start..i]);
                if (i < inner.Length && inner[i] == '\'') i++;
            }
            else
            {
                while (i < inner.Length && inner[i] != ',') i++;
            }
        }
        return result.ToArray();
    }

    private static char UnescapeTomlChar(char escaped) => escaped switch
    {
        '\\' => '\\',
        '"' => '"',
        'n' => '\n',
        'r' => '\r',
        't' => '\t',
        _ => escaped
    };

    private static string EscapeTomlBasicString(string value)
        => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    // ───────────── 共通判定・原子的書き込み ─────────────

    private static McpClientStatus EvaluateConfiguredEntry(
        string key,
        string name,
        string configPath,
        string? configuredCommand,
        string[] configuredArgs,
        string? expectedExe)
    {
        var argsOk = configuredArgs.Length == 1 && configuredArgs[0] == GlobalFlag;
        var hasLegacyConnectionId = configuredArgs.Length == 2
            && configuredArgs[0] == GlobalFlag
            && Regex.IsMatch(configuredArgs[1], @"\A[A-F0-9]{32}\z");

        if (string.IsNullOrWhiteSpace(configuredCommand))
            return new(key, name, configPath, McpClientState.Outdated, configuredCommand, configuredArgs, "missing_command");

        var cmdOk = expectedExe != null && SameExecutablePath(configuredCommand, expectedExe);

        if (cmdOk && argsOk)
            return new(key, name, configPath, McpClientState.Configured, configuredCommand, configuredArgs, null);

        var detail = hasLegacyConnectionId
            ? "legacy_connection_id"
            : !argsOk
                ? "args_mismatch"
                : expectedExe == null
                    ? "no_executable"
                    : "path_mismatch";

        return new(key, name, configPath, McpClientState.Outdated, configuredCommand, configuredArgs, detail);
    }

    private static bool SameExecutablePath(string configured, string expected)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return string.Equals(Path.GetFullPath(configured), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase);

            var a = File.Exists(configured) ? OsShell.PhysicalPath(configured) : Path.GetFullPath(configured);
            var b = File.Exists(expected) ? OsShell.PhysicalPath(expected) : Path.GetFullPath(expected);
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(configured.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (IOException) { }
        }
    }
}
