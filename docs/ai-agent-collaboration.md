# AI Agent Collaboration (Claude Code / Codex CLI)

[< Back to README](../README.md)

Curia is designed to work alongside AI coding agents such as Claude Code and Codex CLI.

## How It Works

Each project managed by Curia contains an `AGENTS.md` at the project root and a set of embedded skills under `.claude/skills/` (and `.codex/skills/`). When you open a terminal inside a date-based work folder like:

```
shared/_work/2026/202603/20260321_fix-login-bug/
```

Claude Code or Codex CLI automatically reads the `AGENTS.md` and skill definitions above this directory. This gives the agent full awareness of:

- Project structure and key paths
- AI context files (`current_focus.md`, `decision_log`, `open_issues.md`)
- Obsidian Knowledge Layer notes
- Active Asana tasks (if synced)

When `_ai-context/curia.local.md` exists directly under a work root, agents follow it for Curia resume and automatic handoffs instead of legacy session-end instructions.

## What the Agent Does Autonomously

The `/project-context` skill enables the agent to act without explicit commands:

| Behavior | Trigger |
|---|---|
| Decision Logging | Architecture / tech decisions detected in conversation -> proposes structured logging to `decision_log/` |
| Session End | Wrap-up phrases detected -> proposes `current_focus.md` update |
| Obsidian Knowledge | After notable work -> proposes writing session summaries or technical notes to the Obsidian vault |
| Update Focus from Asana | Explicit: "update focus from Asana" -> syncs Asana task status into `current_focus.md` |
| Cross-project access | Invoke `/project-context` -> query status, today's tasks, and file paths across all projects |

All proposals require user confirmation before writing. The agent never modifies existing human-written content.

## Typical Agent Session Flow

```mermaid
flowchart TD
    A["Open terminal in work folder"] --> B["Agent reads AGENTS.md + skills"]
    B --> C["Agent reads current_focus.md, project_summary.md"]
    C --> D["Work together (code, design, debug)"]
    D --> E["Agent detects session end"]
    E --> F["Proposes current_focus.md update"]
    E --> G["Proposes decision_log entry (if decisions made)"]
    E --> H["Proposes Obsidian note (if knowledge worth saving)"]
```

## Agent Hub (Multi-CLI Deployment)

The `Agent Hub` page is a control center for deploying sub-agent and context-rule definitions to each project with per-CLI toggles (`Cl` / `Cx` / `Cp` / `Gm`).

```mermaid
flowchart LR
    %% Master Library
    subgraph Library ["Master Library (Reusable Prompt Assets)"]
        direction TB
        A["🤖 Sub-Agents<br>e.g. 'UI Expert', 'Testing Specialist'"]
        R["📜 Context Rules<br>e.g. 'Use C# 12 syntax', 'No magic numbers'"]
    end

    %% Agent Hub UI
    Hub{"Agent Hub UI<br>(Just check the boxes<br>for the tools you use)"}

    %% Auto Deployment
    subgraph Deploy ["Target Project Folder"]
        direction TB
        Cl["For Claude Code<br>→ Appends rules to 'CLAUDE.md'<br>→ Deploys to '.claude/agents/'"]
        Cp["For GitHub Copilot, etc.<br>→ Appends rules to 'copilot-instructions.md'<br>→ Deploys to '.github/agents/'"]
    end

    Library -->|Write prompts once,<br>reuse them across all projects| Hub
    Hub ==>|Automatically generates and updates standard files<br>tailored to each CLI's specific format| Deploy
```

https://github.com/user-attachments/assets/d97fde00-32ae-4220-90e0-9a25c34de40a

- Master library files are stored under `{Cloud Sync Root}\_config\agent_hub\` (`agents/` and `rules/` as JSON + Markdown).
- Agent deployment targets:
  - Claude: `.claude/agents/<name>.md`
  - Codex: `.codex/agents/<name>.toml`
  - Copilot: `.github/agents/<name>.md`
  - Gemini: `.gemini/agents/<name>.md`
- Context rules are appended/removed with `<!-- [AgentHub:<id>] -->` markers in CLI-specific files (`CLAUDE.md`, `AGENTS.md`, `.github/copilot-instructions.md`, `GEMINI.md`) so existing content is preserved.
- For `.claude` / `.codex` / `.gemini` / `.github`, deployment is junction-aware and writes to the junction target when present.
- Includes status sync, target subfolder deployment, batch deploy to all projects, library ZIP import/export, and AI Builder (enabled only when AI Features is on).
- AI Builder generates either an Agent or a Context Rule definition from a free-text prompt; Ctrl+Enter triggers Generate, and Name/Description are auto-filled by the AI.
- Each row in the deployment matrix has an `All` checkbox to toggle all CLI targets at once.
- Agent Hub installs skills to `.claude/skills` (Claude), `.agents/skills` (a shared folder read by Codex, Antigravity and Copilot CLI; in projects and folders Antigravity uses the same place, so the two checkboxes change together), and `.github/skills` (Copilot). At global scope the folders are `~/.claude/skills` (Claude), `~/.agents/skills` (.agents), `~/.copilot/skills` (Copilot), and `~/.gemini/config/skills` (Antigravity). Antigravity also reads `~/.agents/skills`, but at global scope its checkbox does not change together with the .agents checkbox.
- The ? button at the right of the Agent Hub toolbar shows a table of where each tool's skills are installed (project and global) and what else each tool reads.
- Library import accepts ZIP files, folders containing agents and/or skills, and skill folders (each containing `SKILL.md`); saved `.md` files include YAML frontmatter so they are directly usable without deploying.

## Skill Deployment

Curia deploys bundled skills during project setup and Memory connection setup.

- Setup with Also run AI Context Setup deploys the bundled `project-context` skill files under `.claude/skills/project-context/`, `.codex/skills/project-context/`, `.gemini/skills/project-context/`, and `.github/skills/project-context/`.
- Update project-context files (-Force) refreshes bundled `project-context` files. Restore bundled project-context files (keep other skills) restores the bundled `project-context` files and preserves unrelated or custom skills. Neither option resets other skills.
- Setup preserves an existing local CLI folder. For shared CLI folders it reuses only the expected junction target and keeps unexpected junctions with a warning.
- After a successful setup, Configure Memory appears and opens Memory for the project. Memory sharing is optional. Review the work root and permissions before installing the two Curia skills.
- Memory's Install skills and instructions creates missing `.claude/skills/curia-resume/` and `.claude/skills/curia-remember/` files, plus missing instructions in `CLAUDE.md` and `.github/copilot-instructions.md`.
- Existing files are never overwritten. Compare Setup → Project instructions and merge them manually after review.
- For an expected shared `.claude` or `.github` junction at the project root, install writes to the verified shared target. An unexpected junction or a duplicate Curia skill under `.github` or `.agents` stops installation.
- In a shared or managed work root, the full connection instructions are written to `_ai-context/curia.local.md` directly under that work root, and `CLAUDE.md` and `.github/copilot-instructions.md` receive a short pointer. Agents read this mapping only when it is present directly under the current work root and never search other folders.

## Scoped memory and resume

See [Memory setup and migration](collaboration.md) for connection settings, one scope per work root, optional MCP intake, and recovery. Avoid duplicate legacy session-end instructions in a connected scope.
