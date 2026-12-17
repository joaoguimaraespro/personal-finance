# ADR-0014: Bank integrations are read-only by construction

- Status: Proposed
- Date: 2026-12-17
- Extends: [ADR-0005](0005-read-only-broker-integrations.md) (read-only broker integrations)

## Context
Expenses get forgotten when they have to be typed. The owner's everyday accounts are at Revolut, Santander Totta,
Millennium BCP and Caixa Geral de Depósitos. In the EU, PSD2 account information services (AIS) read balances and
movements with the account holder's consent at the bank. Reaching banks directly needs a licensed provider and eIDAS
certificates, so an aggregator is needed. Bank accounts hold everyday money, so the same promise as the brokers must
hold: the app can read, and nothing can make it move money.

## Decision
- **Provider: Enable Banking**, production in its free restricted mode. The owner registers their own application
  and activates it by linking their own accounts; only those accounts are reachable. The terms limit this to "the
  personal use of private individuals", free of charge, with no commercial use, which fits a single-owner,
  self-hosted app. Each owner brings their own application: none is shared or bundled.
- **Coverage** (Enable Banking's ASPSP list for Portugal, read 2026-12-17): Revolut, Santander Totta, Millennium BCP
  and Caixa Geral de Depósitos are all listed for personal accounts with a 180-day maximum consent. The three
  Portuguese banks are marked **beta**: their bank APIs may be less reliable, so statement-file import into the same
  inbox stays as the fallback for every bank. No bank is file-only at the time of writing.
- **AIS only.** Payment initiation exists in the API (`/payments`) but in production "is only available to companies
  holding a PISP license", which an owner's personal application is not. On top of that, the provider `HttpClient`
  gets an `AllowListHttpHandler` with exactly these method + path pairs, and anything else throws before a request
  leaves the process:
  `GET /aspsps`, `POST /auth`, `POST /sessions`, `GET /sessions/{id}`, `DELETE /sessions/{id}`,
  `GET /accounts/{id}/details`, `GET /accounts/{id}/balances`, `GET /accounts/{id}/transactions`.
  `POST /auth` and `POST /sessions` start and complete a read-only consent; they move no money. Every `/payments`
  path is refused.
- **No money-movement names.** The architecture test's forbidden-name list gains `Payment`, `Pay` and
  `InitiatePayment`; the bank contract (`IBankProvider`) has no write operation besides consent start, completion and
  revocation.
- **Authentication.** Each request carries a JWT signed RS256 with the application's private key: header
  `typ: JWT`, `alg: RS256`, `kid: <application id>`; claims `iss: enablebanking.com`, `aud: api.enablebanking.com`,
  `iat`, `exp`, lifetime one hour (the API refuses more than 24 hours).
- **Secrets.** The application's private key and each consent's session id are encrypted with Data Protection, never
  returned by the API, logged, exported, put in the JSON archive or exposed to AI clients. Stored sync errors are
  capped and carry no payloads.
- **Background reads.** The scheduler reads each account at most every 6 hours and sends no PSU headers, staying
  within the limit "many ASPSPs" apply to unattended fetches (4 a day). A manual "sync now" counts as unattended too.
- **Movement identity.** Only booked movements (`BOOK`) are kept. `entry_reference` identifies a movement within its
  account (it is "not globally unique"); without one, a hash of account, booking date, amount, currency, normalised
  description and index among identical movements that day is used. `transaction_id` is never used as an identity.
- **Synced data is a proposal.** Movements go to a review inbox and become ledger transactions only when the owner
  confirms them (architecture principle 4, "nothing financial happens silently").

## Consequences
Consent must be renewed at each bank at most every 180 days; the app reminds 14 days before. The three Portuguese
banks are in beta at the provider, so syncs may fail more often there; statement files cover the gap. The safety
property does not depend on the app behaving correctly: the application cannot initiate payments without a PISP
licence, and the allow-list refuses payment paths even if it could. If Enable Banking's terms or free mode change,
the `IBankProvider` contract lets another AIS provider replace it without touching the inbox.

## Sources
- Terms (restricted mode, free, personal use only, no commercial use): https://enablebanking.com/terms
- Restricted mode by linking own accounts; 4 unattended fetches a day; `BOOK` / `PDNG`; `entry_reference`:
  https://enablebanking.com/docs/faq
- JWT format, endpoints, `maximum_consent_validity`, payments only for PISP-licensed companies:
  https://enablebanking.com/docs/api/reference
- Coverage of the four banks (personal, 180 days, beta flags): https://enablebanking.com/open-banking-apis/pt
  (data from https://enablebanking.com/api/aspsps?country=PT)
