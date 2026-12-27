# Feature Specification: Linked bank accounts show the bank's balance

**Feature Branch**: `feat/003-bank-balance-sync`

**Created**: 2026-12-25

**Status**: Draft

**Input**: Owner request: "To some accounts like Santander that I have, I want the balance synced, like I have for
trading." Decision taken by the owner on 2026-12-25: **the bank balance wins**. Intake record: `intake.json`
(id `003-bank-balance-sync`, accepted).

## Overview

Broker accounts already show what the broker reports. Bank accounts linked through bank sync (Revolut, Santander,
Millennium, CGD) still show only the sum of the movements the owner confirmed, so they drift from the real balance
whenever a movement is missed, waits in the inbox or the opening balance was wrong.

With this feature, every sync of a linked account also reads the bank's balance. The app shows that balance for the
account, everywhere a balance is shown (Accounts, net worth, goals, the assistant and the MCP tools). When the
owner's records do not add up to the bank's figure, the account shows the difference and one action books an
adjustment, so the records catch up without retyping anything.

UI evidence: required.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - A linked account shows the bank's balance (Priority: P1)

The owner links Santander and maps it to the app account "Conta à ordem". After the sync, the account shows the
balance the bank reports, with "Bank balance on 25 Dec" under it, whatever the confirmed movements add up to.

**Independent Test**: with the demo bank, link an account whose bank balance differs from its records; after the sync
the Accounts page and net worth show the bank's figure.

**Acceptance Scenarios**:

1. **Given** a mapped account and a sync that read a balance of 1 250,00 on 25 Dec, **When** the owner opens Accounts,
   **Then** the account shows 1 250,00 and "Bank balance on 25 Dec".
2. **Given** that reading, **When** the owner types an expense of 20,00 dated 26 Dec on the account, **Then** the
   account shows 1 230,00 (the bank balance plus movements dated after the reading), until the next sync reads a newer
   balance.
3. **Given** an account that is not linked, or linked but never read, **When** the owner opens Accounts, **Then** its
   balance is the sum of its movements, as today.
4. **Given** a linked account, **When** the owner opens net worth, **Then** the account counts at the bank's figure
   and the history uses each day's reading where one exists.
5. **Given** the bank refuses the balance request or returns none, **When** the sync runs, **Then** the movements are
   still synced and the account keeps its last reading.

### User Story 2 - See and fix a difference with the records (Priority: P1)

The owner's confirmed movements add up to 1 180,00, 40,00 waits in the inbox, and the bank says 1 250,00. The
account shows "Difference vs your records: +30,00" and an **Adjust** button. Adjust books a balance adjustment of
+30,00 dated the reading's date; the difference disappears.

**Acceptance Scenarios**:

1. **Given** records + waiting inbox items equal the bank balance, **When** the owner opens Accounts, **Then** no
   difference shows.
2. **Given** a difference of +30,00, **When** the owner presses Adjust and confirms, **Then** an entry "Balance
   adjustment" of +30,00 is booked on the reading's date and the difference shows zero.
3. **Given** a balance adjustment, **When** the owner opens the dashboard, budgets, reports or the spending and income
   totals, **Then** the adjustment is not counted in any of them; it shows in the account's history, labelled.
4. **Given** a balance adjustment, **When** the owner deletes it, **Then** the difference shows again.

### Edge Cases

- The bank reports several balance types: use the booked closing balance (`CLBD`), else interim booked (`ITBD`),
  else the first one in the account's currency; never an "expected" or "available" balance that counts pending card
  payments.
- A balance in another currency than the account's is ignored.
- Several syncs on one day keep only the last reading of that day.
- An account re-mapped to another app account: readings stay with the app account they were read for.
- A loan or credit card account mapped to a bank account: same rule, signs as the bank reports them (a card owing
  300,00 shows -300,00).
- Revoked or expired connection: the last reading stays and its date makes its age visible.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Each sync of a mapped bank account MUST read the bank's balance and store at most one reading per app
  account per day (the latest wins), without failing the movement sync when the read fails.
- **FR-002**: The balance of an account with a reading MUST be: latest reading + confirmed movements dated after the
  reading's date. Accounts without a reading keep today's rule.
- **FR-003**: FR-002 MUST apply wherever a current balance is shown: Accounts, net worth, goals, the AI tools and the
  MCP tools.
- **FR-004**: Net worth history MUST use, for each past day, the latest reading on or before that day plus movements
  after it, and today's rule for days before the first reading.
- **FR-005**: The account MUST show the reading's date and, when non-zero, the difference = reading − (records on the
  reading's date + inbox items still waiting with a booking date on or before it). A waiting item that a hand-typed
  record not yet linked to it already accounts for (same match as the inbox's duplicate check: account, amount,
  direction, within 3 days, dated on or before the reading) is not counted again.
- **FR-006**: Adjust MUST book a balance adjustment of the difference on the reading's date, after a confirmation.
- **FR-007**: Balance adjustments MUST count in the account's balance and nowhere else: not in income, expenses,
  budgets, reports, cash flow, savings rate or exports of spending.
- **FR-008**: The balance type chosen MUST follow the order in Edge Cases.
- **FR-009**: Every new string MUST exist in English and Portuguese.

### Key Entities

- **Bank balance reading**: app account, date, amount, currency, the bank's balance type, when it was read.
- **Balance adjustment**: a ledger entry on one account, raising or lowering its balance, outside every report.

## Success Criteria *(mandatory)*

- **SC-001**: After a sync, a linked account's balance equals the bank's booked balance to the cent.
- **SC-002**: One Adjust brings the difference to zero.
- **SC-003**: Zero balance adjustments counted in any income, expense, budget or report figure.

## Assumptions

- Builds on bank sync (feature 001) and its read-only access (ADR-0014): reading balances is already allowed by the
  provider client's allow-list (`/accounts/{id}/balances`); nothing new is requested from the bank.
- Statement imports (files) carry no balance in this feature.
- The decision to let the bank's balance win is recorded in a new ADR.
