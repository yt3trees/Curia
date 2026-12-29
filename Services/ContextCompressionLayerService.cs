using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Curia.Models;

namespace Curia.Services;

public class ContextCompressionLayerService
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly Assembly Assembly = typeof(ContextCompressionLayerService).Assembly;
    private readonly ConfigService _configService;

    public ContextCompressionLayerService(ConfigService configService)
    {
        _configService = configService;
    }

    public async Task<ProjectSetupResult> SetupForProjectAsync(
        string projectName,
        string tier,
        string category,
        CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            var result = new ProjectSetupResult { Success = true };
            try
            {
                var paths = _configService.LoadSettings();
                var localRoot = Environment.ExpandEnvironmentVariables(paths.LocalProjectsRoot);
                var syncRoot = Environment.ExpandEnvironmentVariables(paths.CloudSyncRoot);
                var obsidianRoot = Environment.ExpandEnvironmentVariables(paths.ObsidianVaultRoot);

                SetupWorkspace(obsidianRoot, localRoot, result.Logs);
                var projectSetupOk = SetupProject(projectName, tier, category, localRoot, syncRoot, obsidianRoot, result.Logs);
                if (!projectSetupOk)
                {
                    result.Success = false;
                    result.Message = $"Project setup failed for '{projectName}'.";
                }
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = ex.Message;
                Debug.WriteLine($"[ContextCompressionLayerService] {ex}");
            }

            return result;
        }, ct);
    }

    private static void SetupWorkspace(string obsidianRoot, string localRoot, List<string> logs)
    {
        var workspaceContext = Path.Combine(localRoot, ".context");
        EnsureDirectory(workspaceContext, logs);
        WriteIfMissing(Path.Combine(workspaceContext, "workspace_summary.md"), WorkspaceSummaryTemplate, logs);
        WriteIfMissing(Path.Combine(workspaceContext, "current_focus.md"), CurrentFocusTemplate, logs);
        WriteIfMissing(Path.Combine(workspaceContext, "active_projects.md"), ActiveProjectsTemplate, logs);
        WriteIfMissing(Path.Combine(workspaceContext, "open_issues.md"), OpenIssuesTemplate, logs);

        var globalAiContext = Path.Combine(obsidianRoot, "ai-context");
        EnsureDirectory(globalAiContext, logs);
        EnsureDirectory(Path.Combine(globalAiContext, "tech-patterns"), logs);
        EnsureDirectory(Path.Combine(globalAiContext, "lessons-learned"), logs);
    }

    private static bool SetupProject(
        string projectName,
        string tier,
        string category,
        string localRoot,
        string boxRoot,
        string obsidianRoot,
        List<string> logs)
    {
        logs.Add($"[DEBUG] SetupProject: name={projectName} tier={tier} category={category}");
        var categoryPrefix = category == "domain" ? "_domains" : "";
        var projectSubPath = tier == "mini"
            ? Path.Combine(categoryPrefix, "_mini", projectName)
            : Path.Combine(categoryPrefix, projectName);

        var projectRoot = Path.Combine(localRoot, projectSubPath);
        var boxProjectRoot = Path.Combine(boxRoot, projectSubPath);
        var obsidianProjectRoot = projectName == "_INHOUSE"
            ? Path.Combine(obsidianRoot, "_INHOUSE")
            : Path.Combine(obsidianRoot, "Projects", projectSubPath);
        var obsidianAiContext = Path.Combine(obsidianProjectRoot, "ai-context");

        if (!Directory.Exists(projectRoot))
        {
            logs.Add($"[ERROR] Project not found: {projectRoot}");
            return false;
        }

        EnsureDirectory(obsidianAiContext, logs);
        EnsureDirectory(Path.Combine(obsidianAiContext, "decision_log"), logs);
        EnsureDirectory(Path.Combine(obsidianAiContext, "focus_history"), logs);

        WriteIfMissing(Path.Combine(obsidianAiContext, "project_summary.md"), ProjectSummaryTemplate, logs);
        WriteIfMissing(Path.Combine(obsidianAiContext, "current_focus.md"), CurrentFocusTemplate, logs);
        WriteIfMissing(Path.Combine(obsidianAiContext, "open_issues.md"), OpenIssuesTemplate, logs);
        WriteIfMissing(Path.Combine(obsidianAiContext, "file_map.md"), BuildFileMap(projectName, tier), logs);
        WriteIfMissing(Path.Combine(obsidianAiContext, "decision_log", "TEMPLATE.md"), DecisionLogTemplate, logs);

        var contextJunction = Path.Combine(projectRoot, "_ai-context", "context");
        EnsureDirectory(Path.Combine(projectRoot, "_ai-context"), logs);
        EnsureJunction(contextJunction, obsidianAiContext, logs);

        SetupCliSkillsJunctions(projectRoot, boxProjectRoot, logs);
        return true;
    }

    private static void SetupCliSkillsJunctions(string localProjectRoot, string boxProjectRoot, List<string> logs)
    {
        foreach (var cli in new[] { ".claude", ".codex", ".agents", ".github" })
        {
            var localPath = Path.Combine(localProjectRoot, cli);
            var boxPath = Path.Combine(boxProjectRoot, cli);

            // Directory.Exists は壊れたジャンクション (ターゲット不在) で false を返す。
            // File.GetAttributes ならターゲットを辿らずにエントリ自体の属性を取得できる。
            FileAttributes localAttr;
            bool localEntryExists;
            try
            {
                localAttr = File.GetAttributes(localPath);
                localEntryExists = true;
            }
            catch
            {
                localAttr = default;
                localEntryExists = false;
            }

            logs.Add($"[DEBUG] {cli}: localExists={localEntryExists} attr={localAttr}");

            if (localEntryExists)
            {
                if ((localAttr & FileAttributes.ReparsePoint) != 0)
                {
                    // ReparsePoint = ジャンクション: ターゲットが正しいか検証
                    string? actualFull = null;
                    try
                    {
                        var target = Directory.ResolveLinkTarget(localPath, returnFinalTarget: false);
                        actualFull = target != null ? Path.GetFullPath(target.FullName) : null;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[SetupCliSkillsJunctions] ResolveLinkTarget failed: {ex.Message}");
                    }

                    var expectedFull = Path.GetFullPath(boxPath);
                    logs.Add($"[DEBUG] {cli} junction target: actual={actualFull ?? "null"}");
                    logs.Add($"[DEBUG] {cli} junction expected: {expectedFull}");
                    if (actualFull == expectedFull)
                    {
                        logs.Add($"[SKIP] {cli} junction already exists.");
                        continue;
                    }

                    logs.Add($"[WARN] Unexpected junction preserved: {cli}. Check its target manually.");
                    continue;
                }
                logs.Add($"[SKIP] Preserved local {cli}. No files copied to cloud.");
                continue;
            }

            // Box 側が存在しない場合は作成してからジャンクションを張る
            if (!Directory.Exists(boxPath))
            {
                try
                {
                    Directory.CreateDirectory(boxPath);
                    logs.Add($"[CREATE] {boxPath}");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[SetupCliSkillsJunctions] Cannot create box dir: {ex}");
                    logs.Add($"[INFO] {cli} source not found in BOX and could not be created; skipped.");
                    continue;
                }
            }

            EnsureJunction(localPath, boxPath, logs);
        }
    }

    public static string BuildAgentsTemplate(string projectName)
    {
        try
        {
            var template = ReadCclAssetText("templates/AGENTS.md");
            if (string.IsNullOrWhiteSpace(template))
            {
                return $$"""
# {{projectName}} - AI Agent Instructions

- Project: {{projectName}} / Created: {{DateTime.Now:yyyy-MM-dd}}
""";
            }

            return template
                .Replace("{{PROJECT_NAME}}", projectName)
                .Replace("{{CREATION_DATE}}", DateTime.Now.ToString("yyyy-MM-dd"));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[BuildAgentsTemplate] {ex}");
            return $$"""
# {{projectName}} - AI Agent Instructions

- Project: {{projectName}} / Created: {{DateTime.Now:yyyy-MM-dd}}
""";
        }
    }

    private static string? ReadCclAssetText(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var suffix = $"Assets.ContextCompressionLayer.{normalized.Replace('/', '.')}";
        var resourceNames = Assembly.GetManifestResourceNames();
        var resourceName = Array.Find(
            resourceNames,
            n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        if (resourceName == null)
        {
            var normalizedSuffix = NormalizeResourceKey(suffix);
            resourceName = Array.Find(
                resourceNames,
                n => NormalizeResourceKey(n).EndsWith(normalizedSuffix, StringComparison.Ordinal));
        }

        if (resourceName != null)
        {
            using var stream = Assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                using var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true);
                return reader.ReadToEnd();
            }
        }

        var fallbackPath = Path.Combine(
            AppContext.BaseDirectory,
            "Assets",
            "ContextCompressionLayer",
            normalized.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(fallbackPath) ? File.ReadAllText(fallbackPath, Utf8NoBom) : null;
    }

    private static string NormalizeResourceKey(string value)
    {
        var chars = value
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray();
        return new string(chars);
    }

    private static void EnsureDirectory(string path, List<string> logs)
    {
        if (Directory.Exists(path))
            return;

        Directory.CreateDirectory(path);
        logs.Add($"[CREATE] {path}");
    }

    private static void EnsureJunction(string linkPath, string targetPath, List<string> logs)
    {
        // File.GetAttributes はターゲットを辿らないのでジャンクションが壊れていても属性を取得できる
        FileAttributes linkAttr;
        bool linkEntryExists;
        try
        {
            linkAttr = File.GetAttributes(linkPath);
            linkEntryExists = true;
        }
        catch
        {
            linkAttr = default;
            linkEntryExists = false;
        }

        if (linkEntryExists)
        {
            if ((linkAttr & FileAttributes.ReparsePoint) != 0)
            {
                try
                {
                    var resolved = Directory.ResolveLinkTarget(linkPath, returnFinalTarget: false);
                    var expectedFull = Path.GetFullPath(targetPath);
                    var actualFull = resolved != null ? Path.GetFullPath(resolved.FullName) : null;
                    if (actualFull == expectedFull)
                    {
                        logs.Add($"[SKIP] Junction exists: {linkPath}");
                        return;
                    }
                    logs.Add($"[WARN] Junction has wrong target (actual={actualFull ?? "null"}). Recreating...");
                    Directory.Delete(linkPath);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[EnsureJunction] ResolveLinkTarget/Delete failed: {ex}");
                    logs.Add($"[WARN] Could not validate/remove existing junction: {linkPath}. Skipped.");
                    return;
                }
            }
            else
            {
                logs.Add($"[WARN] {linkPath} exists as a regular directory; skipped junction creation.");
                return;
            }
        }
        // Box Drive のキャッシュ不整合で Directory.Exists が false を返す場合があるため、
        // 存在しなければ作成を試みる (作成失敗時のみスキップ)
        if (!Directory.Exists(targetPath))
        {
            try
            {
                Directory.CreateDirectory(targetPath);
                logs.Add($"[CREATE] {targetPath} (for junction target)");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[EnsureJunction] Cannot create target dir: {ex}");
                logs.Add($"[WARN] Junction target not found and could not be created: {targetPath}");
                return;
            }
        }

        try
        {
            // Unicode パス (日本語等) やアポストロフィ等を含む場合もインジェクションなく正確に扱うため、
            // スクリプト本文は固定とし、パスは環境変数経由で PowerShell に渡す。
            // cmd.exe の mklink /j は OEM コードページ経由で Unicode を失うため使わない
            const string psCommand = "$ErrorActionPreference = 'Stop'; New-Item -ItemType Junction -Path $env:CURIA_JUNCTION_LINK -Target $env:CURIA_JUNCTION_TARGET -Force | Out-Null";
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(psCommand));

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NonInteractive -NoProfile -EncodedCommand {encoded}",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.Environment["CURIA_JUNCTION_LINK"] = Path.GetFullPath(linkPath);
            psi.Environment["CURIA_JUNCTION_TARGET"] = Path.GetFullPath(targetPath);

            using var process = Process.Start(psi);
            string stdout = "";
            string stderr = "";
            if (process != null)
            {
                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                stdout = stdoutTask.GetAwaiter().GetResult();
                stderr = stderrTask.GetAwaiter().GetResult();
            }

            if (process is { ExitCode: 0 })
            {
                logs.Add($"[CREATE] {linkPath} -> {targetPath}");
            }
            else
            {
                var detail = (stdout + stderr).Trim();
                Debug.WriteLine($"[EnsureJunction] PowerShell failed: exit={process?.ExitCode} out={stdout} err={stderr}");
                logs.Add($"[WARN] Failed to create junction: {linkPath}" +
                         (string.IsNullOrEmpty(detail) ? "" : $" ({detail})"));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[EnsureJunction] {ex}");
            logs.Add($"[WARN] Failed to create junction: {linkPath} ({ex.Message})");
        }
    }

    private static void WriteIfMissing(string path, string content, List<string> logs)
    {
        if (File.Exists(path))
        {
            logs.Add($"[SKIP] {path} already exists.");
            return;
        }

        File.WriteAllText(path, content, new UTF8Encoding(false));
        logs.Add($"[CREATE] {path}");
    }

    private static string BuildFileMap(string projectName, string tier)
    {
        return FileMapTemplate
            .Replace("{{PROJECT_NAME}}", projectName)
            .Replace("{{TIER}}", tier)
            .Replace("{{CREATION_DATE}}", DateTime.Now.ToString("yyyy-MM-dd"));
    }

    internal const string ProjectSummaryTemplate = """
# Project Summary

## Overview

- Project name:
- Goal:
- Period:
- Current phase:

## Tech Stack

| Category | Technology |
|---------|------------|
| Language | |
| DB | |
| Infrastructure | |

## Architecture

```
(Text architecture sketch)
```

## Notes

- 
""";

    internal const string CurrentFocusTemplate = """
# Focus

## Currently Doing

- 

## Recent Updates

- 

## Next Actions

- 

## Notes

- 

---

Last Updated: YYYY-MM-DD
""";

    private const string OpenIssuesTemplate = """
# Open Issues

## Open questions

-

## Risks and concerns

-

---
Last Update: YYYY-MM-DD
""";

    private const string DecisionLogTemplate = """
# Decision: {Title}

> Date: YYYY-MM-DD
> Status: Confirmed / Tentative
> Trigger: AI session / Meeting / Solo decision

## Context

## Options

### Option A: {Name}

- Pros:
- Cons:

### Option B: {Name}

- Pros:
- Cons:

## Chosen

**Option X: {Name}**

## Why

## Risks

- 

## Revisit Trigger

- 
""";

    private const string WorkspaceSummaryTemplate = """
# Workspace Summary

## About me

- Role:
- Primary stack:

## Working principles

- 

## Tools

| Category | Tool |
|---------|------|
| AI | |
| Editor | |
| Knowledge | |
| Task management | |
| Shared storage | |
""";

    private const string ActiveProjectsTemplate = """
# Active Projects

## Full Tier

### {ProjectName}

- Status: In progress / Paused / Blocked
- Phase:
- Note:

## Mini Tier

### {ProjectName}

- Status:
- Note:
""";

    private const string FileMapTemplate = """
# File Map - {{PROJECT_NAME}}

<!--
  Tier: {{TIER}} (full / mini)
  Created: {{CREATION_DATE}}
  Updated: {{CREATION_DATE}}
-->

## Junction Mapping

| Local path | Link target | Purpose |
|------------|-------------|---------|
| `_ai-context/context/` | `[obsidianVaultRoot]/Projects/{{PROJECT_NAME}}/ai-context/` | AI context |
| `_ai-context/obsidian_notes/` | `[obsidianVaultRoot]/Projects/{{PROJECT_NAME}}/` | Obsidian notes |
| `shared/` | `[cloudSyncRoot]/{{PROJECT_NAME}}/` | Shared assets |

## Primary files

| Path | Purpose | Priority |
|------|---------|----------|
| `_ai-context/context/project_summary.md` | Project overview and goals | Read first |
| `_ai-context/context/current_focus.md` | Current focus and near-term tasks | Every session |
| `_ai-context/context/decision_log/` | Decision records (latest first) | On key decisions |
| `_ai-context/obsidian_notes/tasks.md` | Tasks (workstreams use `workstreams/<id>/tasks.md`) | On demand |
| `_ai-context/curia.local.md` | Optional local connection. Generated resume and private memory live separately. | Check first |
| `_ai-context/context/file_map.md` | This map | When needed |
""";
}
