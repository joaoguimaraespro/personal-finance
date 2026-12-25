# Implementation Plan: Linked bank accounts show the bank's balance

**Branch**: `feat/003-bank-balance-sync` | **Spec**: `spec.md`

## Summary

Integrations reads the balance during each account sync and hands it to Finance through the existing bank inbox
contract. Finance stores daily readings, overlays them on ledger balances in one place, and offers a balance
adjustment entry. The web app shows the reading's date, the difference and Adjust.

## Technical Context

.NET 10 modular monolith (Finance, Integrations, Investments, Ai), EF Core + PostgreSQL, Angular 22. Tests: xUnit
(`Finance.Tests`, `Integrations.Tests`, `Integration.Tests` with Testcontainers), Vitest.

## Design

### Reading the balance (FR-001, FR-008)

- `BankAccountSync.SyncAsync` calls `provider.GetBalancesAsync` after the movements, picks one with
  `BankBalancePicker.Pick(balances, currency)` (CLBD, ITBD, then the first in the account's currency; `null` when
  none), and calls a new `IBankInbox.RecordBalanceAsync(appAccountId, amount, currency, on, type)`. A provider
  exception there is logged and swallowed for the balance only; the sync result is unchanged.
- The demo provider returns a balance so the e2e stack and screenshots have one.

### Storing readings (FR-001)

- New entity `Finance.Domain/Accounts/BankBalanceReading.cs` (`AccountId`, `On`, `Amount`, `Currency`, `Type`,
  `ReadAtUtc`), unique on (`AccountId`, `On`); `RecordBalanceAsync` upserts. Migration `BankBalanceReadings`.

### One place for the shown balance (FR-002, FR-003, FR-004)

- `AccountBalances.ComputeAsync` gets the overlay: for each account with a reading on or before `asOf` (today when
  null), balance = reading + ledger movements dated after the reading, computed with the same signing rules. Every
  caller (accounts, net worth current and history, goals, the AI tools behind the MCP) then follows without changes.
  Loans with terms keep their amortisation rule; people are never linked.
- A new `AccountBalances.LedgerAsync` keeps the pure ledger sum for the difference.

### Difference and adjustment (FR-005, FR-006, FR-007)

- Account DTO gains `BankBalanceOn` (nullable) and `RecordsDifference` (nullable, non-zero only).
- New `TransactionType.BalanceAdjustment` (value 6, flow `Movement`). The amount stays positive like every entry;
  a new `RaisesBalance` column says the direction, and `AccountBalances` reads it. Reports, budgets, cash flow and
  spending exports list the types they count, so the new type stays out of them; a test per report proves it.
- `POST /api/accounts/{id}/adjust-to-bank` books the current difference (409 when it is zero or there is no reading).

### Web

- `accounts.ts`: under a linked account's balance, "Bank balance on {date}"; when there is a difference, the amount
  and an Adjust button with a confirm dialog; `adjustToBank` in `core/api.ts`.
- Transaction lists show the adjustment with its own label and no category.

### ADR

`docs/adr/0015-bank-balance-wins.md`: linked accounts show the bank's booked balance; records reconcile through
adjustments; why not auto-adjusting (it would fill reports' history with entries).

## Constitution Check

Read-only bank access unchanged (only an already allowed read endpoint). Money is `decimal`; the backend computes the
balance and the difference. Test-first. Synthetic data only.

## Risks

- `AccountBalances` is used widely: the overlay must not change accounts without readings (regression tests on the
  existing balance tests stay green untouched).
- 002 (one inbox) also edits `accounts.ts`; whichever merges second rebases.
