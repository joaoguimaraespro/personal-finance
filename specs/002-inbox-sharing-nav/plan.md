# Implementation Plan: One inbox, one-off sharing, Connections next to Accounts

**Branch**: `feat/002-inbox-sharing-nav` | **Date**: 2026-12-25 | **Spec**: [spec.md](spec.md)

## Summary

A sidebar reorder, one new account flag with an automatic archive rule, and a front-end regrouping of three existing
"to confirm" lists into the Inbox. No new endpoints for the inbox: it reads `/api/expected` and
`/api/interest/pending`, which already exist, and reuses their confirm/skip calls.

## Technical Context

- C# / .NET 10 (Finance module), Angular 22 web app, PostgreSQL; one Finance migration.
- Tests: `Finance.Tests` (domain and commands), `Integration.Tests` (endpoint + migration, CI), Vitest (web).

## Design

### Connections in the sidebar (FR-001)
`web/src/app/shell/shell.ts` `nav()`: move the Connections item from `nav.setup` to `nav.wealth`, after Accounts.

### Temporary people (FR-002 to FR-006)
- **Domain**: `Account` gets `IsTemporary` (only meaningful for `AccountKind.Person`), set by a factory
  `Account.CreateTemporaryPerson(name, currency)`, cleared by `Keep()`. Migration `TemporaryPeople` adds
  `is_temporary boolean not null default false` to `finance.accounts`.
- **Create in one transaction**: `ShareRequest` becomes `(Guid? PersonId, decimal Amount, string? NewPersonName)`;
  exactly one of the two is required (validator). `TransactionShares` resolves a new name: an existing person with
  the same normalised name (trim, case- and accent-insensitive) is reused (restored if archived); otherwise a
  temporary person is created. All inside the transaction create.
- **Archive rule**: `TemporaryPeople.SyncAsync(db, personIds, now, ct)` in `Finance.Application/Sharing/`, called at
  the end of `TransactionCommands.CreateAsync`, `UpdateAsync` and `DeleteAsync` (and restore) with the people the
  change touched (share lines, transfer sides). For each temporary person: balance zero and no open shares → archive;
  non-zero and archived → restore. Balances come from the existing `AccountBalances.ComputeAsync`.
- **Keep**: `POST /api/sharing/{personId}/keep` → 204; 404 for a non-person. AI write tools are unchanged.
- **DTOs**: `PersonDto` and the accounts list expose `isTemporary`; the recurring share picker filters them out.

### One inbox (FR-007 to FR-010)
- `web/src/app/features/inbox/inbox.ts`: in the "To review" tab, above the bank movements, two section components:
  `inbox-recurring.ts` (moved from the Recurring page's pending box: list `/api/expected`, confirm with optional
  amount, skip) and the existing `accounts/interest-pending.ts` moved to `inbox/inbox-interest.ts`. Sections hide
  when empty; the page's empty state shows only when all three are empty.
- Badge: `inboxCount()` in `web/src/app/core/notifications.ts` sums the `InboxItems` count and the number of
  `RecurringDue` and `InterestToReconcile` items.
- Loan instalments: `inbox-loans.ts` lists the `LoanInstalmentDue` notification items and books or skips them
  with the existing loan endpoints; `inboxCount()` counts them too.
- Remove the pending box from `recurring/recurring.ts` and `<app-interest-pending />` from `accounts/accounts.ts`.
- Dashboard (`dashboard/dashboard.ts`): replace the recurring list with a card "N waiting for you" linking to
  `/inbox`; the goals half of that row is unchanged.

## Constitution Check

- Read-only brokers: untouched. Money stays `decimal`, balances computed in the backend (the archive rule runs
  there). Test-first per task. Synthetic names only ("Pessoa Exemplo"). No ADR: no architecture, security or data
  decision beyond one column on an existing table.

## Risks

- The archive rule runs on every transaction change: it only loads the touched people, so the cost is one balance
  query for at most the people of that transaction.
- The e2e `bank-inbox.spec.ts` counts inbox items by `li[data-item]`; the new sections use other selectors so it
  keeps counting bank movements only.
