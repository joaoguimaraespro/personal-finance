# Implementation Plan: Digital movements are recorded through the bank inbox

**Branch**: `feat/004-inbox-digital-movements` | **Spec**: `spec.md`

## Summary

Finance learns which accounts a bank feeds through a small contract that Integrations implements. A pending recurring
entry on such an account gets a derived state (waiting, not seen). A pure matcher recognises waiting movements as
recurring entries or payments with people when the inbox is read, and confirming goes through the existing commands.

## Technical Context

.NET 10 modular monolith (Finance, Integrations, Ai, Exports), EF Core + PostgreSQL, Angular. Tests: xUnit
(`Finance.Tests`, `Integrations.Tests`, `Integration.Tests` with Testcontainers), Vitest, Playwright. No new dependency.

## Design

### Which accounts a bank feeds (FR-001)

- `Finance.Application/Abstractions/IBankFeeds.cs`: `Task<IReadOnlyDictionary<Guid, BankFeed>> GetAsync(ct)`, with
  `BankFeed(DateOnly? LastReadOn)`, keyed by app account. Same direction as `IBrokerDeposits`: Finance defines it, the
  module that owns the data implements it.
- `Integrations.Application/Banks/BankFeeds.cs`: mapped `BankAccountLink`s of connections that are `Active` and not
  `BankSyncSchedule.HasExpired`. `LastReadOn` is the day of `LastSuccessfulSyncUtc`.
- `AccountDto` gains `FedByBank`, for the notice in the forms.

### Entries that wait (FR-002 to FR-005)

- `Finance.Application/Recurring/ExpectedStates.cs`, pure: `Due`, `WaitingForBank`, `NotSeen`, from the entry, its
  template, the feeds, the window and today. The template moves money on a fed account when
  `DuplicateFinder.DirectionOn` gives a direction for either of its accounts; it gives none for earmarked savings.
- **Derived, not stored.** Linking, pausing or expiring a bank changes the answer at once, with no migration or job.
- `ExpectedDto` gains `State` and `BankLastReadOn`. `FinanceNotificationSource` leaves waiting entries out, which also
  keeps them out of the badge, since the badge counts notifications.
- `RecurringCommands.ConfirmAsync` returns the conflict `Expected.WaitsForBank` while an entry waits, judged on the
  account actually paid from, so `CardPayments` keeps working. The endpoint, notifications and AI tool share this path.

### The matcher (FR-006, FR-007, FR-010, FR-012 to FR-014, FR-019)

- `Finance.Application/Inbox/InboxMatcher.cs`: pure functions over loaded rows. In: waiting movements, entries with
  templates, hand-confirmed entries with unlinked transactions, people with balances and open shares, learned rules, the
  settings. Out: per movement an `InboxMatch` (`Recurring`, `AlreadyRecorded` or `Person`) or several candidates.
- `Finance.Application/Inbox/InboxMatching.cs` loads those rows once per call and runs the matcher.
- **Worked out when read, not stored at arrival.** Entries are proposed and debts are created after a movement arrives;
  a stored suggestion would go stale. `BankMovement.Suggested*` keeps its meaning.
- Ranking of entries: merchant already filed under the entry's category, then amount difference, then days apart. A
  greedy pass gives each entry to one movement. Equal rank gives candidates and no preselection.
- A learned rule with another type, category or transfer target rules an entry out.
- Names: the words of `MerchantKey.From(person name, null)` must all be in the movement's `MerchantKey`. More matched
  words win; a tie gives candidates.
- **Learning a person** reuses `CategoryRule`: confirming a payment already teaches merchant to transfer with that
  account. `Suggestions.For` stops using a rule that points to a person; only the matcher uses it, and only while
  something is owed in that direction (FR-017).
- `BankInbox.AddAsync` runs the matcher after the duplicate check and leaves recognised movements out of the AI call.
  The API returns counts and suggestions only; nothing is logged about people.

### Confirming (FR-009, FR-010, FR-016, FR-018, FR-020)

- `ConfirmRequest` gains `ExpectedId`. The client sends what the owner saw, so a change between reading and confirming
  cannot book something else. A resolved entry gives 409; another account or direction gives 400. The tolerance is not
  enforced here: the owner may choose an entry outside it.
- `RecurringCommands.FulfilAsync` builds the draft with `ToDraft(movement.BookedOn, movement.Amount)` in the movement's
  currency, shares it as `ConfirmAsync` does, and stores the transaction, the entry and the movement in one save. The
  source is the movement's, the external id `bank:<movement>` (already unique) stops a second booking, and
  `ExpectedTransactionId` links the entry. Afterwards: one-off people, interest, and the transfer's other leg.
- A person: `Type = Transfer` with the person as `CounterAccountId`. `InboxCommands.DraftFor` already builds the same
  transfer as `SharingEndpoints.SettleAsync`, and `TransactionCommands.CreateAsync` archives settled one-off people.
- Already recorded: the existing `/link` endpoint.
- `ConfirmAllAsync` takes the matches into account as FR-020 says.

### API

- `GET /api/inbox`: items gain `match` and `matchCandidates`: `kind`, `id` (entry, transaction or person), `name`,
  `dueOn`, `showsMonth`, `expectedAmount`, `difference`, `tolerancePercent`, `balance`, `balanceAfter`.
- `GET /api/inbox/{id}/options`: every entry and person the item can be filed as, in the same shape. Loaded when Change
  opens.
- `GET` and `PUT /api/inbox/settings`: gain `amountTolerancePercent` and `matchWindowDays`, validated. A `PUT` without
  them keeps the stored values.

### Data

One migration, `InboxMatchSettings`: two columns on `inbox_settings`, with defaults 10 and 5. The JSON archive writes and
reads them; an older archive gets the defaults.

### Web

- `inbox.ts` is 435 lines, so the new parts are components: `inbox-match.ts` (what the item is, and its figures) and
  `inbox-change.ts` (File as). `inbox-recurring.ts` gets the "Waiting for the bank" and "Not seen at the bank" groups.
- `rules.ts` gets the tolerance and window next to the AI setting, and shows a person's name as a rule's target.
- `shared/bank-fed-notice.ts`, used by `quick-add.ts` and `sharing.ts`.

### ADR

`docs/adr/0016-bank-movements-are-the-record.md`: on fed accounts the movement is the record; entries wait and are
confirmed by matching; the state and the matches are derived. Alternatives: confirming exact matches automatically
(breaks "nothing financial happens silently"); storing suggestions at arrival (goes stale); a flag on each entry (the
owner would have to keep it in step with the connections).

## Constitution Check

| Principle | How |
|---|---|
| I. Read-only | No new bank request. A settlement is a ledger entry; no code moves money. No forbidden method names |
| II. Exact money | `decimal`; differences and balances are computed in Finance; the UI displays them |
| III. Test-first | Every task starts with its failing tests; the matcher is pure, so its rules have unit tests |
| IV. Boundaries | Finance defines `IBankFeeds`, Integrations implements it; one EF Core migration; no raw SQL |
| V. No personal data | Demo bank, synthetic statement, "Pessoa Exemplo" |

## Risks

- **A wrong match books a wrong category.** Nothing is confirmed without the owner, the reason is on the item, and a
  learned rule rules an entry out.
- **Existing tests that confirm entries on linked accounts** may meet the new conflict. That is the intended change
  (FR-004): such a test is changed only where it asserts the old flow on a fed account, and the commit says why.
- **The follow-ups pull request edits near here** (`Suggestions.cs`, `RuleEndpoints.cs`, `accounts.ts`,
  `BankEndpoints.cs`). Whichever merges second updates its branch.
- **Confirming saves in two steps today**; the new recurring path uses one save. The existing path does not change.

## Rollback

Reverting the pull request restores today's flow: entries on linked accounts are proposed again. The two settings columns
are additive and can stay.
