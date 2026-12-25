# API contract: inbox, rules and bank connections

All endpoints sit behind the existing cookie session, MFA policy and anti-forgery checks. Responses never contain
provider keys, session ids or full IBANs.

## Inbox (`/api/inbox`, Finance)

| Method | Path | Body / query | Result |
|---|---|---|---|
| GET | `/api/inbox` | `?state=New` (default), `Ignored`, `AutoLinked`; `?accountId=` | items: id, account, bookedOn, amount, currency, direction, description, counterparty, suggestedType, suggestedCategoryId, suggestionSource, duplicateCandidates [{id, occurredOn, description}], linkedTransaction |
| POST | `/api/inbox/{id}/unlink` | | 204 (undo an automatic link: `Linked → New`) |
| GET | `/api/inbox/count` | | `{ new: n }` |
| POST | `/api/inbox/{id}/confirm` | optional `{ type, categoryId, description, nature, counterAccountId }` | 201 `{ transactionId }`; 409 if not `New` |
| POST | `/api/inbox/confirm-all` | `{ ids?: [] }` (default: all `New` with a suggestion and no duplicate flag) | `{ confirmed, skipped }` |
| POST | `/api/inbox/{id}/link` | `{ transactionId }` | 204; 409 if the transaction is already linked |
| POST | `/api/inbox/{id}/ignore` | | 204 |
| POST | `/api/inbox/{id}/restore` | | 204 (`Ignored → New`) |
| GET/PUT | `/api/inbox/settings` | `{ aiSuggestionsEnabled }` | |

## Rules (`/api/inbox/rules`, Finance)

| Method | Path | Body | Result |
|---|---|---|---|
| GET | `/api/inbox/rules` | | merchantKey, type, categoryId, nature, hits, lastUsed |
| PUT | `/api/inbox/rules/{id}` | `{ type, categoryId, nature }` | 204 |
| DELETE | `/api/inbox/rules/{id}` | | 204 |

## Banks (`/api/banks`, Integrations)

| Method | Path | Body | Result |
|---|---|---|---|
| GET/PUT | `/api/banks/provider` | PUT `{ applicationId, privateKeyPem }` | GET returns `{ configured, applicationId }` only |
| GET | `/api/banks/institutions` | `?country=PT` | name, country, logo, maxConsentDays |
| POST | `/api/banks/connections` | `{ bank, country, displayName }` | `{ id, redirectUrl }` (consent page) |
| POST | `/api/banks/callback` | `{ code, state }`, sent by the SPA page `/connections/bank-callback` | `{ id }`; 400 on a wrong, reused or expired `state` |
| GET | `/api/banks/connections` | | id, displayName, bank, status, consentExpiresOn, lastSync, lastError, accounts[] |
| PUT | `/api/banks/accounts/{id}` | `{ appAccountId }` or `{ createAccount: { name, type } }`, plus `syncFrom` | 204; queues the first sync |
| POST | `/api/banks/connections/{id}/sync` | | 202 |
| POST | `/api/banks/connections/{id}/renew` | | `{ redirectUrl }` |
| PATCH | `/api/banks/connections/{id}` | `{ displayName?, paused? }` | 204 |
| DELETE | `/api/banks/connections/{id}` | | 204 (revokes the session at the provider) |
| POST | `/api/banks/statements/preview` | multipart file + `appAccountId` | `{ bank, rows: [{ bookedOn, description, amount, currency, direction, status }], new, alreadyKnown }`; 400 on an unrecognised file |
| POST | `/api/banks/statements/import` | same | `{ added, linked, skipped }` (`linked`: matched to a transaction typed by hand) |

The provider's `redirect_url` is the SPA route `/connections/bank-callback?code&state`, not an API route: the
session cookie is `SameSite=Strict`, so a cross-site redirect from the bank carries no cookie. The page loads without
it, then posts `code` and `state` to `POST /api/banks/callback`, a same-site request where the session, MFA and
anti-forgery checks all apply (João, 2026-12-19: option B). `state` is 32 random bytes, stored only as a SHA-256 hash,
single-use, expiring after 15 minutes and bound to the pending connection.

## Provider allow-list (Enable Banking, outbound)

`GET /aspsps`, `POST /auth`, `POST /sessions`, `GET /sessions/{id}`, `DELETE /sessions/{id}`,
`GET /accounts/{id}/details`, `GET /accounts/{id}/balances`, `GET /accounts/{id}/transactions`. Anything else throws.
