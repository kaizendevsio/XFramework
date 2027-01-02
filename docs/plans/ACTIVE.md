---
status: active-index
last_updated: 2026-11-15
owner: ai-agents
---

# Active Plans

Agents: read this file before starting or resuming non-trivial work. If the user says "continue", "pick this back up", or references unfinished work, choose the matching entry by title, status, branch, relevant files, or resume prompt, then read the linked plan before editing.

## Active

| Plan | Status | Branch | Last Updated | Resume Prompt |
|---|---|---|---|---|
| [Spending app and .NET 11 upgrade](2026-11-14-001-feat-spending-dotnet11-plan.md) | Initial app built; manual Spendee parity in progress; bank connections excluded | `codex/dotnet11-spending-tenant` | 2026-11-15 | Read implementation status and UI-HANDOFF Round 11. Customization, graphs, budgets and CSV are built; finish demo credential diagnostics and live acceptance, then remaining manual parity. |

## Blocked

No blocked plans currently registered on develop.

| Plan | Blocker | Branch | Last Updated | Resume Prompt |
|---|---|---|---|---|

## Draft / Pending

No draft or pending plans currently registered on develop.

| Plan | Status | Branch | Last Updated | Resume Prompt |
|---|---|---|---|---|

## Recently Completed

| Plan | Completed | Outcome |
|---|---|---|
| [AI Agent Knowledgebase Refresh](2026-05-21-001-refactor-ai-agent-knowledgebase-plan.md) | 2026-05-21 | Refreshed canonical agent guidance, docs navigation, and historical guidance labeling. |

## Archived / Superseded

No archived or superseded active plans currently registered on develop.

| Plan | Archived | Reason |
|---|---|---|

## Maintenance Rules

- Add active work to Active when the plan is created or activated.
- Move blocked work to Blocked or set its Active status to `blocked` with a blocker note.
- Remove completed work from Active and add it to Recently Completed in the same change.
- Remove abandoned or superseded work from Active and add it to Archived / Superseded.
- Keep resume prompts imperative and specific enough for a fresh agent session.
- Keep this file concise; put detailed task checklists in the linked plan file.
