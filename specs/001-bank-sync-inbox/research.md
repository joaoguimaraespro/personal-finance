# Research: Bank sync with a review inbox

## R1. Bank data provider

- **Decision**: Enable Banking Accounts API, restricted (personal use) production mode, behind an `IBankProvider`
  contract so another provider can replace it.
- **Rationale**: Free for an individual reading their own accounts, no contract or eIDAS certificate, EU PSD2 AIS
  (account information only, which by law cannot initiate payments). Fits the single-owner, self-hosted model: the
  owner registers their own application and pastes its id and private key into the app.
- **Alternatives considered**:
  - *GoCardless Bank Account Data (ex-Nordigen)*: stopped accepting new sign-ups in 2025.
  - *Plaid*: what Claude Personal Finance uses; US-centred, no free personal tier for Portuguese banks.
  - *Salt Edge, Tink, Yapily*: business contracts and pricing, not personal use.
  - *Direct bank PSD2 APIs*: need a licensed TPP and eIDAS certificates.
  - *Statement files only*: kept as the fallback (story 5), not the main path.
- **Verified in T001 (2026-12-17)**, recorded in [ADR-0014](../../docs/adr/0014-read-only-bank-integrations.md):
  - Coverage (provider ASPSP list, PT): Revolut, Santander Totta, Millennium BCP and Caixa Geral de Depósitos, all for
    personal accounts, 180-day maximum consent. The three Portuguese banks are flagged beta; Revolut is not. No bank is
    file-only.
  - Terms: free; production limited to linked accounts "for the personal use of private individuals"; no commercial
    use.
  - Unattended reads: "many ASPSPs" allow 4 a day; the provider recommends fetching again after 6 hours.
  - Payments in production need a PISP licence, so an owner's application cannot initiate them.

## R2. Read-only by construction

- **Decision**: The Enable Banking `HttpClient` gets the existing `AllowListHttpHandler` with exactly these
  method + path pairs: `GET /aspsps`, `POST /auth`, `POST /sessions`, `GET /sessions/{id}`, `DELETE /sessions/{id}`,
  `GET /accounts/{id}/details`, `GET /accounts/{id}/balances`, `GET /accounts/{id}/transactions`. Anything else,
  in particular every `/payments` path, throws before leaving the process.
- **Rationale**: `POST /auth` and `POST /sessions` start and complete an AIS consent; they move no money. The
  application is registered for AIS only, so the credentials themselves cannot initiate payments, the same layered
  guarantee as ADR-0005. The architecture test's forbidden-name list gains `Payment`, `Pay` and `InitiatePayment`.
- **Alternatives considered**: a generated SDK (rejected: it would ship payment methods into the codebase).

## R3. Authentication with the provider

- **Decision**: Each request carries a short-lived JWT (RS256) signed with the owner's application private key,
  `kid` = application id, built with `System.Security.Cryptography` (no new package). The key and the session id are
  stored encrypted with Data Protection, like broker credentials.
- **Verified claims**: header `typ: JWT`, `alg: RS256` (the only one supported), `kid: <application id>`; body
  `iss: enablebanking.com`, `aud: api.enablebanking.com`, `iat`, `exp`; maximum lifetime 24 h (we use 1 h).
  Base URL `https://api.enablebanking.com`.

## R4. Pagination and sync window

- **Decision**: `GET /accounts/{id}/transactions?date_from=…` repeated with `continuation_key` until it is null; an
  empty page with a key is not the end. `date_from` is the later of the account's start date and the last successful
  sync minus 5 days (late bookings). Only `BOOK` status entries are kept (FR-007).
- **Schedule**: at most every 6 hours per connection (4 per day, FR-005), backing off like `SyncSchedule` after
  failures.

## R5. Movement identity (FR-009)

- **Decision**: `entry_reference` when the bank gives one (unique per account, not globally; `transaction_id` is
  only for fetching details and is never an identity); otherwise a SHA-256 of
  account + booking date + amount + currency + normalised description + index among identical movements that day.
  Stored per bank account with a unique index. Statement-file rows use the same fallback identity, so a file row and a
  synced movement for the same payment collide and are not doubled (story 5, scenario 3) when the description
  normalises the same; otherwise the duplicate check (R7) still flags it.

## R6. Category suggestion

- **Decision**: (1) a rule table keyed by a normalised merchant key (counterparty name, else description with case,
  digits, card masks and references removed); (2) when no rule matches and the owner enabled it, one AI call per sync
  batch through the existing Anthropic assistant model, given only descriptions, signs and the owner's category names,
  returning a category key per item, validated against active categories (invalid answers are dropped).
- **Rationale**: Rules are deterministic, free and private; the AI only fills the gap and is off by default.
- **Alternatives considered**: a local classifier (too little data at the start); AI for every item (cost, privacy).

## R7. Duplicates (FR-019)

- **Decision**: same app account, same base amount and direction, `occurred_on` within ±3 days, transaction not
  already linked to a bank movement, not soft-deleted. The closest date wins; a tie shows the oldest.

## R8. Where the code lives

- **Decision**: connections, provider client, sync and statement parsers in **Integrations** (like the brokers);
  movements, inbox decisions, rules and duplicate detection in **Finance**, because confirming writes a ledger
  transaction in the same unit of work. Integrations hands movements to Finance through a Finance abstraction
  `IBankInbox`, the same direction `IBrokerDeposits` uses today. The broker-movement review (`BrokerMovementState`
  Pending / Recorded / Ignored) is the existing precedent for the inbox flow.

## R9. Statement files

- **Decision**: one parser per bank behind `IBankStatementParser` (detects its own format from headers). Formats are
  learned from synthetic files the owner describes (column names, date and decimal formats), never from real
  statements committed to the repo.
