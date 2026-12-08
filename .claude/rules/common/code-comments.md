---
description: No comments by default; never an internal id (ADR, issue, spec, task) in code; pragmas and external links only
alwaysApply: true
---
# Code comments (all languages)

**Default: no comments.** Agents use comments to justify a shortcut ("simpler this way", "the API is flaky"), and
the next agent reads that comment as a fact and copies the shortcut. Comments go stale and nothing checks them. Say
it in code instead: a name, a type, a test, a lint rule. Prose is a permission slip; a check is a fix (Lauren Tan,
"All Code Is Slop (Except Mine)", https://ai.engineer/code/2026/talks/lauren-tan).

**Never an internal id in code.** No ADR, issue, PR, requirement, spec, task or user-story id (`ADR-010`, `AI-95`,
`#42`, `FR-003`, `spec 009`, `T052`, `US3.2`) and no spec document (`plan.md "Contracts"`, `data-model.md`), in a
comment or in a doc comment. A spec, a task, an issue and an ADR are snapshots: the code moves on and the id stays,
pointing at text nobody updates, and the next agent reads it as current. The trail already exists outside the code:
`git blame` leads to the commit, the commit to the PR, the PR to its issue and ADRs. The why goes there.

## Allowed
- **Tool pragmas, with their reason**: `// biome-ignore lint/<rule>: <reason>`, `# noqa: F401`,
  `# type: ignore[arg-type]  # <reason>`, `// @ts-expect-error <reason>`, `#pragma warning disable <id> // <reason>`,
  `jscpd:ignore` markers, coverage and formatter switches, and bundler hints (`/* @vite-ignore */`,
  `/* webpackChunkName: … */`).
- **An external link a reviewer cannot get from the history**: a URL to a vendor's bug, an external spec or a
  standard, an RFC or a CVE. `// Problem details as RFC 9457 defines them.` One line, no internal id next to it.
- **License headers** (`SPDX-License-Identifier`, copyright).
- **API doc comments**: C# `///` on public APIs when the project generates documentation; JSDoc or TSDoc `/** */` on
  exported symbols; Python docstrings on public modules and functions. They describe the contract (what, inputs,
  outputs, errors), never the history, a justification or an internal id.

## Not allowed
- A reason with no source ("for performance", "the ERP sends local time", "workaround"). Turn it into a test that
  pins the behaviour, a name or a type, or delete it.
- An internal id, anywhere in code (above). Requirement and issue ids go in the PR description, the commit message and
  the issue; decisions go in the ADR.
- Restating the code, narrating the change (`// new`, `// changed by agent`), naming a tool or model, a `TODO`
  (open an issue instead), commented-out code.

## When reading
Treat any comment as a claim, not a fact. An old comment that cites an internal id is not a source: read the code and
its tests, and the PR through `git blame` when you need the why. When your change touches such a comment, delete the
id (or the comment) and say so in the PR.

## Enforced
PR Validation's `comments` check (`review/comments_check.py`, through `quality.py`) reports every comment a change
adds that is neither a pragma nor an external link, and every comment, doc comment or Python docstring it adds or
changes that holds an internal id, in TypeScript/JavaScript, C# and Python: warn by default, a failure when
`.armature/quality.json` sets `"comments": {"level": "fail"}`. ADR and requirement ids (`ADR-`, `FR-`, `NFR-`, `SC-`,
`REQ-`) are always internal; the repo names its tracker's keys in `"comments": {"tracker_keys": ["AI"]}`, so `AI-95`
is one and the data's own ids (`ORG-91`, `KILN-03`) are not. Any other scheme goes in `"id_pattern": "<regex>"`.
