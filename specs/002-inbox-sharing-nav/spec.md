# Feature Specification: One inbox, one-off sharing, Connections next to Accounts

**Feature Branch**: `feat/002-inbox-sharing-nav`

**Created**: 2026-12-25

**Status**: Draft

**Input**: Owner review of the UI: "Some things should be close to the Accounts tab. Sharing should be better,
because sometimes I don't want to add the person to Sharing for good, it can be temporary. And 'Waiting for
confirmation' could go in the same inbox as the bank movements." Decisions taken by the owner on 2026-12-25:
Connections moves next to Accounts; a temporary person is a one-off name typed while sharing; one unified inbox
replaces the separate pending boxes. Intake record: `intake.json` (id `002-inbox-sharing-nav`, accepted).

## Overview

Three changes that make the app quieter to use:

1. **Connections sits next to Accounts.** Linking a bank or broker creates and maps accounts, so the page belongs
   in "Wealth" right after Accounts, not in "Setup".
2. **One-off people in Sharing.** While sharing an expense the owner can type a new name. That person exists only
   while money is owed: once the balance is settled they are archived by themselves. "Keep" makes them permanent.
3. **One inbox.** Everything that waits for the owner's decision lives in the Inbox: bank movements (already
   there), recurring entries to confirm, estimated interest to confirm and loan instalments due. One badge counts them
   all. The Recurring
   page, the Accounts page and the dashboard stop showing their own pending lists; the dashboard shows a short card
   that leads to the Inbox.

UI evidence: required.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Everything to confirm in one place (Priority: P1)

The owner opens the Inbox and sees, in one list of sections, the bank movements to review, the recurring entries
due, the interest months to confirm and the loan instalments due, each with the same actions it has today.

**Why this priority**: today the same kind of chore is spread over three pages and the dashboard; the owner misses
items and the sidebar badge only counts bank movements.

**Independent Test**: with a due recurring entry, a closed interest month and two new bank movements, the badge
shows 4; the Inbox shows the three sections; confirming the recurring entry records the transaction and the badge
drops to 3; the Recurring and Accounts pages show no pending box.

**Acceptance Scenarios**:

1. **Given** a recurring entry is due, **When** the owner opens the Inbox, **Then** it is listed under "Recurring to
   confirm" with Confirm (amount editable for variable bills) and Skip.
2. **Given** a month of estimated interest has closed, **When** the owner opens the Inbox, **Then** it is listed
   under "Interest to confirm" with Confirm and a field for the real amount.
3. **Given** a loan instalment is due, **When** the owner opens the Inbox, **Then** it is listed under "Loan
   instalments" with Book and Skip, as in the notification bell today.
4. **Given** items of all four kinds wait, **When** the sidebar renders, **Then** the Inbox badge equals their sum.
5. **Given** nothing waits in a section, **When** the Inbox renders, **Then** that section is not shown; with
   nothing at all, the existing empty state is shown.
6. **Given** items wait, **When** the owner opens the dashboard, **Then** a card shows how many and links to the
   Inbox, and the dashboard no longer lists the recurring entries itself.

---

### User Story 2 - Share an expense with someone just this once (Priority: P1)

While recording an expense the owner turns on "Share with people", types a name that is not in the list, and saves.
The person appears in Sharing with what they owe. When they pay it back, they disappear from Sharing.

**Why this priority**: today sharing one dinner means creating a person first, and that person stays forever.

**Independent Test**: share an expense with a typed name "Pessoa Exemplo"; Sharing shows them owing their part;
record "Received" for that amount; they are no longer listed (they appear under archived people); a permanent person
with a zero balance is still listed.

**Acceptance Scenarios**:

1. **Given** the share picker is open, **When** the owner types a name that matches no person and adds it, **Then**
   it becomes a chip like any person and the expense saves with their part, in one step.
2. **Given** a temporary person's balance returns to zero (paid back, settled outside the app, or the expense is
   deleted), **When** the change is saved, **Then** the person is archived.
3. **Given** an archived temporary person, **When** a later change makes their balance non-zero (an edit, a restored
   expense), **Then** they are restored.
4. **Given** a temporary person, **When** the owner chooses "Keep" on their card, **Then** they become permanent and
   are never archived automatically.
5. **Given** the person list in Sharing, **When** it renders, **Then** temporary people carry a "One-off" badge.

---

### User Story 3 - Connections next to Accounts (Priority: P2)

The owner finds Connections right after Accounts in the "Wealth" group of the sidebar.

**Independent Test**: the sidebar's Wealth group reads Accounts, Connections, Portfolio, Loans, Net worth; Setup
reads Categories, Settings; the active highlight still works on `/connections` and its callback page.

### Edge Cases

- A typed name equal to an existing person's name (case and accents ignored) selects that person instead of creating
  a new one.
- A typed name equal to an archived person's name restores and selects that person.
- Temporary people are not offered for recurring entries' shares (a recurring share implies a lasting relationship).
- An expense saved with a new name that then fails validation creates no person.
- The phone's bottom tab bar is unchanged; the "More" sheet follows the sidebar order.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The sidebar MUST list Connections in the Wealth group directly after Accounts, and no longer in Setup.
- **FR-002**: A share line MUST accept either an existing person or a new name; a new name creates a temporary person
  in the same database transaction as the expense.
- **FR-003**: A temporary person MUST be archived when their balance becomes zero after any transaction change, and
  restored when it becomes non-zero again.
- **FR-004**: The owner MUST be able to make a temporary person permanent ("Keep"); permanent people are never
  archived automatically.
- **FR-005**: The Sharing page MUST mark temporary people as one-off.
- **FR-006**: Temporary people MUST NOT be offered as recurring share participants.
- **FR-007**: The Inbox MUST show recurring entries due, interest months to confirm and loan instalments due as
  sections next to bank movements, with the same actions and results as today.
- **FR-008**: The Inbox badge MUST count bank movements, recurring entries due, interest months to confirm and loan
  instalments due.
- **FR-009**: The Recurring page and the Accounts page MUST NOT show their own pending boxes.
- **FR-010**: The dashboard MUST replace its recurring list with a card showing the number of items waiting and a
  link to the Inbox.
- **FR-011**: Every new string MUST exist in English and Portuguese.

### Key Entities

- **Person** (an account of kind Person): gains `IsTemporary`. Temporary people are created from a share line and
  archived automatically when settled.

## Success Criteria *(mandatory)*

- **SC-001**: Every item waiting for the owner is reachable from one page, and the badge matches the number due today or before (recurring proposals not yet due are listed under "Coming up" and not counted).
- **SC-002**: Sharing an expense with someone new takes one form, with no visit to Sharing first.
- **SC-003**: A one-off person who has paid back is no longer in the Sharing list.

## Assumptions

- Broker movements to classify stay in the notification bell as today (the owner chose to move loans only).
- Loan instalments due come from the existing `LoanInstalmentDue` notifications and book/skip endpoints.
- The Inbox's existing tabs (To review, Ignored, Linked automatically) keep applying to bank movements only.
