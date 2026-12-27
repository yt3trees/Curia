# {{PROJECT_NAME}} - AI Agent Instructions

- Project: {{PROJECT_NAME}} / Created: {{CREATION_DATE}}

## Curia collaboration

If `_ai-context/curia.local.md` exists directly under this work root, read it first. Use only that Curia connection for context and handoffs. Skip legacy session instructions, global snapshots and automatic Focus updates, even if the connection is disabled. Never search other roots.

## Context (legacy mode only)

- `_ai-context/context/` - AI context files (project_summary, current_focus, decision_log)
- `_ai-context/obsidian_notes/` - Obsidian Knowledge Layer
- `shared/` - Cloud Sync shared folder junction

## Directory Structure

```
Documents/Projects/{{PROJECT_NAME}}/
├── _ai-context/
│   ├── context/          # → [obsidianVaultRoot]/.../ai-context/
│   └── obsidian_notes/   # → [obsidianVaultRoot]/...
├── shared/               # → [cloudSyncRoot]/{{PROJECT_NAME}}/
│   ├── docs/ reference/ records/ _work/
└── development/source/   # Git-managed

```
