---
description: Schema changes, migrations, constraints, indexes, backfills and tenant isolation, for any stack
paths:
  - "**/*.sql"
  - "**/migrations/**"
  - "**/Migrations/**"
  - "**/alembic/**"
  - "**/*DbContext*.cs"
  - "**/*Configuration.cs"
  - "**/data-model.md"
---
# Database changes

- Migrations go through the repo's tool (EF Core migrations, Alembic, plain SQL files). Never hand-edit a migration
  that has already been applied anywhere.
- Invariants live in the database too: NOT NULL, CHECK, UNIQUE and foreign keys, not only in code. Name things as the
  repo does (e.g. snake_case through the Npgsql conventions).
- Migrations are reversible where possible. A destructive change goes expand → migrate data → contract, across
  separate deployments; state any data-loss risk that remains.
- Index for the queries the feature runs, checked with `EXPLAIN (ANALYZE, BUFFERS)` on realistic synthetic volumes
  when performance is in the acceptance criteria. No speculative indexes.
- Multi-tenant data: every query path is filtered by tenant, and a test proves cross-tenant isolation.
- Backfills run in batches, idempotent and resumable.
- Tests run against a real PostgreSQL (Testcontainers or the repo's test database), never an in-memory substitute.
- Never run anything against a production or shared database.

## Data ownership

When a repo has more than one service or module that owns data:

- Every table has one owning service or module, and only the owner writes to its schema.
- Other services and modules read or change that data through the owner's API (HTTP or an in-process interface),
  never through its tables, its schema or a copy of them. Inside one .NET app this is one DbContext per module
  ([data access](../csharp/data-access.md)).
- A spec or plan that adds data names its owner, and why, in its data model. Moving data from one owner to another
  gets an ADR first.
- Each repo names its own owners in its rules (`.claude/rules/project/`) and in one line of its AGENTS.md, not here.
