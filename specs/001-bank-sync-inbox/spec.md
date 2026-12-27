# Feature Specification: Bank sync with a review inbox

**Feature Branch**: `feat/001-bank-sync-inbox`

**Created**: 2026-12-16

**Status**: Draft

**Input**: User description: "I forget to register expenses and it takes a lot of time. Connect the app to my bank
accounts (Revolut, Santander Totta, Millennium BCP, Caixa Geral de Depósitos) and put into an inbox only the
expenses I have not confirmed yet, each with a suggested category." Intake record: `intake.json` (id
`bank-sync-inbox`, accepted).

## Overview

The owner links their everyday bank accounts once. The app reads new bank movements a few times a day and puts
each one in an **inbox** with a suggested category. Nothing reaches the ledger, budgets or reports until the owner
confirms it. Confirming is one click per item (or one for all), changing the category teaches the app for next
time, and a movement the owner already typed by hand is flagged so it is not counted twice. When the bank link
cannot be used, a bank statement file feeds the same inbox.

Bank access is **read-only by construction**, the same promise the broker integrations make
([ADR-0005](../../docs/adr/0005-read-only-broker-integrations.md)): the app can read balances and movements and
nothing else. A new ADR records the bank provider decision.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Review synced bank movements in an inbox (Priority: P1)

The owner links a bank account. From then on, new movements on that account appear in an inbox, each with a
suggested category. The owner confirms them, changes a category, or ignores an item. Only confirmed items become
ledger transactions.

**Why this priority**: This is the whole point of the feature: expenses get registered without typing them, and the
owner keeps control of what enters the ledger.

**Independent Test**: With the demo bank provider (fictitious data), link an account, run a sync, and check that the
movements appear in the inbox and not in the ledger; confirm one and check that exactly one ledger transaction
exists with the chosen category, account, date and amount.

**Acceptance Scenarios**:

1. **Given** a linked bank account with three new movements, **When** a sync runs, **Then** the inbox shows three
   items (date, description, amount, account, suggested category) and the ledger, budgets and reports are unchanged.
2. **Given** an inbox item with a suggested category, **When** the owner confirms it, **Then** one ledger transaction
   is created with that category, the item's account, date and amount, provenance "bank", and the item leaves the
   inbox.
3. **Given** an inbox item, **When** the owner picks another category and confirms, **Then** the transaction gets the
   chosen category.
4. **Given** an inbox item, **When** the owner ignores it, **Then** it leaves the inbox, never reaches the ledger, and
   does not come back on the next sync.
5. **Given** several inbox items with suggestions, **When** the owner chooses "confirm all", **Then** every item that
   has a category becomes a ledger transaction and items without a category stay in the inbox.
6. **Given** a movement already in the inbox, confirmed or ignored, **When** the bank returns it again on a later
   sync, **Then** no second inbox item and no second transaction are created.
7. **Given** an incoming bank movement (salary, refund), **When** it is synced, **Then** it is an income item with an
   income category suggestion; a movement between two of the owner's own linked accounts is suggested as a transfer.

---

### User Story 2 - Category suggestions that learn (Priority: P1)

Each inbox item arrives with a suggested category. Suggestions come first from what the owner did before: when they
confirm a movement from a merchant with a category, the next movement from that merchant gets the same suggestion.

**Why this priority**: Without good suggestions the inbox is just typing in a different place; with them, most items
are one click.

**Independent Test**: Confirm an item from merchant "SUPERMERCADO EXEMPLO" as Groceries; sync a new movement from
the same merchant and check that Groceries is suggested and marked as learned.

**Acceptance Scenarios**:

1. **Given** the owner confirmed a movement from a merchant with category X, **When** a new movement from the same
   merchant arrives, **Then** X is suggested and the item shows why ("you filed this merchant as X").
2. **Given** a learned rule for a merchant, **When** the owner confirms a new item from that merchant with a different
   category Y, **Then** the rule now suggests Y.
3. **Given** no rule matches, **When** the owner has turned on AI suggestions, **Then** the AI suggests a category
   from the owner's own categories and the item shows it came from the AI.
4. **Given** no rule matches and AI suggestions are off (the default), **When** the item arrives, **Then** it has no
   suggestion and "confirm all" leaves it in the inbox.
5. **Given** the owner opens the list of learned rules, **When** they delete or edit one, **Then** later items use the
   changed rules, and an edit also changes the suggestion of the merchant's items still waiting.

---

### User Story 3 - Movements already entered by hand stay out of the inbox (Priority: P1)

The owner sometimes types an expense right away. When the same movement later arrives from the bank, the app links
it to that transaction by itself, so the inbox only holds what is not registered yet. When more than one typed
transaction could be the match, the inbox asks which one.

**Why this priority**: Double counting would make budgets and reports wrong, which is worse than not syncing at all.

**Independent Test**: Enter a manual expense of 12.50 on an account; sync a bank movement of 12.50 on the same
account two days later; check that it does not appear in the inbox, is listed under "linked automatically", and that
no new transaction exists.

**Acceptance Scenarios**:

1. **Given** exactly one manual transaction on account A for amount M within 3 days of a bank movement on A for M,
   **When** the movement arrives, **Then** it is linked to that transaction automatically, never enters the inbox,
   and appears in a "linked automatically" list.
2. **Given** an automatic link, **When** the owner undoes it, **Then** the movement goes to the inbox as a new item and
   the transaction is no longer linked to it.
3. **Given** two or more manual transactions that could match, **When** the movement arrives, **Then** it enters the
   inbox flagged "likely already registered", showing the candidates; choosing one links it and creates nothing.
4. **Given** a flagged item, **When** the owner decides it is a different expense and confirms it, **Then** a new
   transaction is created.
5. **Given** a flagged item, **When** "confirm all" runs, **Then** flagged items stay in the inbox.
6. **Given** a newly linked account whose earlier months were partly typed by hand, **When** the first sync reads
   those months, **Then** the typed ones are linked automatically and only the missing ones reach the inbox.

---

### User Story 4 - Link and keep bank connections healthy (Priority: P2)

The owner links each of their four banks by signing in at the bank (through the provider's consent page), chooses
which accounts to share and maps each one to an account in the app. The app reminds them before the consent expires
and shows when a connection needs attention.

**Why this priority**: Needed to get real data in, but story 1 can be built and tested with the demo provider first.

**Independent Test**: Start a link with the demo provider, complete the consent, map the account, and check that the
connection shows the consent expiry date; move the clock to 14 days before expiry and check that a reminder appears.

**Acceptance Scenarios**:

1. **Given** the provider credentials are configured, **When** the owner starts "link a bank" and picks Revolut,
   Santander Totta, Millennium BCP or Caixa Geral de Depósitos, **Then** they are sent to the bank's consent page and,
   on return, see the shared accounts to map to app accounts.
2. **Given** the shared accounts, **When** the owner maps one, **Then** they can pick an account that already exists
   in the app (its history and balance are kept) or create a new app account prefilled from the bank account (bank
   name, currency, type).
3. **Given** a linked account, **When** the owner sets the start date at linking, **Then** the first sync reads
   movements from that date (default: 90 days back, or the oldest date the bank allows if that is later), so expenses
   that were never registered are caught up.
4. **Given** the owner finishes linking and maps an account, **When** they save the mapping, **Then** the first sync
   starts immediately and its movements appear in the inbox without waiting for the schedule.
5. **Given** a consent that expires in 14 days or less, **When** the owner opens the app, **Then** a notification asks
   them to renew it; after it expires, the connection is marked "needs attention" and syncs stop until renewed.
6. **Given** the bank refuses a sync, **When** the error is stored, **Then** the connection shows a message without
   credentials or raw bank data and the next attempt backs off.
7. **Given** a linked connection, **When** the owner removes it, **Then** syncing stops, stored tokens are deleted,
   and confirmed transactions stay in the ledger.

---

### User Story 5 - Statement file import into the same inbox (Priority: P3)

When a bank link is not available (consent lapsed, bank API down, or the owner prefers not to link), the owner
uploads a statement file exported from the bank's website or app, and its movements go into the same inbox with the
same suggestions and duplicate checks.

**Why this priority**: A fallback; the inbox and suggestions already deliver value with the bank link.

**Independent Test**: Upload a synthetic statement file in each supported bank's format (Revolut first) and check that the
movements appear in the inbox; upload the same file again and check that nothing new appears.

**Acceptance Scenarios**:

1. **Given** a statement file from a supported bank (Revolut in this feature), **When** the owner uploads it and picks the app account,
   **Then** a preview shows the movements found and, on confirm, they appear in the inbox.
2. **Given** a file uploaded before, **When** it is uploaded again, **Then** movements already in the inbox, confirmed
   or ignored are skipped and the preview says how many.
3. **Given** a movement that arrived from the bank link, **When** the same movement is in an uploaded file, **Then** it
   is not added twice.
4. **Given** a file that is not a recognised statement, **When** it is uploaded, **Then** the owner sees a clear error
   and nothing is added.

### Edge Cases

- A pending card payment later settles with a different amount or date: only booked movements enter the inbox;
  pending ones are not shown.
- A movement in a foreign currency (Revolut): the item shows the original amount and currency, and the confirmed
  transaction uses the app's existing currency and rate handling.
- The bank changes a movement's description between syncs: the movement's identity does not depend on its
  description, so it is not duplicated.
- The bank returns no stable movement id: a fallback identity from account, date, amount and a running index of
  identical movements that day prevents duplicates.
- A category used by a learned rule is archived: the rule stops suggesting it.
- An inbox item's account is archived in the app: the item stays visible but cannot be confirmed until mapped to an
  active account.
- The provider is unreachable for days: when it is back, the sync reads from the last successful date, so no
  movement is lost (within what the bank still returns).
- The desktop app is closed for a week: syncs run when it opens again.
- Card refunds: an incoming movement matching an earlier expense from the same merchant is suggested as a refund of
  it, using the existing refund support.

## Requirements *(mandatory)*

### Functional Requirements

**Bank access**

- **FR-001**: The app MUST read balances and booked movements of the owner's linked accounts at Revolut, Santander
  Totta, Millennium BCP and Caixa Geral de Depósitos through one PSD2 account-information provider.
- **FR-002**: Bank access MUST be read-only by construction: only allow-listed read requests can reach the provider,
  and no code path can start a payment or a transfer (enforced by a test that fails the build).
- **FR-003**: Provider keys and bank consent tokens MUST be stored encrypted, never returned by the API, logged,
  exported, or exposed to AI clients.
- **FR-004**: The owner MUST be able to link, rename, pause, renew and remove a bank connection, and map each shared
  bank account to one app account: either an account that already exists in the app, or a new one created from the
  bank account's details.
- **FR-005**: The app MUST sync an account right away when it is linked and mapped to an app account, then each
  active connection on a schedule within the bank's daily limits (at most 4 background reads per account per day)
  and on demand, and back off after failures.
- **FR-006**: The app MUST remind the owner 14 days before a consent expires and mark the connection as needing
  attention once it expires or is revoked.
- **FR-007**: Only booked movements MUST enter the inbox; pending movements are ignored.

**Inbox**

- **FR-008**: Synced and imported movements MUST go into an inbox and MUST NOT affect the ledger, balances, budgets,
  reports, exports or AI read tools until confirmed.
- **FR-009**: The same bank movement MUST never create more than one inbox item or more than one transaction, across
  syncs, file imports and both sources together.
- **FR-010**: The owner MUST be able to confirm an item (optionally changing category, type, description and nature),
  ignore it, undo an ignore, or link it to an existing transaction.
- **FR-011**: The owner MUST be able to confirm all items that have a suggestion and are not flagged as duplicates in
  one action.
- **FR-012**: Confirming MUST create the ledger transaction through the same validation and audit trail as a manual
  entry, with provenance "bank" (or "bank file") and the movement's identity, so the change history shows where it
  came from.
- **FR-013**: A confirmed transaction MUST stay editable like a manual one; deleting it MUST NOT bring the movement
  back into the inbox.
- **FR-014**: The inbox MUST show a count in the navigation and a notification when new items arrive.

**Suggestions**

- **FR-015**: Each item MUST get a suggested type (expense, income, transfer between own accounts) and category.
- **FR-016**: Confirming an item from a merchant MUST create or update a rule merchant → category (and type) used for
  later items and for the merchant's items still waiting; the owner MUST be able to list, edit and delete rules.
- **FR-017**: When no rule matches and the owner has enabled AI suggestions, the app MUST ask the AI for a category
  chosen from the owner's own active categories, sending only the movement's description, amount sign and the category
  names; AI suggestions are off by default.
- **FR-018**: Each suggestion MUST show its source (learned rule, AI, none).

**Duplicates**

- **FR-019**: A movement MUST be linked automatically, without entering the inbox, when exactly one ledger transaction
  exists on the same app account, with the same amount and direction, dated within 3 days, not already linked to a
  bank movement. With two or more such transactions it MUST enter the inbox flagged as a likely duplicate, showing the
  candidates.
- **FR-020**: Linking a flagged item to a transaction MUST record the movement against it, so the movement is never
  proposed again.

**Statement files**

- **FR-021**: The owner MUST be able to upload a Revolut statement file, preview the movements and send them to the
  inbox; an unrecognised file MUST be rejected with nothing added. Santander Totta, Millennium BCP and CGD statement
  files follow once the owner has described their export formats (João, 2026-12-19: option 3); all four banks sync
  directly through the bank link in the meantime.

**Setup guide**

- **FR-025**: The app MUST show, on the Connections page, a step-by-step guide to set up bank sync from nothing:
  create the Enable Banking account and a production application (account information only), with the exact redirect
  URL of this installation to copy; download the private key; activate restricted mode by linking one's own accounts
  in the Enable Banking Control Panel; paste the application id and key; link each bank; map each account; what
  renewing consent every 180 days involves; and how to export a Revolut statement. Each step shows whether it is
  already done in this installation (keys saved, a bank linked, accounts mapped).

**Data**

- **FR-022**: Inbox items, rules and connections MUST be covered by the existing backup and JSON archive, without
  provider keys or consent tokens.
- **FR-023**: Movement identities of confirmed, linked and ignored items MUST be kept as long as the connection's data
  is kept, so a movement never returns to the inbox.
- **FR-024**: Automatic links MUST be listed for the owner and each MUST be undoable; undoing sends the movement to
  the inbox as a new item.

### Key Entities

- **Bank connection**: one consent at one bank: bank, display name, status (active, needs attention, paused),
  consent expiry, last successful sync, last error (no secrets), encrypted tokens.
- **Linked bank account**: one account shared by a connection, mapped to one app account; carries the sync start date.
- **Bank movement**: what the bank reported: stable identity, booking date, amount and currency, direction,
  description, counterparty/merchant, source (link or file). Kept even after confirmation, so it is never proposed
  again.
- **Inbox item**: a bank movement awaiting a decision: suggested type and category, suggestion source, duplicate
  candidate, state (new, confirmed, ignored, linked) and the resulting transaction.
- **Category rule**: a normalised merchant key → type, category (and nature); created and updated from
  confirmations, editable by the owner.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A week of the owner's card spending can be registered in under 2 minutes from the inbox, against
  typing each one today.
- **SC-002**: After one month of use, at least 80 % of new inbox items arrive with a correct suggestion (confirmed
  without changing the category).
- **SC-003**: Zero duplicate transactions from the same bank movement, across repeated syncs and file uploads (tested
  with repeated runs over the same synthetic data).
- **SC-004**: Zero unconfirmed movements counted in any figure the app shows: balances, budgets, reports, exports or
  AI answers.
- **SC-005**: No request that could move money can be made with the stored bank credentials (checked by the
  architecture test and the request allow-list).
- **SC-006**: The owner is reminded of an expiring consent at least 14 days before it lapses, every time.

## Assumptions

- **Provider**: Enable Banking, in its free restricted (personal use) mode, which only returns accounts the owner
  links themselves. Its coverage of the four banks and its terms are verified as the first task, before the ADR is
  accepted; if a bank is not covered, that bank uses statement files only.
- **Single owner**: the app has one owner (constitution), so the free personal mode fits: the owner registers their
  own provider application and enters its keys in the app. No provider account is shared or resold.
- **Desktop app**: syncs run only while the desktop app is open; on a server install, the existing job host runs them.
- **First sync**: starts from a date the owner picks when linking (default: 90 days back, capped by what the bank
  returns), so expenses never registered are caught up; movements already typed by hand are linked automatically
  (FR-019), so the inbox is not flooded.
- **Duplicate window**: 3 days, the usual gap between a card payment and its booking.
- **Merchant key**: the counterparty name when the bank gives one, otherwise the description normalised (case,
  digits, card and reference numbers removed).
- **AI**: suggestions use the existing assistant model configuration and its consent; they are off until the owner
  turns them on.
- **Balance reconciliation** (bank balance vs app balance) is out of scope for this feature.
- **No personal data in the repo**: tests, fixtures and screenshots use a demo bank provider and synthetic statement
  files only (constitution, principle V).
