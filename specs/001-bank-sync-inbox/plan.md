# Implementation Plan: Bank sync with a review inbox

**Branch**: `feat/001-bank-sync-inbox` | **Date**: 2026-12-16 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `specs/001-bank-sync-inbox/spec.md`

## Summary

Read-only PSD2 sync of the owner's accounts at Revolut, Santander Totta, Millennium BCP and Caixa Geral de Depósitos
through Enable Banking (free personal mode). Booked movements land in a Finance **inbox** (`bank_movements`), never in
the ledger, each with a suggested type and category from learned merchant rules (and optionally the AI). The owner
confirms (one or all), changes, links to a hand-entered duplicate, or ignores. Confirming creates the transaction
through the existing transaction command path, so validation and audit are unchanged. Statement files from the same
banks feed the same inbox. A new ADR-0014 records the provider and the read-only guarantees. Research: [research.md](research.md);
entities: [data-model.md](data-model.md); API: [contracts/inbox-api.md](contracts/inbox-api.md).

## Technical Context

**Language/Version**: C# / .NET 10 (backend), TypeScript / Angular 22 (web)

**Primary Dependencies**: ASP.NET Core minimal APIs, EF Core + Npgsql, FluentValidation, Data Protection,
`System.Security.Cryptography` (RS256 JWT, no new package), spartan/ui (ADR-0007)

**Storage**: PostgreSQL; new tables in `integrations` (connections, bank accounts, provider settings, sync jobs) and
`finance` (bank movements, category rules, inbox settings); one migration per module

**Testing**: xUnit unit tests (`Finance.Tests`, `Integrations.Tests`), `Architecture.Tests`, Testcontainers
`Integration.Tests` (CI), Vitest for the web app; Enable Banking faked with a recorded-shape `HttpMessageHandler`
and a `DemoBankProvider` with fictitious data

**Target Platform**: server install (Docker) and desktop app (ADR-0010); syncs run in the existing job host

**Project Type**: web application (modular monolith + Angular SPA)

**Performance Goals**: a sync of 4 accounts × 1 month finishes in under 30 s; the inbox of 200 items loads in under
1 s

**Constraints**: ≤ 4 background reads per bank account per day; read-only allow-list; no personal data in the repo

**Scale/Scope**: one owner, ~4 connections, ~6 accounts, ~300 movements a month

## Constitution Check

| Principle | How this plan complies |
|---|---|
| I. Read-only brokers (and now banks) | AIS-only provider application; `AllowListHttpHandler` with 8 method+path pairs, every `/payments` path refused; architecture test forbids `Payment`/`Pay`/`InitiatePayment` names; ADR-0014 extends ADR-0005 to banks. |
| II. Money exact, backend calculates | `decimal` everywhere; duplicate matching and FX on confirm happen in the backend; the inbox UI only displays. |
| III. Test-first | Every task starts with a failing test; the allow-list and the "inbox never counts" rule (SC-004) get dedicated tests. |
| IV. Module boundaries | Integrations → Finance only through the `IBankInbox` abstraction (same direction as `IBrokerDeposits`); AI suggestion through `ICategorySuggester` implemented in Ai; one migration per module; no raw SQL. |
| V. No personal data | Demo bank provider and synthetic statement files only; masked IBANs (last 4); keys and sessions encrypted and excluded from exports. |
| Product constraints | Every UI string in `en.json` and `pt-PT.json`; bank guide in `docs/bank-integrations.md` kept in sync with the in-app guide. |

Result: **pass**, no waivers. Re-checked after design: pass.

## Project Structure

### Documentation (this feature)

```text
specs/001-bank-sync-inbox/
├── spec.md
├── intake.json
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/inbox-api.md
├── checklists/requirements.md
└── tasks.md
```

### Source Code (repository root)

```text
docs/adr/0014-read-only-bank-integrations.md        new ADR
docs/bank-integrations.md                           owner guide (link a bank, renew consent, statement files)
backend/src/SharedKernel/DataSource.cs              + Bank = 40, BankFile = 41
backend/src/SharedKernel/Notifications/             + InboxItems, BankAttention kinds
backend/src/Modules/Finance/
  Finance.Domain/Inbox/                             BankMovement, CategoryRule, MerchantKey, InboxSettings
  Finance.Application/Abstractions/IBankInbox.cs    what Integrations calls to add movements
  Finance.Application/Abstractions/ICategorySuggester.cs
  Finance.Application/Inbox/                        BankInbox (add + suggest + duplicate check), InboxCommands,
                                                    InboxEndpoints, RuleEndpoints, InboxNotificationSource
  Finance.Infrastructure/Persistence/               configurations + migration BankInbox
backend/src/Modules/Integrations/
  Integrations.Application/Banks/                   BankConnection, BankAccountLink, BankProviderSettings,
                                                    IBankProvider, BankSyncPipeline, BankSyncSchedule,
                                                    BankEndpoints, BankConnectionNotificationSource,
                                                    IBankStatementParser, StatementImport
  Integrations.Infrastructure/EnableBanking/        EnableBankingClient (JWT + allow-list), EnableBankingProvider
  Integrations.Infrastructure/Banks/Demo/           DemoBankProvider
  Integrations.Infrastructure/Banks/Statements/     Revolut, Santander, Millennium, Cgd parsers
  Integrations.Infrastructure/Persistence/          configurations + migration BankConnections
backend/src/Modules/Ai/Ai.Application/Suggestions/  AiCategorySuggester
backend/src/Modules/Exports/Exports.Application/    JsonArchive (+ movements, rules; no secrets)
backend/tests/                                      Finance.Tests/Inbox*, Integrations.Tests/Bank*,
                                                    Architecture.Tests, Integration.Tests/BankInbox*
web/src/app/features/inbox/                         inbox page, confirm dialog, rules page
web/src/app/features/connections/                   bank section, link wizard, statement upload
web/public/i18n/en.json, pt-PT.json
```

**Structure Decision**: existing modular monolith; connections and the provider in Integrations (like brokers),
the inbox and rules in Finance (they write the ledger), AI suggestion in Ai behind a Finance abstraction.

## Delivery slices

1. **Foundation**: ADR-0014 after verifying coverage and terms; data sources; read-only guard test.
2. **Inbox core (stories 1–3) with the demo provider**: movements, suggestions, duplicates, confirm/ignore/link,
   API, UI. Usable end to end before any real bank.
3. **Real banks (story 4)**: Enable Banking client, link wizard, sync job, consent reminders.
4. **AI suggestions** (opt-in) and **statement files (story 5)**.
5. **Archive, docs, e2e**.

## Risks

| Risk | Mitigation |
|---|---|
| A bank is not covered or restricted mode terms changed | T001 verifies before any provider code; statement files cover any gap |
| Consent renewal every 90–180 days is forgotten | 14-day reminder + "needs attention" state (FR-006) |
| Banks change descriptions between syncs | identity never depends on description when an entry reference exists (R5) |
| Inbox items leaking into figures | they are not transactions at all; an integration test asserts every report is unchanged after a sync (SC-004) |
| AI sees financial text | off by default; minimal payload (description, sign, category names); goes through the existing assistant consent |

## Complexity Tracking

None: no constitution violations to justify.
