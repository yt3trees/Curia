# Curia

[日本語版はこちら](README-ja.md)

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![wpf-ui](https://img.shields.io/badge/wpf--ui-3.x-0078D4)
![Platform](https://img.shields.io/badge/platform-Windows-0078D4?logo=windows)
![License](https://img.shields.io/badge/license-MIT-green)

A Windows desktop app for managing multiple projects, maintaining shared context, and handing off work seamlessly across Claude Code, GitHub Copilot, Codex, and Antigravity.

## Continue Work Across Claude Code, GitHub Copilot, Codex, and Antigravity

Switch AI tools without losing track of what was decided, what was verified, or what to check next. Curia acts as the project-scoped bridge across Claude Code, GitHub Copilot (VS Code Chat / CLI), Codex, and Antigravity, keeping Asana tasks, local tasks, decision logs, and Memory as the source of truth.

1. Open `Memory` for a project or workstream, click the connection button in the top-right corner, choose one or more local `Work root` folders (the project root and/or repositories under `development/source/<repo>`), and configure what to share (task references, handoff intake, MCP or file bridge).
2. Click `Save & set up` to install the `curia-resume`, `curia-remember` and `curia-task` skills and client instructions.
   - When a `Work root` is a Git repository (such as `development/source/<repo>`), Curia writes `CLAUDE.local.md`, `.github/instructions/curia.local.instructions.md`, `AGENTS.override.md`, `.agents/rules/curia.local.md`, `.claude/skills/curia-*`, and `.agents/skills/curia-*` and automatically registers them in `.git/info/exclude` so your repository and `.gitignore` stay clean.
3. Click `Test connection` / `Copy test prompt` to verify both clients, then resume any session with "where did I leave off?" or hand off progress naturally during normal work.

See the [setup, migration and recovery guide](docs/collaboration.md) and the [collaboration design overview (Japanese HTML)](docs/curia-collaboration-ja.html).

```mermaid
flowchart TD
    User("User")

    subgraph Clients ["AI Coding Clients"]
        CC["Claude Code<br>(Terminal)"]
        GH["GitHub Copilot<br>(VS Code Chat / CLI)"]
        AG["Codex / Antigravity<br>(CLI / IDE)"]
    end

    subgraph Curia ["Curia (Tray Desktop App)"]
        Bridge["Memory & Collaboration Bridge<br>(curia-resume / curia-remember / curia-task / MCP)"]
        UI["Dashboard / Editor / Memory / Wiki / Agent Hub"]
    end

    subgraph Sources ["Sources of Truth"]
        Asana["Asana & Local Tasks<br>(tasks.md)"]
        Context["Context & Decisions<br>(current_focus.md / decision_log)"]
        Knowledge["Memory & Wiki<br>(Obsidian Vault / Daily & Approved)"]
    end

    User -->|"Work & Review"| Clients
    User -->|"Overview & Approval"| UI

    CC <-->|"Read resume snapshot<br>Submit handoffs & task proposals"| Bridge
    GH <-->|"Read resume snapshot<br>Submit handoffs & task proposals"| Bridge
    AG <-->|"Read resume snapshot<br>Submit handoffs & task proposals"| Bridge

    Bridge <-->|"Verify scope, evidence<br>& permissions"| Sources
    UI <-->|"Manage & Approve"| Sources
```

https://github.com/user-attachments/assets/092f578e-d4bf-4b08-90dd-7b4d151ab0a7

https://github.com/user-attachments/assets/e4eb870c-c551-449f-8ca6-264e4f168ece

## Who It Is For

- Developers and leads managing multiple parallel projects, or a complex long-term project
- Teams and individuals switching between Claude Code and GitHub Copilot (VS Code Chat / CLI) who want work to continue from where the previous session stopped
- Users who want a structured local workspace with `current_focus.md`, `decision_log`, Memory, and Wiki browsable from one tray-first Dashboard

Asana integration is completely optional; Curia works as a standalone context and AI collaboration manager.

## Core Features

| Page | What You Can Do |
|---|---|
| Dashboard | Project health overview, drag/reorder cards, Today Queue, shared pinned folders, background AI Proposal Inbox, and What's Next suggestions |
| Editor | Syntax-highlighted Markdown editing (AvalonEdit) with diff view, AI-powered Focus updates, Decision Log generation, and Meeting Notes import |
| Schedule | Weekly schedule view with ICS / Outlook calendar sync and upcoming event notifications |
| Timeline | Review recent project activity and file changes in chronological order |
| Memory | Claude Code / GitHub Copilot / Codex / Antigravity handoff hub: multi-root support per project, scoped resume snapshots, automatic handoff intake (MCP or file bridge), task change proposals, review/approval into Daily and Approved memory (Fact / Lesson / Preference / Decision), and clean Git repo setup via `.git/info/exclude` |
| Wiki | LLM-powered project knowledge base: ingest sources, query across notes, and lint for consistency |
| Git Repos | Recursively scan workspace roots for Git repositories and uncommitted changes |
| Asana Sync | Sync Asana tasks to project and workstream Markdown files (`tasks.md`) |
| Agent Hub | Manage reusable sub-agents, context rules, and skills, and deploy/undeploy per project, subfolder (`development/source/<repo>`), or global profile across Claude Code, GitHub Copilot, Codex CLI, and Antigravity (automatically excludes deployed skills/agents via `.git/info/exclude` inside Git repos) |
| Agent Chat | Built-in AI chat with project-aware context and tools |
| Setup | Create, check, and archive projects, convert tiers (full/mini), and manage workstreams |
| Settings | Global hotkey (`Ctrl+Shift+P`), workspace roots, LLM API / CLI providers, live English/Japanese language switch, and signed auto-updates |

Additional productivity features:
- Global Quick Capture for AI-classified notes and tasks from anywhere
- System tray integration with Pomodoro timer and silence alerts
- Command Palette for fast navigation across projects and folders

## Screenshots

| Dashboard | Editor |
|---|---|
| ![](_assets/Dashboard.png) | ![](_assets/Editor.png) |

| Agent Hub | Wiki |
|---|---|
| ![](_assets/AgentHub.png) | ![](_assets/Wiki-Pages.png) |

| AI: What's Next | AI: Import Meeting Notes |
|---|---|
| <img src="_assets/ai-feature/WhatsNext.png" alt="What's Next" /> | <img src="_assets/ai-feature/ImportMeetingNotes_2.png" alt="Import Meeting Notes" /> |

See the [UI Guide](docs/ui-guide.md) for all pages and AI feature screenshots.

## Quick Start (5 Minutes)

### 1. Download from GitHub Releases

- Open the [latest GitHub Release](https://github.com/yt3trees/Curia/releases)
- Download the `.zip` archive and extract it to any folder (e.g., `C:\Tools\Curia\`)

### 2. Launch `Curia.exe`

- Double-click `Curia.exe`
- If Windows SmartScreen appears, click `More info` -> `Run anyway`
- Switch between English and Japanese anytime in `Settings`

### 3. Configure required paths

Open `Settings`, set these paths, and save (if you do not use Box/OneDrive or Obsidian, point them to any local folders):

- `Local Projects Root` (parent folder for local working projects)
- `Cloud Sync Root` (parent folder for cloud-synced shared project files)
- `Obsidian Vault Root` (parent folder for your Obsidian vault or general notes)

Required config files are created automatically in `%USERPROFILE%\.curia\` when you save.

### 4. Optional: Set up Asana or LLM / AI features

- Asana integration: see [Asana Setup](docs/asana-setup.md)
- LLM / AI providers (OpenAI, Azure OpenAI, Claude Code CLI, Antigravity, Codex CLI, GitHub Copilot CLI): see [AI Features](docs/ai-features.md)

### 5. Create your first project and connect AI clients

1. Open `Setup`, enter a `Project Name` (e.g., `TestProject`), and click `Setup Project`.
2. Open `Dashboard` to see the project and start editing `current_focus.md` in `Editor`.
3. To share context across Claude Code and GitHub Copilot, open `Memory`, click the connection button in the top-right corner, set the `Work root`, and click `Save & set up`.

## Requirements

- Windows 10 / 11
- Git
- .NET 10 SDK is needed only when building from source (release builds are self-contained and require no runtime)
- A Mac version (macOS 13 or later, built with Avalonia) is in development. It is not in the releases yet; on a Mac with the .NET 10 SDK, build it with `bash Mac/Packaging/build-app.sh`

Tech stack: .NET 10 + WPF, wpf-ui 3.x, AvalonEdit, CommunityToolkit.Mvvm, DiffPlex

## Documentation

- [AI Collaboration Setup & Recovery](docs/collaboration.md) - Connecting Claude Code and GitHub Copilot, MCP / file intake, migration, and troubleshooting
- [Daily Workflow](docs/daily-workflow.md) - Recommended daily flow, core context files, and feature map
- [AI Features](docs/ai-features.md) - LLM setup, What's Next, Decision Log, Meeting Notes import, and Quick Capture
- [Wiki Features](docs/wiki-features.md) - Building a project knowledge base: ingest, query, and lint
- [AI Agent Collaboration & Agent Hub](docs/ai-agent-collaboration.md) - Context conventions and managing reusable agents, rules, and skills per project and CLI
- [UI Guide](docs/ui-guide.md) - Screenshots and operation guide for each page
- [Asana Setup](docs/asana-setup.md) - Credentials, sync settings, and Asana Sync reference
- [Folder Layout](docs/folder-layout.md) - Project folder structure, junctions, and what Setup creates
- [Configuration](docs/configuration.md) - Config files and keyboard shortcuts
- [Auto-Updates](docs/updates.md) - Signed update download and verification details

## Notes

- Curia is designed for system tray usage; toggle visibility anytime with `Ctrl+Shift+P` (configurable).
- Closing the window hides it to the tray instead of exiting.
- Hold `Shift` while closing to fully quit.
