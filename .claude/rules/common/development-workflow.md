---
description: How a change moves from an issue to a pull request: Spec Lane or Fix Lane, research first, gates, git conventions
alwaysApply: true
---
# Development workflow

The repo's `AGENTS.md` is the source for its workflow; this rule is the default.

## Pick the lane
- **Fix Lane** (a fix, debt, one change): acceptance criteria in the issue, a failing test, the smallest fix, the
  gate, a pull request. For a bug, the `fix` skill (`/fix <issue or description>`) runs it: diagnose (a read-only
  Investigate session when the cause is unclear), write `specs/fix-<ID>/` with the root cause and a small
  `tasks.md`, build it with the Task Loop, then propose the check that would have caught the bug class. A fix that
  needs more than about two tasks or a design decision becomes a Feature.
- **Spec Lane** (a feature, more than one change): spec, plan and tasks with Spec Kit in `specs/<NNN-slug>/`, citing
  requirement IDs. Open a draft pull request with the spec and stop until a person approves it. Then the Task Loop
  runs one session for the feature, test first, each task ended by `task-done` (guards, gate, one commit per task).

## Verification, the pull request and the review loop
- **Screenshots only when the design changed, as the work says explicitly**: a `[UI]` task, `UI evidence: required`
  in the spec, or an issue labelled `ui` or `visual-bug`. A feature with no design needs none; never decide it from
  the files changed. The agent takes them at its verification step with Playwright (the `visual-check` skill or the
  Playwright MCP), opens every image and checks it against the spec, the design or the bug. Not in CI.
- The agent writes the pull request with the `open-pr` skill: what was implemented (by ids), the risk tier and
  rollback, the verification (gate results, the `UI evidence:` line, where the screenshots are: one comment on the
  Linear issue with them embedded, or the local work vault for work projects), what is not done, `Fixes <ID>`.
- **"Review" means "read my comments".** When the person says "review", "revê", "check my comments" or "I reviewed
  it" after a PR was opened in the session, run `address-review` on that PR's comments; a fresh code review only when
  asked for "a code review".
- Review comments go through the `address-review` skill: in the Spec Lane each actionable comment becomes a task in
  a `## Review round <k>` section of `tasks.md` and the Task Loop runs again; in the Fix Lane the same,
  in `specs/fix-<ID>/tasks.md`; a PR with no task file gets test-first fixes here. One PR comment maps each review comment to its task or commit. Repeat until a person approves and
  merges. This usually happens in the same session that built the work: the person comments, says "review", and the
  loop runs again.
- **Learn during review:** `address-review` turns a comment that states a general rule (or starts with `rule:`) into
  a check in the same round (lint rule, banned API, test, type; prose only when nothing can check it) and records it
  in `.armature/review/lessons-ledger.json`. A `review-lessons` sweep catches what was missed (by hand, or
  in the weekly job `weekly.sh` for repos that opt in).

## Before writing new code
- Search the codebase for an existing implementation or pattern and follow it.
- Read the current docs of the library at the version the repo pins (official docs first).
- Prefer a maintained library over hand-rolled utility code; check its licence.

## Git
- Short-lived `<type>/<slug>` branch, Conventional Commits (`type(scope): summary`, at most 72 characters), one
  logical change per commit, small pull requests with `Fixes <ISSUE-ID>` in the body.
- No `Co-Authored-By` trailers, agent names or AI tool references in commits or pull requests.
- Never push to `main`, force-push, skip hooks or merge. A person merges.
- Details: the `git-workflow` skill.

## Decisions
- A decision with non-obvious trade-offs gets an ADR in `docs/adr/` before or with the change.

<!-- Adapted from affaan-m/ECC rules/common/development-workflow.md and git-workflow.md (MIT) at d2ef268; merged with Armature's Spec Lane/Fix Lane and the owner's git rules (no attribution, a person merges). -->
