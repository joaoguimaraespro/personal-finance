---
description: "Tasks for 003-bank-balance-sync"
---

# Tasks: Linked bank accounts show the bank's balance

**Input**: `specs/003-bank-balance-sync/` (spec, plan)

**Rules**: every task is test-first (constitution III) and done only when the gate in `.agent-loop.env` passes.
Synthetic names and amounts only. Every new string in `web/public/i18n/en.json` and `web/public/i18n/pt-PT.json`.

## Phase 1: Readings (US1)

- [ ] T001 [@dotnet] [US1] Add the ADR `docs/adr/0015-bank-balance-wins.md`, the entity `backend/src/Modules/Finance/Finance.Domain/Accounts/BankBalanceReading.cs`, its mapping and the `BankBalanceReadings` migration in `backend/src/Modules/Finance/Finance.Infrastructure/Persistence/FinanceDbContext.cs`, and `RecordBalanceAsync` on `backend/src/Modules/Finance/Finance.Application/Abstractions/IBankInbox.cs` implemented in `backend/src/Modules/Finance/Finance.Application/Inbox/BankInbox.cs`, with tests in `backend/tests/Finance.Tests/Inbox/BankBalanceReadingTests.cs`. Acceptance: one reading per account per day, the latest wins; a reading in another currency than the account's is refused; the migration applies on a seeded database (FR-001).
- [ ] T002 [@dotnet] [US1] Read and record the balance in `backend/src/Modules/Integrations/Integrations.Application/Banks/BankAccountSync.cs` with a new `backend/src/Modules/Integrations/Integrations.Application/Banks/BankBalancePicker.cs`, and give the demo bank a balance in `backend/src/Modules/Integrations/Integrations.Infrastructure/Banks/Demo/DemoBankProvider.cs`, with tests in `backend/tests/Integrations.Tests/BankBalancePickerTests.cs` and `backend/tests/Integrations.Tests/BankSyncPipelineTests.cs`. Acceptance: CLBD before ITBD before the first in the account's currency, never expected or available types; a provider failure on balances leaves the movement sync result unchanged; an unmapped account reads nothing (FR-001, FR-008).

## Phase 2: Shown balance (US1)

- [ ] T003 [@dotnet] [US1] Overlay readings in `backend/src/Modules/Finance/Finance.Application/Accounts/AccountBalances.cs` (latest reading on or before the day + movements after it; keep a `LedgerAsync` with the pure sum), with tests in `backend/tests/Finance.Tests/Accounts/AccountBalancesReadingTests.cs`. Acceptance: no reading keeps today's figure; a reading of 1250 plus a later expense of 20 gives 1230; a past day before the first reading uses the ledger; loans with terms keep their schedule (FR-002, FR-004).
- [ ] T004 [@dotnet] [US1] Prove every balance surface follows the overlay: net worth current and history in `backend/src/Modules/Investments/Investments.Application/NetWorth/NetWorthService.cs`, goals in `backend/src/Modules/Finance/Finance.Application/Goals/GoalEndpoints.cs` and the account balances tool in `backend/src/Modules/Ai/Ai.Application/Tools/FinanceTools.cs`, with tests in `backend/tests/Integration.Tests/BankBalanceSurfacesTests.cs`. Acceptance: with a reading on a linked account, net worth, its history for that day, the goal's progress and the AI tool all use the bank figure (FR-003, FR-004).

## Phase 3: Difference and adjustment (US2)

- [ ] T005 [@dotnet] [US2] Add `TransactionType.BalanceAdjustment` with `RaisesBalance` in `backend/src/Modules/Finance/Finance.Domain/Transactions/Transaction.cs` (migration `BalanceAdjustments`), count it in `backend/src/Modules/Finance/Finance.Application/Accounts/AccountBalances.cs` only, with tests in `backend/tests/Finance.Tests/Transactions/BalanceAdjustmentTests.cs` and `backend/tests/Integration.Tests/BalanceAdjustmentReportsTests.cs`. Acceptance: +30 raises and -30 lowers the balance; the dashboard totals, budgets, reports, cash flow and the spending export do not change when an adjustment is added (FR-007).
- [ ] T006 [@dotnet] [US2] Add `BankBalanceOn` and `RecordsDifference` to the account DTO and `POST /api/accounts/{id}/adjust-to-bank` in `backend/src/Modules/Finance/Finance.Application/Accounts/AccountEndpoints.cs`, with tests in `backend/tests/Integration.Tests/AdjustToBankEndpointTests.cs`. Acceptance: the difference counts waiting inbox items booked on or before the reading's date; adjust books the difference on the reading's date and the next read shows zero; 409 with no reading or no difference; 404 for another account id (FR-005, FR-006).
- [ ] T007 [@angular] [UI] [US2] Show "Bank balance on {date}", the difference and an Adjust button with a confirmation in `web/src/app/features/accounts/accounts.ts`, add `adjustToBank` to `web/src/app/core/api.ts`, label balance adjustments in `web/src/app/features/transactions/transactions.ts`, with tests in `web/src/app/features/accounts/accounts.spec.ts`. Acceptance: the date shows only for accounts with a reading; the difference and Adjust show only when non-zero; after Adjust the list reloads and the difference is gone (FR-005, FR-006, FR-009).
- [ ] T008 [UI] Screenshots at 1440 and 390 px, light and dark, of Accounts with a linked account showing its bank balance and a difference, the confirm dialog, the account after Adjust and the transaction list with the adjustment, taken with Playwright against the demo stack and saved outside the repo. Acceptance: every scenario of US1 and US2 that has a screen is captured and checked.
