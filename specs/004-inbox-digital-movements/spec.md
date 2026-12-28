# Feature Specification: Digital movements are recorded through the bank inbox

**Feature Branch**: `feat/004-inbox-digital-movements`

**Created**: 2026-12-27

**Status**: Approved by the owner on 2026-12-27

**Input**: Owner request: "the bank inbox becomes the way every digital movement is recorded, and it validates money
coming in, not only expenses."

## Overview

Bank sync already puts booked movements in the inbox with a suggested category. The inbox does not know what the owner
expects to receive or pay, so three things still go wrong: the same salary waits twice (once as a recurring entry,
once as a bank movement), a friend's repayment looks like income, and nothing says when expected money did not come.

With this feature:

1. **On an account fed by a bank, the bank movement is the record.** Recurring entries on it wait for their movement
   and are confirmed by matching it. Cash and unlinked accounts work as today.
2. **The inbox says what money is.** A movement can be recognised as "Salary for January", as "Payment from Pessoa
   Exemplo", or as a payment to someone the owner owes. The owner always has the last word.

Nothing is booked without the owner's confirmation, as today.

UI evidence: required.

### Terms

- **Account fed by a bank**: an app account mapped to a shared bank account whose connection is active and whose
  consent has not expired. A paused, expired, removed or "needs attention" connection does not feed its accounts.
- **Waiting entry**: a pending recurring entry whose money will arrive as a movement on an account fed by a bank.
- **Window**: the days before and after the expected day in which a movement can match an entry (default 5).
- **Tolerance**: how far the amount can be from the expected one and still match, in percent (default 10 %).

## Decisions for the owner

These are product choices. The owner approved all four, as recommended, on 2026-12-27.

| # | Question | Recommended (used below) | Alternatives |
|---|---|---|---|
| D1 | Quick-add on an account fed by a bank | **Warn and allow** (decided by the owner on 2026-12-27). It steers to the inbox and still works when a sync fails; an exact match within 3 days is linked, not booked twice | Block; allow silently |
| D2 | Tolerance and window | **±10 % and ±5 days**, shown on each match and editable next to the inbox rules | Fixed values; a value per recurring entry |
| D3 | What "Confirm all" takes | **Recurring matches with the exact amount only.** Different amounts and payments with people are confirmed one by one | Every match |
| D4 | An expected entry whose movement never comes | **After the window it counts as "Not seen at the bank"**, with Record by hand and Skip | Wait forever; skip it automatically |

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Recurring entries wait for the bank (Priority: P1)

The owner's salary goes to an account fed by a bank. The app stops asking them to confirm it by hand. It shows the
salary as "Waiting for the bank" and asks nothing until the movement arrives.

**Why this priority**: today every recurring entry on a linked account is asked for twice, and confirming both books
it twice when the amount or the date differs.

**Independent Test**: with one monthly entry on an account fed by the demo bank and another on a cash account, both
due today, only the cash one is asked for and counted in the badge.

**Acceptance Scenarios**:

1. **Given** an entry due today on an account fed by a bank, **When** the owner opens the Inbox, **Then** it is listed
   under "Waiting for the bank" with its day and amount, offers Skip and no Confirm, and is in neither the badge nor
   the notifications.
2. **Given** an entry due today on a cash or unlinked account, **When** the owner opens the Inbox, **Then** it is
   proposed with Confirm and Skip, as today.
3. **Given** a waiting entry whose window ended with no match confirmed, **When** the owner opens the Inbox, **Then** it
   is listed as "Not seen at the bank", with the day the account was last read, Record by hand and Skip, and it counts
   in the badge and the notifications.
4. **Given** a waiting entry, **When** its connection is paused, expires or is removed, **Then** the entry goes back to
   today's flow; when the bank feeds the account again, it waits again.
5. **Given** a waiting entry, **When** an AI client or an old screen tries to confirm it by hand, **Then** it is refused
   with a message saying that the bank movement will confirm it.

---

### User Story 2 - Salary and other recurring entries are recognised (Priority: P1)

A movement of 1 850,00 arrives on 25 January. The inbox shows it as "Salary for January". Confirming it records the
income and fulfils the recurring entry, in one step.

**Why this priority**: without it, User Story 1 would leave entries waiting for something nobody matches.

**Independent Test**: create a monthly income of 1 850,00 on day 25 on the demo account, sync, confirm the item, and
check that there is one transaction, the entry is confirmed by it and nothing else waits.

**Acceptance Scenarios**:

1. **Given** a pending entry "Salary" of 1 850,00 due 25 January, **When** a movement of +1 850,00 on 25 January waits
   on the same account, **Then** the item shows "Salary for January" and "Same amount as expected".
2. **Given** that item, **When** the owner confirms it, **Then** one transaction is created with the entry's category,
   type, description, split and shares and the movement's day and amount, its source is the bank, and the entry is
   confirmed by it.
3. **Given** a movement of +1 900,00 for that entry, **When** the item is shown, **Then** it says "Expected 1 850,00,
   50,00 more" and the tolerance in use, before anything is confirmed; confirming books 1 900,00.
4. **Given** a movement of +2 100,00 (outside 10 %) or one 6 days away, **When** the item is shown, **Then** the entry
   is not suggested, and the owner can still choose it by hand.
5. **Given** a rent or a subscription, **When** its outgoing movement arrives, **Then** it is recognised in the same way.
6. **Given** two entries that fit one movement equally well, **When** the item is shown, **Then** none is preselected
   and both are offered.
7. **Given** a movement from a merchant the owner files under another category, **When** its amount and day happen to fit
   an entry, **Then** the entry is not suggested (weekly groceries are not taken for a subscription).
8. **Given** an entry already confirmed by hand whose transaction no movement is linked to, **When** its movement
   arrives within the tolerance and the window, **Then** the item says it is already recorded, and confirming links it
   and books nothing.

---

### User Story 3 - A repayment settles what a person owes (Priority: P1)

"Pessoa Exemplo" owes the owner 30,00 for a dinner. A movement of +30,00 from them arrives. The inbox suggests "Payment
from Pessoa Exemplo". Confirming it settles the debt; as a one-off person, they are archived.

**Why this priority**: booked as income, a repayment inflates income and the savings rate and leaves the debt open.

**Independent Test**: share an expense with a one-off person, import a statement with their payment, confirm the
suggestion, and check that their balance is zero, they are archived and the month's income did not change.

**Acceptance Scenarios**:

1. **Given** a person who owes 30,00, **When** a movement of +30,00 whose counterparty holds their name waits, **Then**
   the item shows "Payment from Pessoa Exemplo", "Owes 30,00" and "Settled after this".
2. **Given** that item, **When** the owner confirms it, **Then** it is recorded as being paid back (neither income nor
   spending), the balance is 0,00 and a one-off person is archived.
3. **Given** a payment of 20,00, **When** the item is shown, **Then** it says that 10,00 is still owed after it;
   confirming leaves the person active and owing 10,00.
4. **Given** a payment of 50,00, **When** the item is shown, **Then** it says that the owner would owe them 20,00 after
   it, before anything is confirmed.
5. **Given** a movement with no recognisable name whose amount is exactly what one person owes in total, or for one
   shared expense, **When** nothing else explains it, **Then** that person is suggested; with two such people, both are
   offered and none is preselected.
6. **Given** a person the owner owes 12,00, **When** an outgoing movement to them arrives, **Then** it is suggested as
   "Payment to Pessoa Exemplo" with the same rules in the other direction.
7. **Given** nobody owes anything in the movement's direction, **When** it arrives, **Then** no person is suggested.

---

### User Story 4 - The owner changes what a movement is (Priority: P2)

The suggestion is wrong. The owner opens "Change" and files the movement as something else.

**Why this priority**: today only the category can be changed; wrong guesses about people and salary need a way out.

**Independent Test**: take an item suggested as a payment from one person and confirm it as another person, as plain
income, and as a recurring entry, checking the result each time.

**Acceptance Scenarios**:

1. **Given** any item, **When** the owner opens Change, **Then** they can choose a pending recurring entry of that
   account and direction, a person, a plain income or expense with a category, a refund (incoming), or a transfer to
   another of their accounts.
2. **Given** a recurring entry or a person in that list, **When** it is shown, **Then** the difference to the expected
   amount, or the balance after the payment, is shown before confirming.
3. **Given** the owner chose a person for a counterparty that does not hold their name, **When** the next movement from
   that counterparty arrives and that person has something open in that direction, **Then** they are suggested.
4. **Given** any suggestion, **When** the owner ignores the item, **Then** nothing is booked, and the entry keeps
   waiting and the debt stays open.

---

### User Story 5 - Typing on a fed account is the exception (Priority: P2)

The owner opens quick-add and picks an account fed by a bank. A notice says its movements come from the bank and links
to the Inbox. Saving is still possible.

**Independent Test**: pick a fed account and see the notice; pick a cash account and see none; save on the fed account,
import the same movement and check that it is linked, not booked twice.

**Acceptance Scenarios**:

1. **Given** a new entry on a fed account (either side of a transfer), **When** the account is chosen in quick-add, or
   in "Received" and "Paid" in Sharing, **Then** the notice shows and Save stays available.
2. **Given** a cash or unlinked account, or an existing entry being edited, **When** the form shows, **Then** there is no
   notice.
3. **Given** an AI client records an entry on a fed account, **When** it succeeds, **Then** its answer says that the
   bank will bring the same movement to the inbox.

### Edge Cases

- **Money that never moves**: savings set aside inside the same account have no bank movement; they keep today's flow.
- **Bill paid with a broker's card**: the bill can still be confirmed from the broker's movement, even when its usual
  account is fed by a bank.
- **Transfer between two fed accounts**: one of its two movements matches the entry; confirming it links the other.
- **Paid early or late across a month end**: the title uses the expected day's month; the transaction uses the bank's
  day. Weekly and daily entries show the day instead of the month.
- **Another currency**: an entry in another currency than the movement is never suggested; it can be chosen by hand and
  is booked at the movement's amount.
- **Hand-typed copy**: a movement that auto-links to a typed transaction (feature 001) stays linked. If that transaction
  was typed and not confirmed from the entry, the entry ends as "Not seen at the bank" and the owner skips it.
- **Two movements, one entry**: the best one gets the suggestion (same category filed before, then closest amount, then
  closest day). Once the entry is confirmed, the other is no longer suggested and cannot be confirmed as it.
- **Several repayments waiting from one person**: each shows the balance as it is now; after confirming one, the others
  show the new balance.
- **Debt created after the payment arrived**: an item already waiting gets the suggestion too, because suggestions
  about entries and people are worked out when the inbox is read.
- **Statement files**: movements from a file get the same recognition, on fed and unlinked accounts alike.
- **Archived people**: not suggested and not offered.

## Requirements *(mandatory)*

### Functional Requirements

**Recurring entries on fed accounts**

- **FR-001**: The app MUST know, for each account, whether a bank feeds it (Terms) and the day it was last read.
- **FR-002**: A pending entry that moves money on a fed account MUST wait for the bank: not offered for confirmation,
  not in the badge or notifications, listed under "Waiting for the bank" with Skip.
- **FR-003**: After its window ends, a waiting entry that no movement in the inbox is recognised as MUST show as "Not
  seen at the bank" with the last read day, Record by hand and Skip, and count in the badge and notifications.
- **FR-004**: Confirming a waiting entry by hand before that MUST be refused, from the app and from AI clients alike,
  except when it is paid from an account no bank feeds.
- **FR-005**: Entries on accounts no bank feeds, and entries that move no money, MUST keep today's flow.

**Recognising recurring entries**

- **FR-006**: A waiting movement MUST be suggested as a pending entry when account, direction and currency are the same,
  the amount is within the tolerance and the booking day is within the window; except when the movement is a transfer to
  another own account the entry does not name, or its merchant has a learned rule that files it differently.
- **FR-007**: An entry MUST be suggested for one movement at most (both sides of a transfer between two fed accounts
  count as one: confirming either links the other), and a movement MUST have one preselected entry at
  most; equally good entries are all offered with none preselected.
- **FR-008**: The item MUST show the entry's name and period, the expected amount, the difference when there is one, and
  the tolerance used, before it is confirmed.
- **FR-009**: Confirming MUST, in one step, create one transaction from the entry (type, category, nature, split,
  shares, bucket, description) with the movement's day and amount, and mark the entry and the movement as confirmed.
- **FR-010**: A movement that fits an entry already confirmed by hand, with a transaction no movement is linked to, MUST
  be suggested as already recorded; confirming links it and creates nothing.
- **FR-011**: The owner MUST be able to see and change the tolerance (0 to 50 %) and the window (0 to 7 days); defaults
  are 10 % and 5 days. Both are part of the JSON archive.

**Payments with people**

- **FR-012**: An incoming movement MUST be suggested as a payment from an active person who owes the owner when every
  word of the person's name is in the counterparty (or in the description when the bank gives none), or the owner filed
  that counterparty as that person before. A transfer between the owner's own accounts is never a payment.
- **FR-013**: Without such a match, it MUST be suggested when the amount is exactly one person's balance or one open
  share, and the movement has no recurring match, own-account transfer, refund or learned rule.
- **FR-014**: Outgoing movements MUST follow FR-012 and FR-013 for people the owner owes, using the balance only.
- **FR-015**: The item MUST show the person's balance now and after the payment, including when it is partial or more
  than what is owed.
- **FR-016**: Confirming MUST record the same settlement as "Received" or "Paid" in Sharing, so balances, partial
  payments and the archiving of one-off people work as today.
- **FR-017**: Filing a counterparty as a person MUST NOT make later movements from them a payment when nothing is owed in
  that direction.

**The owner decides**

- **FR-018**: The owner MUST be able to file any item as another entry, another person, plain income or expense, a refund
  or a transfer, or ignore it (User Story 4).
- **FR-019**: When several apply, the order MUST be: a typed transaction (auto-link, or flagged when two or more fit),
  recurring entry, own-account transfer, person by name, learned rule or refund, person by amount, AI.
- **FR-020**: "Confirm all" MUST take recurring matches with the exact amount and today's ready items, and MUST leave
  different amounts, several candidates, already recorded items and payments with people for the owner.
- **FR-021**: A movement recognised as an entry or a person on arrival MUST NOT be sent to the AI for a category.

**Typing by hand**

- **FR-022**: Quick-add, and Received and Paid in Sharing, MUST show the notice of User Story 5 for new entries on fed
  accounts, without blocking them (D1). An AI client's answer MUST carry the same information.

**General**

- **FR-023**: Every amount, difference and balance shown MUST come calculated from the backend.
- **FR-024**: Every new string MUST exist in English and Portuguese.
- **FR-025**: Recognition MUST NOT change any balance, report or recurring entry until the owner confirms.

### Key Entities

- **Bank feed**: which app accounts a bank feeds, and the day each was last read. Derived from the bank connections.
- **Inbox match**: what the app thinks a movement is: an entry, an entry already recorded, or a person, with the figures
  the owner needs. Worked out when read; never stored.
- **Inbox settings**: gain the tolerance and the window.

## Success Criteria *(mandatory)*

- **SC-001**: Over a synthetic month with salary, rent, a subscription and two repayments on fed accounts, every movement
  is recorded from the inbox with nothing typed, and each entry and debt ends confirmed or settled.
- **SC-002**: In that month no movement is counted twice, including when the sync runs again.
- **SC-003**: Repayments change income, expenses and the savings rate by 0,00.
- **SC-004**: A recognised salary with the expected amount takes one press to confirm.
- **SC-005**: With no bank linked, every existing test of the recurring, sharing and quick-add flows passes unchanged.

## Out of scope

- The follow-ups from feature 003 (net-worth history recompute, the adjust dialog at 390 px, re-suggesting waiting items
  when a rule changes, the cap on the first sync's start date): they go in their own pull request.
- Loan instalments and interest months on fed accounts. They keep their own confirmation; a movement with the same amount
  within 3 days still auto-links.
- Splitting one movement between several people or entries, and creating a person from the inbox.
- Changes to workflow files, including the rate limit of the CI end-to-end stack.

## Assumptions

- Builds on features 001 (inbox), 002 (one inbox, one-off people) and 003 (bank balance).
- Entries are proposed up to 7 days ahead, as today, so a movement up to 7 days early can still find its entry; this is
  why the window stops at 7.
- The tolerance and the window are the same for all entries.
- The app never contacts the person or the bank about a payment; it only reads.
