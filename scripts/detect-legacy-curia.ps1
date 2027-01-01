<#
.SYNOPSIS
    Detects legacy Curia collaboration artifacts (project-context skill, legacy CCL sections, legacy config dir).

.DESCRIPTION
    Read-only diagnostic script. Scans Curia config directories, LocalProjectsRoot, and CloudSyncRoot
    for retired legacy artifacts:
      1. Legacy config directory (%USERPROFILE%\Documents\Projects\_config)
      2. Retired built-in skill in Agent Hub library (agent_hub\skills\project-context)
      3. Deployed project-context skills under .claude/.codex/.gemini/.github/skills/project-context
      4. Legacy instruction sections in AGENTS.md, CLAUDE.md, shared/AGENTS.md, .github/copilot-instructions.md
      5. Duplicate curia-resume / curia-remember / curia-task skills under .github/skills or .agents/skills

.PARAMETER ConfigDir
    Override Curia config directory. Defaults to $env:CURIA_CONFIG_DIR, %USERPROFILE%\.curia, or legacy path.

.PARAMETER ProjectsRoot
    Override LocalProjectsRoot. Defaults to value in settings.json.

.PARAMETER CloudSyncRoot
    Override CloudSyncRoot. Defaults to value in settings.json.

.PARAMETER Json
    Output findings as JSON.

.EXAMPLE
    pwsh -File .\scripts\detect-legacy-curia.ps1

.EXAMPLE
    powershell.exe -ExecutionPolicy Bypass -File .\scripts\detect-legacy-curia.ps1 -Json
#>
[CmdletBinding()]
param(
    [string]$ConfigDir,
    [string]$ProjectsRoot,
    [string]$CloudSyncRoot,
    [switch]$Json
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Expand-PathValue {
    param([string]$Value)
    if ([string]::IsNullOrWhiteSpace($Value)) { return '' }
    return [Environment]::ExpandEnvironmentVariables($Value.Trim())
}

function Resolve-ConfigDir {
    param([string]$Explicit)
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        return Expand-PathValue $Explicit
    }
    if (-not [string]::IsNullOrWhiteSpace($env:CURIA_CONFIG_DIR)) {
        return Expand-PathValue $env:CURIA_CONFIG_DIR
    }
    $newDefault = Join-Path $env:USERPROFILE '.curia'
    if (Test-Path (Join-Path $newDefault 'settings.json')) {
        return $newDefault
    }
    $legacyDefault = Join-Path $env:USERPROFILE 'Documents\Projects\_config'
    if (Test-Path (Join-Path $legacyDefault 'settings.json')) {
        return $legacyDefault
    }
    return $newDefault
}

function Add-Finding {
    param(
        [System.Collections.Generic.List[object]]$List,
        [string]$Category,
        [string]$Severity,
        [string]$Path,
        [string]$Detail
    )
    $List.Add([PSCustomObject]@{
        Category = $Category
        Severity = $Severity
        Path     = $Path
        Detail   = $Detail
    })
}

function Test-IsReparsePoint {
    param([string]$Path)
    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
        return (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
    }
    catch {
        return $false
    }
}

function Get-ProjectDirectories {
    param([string]$Root)
    $dirs = [System.Collections.Generic.List[string]]::new()
    if ([string]::IsNullOrWhiteSpace($Root) -or -not (Test-Path -LiteralPath $Root)) {
        return $dirs
    }

    $containers = @(
        $Root,
        (Join-Path $Root '_mini'),
        (Join-Path $Root '_domains'),
        (Join-Path $Root '_domains\_mini')
    )

    foreach ($container in $containers) {
        if (-not (Test-Path -LiteralPath $container)) { continue }
        foreach ($child in Get-ChildItem -LiteralPath $container -Directory -ErrorAction SilentlyContinue) {
            if ($child.Name -in @('_mini', '_domains', '_archive', '_config', '.context')) { continue }
            $dirs.Add($child.FullName)
        }
    }

    return $dirs
}

$findings = [System.Collections.Generic.List[object]]::new()
$resolvedConfigDir = Resolve-ConfigDir -Explicit $ConfigDir
$settingsPath = Join-Path $resolvedConfigDir 'settings.json'

$settings = $null
if (Test-Path -LiteralPath $settingsPath) {
    try {
        $settings = Get-Content -LiteralPath $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
    }
    catch {
        Add-Finding -List $findings -Category 'Config' -Severity 'Warn' -Path $settingsPath -Detail "Failed to parse settings.json: $($_.Exception.Message)"
    }
}

if ([string]::IsNullOrWhiteSpace($ProjectsRoot) -and $null -ne $settings -and $settings.PSObject.Properties['LocalProjectsRoot']) {
    $ProjectsRoot = Expand-PathValue $settings.LocalProjectsRoot
}
else {
    $ProjectsRoot = Expand-PathValue $ProjectsRoot
}

if ([string]::IsNullOrWhiteSpace($CloudSyncRoot) -and $null -ne $settings -and $settings.PSObject.Properties['CloudSyncRoot']) {
    $CloudSyncRoot = Expand-PathValue $settings.CloudSyncRoot
}
else {
    $CloudSyncRoot = Expand-PathValue $CloudSyncRoot
}

# 1. Legacy config directory check
$legacyConfigDir = Join-Path $env:USERPROFILE 'Documents\Projects\_config'
if (Test-Path -LiteralPath (Join-Path $legacyConfigDir 'settings.json')) {
    $detail = if ($resolvedConfigDir.TrimEnd('\') -ieq $legacyConfigDir.TrimEnd('\')) {
        'Active config is still using legacy Documents\Projects\_config (default is %USERPROFILE%\.curia).'
    }
    else {
        'Legacy config directory still exists alongside the new config directory.'
    }
    Add-Finding -List $findings -Category 'LegacyConfig' -Severity 'Info' -Path $legacyConfigDir -Detail $detail
}

# 2. Retired project-context skill in Agent Hub library
$hubConfigRoots = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
if (-not [string]::IsNullOrWhiteSpace($resolvedConfigDir)) { [void]$hubConfigRoots.Add($resolvedConfigDir) }
if (-not [string]::IsNullOrWhiteSpace($CloudSyncRoot)) { [void]$hubConfigRoots.Add((Join-Path $CloudSyncRoot '_config')) }

foreach ($hubRoot in $hubConfigRoots) {
    $hubProjectContext = Join-Path $hubRoot 'agent_hub\skills\project-context'
    if (Test-Path -LiteralPath $hubProjectContext) {
        Add-Finding -List $findings -Category 'LegacyLibrarySkill' -Severity 'Warn' -Path $hubProjectContext -Detail 'Retired project-context skill exists in Agent Hub library.'
    }
}

# 3. Scan projects (LocalProjectsRoot and CloudSyncRoot)
$cliDirs = @('.claude', '.codex', '.gemini', '.github')
$legacyInstructionPatterns = @(
    @{ Name = 'CCL section'; Regex = '##\s+Context Compression Layer' },
    @{ Name = '/project-context mention'; Regex = '/project-context\b' },
    @{ Name = 'curator_state.json reference'; Regex = 'curator_state\.json' },
    @{ Name = 'Legacy session start section'; Regex = '###\s+Session Start \(legacy mode only\)' },
    @{ Name = 'Legacy context section'; Regex = '##\s+Context \(legacy mode only\)' }
)

$scanRoots = @(
    @{ Label = 'Local'; Path = $ProjectsRoot },
    @{ Label = 'Cloud'; Path = $CloudSyncRoot }
)

foreach ($scan in $scanRoots) {
    $rootPath = $scan.Path
    if ([string]::IsNullOrWhiteSpace($rootPath) -or -not (Test-Path -LiteralPath $rootPath)) { continue }

    $projectDirs = Get-ProjectDirectories -Root $rootPath
    foreach ($projDir in $projectDirs) {
        # 3a. Deployed project-context skill
        foreach ($cli in $cliDirs) {
            $cliPath = Join-Path $projDir $cli
            if (-not (Test-Path -LiteralPath $cliPath)) { continue }

            # Avoid duplicate reports when Local CLI folder is a junction into CloudSyncRoot
            if ($scan.Label -eq 'Local' -and (Test-IsReparsePoint -Path $cliPath) -and -not [string]::IsNullOrWhiteSpace($CloudSyncRoot)) {
                continue
            }

            $legacySkillDir = Join-Path $cliPath 'skills\project-context'
            if (Test-Path -LiteralPath $legacySkillDir) {
                Add-Finding -List $findings -Category 'LegacyDeployedSkill' -Severity 'Warn' -Path $legacySkillDir -Detail "Retired project-context skill deployed under $cli."
            }
        }

        # 3b. Duplicate curia-resume / curia-remember / curia-task under .github or .agents
        foreach ($dupCli in @('.github', '.agents')) {
            $dupCliPath = Join-Path $projDir $dupCli
            if (-not (Test-Path -LiteralPath $dupCliPath)) { continue }
            if ($scan.Label -eq 'Local' -and (Test-IsReparsePoint -Path $dupCliPath) -and -not [string]::IsNullOrWhiteSpace($CloudSyncRoot)) {
                continue
            }
            foreach ($collabSkill in @('curia-resume', 'curia-remember', 'curia-task')) {
                $dupSkillMd = Join-Path $dupCliPath "skills\$collabSkill\SKILL.md"
                if (Test-Path -LiteralPath $dupSkillMd) {
                    Add-Finding -List $findings -Category 'DuplicateCollabSkill' -Severity 'Warn' -Path $dupSkillMd -Detail "Duplicate $collabSkill under $dupCli (should live only under .claude/skills)."
                }
            }
        }

        # 3c. Legacy instruction files
        $instructionFiles = @(
            (Join-Path $projDir 'AGENTS.md'),
            (Join-Path $projDir 'CLAUDE.md'),
            (Join-Path $projDir 'shared\AGENTS.md'),
            (Join-Path $projDir '.github\copilot-instructions.md')
        )
        foreach ($mdFile in $instructionFiles) {
            if (-not (Test-Path -LiteralPath $mdFile)) { continue }
            if ($scan.Label -eq 'Local' -and $mdFile -like '*\shared\*' -and (Test-IsReparsePoint -Path (Join-Path $projDir 'shared')) -and -not [string]::IsNullOrWhiteSpace($CloudSyncRoot)) {
                continue
            }
            try {
                $text = Get-Content -LiteralPath $mdFile -Raw -Encoding UTF8
            }
            catch {
                continue
            }
            if ([string]::IsNullOrEmpty($text)) { continue }

            $matched = [System.Collections.Generic.List[string]]::new()
            foreach ($pat in $legacyInstructionPatterns) {
                if ($text -match $pat.Regex) {
                    $matched.Add($pat.Name)
                }
            }
            if ($matched.Count -gt 0) {
                Add-Finding -List $findings -Category 'LegacyInstructions' -Severity 'Warn' -Path $mdFile -Detail ("Contains: " + ($matched -join ', '))
            }
        }
    }
}

if ($Json) {
    $findings | ConvertTo-Json -Depth 4
}
else {
    Write-Host "Curia legacy artifact scan"
    Write-Host "  ConfigDir    : $resolvedConfigDir"
    Write-Host "  ProjectsRoot : $(if ($ProjectsRoot) { $ProjectsRoot } else { '(not set)' })"
    Write-Host "  CloudSyncRoot: $(if ($CloudSyncRoot) { $CloudSyncRoot } else { '(not set)' })"
    Write-Host ""

    if ($findings.Count -eq 0) {
        Write-Host "No legacy artifacts found."
    }
    else {
        Write-Host "Found $($findings.Count) item(s):"
        $findings | Format-Table -AutoSize Category, Severity, Path, Detail
    }
}

if ($findings.Count -gt 0) {
    exit 1
}
exit 0
