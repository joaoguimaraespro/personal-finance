# ADR-0016: On linked accounts the bank movement is the record

- Status: Proposed
- Date: 2026-12-27
- Extends: [ADR-0014](0014-read-only-bank-integrations.md) (read-only bank integrations)

## Context
On an account linked to a bank, the same salary or rent reached the owner twice: as a recurring entry to confirm and as
a bank movement in the inbox. Confirming both counted it twice. Money coming in from someone who shares costs with the
owner looked like income, so the owner had to know to record it in Sharing instead.

## Decision
- **The bank movement is the record.** A recurring entry that moves money on an account a bank feeds waits for its
  movement and is confirmed by it. Until its window ends it cannot be confirmed by hand, in the app or by an AI client.
- **After the window it is "Not seen at the bank"**, and the owner records it by hand or skips it. An account that no
  bank feeds, or whose connection is paused or expired, keeps the earlier flow.
- **The inbox says what a movement is**: a recurring entry (same account and direction, amount and day within limits the
  owner sets), an entry already recorded by hand, or a payment with a person who owes the owner or is owed.
- **Nothing is booked without the owner.** "Confirm all" takes a recurring entry only when the amount is the expected
  one; another amount, several candidates and payments with people are confirmed one by one.
- **The state and the matches are worked out on every read and never stored**, from the bank connections, the entries,
  the balances and the learned rules.
- **Typing on a linked account stays possible, with a notice.** The bank can be late or a sync can fail.

## Alternatives
- **Confirm exact matches automatically.** Rejected: it breaks "nothing financial happens silently".
- **Store the match when the movement arrives.** Rejected: it goes stale when an entry, a balance or a rule changes.
- **Mark each recurring entry as "paid through the bank".** Rejected: the owner would have to keep it in step with the
  bank connections.
- **Block typing on linked accounts.** Rejected: nothing could be recorded while the bank is late.

## Consequences
A linked account needs the inbox for its recurring entries, and an entry due today no longer asks for anything until the
bank answers. A payment that never reaches the bank shows up a few days later instead of on its day. Reading the inbox
costs a fixed number of extra queries.
