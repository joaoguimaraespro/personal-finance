# Data model: Bank sync with a review inbox

Money is `numeric(19,4)` / `decimal`; rates `numeric(19,10)`. All tables carry the usual `id`, `created_at_utc`,
`updated_at_utc`.

## Integrations schema

### `bank_connections` (`BankConnection`)

| Field | Notes |
|---|---|
| `provider` | `EnableBanking`, `Demo` |
| `bank_name`, `bank_country` | as listed by the provider (e.g. "Caixa Geral de Depósitos", PT) |
| `display_name` | owner-editable |
| `protected_session` | encrypted provider session id; never returned or logged |
| `status` | `Pending` (consent started), `Active`, `NeedsAttention`, `Paused` |
| `consent_expires_on` | date; drives the 14-day reminder |
| `last_successful_sync_utc`, `last_error` (≤ 500 chars, no secrets) | |

Transitions: `Pending → Active` on consent callback; `Active → NeedsAttention` on expiry, revocation or rejected
credentials; `NeedsAttention → Active` on renewal; `Active ↔ Paused` by the owner. Removing a connection deletes the
row and its tokens (and calls `DELETE /sessions/{id}`).

### `bank_accounts` (`BankAccountLink`)

`connection_id`, `provider_account_id` (opaque uid), `masked_iban` (last 4 only), `currency`, `app_account_id`
(nullable until mapped; an existing app account or one created from the bank account), `sync_from` (date,
default 90 days back), `last_booked_on`.

### Provider settings

`bank_provider_settings` (`BankProviderSettings`, one row): provider, application id, `protected_private_key`
(Data Protection). Never returned by the API; excluded from exports and the JSON archive.

`bank_sync_jobs` reuses the shape of `SyncJob` (trigger, outcome, imported, ignored, errors without payloads).

## Finance schema

### `bank_movements` (`BankMovement`)

| Field | Notes |
|---|---|
| `account_id` | app account (Finance) |
| `source` | `Bank` (link) or `BankFile` (statement) |
| `identity` | provider entry reference or fallback hash (research R5); **unique with `account_id`** |
| `booked_on`, `value_on` | dates |
| `amount`, `currency`, `direction` | amount always positive; direction `Out` / `In` |
| `description`, `counterparty` | sanitised, capped at 300 chars |
| `merchant_key` | normalised (R6) |
| `state` | `New`, `Confirmed`, `Linked`, `Ignored` |
| `suggested_type`, `suggested_category_id`, `suggestion_source` | `Rule`, `Ai`, `None` |
| `duplicate_candidates` | transaction ids when two or more could match (flag while `New`) |
| `linked_automatically` | true when the sync linked it to the only matching transaction (FR-019) |
| `transaction_id` | set when `Confirmed` or `Linked` |
| `decided_at_utc` | |

Transitions: `New → Confirmed` (creates a transaction), `New → Linked` (points at an existing one), `New → Ignored`,
`Ignored → New` (undo), `Linked → New` (undo of an automatic link, FR-024; clears the link). `Confirmed`/`Linked` are final; deleting the transaction keeps the movement (FR-013).

### `category_rules` (`CategoryRule`)

`merchant_key` (unique), `type` (Expense / Income / Transfer), `category_id`, `nature` (nullable),
`counter_account_id` (for transfers), `hits`, `last_used_utc`. Created or updated on every confirmation; editable and
deletable by the owner. A rule whose category is archived is skipped.

### `transactions` (existing)

New `DataSource` values `Bank = 40` and `BankFile = 41`; `external_id` = `bank:{movement id}` so the existing
`(source, external_id)` unique index also guards FR-009.

### `inbox_settings` (`InboxSettings`, one row)

`ai_suggestions_enabled` (bool, default false).
