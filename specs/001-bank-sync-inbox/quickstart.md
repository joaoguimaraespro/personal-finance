# Quickstart: try the bank inbox locally

Uses only fictitious data.

1. Start the app with the demo data enabled (`scripts/local-up.sh`, demo providers on).
2. **Connections → Banks → Link a bank → Demo Bank.** Approve the fake consent, map "Demo current account" to an app
   account, keep the start date.
3. Press **Sync now**. The **Inbox** badge shows the new items; the dashboard and the month view are unchanged.
4. Confirm one item as suggested, change the category of another, ignore a third. Check that only the first two are
   in **Transactions**, with source "Bank".
5. Press **Sync now** again: nothing new appears (no duplicates).
6. Add a manual expense equal to a demo movement and sync again: the item shows "likely already registered"; choose
   **Link**.
7. **Inbox → Rules** lists the merchant you re-categorised.
8. **Connections → Banks → Import statement**: upload `backend/tests/Integrations.Tests/Fixtures/statements/demo-cgd.csv`
   twice; the second preview says everything is already known.

Real banks: follow `docs/bank-integrations.md` (register your own Enable Banking application, paste its id and key,
link each bank).
