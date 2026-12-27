# ADR-0015: The bank's balance wins on linked accounts

- Status: Proposed
- Date: 2026-12-27
- Extends: [ADR-0014](0014-read-only-bank-integrations.md) (read-only bank integrations)

## Context
A bank account linked through bank sync shows the sum of the movements the owner confirmed. That drifts from the real
balance whenever a movement is missed, waits in the inbox, or the opening balance was wrong. Broker accounts already
show what the broker reports. The balance endpoint is already in the read-only allow-list of ADR-0014.

## Decision
- **A linked account shows the bank's booked balance.** Every sync of a mapped account reads it and stores at most one
  reading per app account per day; the latest read of the day wins. The owner decided this on 2026-12-25.
- **Balance = latest reading + movements dated after it.** Accounts without a reading keep the sum of their movements.
  The rule lives in one place (`AccountBalances`), so accounts, net worth, goals and the AI tools agree. Loans with
  terms keep their amortisation plan.
- **Only booked balances.** Closing booked (`CLBD`), else interim booked (`ITBD`), else the first other balance in the
  account's currency, never an expected or available one: those count pending card payments.
- **Records reconcile through adjustments.** The account shows the difference between the reading and the owner's
  records, waiting inbox items included. The owner can book it as a balance adjustment: a ledger entry that changes
  the account's balance and counts in no income, expense, budget or report.
- **A failed balance read never fails the sync.** Movements are still synced and the account keeps its last reading,
  whose date makes its age visible.

## Alternatives
- **Adjust automatically on every sync.** Rejected: it would fill the history with entries nobody asked for, hide
  movements that are really missing, and break "nothing financial happens silently".
- **Keep the ledger balance and only show the bank's next to it.** Rejected: net worth and goals would stay wrong until
  every movement is confirmed.
- **Rewrite the opening balance.** Rejected: it changes past figures and leaves no trace of the correction.

## Consequences
A linked account is right after each sync even when the records are incomplete, and the difference says how incomplete
they are. Movements typed for the reading's own day do not change the shown balance until the next reading. Net worth
history follows the readings from the first one on, so it can step on that day. When a consent ends the last reading
stays, plus later movements, until the bank is linked again.
