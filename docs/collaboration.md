# Continue work across Claude Code and GitHub Copilot

Open Memory from a Dashboard project menu, from Setup → Configure Memory after a successful project setup, or from the Memory buttons in Setup Workstreams. Select one project and workstream. Under Connection and sharing, enter the exact local work root used by the client. Use one scope per work root. Another scope cannot use an already assigned work root. Disable the previous connection before changing a root, and existing memory stays tied to its original root. Keep Curia's configuration outside source control, cloud sync and shared folders. The default location is %USERPROFILE%\.curia.

1. Enable Share task IDs and dates for cached IDs, sources, status, priorities, deadlines and versions. Titles are optional. Enable Allow intake for submissions and Share daily handoffs for the next agent to see eligible notes and evidence. Optionally enable Use MCP for intake with Allow intake to submit handoffs through MCP propose_handoff only. Never submit through both MCP and a file.
2. Save connection and inspect Preview. Install skills and instructions creates missing curia-resume, curia-remember and curia-task files in .claude/skills and .agents/skills, plus CLAUDE.md and .github/copilot-instructions.md. In a shared or managed work root, the full instructions go to _ai-context/curia.local.md directly under that work root, and CLAUDE.md and .github/copilot-instructions.md receive a short pointer. An unexpected .claude or .github junction or a duplicate Curia skill under .github or .agents stops installation. Existing files are preserved. Merge Setup → Project instructions into existing instructions yourself after review. Recheck after changing settings. Keep local paths out of commits.
3. Grant the client read access to bridge/focus.generated.md. For file intake, grant permission to create files in bridge/intake under the displayed directory. With Use MCP for intake the client submits through MCP and does not create intake files. Keep the parent directory private. Both CLIs were tested with --add-dir pointing at bridge and appropriate tool permissions. Respect organizational restrictions.
4. Start a new session and ask to continue or invoke /curia-resume. If _ai-context/curia.local.md exists directly under the work root, use only that mapping for this connection and never search other folders. Check the scope, task IDs and timestamps. Keep Curia in the tray for refresh after changes and every 30 seconds. Use /curia-remember if the client missed an important delta. Automatic selection is best effort.
5. Handoffs and review promotes entries to long-term memory. Review corrections, keep separate follow-ups, reject or exclude records. Source files and private history remain available. Check again on (private) snoozes a task without changing the shared deadline. Choose what AI reads with the switches under Shared with AI. AI tools can also take out a finished or wrong record with a reason (kind hold). The record is kept, and one you turn back on cannot be taken out again by AI. Save & set up updates earlier bundled skills that were not edited.
6. Closing a workstream, archiving a project or converting its tier without Dry Run disables Memory connections for the affected scopes. Reconnect from Memory after reopening or moving the project. Dashboard highlights show the latest Resume and any Needs review items. Click one to open its Memory scope.

Optional MCP can be registered once globally from Memory → Connection to AI tools (**Global MCP setup**) for Claude Code, Codex, GitHub Copilot CLI, and Antigravity (the same panel also shows copyable manual and VS Code `.vscode/mcp.json` snippets). Global registration launches the published Curia executable with `["--curia-mcp"]` and automatically resolves the active connection for the current working directory (returning zero tools outside registered work roots). The per-connection form `--curia-mcp <connection-id>` remains supported for backward compatibility. Enable Allow MCP task proposals for task tools. Enable Allow intake and Use MCP for intake for the propose_handoff tool. get_resume, list_tasks and get_proposal_status are always listed. Allow MCP task proposals adds get_task, claim_task, update_task and propose_task_change; MCP intake adds propose_handoff. Registration examples are also at the end of the [curia-task skill](../Assets/ContextCompressionLayer/skills/curia-task/SKILL.md). propose_handoff takes one `handoff` argument containing schema 1 curia-remember JSON for the registered scope with a unique request_id. Submit through MCP or file intake, never both. get_proposal_status also reports handoff state. A create proposal also accepts `body` (Markdown up to 32 KB), `assignee` (human, agent:any or agent:<kind>) and `origin_task` (the brief it came from). A body that looks like it contains a secret is refused. At most 5 create proposals can be pending per connection, and resending the same request_id with the same content does not add another. Approve or reject task proposals in Task proposals, which shows the body, assignee and origin. The stdio process does not open another window.

## Give tasks to agents

### Task briefs

The details of one task (its brief) are stored in obsidian_notes/task-briefs/<ID>.md in the project's Obsidian folder, or in task-briefs/ next to a workstream's tasks.md. IDs look like T-YYMMDD-xxx. The body uses the headings 目的 (purpose), 背景 (background), 受け入れ条件 (acceptance criteria), 制約・禁止事項 (constraints), 進め方のヒント (hints) and 引き継ぎメモ (handoff notes). Keep these Japanese headings in both UI languages, because Curia reads the sections by name. A brief is created when you enter details or an assignee while adding a task, or write details on the Tasks screen. The tasks.md row is still the record of completion.

The status is todo, doing, blocked, review, done or cancelled. The assignee is human, agent:any, agent:<kind> (such as claude_code, copilot, codex or antigravity) or empty. Only unfinished briefs assigned to an agent are handed to agents, up to 100 per connection.

### Tasks screen

Tasks in the navigation filters by status, project and assignee, and searches. The detail pane shows and edits the body, and shows the checked acceptance criteria (self-reported), progress history and artifacts. Approving completion, returning a task, unblocking and releasing a claim are your operations. Today on the Dashboard opens the detail too, and the Dashboard shows how many tasks await review. The Tasks screen is Windows only; the Mac app does not have it yet.

### Flow

Agents follow the [curia-task skill](../Assets/ContextCompressionLayer/skills/curia-task/SKILL.md) installed by Save & set up.

1. list_tasks shows the brief ID (brief=), status and assignee. get_task returns the body, acceptance criteria, dependencies, handoff notes and progress log. Titles are included only with Include titles, but get_task returns the body as written.
2. claim_task starts a task that is todo, assigned to the caller or agent:any, with its dependencies done and with acceptance criteria. It returns a claim number and a 2 hour expiry.
3. update_task records work. progress moves the expiry to 2 hours after that record. blocked, handoff and submit end the claim and move the brief to blocked, todo and review. These three are also appended to the handoff notes.
4. Approve a task in review on the Tasks screen, or return it with a reason. Agents cannot complete a task. Approving a local task also completes its tasks.md row. For an Asana task neither Asana nor the row changes, so complete it in Asana.

Creating a task, with its body, is a proposal that you approve in Memory's Task proposals. Claiming, progress, handoff and completion reports on an assigned task need no approval. Use curia-task for a task's progress and handoff and curia-remember for decisions and lessons that outlast the task; do not submit the same content to both.

### Delivery and expiry

A pending reply from MCP means the record is saved and waiting for Curia, which takes it in while running. An expired claim is shown as not responding. It is not released automatically and accepts no more records; release it on the Tasks screen.

### Limits

- Agents run on the same PC as Curia and connect over stdio MCP. There is no network access from another machine.
- A claim belongs to an agent kind, which the caller reports itself. Two sessions of the same kind cannot be told apart.
- Claim and progress files stay in the connection folder.
- Secret detection is basic and does not catch everything. Text you write yourself is not checked.
- Connection from real MCP clients, and automatic selection of curia-task by a client, have not been verified.
- Existing instruction files are not rewritten. For a connection set up earlier with MCP tasks allowed, Test connection reports the instructions as different. Review Setup → Project instructions and merge by hand.

## Migration and recovery

There is no bulk migration. Preserve handwritten Focus and avoid duplicate legacy session-end instructions. Disable sharing and revoke client access to disconnect. Back up the current file and compare its .before-curia-sync.bak copy before restoring. If a generated file was edited manually, preserve it under a different name before regenerating. If Asana succeeded but local reflection failed, sync only. Verify uncertain creations in Asana before moving the matching pending receipt out of task-receipts. Local recovery does not undo remote changes.

See the [Japanese operating guide](collaboration-ja.md) and [verification record](collaboration-progress-ja.md).
