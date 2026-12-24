# Quickstart: try the bank inbox locally

Uses only fictitious data.

1. Start the app with the demo data enabled (`scripts/local-up.sh`, demo providers on).
2. **Connections → Banks → Link a bank → Banco Demo.** It needs no sign-in: you come straight back. Map "Conta Demo"
   to an app account and keep the start date; the first sync starts right away.
3. The **Inbox** badge shows the new items; the dashboard and the month view are unchanged.
4. Confirm one supermarket item with a category, confirm another one with a different category, ignore a third. Check
   that only the first two are in **Transactions**, with source "Bank".
5. Press **Sync now** again: nothing new appears (no duplicates).
6. **Inbox → Rules** lists the merchant you re-categorised.
7. Create an app account "Revolut demo" and add three manual expenses to it: 23.45 EUR on 2 March 2026, and 41.25 EUR
   twice on 5 March 2026.
8. **Connections → Banks → Import statement**: upload
   `backend/tests/Integrations.Tests/Fixtures/statements/demo-revolut.csv` to that account. The 23.45 movement is
   linked to your expense by itself; the 41.25 one shows "likely already registered": choose **Link**.
9. Upload the same file again: the preview says everything is already known.

Real banks: follow `docs/bank-integrations.md` (register your own Enable Banking application, paste its id and key,
link each bank).
