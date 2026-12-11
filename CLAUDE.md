# Notes for Claude

Read `docs/CONTEXT.md` first. It summarises the layout, design, commands, PC rules and current status, so you don't need to re-read large docs or source files to get started.

Manage context and usage:
- Prefer summaries and context docs over re-reading files. Read only the line ranges you need (grep, then `sed -n`).
- Keep running summaries of reviews and test runs in docs (e.g. `docs/GAPS-REVIEW.md`) and update `docs/CONTEXT.md` when status or a key fact changes.
- Give subagents narrow briefs with the facts they need; use cheaper models for routine work; ask for short results.
- Grep logs for summary lines instead of reading whole logs.

Safety: never modify the real game install or the owner's saves, never commit game files or DLLs, use only test copies A and B on the PC.
