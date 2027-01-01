---
name: curia-remember
description: Use before replying to a decision, reported result or new next step, including "今日はここまで", "確認しました" or "次は…" with new information. Submit a concise Curia handoff without waiting for an explicit request. Works with Claude Code, GitHub Copilot, Codex, and Antigravity. Also use when asked to remember or hand off, or to forget or stop sharing a record, and when a record in the resume is finished, outdated or wrong. Skip empty farewells, greetings, routine status updates, task-only operations and no-record requests.
---

# Curia Remember

Leave the next Claude Code, GitHub Copilot, Codex, or Antigravity session only the delta it needs: what changed, why, what is actually known, and what remains. Act during normal work when a meaningful delta appears; do not wait for "remember" and do not interrupt the user's main task for recordkeeping.

## Authorization and activation

Before writing, confirm that the current project's Curia instructions provide all three values:

- the authorized workspace root (the only tree you may reference)
- the authorized scope: exact `project` and `workstream` values
- the authorized route, either one intake directory or the Curia MCP propose_handoff tool

Use those values exactly as given. Do not infer, search for, or construct them from the current directory, environment, config files, or other projects. Read only the configured focus.generated.md for the current authorization check, even when it is outside the work root. Do not open other files outside the authorized root. Do not widen the scope.

Write a handoff spontaneously only when Curia instructions allow automatic handoff for this project and a durable delta exists:

- a decision was made, with the chosen option, its reason, and its scope
- a pending step advanced or was verified, including the result and what remains. A user reporting a completed check and a new next step is progress even if you did not run the check. Use reported and link the follow-up.
- a lesson was verified, with the condition, the action taken, and how it was confirmed
- work is stopping with an unresolved next step, with what is known, what is unknown, and a concrete next check

If those three values are missing, unclear, or not authorized, do not write. If the user explicitly asked, say nothing was saved and optionally show a short draft in the reply; do not persist it elsewhere. If no explicit request was made, do nothing.

## Do not record

Respect "no-record" immediately and silently:

- If the user says not to record, not to remember, "off the record", "forget this", or otherwise declines, stop. Do not write, do not ask again, do not save it later, and do not route it to another location or tool.
- A denial, rejected write, missing authorization, or failed check ends this attempt. Do not retry under another filename, in another folder, through another tool or channel, or as a fallback format.
- Skip greetings, thanks, farewells, small talk, status-only replies, routine file edits, pure task operations, and work that is already recorded or has no meaningful delta. Do not create "session finished" or "work complete" boilerplate notes. If nothing changes what the next session should do, produce no file and no confirmation question.
- Do not record discussion options as decisions. Do not turn a "this time only" preference into a permanent rule.

For an explicit Curia connection test only, use the requested probe- ID, exact summary "Curia connection test", reported verification, empty evidence and no optional fields. Use the same scope, permissions and route checks. This diagnostic is excluded from work history.

## Content rules

- One distinct point per handoff file. Keep the summary short and focused on the delta. Reference existing code or documents by brief relative path instead of repeating them.
- For a decision, state the chosen option, the reason, and where it applies. Do not include options that are still being considered as if they were settled.
- For a lesson, include the conditions that trigger it, the action that works, and how it was verified. If it was not verified, treat it as reported or unverified and, when useful, make verification the next step.
- For unresolved work, separate what was observed from what is still a hypothesis. Give one concrete next step only when it exists; never invent follow-up work for completed work.
- Keep evidence separate from hypotheses. Use `verified` only when you directly observed or tested the claim in this session. Use `reported` when a person or another source stated it without independent confirmation. Use `unverified` for assumptions, guesses, or unchecked ideas. A decision being made does not prove its implementation works.
- Never include secrets or credentials (tokens, passwords, API keys, private keys, personal data), conversation transcripts or verbatim chat logs, unrelated projects, or personal memory. Do not include absolute local paths; evidence paths must be relative.
- Never duplicate. Do not submit the same decision, lesson, or next step again under a new request ID, and do not write this handoff through more than one channel. Compare against the authorized resume and this session only. Never enumerate or read the intake. Curia deduplicates submissions.
- This skill never performs direct task changes. Do not complete, create, delete, reschedule, comment on, or reprioritize tasks, do not touch task files, `MEMORY.md`, `current_focus.md`, decision logs, source files, or configuration, and do not call tools or commands that change tasks. Progress, blockers, handoffs and completion reports on a Curia task you claimed belong to curia-task; do not submit the same content through both.

## Intake route

Verify the snapshot allows automatic intake and the route agrees with the instructions. If it says MCP only, call propose_handoff once with the JSON below as the handoff object. Treat Pending as awaiting intake. Never submit a file for that route or retry after denial.

For file intake, create exactly one new UTF-8 (no BOM) JSON file named `<request_id>.json` in the authorized intake directory. Never overwrite, append to, or rename an existing file. Do not create the directory or search for another one; if it is missing, stop and report nothing was saved.

Schema:

```json
{
  "schema": 1,
  "request_id": "unique-request-id",
  "kind": "handoff",
  "source": "claude_code",
  "scope": {
    "project": "exact authorized project",
    "workstream": "exact authorized workstream"
  },
  "summary": "concise statement of the delta",
  "verification": "reported",
  "evidence": [
    "relative/path/to/file"
  ],
  "next": "optional concrete next step"
}
```

Field rules:

- `schema`: the integer `1`.
- `request_id`: the ID supplied by Curia instructions or the user if one is given; otherwise generate a new unique ID. It is also the filename stem. Use 1–80 ASCII letters, digits, hyphens or underscores with no path separators, no `..`, and no secret data. Never reuse an ID and never invent a task ID.
- `kind`: `handoff`, or `hold` to take a record out of the resume (see below).
- `source`: exactly the active client: `claude_code`, `copilot_chat`, `copilot_cli`, `codex_cli`, or `antigravity` (use `copilot` for a GitHub Copilot client that is neither the CLI nor Chat). Do not guess; if it cannot be determined, do not write.
- `scope`: exact `project` and `workstream` values from Curia instructions. Do not add or broaden fields.
- `summary`: the concise delta. No greeting, transcript, or unsupported conclusion.
- `verification`: exactly `verified`, `reported`, or `unverified`, using the definitions above.
- `evidence`: a JSON array of relative file paths from inside the authorized root that directly support the summary. No absolute paths, URLs, `..`, invented paths, or unrelated files. Never cite the resume as proof for a new decision. Use `[]` when no file supports it; do not label the handoff `verified` on the strength of an unsupported claim.
- `next`: optional. Include only a concrete unresolved next step; omit the field when there is none.
- `task`: if known from the snapshot, copy the exact task as {"source":"asana","id":"12345"} or use source "local" with its actual ID. Never invent IDs.
- When advancing the exact pending Next step, include `follow_up` (prior request ID) and `expected_version` (its integer version). Match its task exactly, or if it had no task, cite at least one common supporting file. Include the remaining next step for partial progress. Omit next only for an observed, evidence-backed verification resolving that step. Preserve the reason briefly in the summary. Do not use follow_up for unrelated work, contradictions, corrections or policy changes. Submit meaningful progress and test results without waiting for a reminder.
- Only when the user explicitly retracts or corrects a prior claim, provide supersedes (original request ID) and expected_version (integer) from the authorized snapshot. When unavailable leave the original unchanged and ask for review. A new test result or progress on a previously planned step is a separate handoff. Omit supersedes for follow-ups. A failed check does not revoke the earlier design decision.
- If the snapshot has no matching project, workstream and enabled intake permission, stop. Do not add other fields.

## Take a record out of the resume

A record that no longer helps the next session can be taken out. Curia keeps the record, only stops listing it in the resume, and the user can turn it back on.

- Do it when the user asks to forget or stop sharing a record, or when you have established that a record in the snapshot is finished, outdated or wrong and nothing remains to be done. Being unrelated to the current task is not a reason. If you are unsure, leave it in or ask.
- Do not use it when a `follow_up` handoff applies. That already replaces the earlier record.
- Only for a record listed in the authorized snapshot. Use the same authorization, permission and route checks, and submit one request per record.
- Set `kind` to `hold`, `follow_up` to the ID of the record, `expected_version` to its integer version, and `summary` to a short reason in the user's language. Use `reported` when the user said so and `verified` when you checked it. Set `evidence` to `[]` and omit `next`, `task` and `supersedes`.
- If the record appears again in a later snapshot, the user turned it back on. Do not submit it again.
- Tell the user in one short sentence which record you asked to take out and why. It is pending until Curia reads it. You cannot delete or exclude records permanently; the user does that in Curia.

```json
{
  "schema": 1,
  "request_id": "hold-unique-request-id",
  "kind": "hold",
  "source": "claude_code",
  "scope": { "project": "exact authorized project", "workstream": "exact authorized workstream" },
  "summary": "short reason",
  "verification": "reported",
  "evidence": [],
  "follow_up": "ID of the record in the snapshot",
  "expected_version": 1
}
```

## Reporting status

- If file creation succeeds, report it as pending intake: the file was created and is still waiting for Curia to read and accept it. Do not call it recorded, saved to memory, reflected in a decision log, or updated in tasks.
- If explicitly requested and creation is skipped, denied, fails, or is blocked by a duplicate, report not saved or not submitted. Do not retry through another path and do not claim success.

## No hooks

Do not install hooks, edit client or project configuration, register background watchers, or change settings. This skill only describes what the active agent does during the conversation.

## Examples

- "Decision: we will keep option B because timezone preservation matters; applies to the sync service." -> one handoff with the decision, reason, and scope; implementation is not verified unless it was tested.
- "The date-only update dropped the time; preserving the time after reload worked in a test." -> one handoff with the reproduction condition, fix, confirmation, and `verified`; do not close any task.
- "The time is probably lost during sync; need to reproduce it." -> write only as `unverified` with the concrete reproduction as the next step if useful; never state that sync is the proven cause.
- "Thanks, all good." -> no file.
- The user says not to record -> no file and no follow-up.
