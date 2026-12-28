# Bank integrations (read-only)

Bank movements come into a **review inbox** and count nowhere until you confirm them. The shown balance of a linked
account follows the bank: each sync reads it, and movements dated after that reading are added to it
([ADR-0015](adr/0015-bank-balance-wins.md)). The app can only read: it has no code that moves money, and the provider
client is wrapped in an allow-list that refuses every other request before it leaves the process
([ADR-0014](adr/0014-read-only-bank-integrations.md)).

The same steps are built into the app (*Connections → Banks → Set up bank sync*), in English and Portuguese, with a
tick on each step this installation already shows as done. Keep both in sync when Enable Banking changes its pages.

## Try it without a real bank

With the demo data enabled (`scripts/local-up.sh`), *Link a bank* offers **Banco Demo**. It needs no account and no
keys, and all its data is fictitious.

## Set up bank sync

Bank data comes through [Enable Banking](https://enablebanking.com), with your own application. Its restricted mode is
free, for the personal use of private individuals only ([terms](https://enablebanking.com/terms)).

1. **Create an Enable Banking account** and open its Control Panel.
2. **Create a production application** with **account information only**, no payments. Give it this installation's
   redirect URL, exactly as the in-app guide shows it (it has a copy button):

   ```text
   <origin>/connections/bank-callback
   ```

   `<origin>` is the address you open the app at, for example `https://finance.example.test`. If you open the app at
   another address later, that address needs its own redirect URL.
3. **Download the private key** (a `.pem` file) and note the **application id**. Do not share the file.
4. **Link your own accounts** in the Control Panel. This activates the application in restricted mode, limited to those
   accounts ([questions and answers](https://enablebanking.com/docs/faq)).
5. **Paste the application id and the key** in *Connections → Banks → Provider keys*.
6. **Link each bank** with *Link a bank*: you sign in at the bank and come back to the app.
7. **Map every account** with *Map accounts*, to an existing app account or to a new one. The first sync starts right
   away and its movements wait in the inbox. If the bank shares less history than the start date you picked, the sync
   begins at the oldest day it allows.
8. **Renew the consent every 180 days** at most. The app reminds you 14 days before; *Renew consent* takes you to the
   bank again and keeps your accounts and movements.
9. **Optional: import a statement** when sync is not available. In Revolut, open the account, ask for its statement in
   Excel (CSV) format, and upload it with *Import statement*. Movements the app already has are skipped.

## What the inbox recognises

On a linked account the bank movement is the record ([ADR-0016](adr/0016-bank-movements-are-the-record.md)).

- **Recurring entries wait for the bank.** A salary, a rent or a subscription on a linked account is listed under
  *Waiting for the bank*, where it can only be skipped. When its movement arrives, the item says what it is ("Salary for
  January") and confirming it completes the entry. With another amount, the expected amount and the difference are shown
  first.
- **How close is close enough.** By default within 10 % of the amount and 5 days of the expected day. Change both in
  *Inbox → Rules*.
- **Not seen at the bank.** When those days pass without a movement, the entry asks for a decision: record it by hand or
  skip it. The day the bank was last read is next to it.
- **Payments with people.** Money from someone who owes you, or to someone you owe, is suggested as a payment, with the
  balance now and after it. The name must be in the movement, or the amount must be exactly what is owed or one open
  share. It counts as neither income nor expense.
- **Change** files an item as something else: another entry, another person, plain income or expense, a refund or a
  transfer. **Confirm all** leaves other amounts, unclear matches and payments with people for you.
- **Typing by hand still works** on a linked account and shows a notice. An exact match within 3 days is linked instead
  of booked twice. Cash and accounts without a bank work as before.

## Coverage

| Bank | Sync (Enable Banking, Portugal) | Statement file |
|---|---|---|
| Revolut | Yes | CSV |
| Santander Totta | Yes, beta at the provider | Not yet |
| Millennium BCP | Yes, beta at the provider | Not yet |
| Caixa Geral de Depósitos | Yes, beta at the provider | Not yet |

"Beta" is Enable Banking's own label: syncs may fail more often there. Coverage was read on 2026-12-17
([current list](https://enablebanking.com/open-banking-apis/pt)).

## What is stored

- The private key and each bank consent are encrypted, never returned by the API, logged, exported or given to AI
  clients.
- Movements, your decisions and the learned rules are part of the backup and the JSON archive. Bank links, keys and
  consents are **not** in the archive: after restoring one into a new installation, save the keys and link the banks
  again. Map each bank account to its restored app account and nothing you already decided comes back.
- A bank balance dated before today also corrects the net worth already recorded for the days since then.
- Each account is read at most every 6 hours, plus when you press *Sync now*.
