---
description: "Tasks for 002-inbox-sharing-nav"
---

# Tasks: One inbox, one-off sharing, Connections next to Accounts

**Input**: `specs/002-inbox-sharing-nav/` (spec, plan)

**Rules**: every task is test-first (constitution III) and done only when the gate in `.agent-loop.env` passes.
Synthetic names only. Every new string in `web/public/i18n/en.json` and `web/public/i18n/pt-PT.json`.

## Phase 1: Connections next to Accounts (US3)

- [ ] T001 [@angular] [UI] [US3] Move Connections from the Setup group to the Wealth group, right after Accounts, in `web/src/app/shell/shell.ts`, with a test in `web/src/app/shell/shell.spec.ts`. Acceptance: Wealth reads Accounts, Connections, Portfolio, Loans, Net worth; Setup reads Categories, Settings; `/connections/bank-callback` still highlights Connections (FR-001).

## Phase 2: One-off people (US2)

- [ ] T002 [@dotnet] [US2] Add `IsTemporary`, `Account.CreateTemporaryPerson` and `Keep()` to `backend/src/Modules/Finance/Finance.Domain/Accounts/Account.cs`, its EF mapping and the `TemporaryPeople` migration in `backend/src/Modules/Finance/Finance.Infrastructure/Persistence/FinanceDbContext.cs`, with tests in `backend/tests/Finance.Tests/Accounts/TemporaryPersonTests.cs`. Acceptance: only a Person can be temporary; `Keep()` clears the flag; the migration applies on a seeded database with existing people left permanent (FR-004).
- [ ] T003 [@dotnet] [US2] Accept `NewPersonName` on share lines in `backend/src/Modules/Finance/Finance.Application/Transactions/TransactionShares.cs` (validator: exactly one of `PersonId` and `NewPersonName`; reuse a person with the same normalised name, restoring an archived one; otherwise create a temporary person in the same transaction), with tests in `backend/tests/Finance.Tests/Sharing/NewPersonShareTests.cs`. Acceptance: one save creates the expense, the share and the person; "  pessoa exemplo " reuses "Pessoa Exemplo"; a failing expense leaves no person (FR-002).
- [ ] T004 [@dotnet] [US2] Add `backend/src/Modules/Finance/Finance.Application/Sharing/TemporaryPeople.cs` and call it from `CreateAsync`, `UpdateAsync` and `DeleteAsync` in `backend/src/Modules/Finance/Finance.Application/Transactions/TransactionCommands.cs`, with tests in `backend/tests/Finance.Tests/Sharing/TemporaryPeopleTests.cs`. Acceptance: settling (with or without an account) archives a temporary person at zero; deleting the only shared expense archives them; editing it back restores them; a permanent person at zero stays active (FR-003).
- [ ] T005 [@dotnet] [US2] Add `POST /api/sharing/{personId}/keep` and `IsTemporary` on `PersonDto` and the accounts list in `backend/src/Modules/Finance/Finance.Application/Sharing/SharingEndpoints.cs` and `backend/src/Modules/Finance/Finance.Application/Accounts/AccountEndpoints.cs`, with an endpoint test in `backend/tests/Integration.Tests/TemporaryPeopleEndpointTests.cs`. Acceptance: keep returns 204 and the person is permanent; 404 for a non-person; the overview lists temporary people with the flag (FR-004, FR-005).
- [ ] T006 [@angular] [UI] [US2] Let the share picker add a typed name in `web/src/app/features/transactions/quick-add.ts` and `web/src/app/shared/share-lines.ts`, show the "One-off" badge and a "Keep" action on the person card in `web/src/app/features/sharing/sharing.ts`, keep temporary people out of the recurring share picker in `web/src/app/features/recurring/recurring.ts`, add `keepPerson` to `web/src/app/core/api.ts`, with tests in `web/src/app/shared/share-lines.spec.ts` and `web/src/app/features/sharing/sharing.spec.ts`. Acceptance: a typed name becomes a chip and is sent as `newPersonName`; a name matching an existing person selects that person; Keep calls the endpoint and the badge goes away (FR-002, FR-005, FR-006, FR-011).

## Phase 3: One inbox (US1)

- [ ] T007 [@angular] [UI] [US1] Add the recurring and interest sections to the Inbox: new `web/src/app/features/inbox/inbox-recurring.ts` (from the Recurring page's pending box) and `web/src/app/features/inbox/inbox-interest.ts` (moved from `web/src/app/features/accounts/interest-pending.ts`), shown in the To review tab of `web/src/app/features/inbox/inbox.ts`, and count them in `inboxCount()` in `web/src/app/core/notifications.ts`, with tests in `web/src/app/features/inbox/inbox.spec.ts` and `web/src/app/core/notifications.spec.ts`. Acceptance: each section lists its items with today's actions and hides when empty; the empty state shows only when all are empty; the badge sums the three kinds (FR-007, FR-008, FR-011).
- [ ] T008 [@angular] [UI] [US1] Remove the pending box from `web/src/app/features/recurring/recurring.ts` and `<app-interest-pending />` from `web/src/app/features/accounts/accounts.ts`, and replace the dashboard's recurring list with a "waiting for you" card linking to `/inbox` in `web/src/app/features/dashboard/dashboard.ts`, with tests in `web/src/app/features/dashboard/dashboard.spec.ts`. Acceptance: the Recurring and Accounts pages show no pending box; the dashboard card shows the count and links to the Inbox, and is absent when nothing waits (FR-009, FR-010, FR-011).
- [ ] T009 [UI] Screenshots at 1440 and 390 px, light and dark, of the sidebar, the Inbox with all three sections, the share picker with a typed name and the Sharing page with a one-off person, taken with Playwright against the demo stack and saved outside the repo. Acceptance: every screen in the spec's stories is captured and checked against its acceptance scenarios.
