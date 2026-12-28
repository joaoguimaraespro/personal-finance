import {
  APIRequestContext,
  APIResponse,
  BrowserContext,
  Locator,
  Page,
  Response,
  expect,
  test,
} from '@playwright/test';

const STATEMENT = '../backend/tests/Integrations.Tests/Fixtures/statements/demo-revolut.csv';
const GROCERIES = 'COMPRA 4521 SUPERMERCADO EXEMPLO';
const COFFEE = 'COMPRA 4521 CAFE EXEMPLO';
const SALARY = 'TRF SALARIO EMPRESA EXEMPLO';
const REPAYMENT = `Type,Product,Started Date,Completed Date,Description,Amount,Fee,Currency,State,Balance
TRANSFER,Current,2026-03-10 10:00:00,2026-03-10 10:00:05,Transfer from Pessoa Exemplo,20.00,0.00,EUR,COMPLETED,1100.11
`;
const SYNC_TIMEOUT = 60_000;
const shots = process.env['E2E_SCREENSHOTS'];

interface LedgerPage {
  total: number;
  items: { source: string; categoryKey: string | null }[];
}

interface InboxItem {
  id: string;
  accountId: string;
  bookedOn: string;
  description: string;
  suggestionSource: string;
  isFlagged: boolean;
}

interface Connection {
  displayName: string;
  lastSync: string | null;
}

/**
 * The API allows 600 requests a minute per IP, and this test runs in the same minute as the journey, all through
 * one proxy IP. On a 429, wait for the window to reset and send the request again; the checks stay the same.
 */
async function withinRateLimit(send: () => Promise<APIResponse>): Promise<APIResponse> {
  for (let attempt = 0; ; attempt++) {
    const res = await send();
    if (res.status() !== 429 || attempt === 2) return res;
    await new Promise((resolve) => setTimeout(resolve, 31_000));
  }
}

/** Opens the rules page; when any of its requests hit the rate limit, waits for the window to reset and reloads. */
async function openRulesWithinRateLimit(page: Page): Promise<void> {
  for (let attempt = 0; ; attempt++) {
    let limited = false;
    const onResponse = (res: Response) => {
      if (res.status() === 429) limited = true;
    };
    page.on('response', onResponse);
    const loaded = ['/api/inbox/rules', '/api/categories'].map((path) =>
      page.waitForResponse((res) => new URL(res.url()).pathname === path),
    );
    if (attempt === 0) {
      await page.getByRole('link', { name: 'Rules' }).click();
    } else {
      await page.reload();
    }
    await Promise.all(loaded);
    page.off('response', onResponse);
    if (!limited || attempt === 2) return;
    await new Promise((resolve) => setTimeout(resolve, 31_000));
  }
}

async function get<T>(request: APIRequestContext, url: string): Promise<T> {
  const res = await withinRateLimit(() => request.get(url));
  expect(res.ok(), `${url}: ${res.status()}`).toBe(true);
  return res.json();
}

async function post<T>(
  request: APIRequestContext,
  context: BrowserContext,
  url: string,
  data: unknown,
): Promise<T> {
  const xsrf = (await context.cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '';
  const res = await withinRateLimit(() =>
    request.post(url, { data, headers: { 'X-XSRF-TOKEN': xsrf } }),
  );
  expect(res.ok(), `${url}: ${res.status()}`).toBe(true);
  return res.json();
}

async function screenshots(page: Page, name: string) {
  if (!shots) return;
  for (const theme of ['light', 'dark']) {
    await page.evaluate(
      (dark) => document.documentElement.classList.toggle('dark', dark),
      theme === 'dark',
    );
    await page.waitForTimeout(400);
    await page.screenshot({ path: `${shots}/${name}-1440-${theme}.png` });
  }
  await page.evaluate(() => document.documentElement.classList.remove('dark'));
}

/** The newest inbox item with this description, pinned by id so it can be followed out of the list. */
async function newest(page: Page, description: string): Promise<Locator> {
  const id = await page
    .locator('li[data-item]')
    .filter({ hasText: description })
    .first()
    .getAttribute('data-item');
  return page.locator(`li[data-item="${id}"]`);
}

async function confirmAs(page: Page, item: Locator, category: string) {
  await item.locator('[id^="inbox-category-"]').click();
  await page.getByRole('option', { name: category }).click();
  await item.getByRole('button', { name: 'Confirm', exact: true }).click();
  await expect(item).toHaveCount(0);
}

async function openStatement(
  page: Page,
  account: string,
  file: Parameters<Locator['setInputFiles']>[0] = STATEMENT,
): Promise<Locator> {
  await page.getByRole('button', { name: 'Import statement' }).click();
  const dialog = page.getByRole('dialog', { name: 'Import a bank statement' });
  await dialog.locator('#statement-account').click();
  await page.getByRole('option', { name: account }).click();
  await dialog.locator('input[type="file"]').setInputFiles(file);
  return dialog;
}

test('bank movements wait in the inbox until the owner decides, and never count twice', async ({
  page,
  context,
}) => {
  test.setTimeout(300_000);
  const inboxItems = page.locator('li[data-item]');
  const ledger = (query = '') =>
    get<LedgerPage>(page.request, `/api/transactions?pageSize=50${query}`);
  const inboxTotal = async () =>
    (await get<unknown[]>(page.request, '/api/inbox?state=New')).length;
  const lastSync = async () =>
    (await get<Connection[]>(page.request, '/api/banks/connections')).find(
      (c) => c.displayName === 'Banco Demo',
    )?.lastSync ?? null;

  // Against the production stack the API is told it sits behind HTTPS (E2E_FORWARDED_HTTPS), so the bank sends
  // the browser back to https:// on the plain-HTTP port. Do what the HTTPS terminator would: serve the origin.
  if (process.env['E2E_FORWARDED_HTTPS']) {
    const origin = new URL(test.info().project.use.baseURL ?? '');
    await page.route(`https://${origin.host}/**`, (route) =>
      route.fulfill({
        status: 302,
        headers: {
          location: route
            .request()
            .url()
            .replace(/^https:/, 'http:'),
        },
      }),
    );
  }

  await page.goto('/connections');
  await expect(page.getByRole('heading', { name: 'Banks', exact: true })).toBeVisible();
  const ledgerBefore = (await ledger()).total;

  await test.step('link the demo bank and map its account', async () => {
    await page.getByRole('button', { name: 'Link a bank' }).click();
    await page.locator('[data-institution="Banco Demo"]').click();
    await page.getByRole('button', { name: 'Continue to the bank' }).click();
    const mapping = page.getByRole('dialog', { name: 'Map bank accounts' });
    await expect(mapping).toBeVisible();
    const current = mapping.getByRole('listitem').filter({ hasText: 'Conta Demo' });
    await current.getByRole('radio', { name: 'New account' }).click();
    await screenshots(page, 'bank-mapping');
    await current.getByRole('button', { name: 'Save and sync' }).click();
    await expect(page.getByText('Account mapped; the first sync has started.')).toBeVisible();
    await expect.poll(lastSync, { timeout: SYNC_TIMEOUT }).not.toBeNull();
  });

  await page.goto('/inbox');
  await expect(inboxItems.first()).toBeVisible();
  const synced = await inboxTotal();
  await test.step('synced movements wait in the inbox and leave the ledger alone', async () => {
    await expect(
      page.getByLabel(`${synced} movements to review`).and(page.locator(':visible')),
    ).toBeVisible();
    expect((await ledger()).total).toBe(ledgerBefore);
    await screenshots(page, 'inbox-synced');
  });

  await test.step('confirm, confirm with another category, and ignore', async () => {
    await confirmAs(page, await newest(page, GROCERIES), 'Groceries');
    await confirmAs(page, await newest(page, GROCERIES), 'Restaurants');
    const ignored = await newest(page, GROCERIES);
    await ignored.getByRole('button', { name: 'Ignore' }).click();
    await expect(ignored).toHaveCount(0);
    await page.getByRole('tab', { name: 'Ignored' }).click();
    await expect(inboxItems).toHaveCount(1);
    await expect(inboxItems).toContainText(GROCERIES);

    const filed = await ledger(`&search=${encodeURIComponent(GROCERIES)}`);
    expect(filed.items.map((t) => t.source)).toEqual(['Bank', 'Bank']);
    expect(filed.items.map((t) => t.categoryKey).sort()).toEqual(['groceries', 'restaurants']);
    expect((await ledger()).total).toBe(ledgerBefore + 2);

    await page.goto('/transactions');
    await page.getByRole('searchbox', { name: 'Search' }).fill(GROCERIES);
    const rows = page.getByRole('listitem').filter({ hasText: GROCERIES });
    await expect(rows).toHaveCount(2);
    await expect(rows.first().getByText('Bank', { exact: true })).toBeVisible();
    await screenshots(page, 'transactions-bank');
  });

  await test.step('a second sync brings nothing new', async () => {
    const firstSync = await lastSync();
    await page.goto('/connections');
    await page
      .locator('[data-bank-connection]')
      .filter({ hasText: 'Banco Demo' })
      .getByRole('button', { name: 'Sync now' })
      .click();
    await expect.poll(lastSync, { timeout: SYNC_TIMEOUT }).not.toBe(firstSync);
    const decided = 3;
    expect(await inboxTotal()).toBe(synced - decided);
    expect((await ledger()).total).toBe(ledgerBefore + 2);
  });

  await test.step('the rules list shows the category chosen last', async () => {
    await page.goto('/inbox');
    await confirmAs(page, await newest(page, COFFEE), 'Restaurants');
    await openRulesWithinRateLimit(page);
    const rules = page.locator('li[data-rule]');
    await expect(rules).toHaveCount(2);
    await expect(rules.filter({ hasText: 'SUPERMERCADO EXEMPLO' })).toContainText('Restaurants');
    await screenshots(page, 'rules');
  });

  await test.step('a statement import sends only what is missing to the inbox', async () => {
    const { id: accountId } = await post<{ id: string }>(page.request, context, '/api/accounts', {
      name: 'Revolut demo',
      kind: 'Bank',
      currency: 'EUR',
      openingBalance: 1000,
      openingBalanceOn: '2026-01-01',
    });
    const categories = await get<{ id: string; key: string }[]>(page.request, '/api/categories');
    const categoryId = categories.find((c) => c.key === 'groceries')?.id;
    for (const [occurredOn, amount, description] of [
      ['2026-03-02', 23.45, 'Typed groceries'],
      ['2026-03-05', 41.25, 'Typed cash one'],
      ['2026-03-05', 41.25, 'Typed cash two'],
    ]) {
      const typed = { type: 'Expense', occurredOn, amount, accountId, categoryId, description };
      await post(page.request, context, '/api/transactions', typed);
    }

    await page.goto('/connections');
    const upload = await openStatement(page, 'Revolut demo');
    await expect(upload.getByText('7 new · 0 already known')).toBeVisible();
    await screenshots(page, 'statement-new');
    await upload.getByRole('button', { name: 'Send to inbox' }).click();
    await expect(
      page.getByText('Added to the inbox: 6. Matched to transactions you had already typed: 1.'),
    ).toBeVisible();
  });

  await test.step('the single match is linked automatically', async () => {
    await page.goto('/inbox');
    await page.getByRole('tab', { name: 'Linked automatically' }).click();
    await expect(inboxItems).toHaveCount(1);
    await expect(inboxItems).toContainText('Typed groceries');
    await screenshots(page, 'inbox-linked');
  });

  await test.step('confirm all takes the learned items, and the ambiguous match is linked by hand', async () => {
    await page.getByRole('tab', { name: 'To review' }).click();
    const items = await get<InboxItem[]>(page.request, '/api/inbox?state=New');
    const learned = items.filter((i) => i.suggestionSource === 'Rule' && !i.isFlagged);
    const merchants = items.filter(
      (i) => !i.isFlagged && [GROCERIES, COFFEE].includes(i.description),
    );
    expect(merchants.length).toBeGreaterThan(2);
    expect(merchants.every((i) => i.suggestionSource === 'Rule')).toBe(true);
    await page.getByRole('button', { name: 'Confirm all suggested' }).click();
    await expect(
      page.getByText(
        `${learned.length} confirmed, ${items.length - learned.length} left to review`,
      ),
    ).toBeVisible();
    const flagged = page.locator('li[data-item]:has([data-candidate])');
    await expect(flagged).toHaveCount(1);
    await expect(flagged).toContainText('Likely already registered');
    await expect(flagged.locator('[data-candidate]')).toHaveCount(2);
    await flagged.scrollIntoViewIfNeeded();
    await screenshots(page, 'inbox-flagged');

    const beforeLink = (await ledger()).total;
    await flagged.getByRole('button', { name: 'Link to this' }).first().click();
    await expect(flagged).toHaveCount(0);
    expect((await ledger()).total).toBe(beforeLink);
  });

  await test.step('the same statement again has nothing to import', async () => {
    await page.goto('/connections');
    const again = await openStatement(page, 'Revolut demo');
    await expect(again.getByText('0 new · 7 already known')).toBeVisible();
    await expect(again.getByRole('button', { name: 'Send to inbox' })).toBeDisabled();
    await screenshots(page, 'statement-known');
  });

  await test.step('a salary waits for the bank and is confirmed as its entry in one press', async () => {
    const waiting = await get<InboxItem[]>(page.request, '/api/inbox?state=New');
    const paid = waiting.find((i) => i.description === SALARY);
    if (!paid) throw new Error('The demo bank brought no salary');
    const categories = await get<{ id: string; key: string }[]>(page.request, '/api/categories');
    await post(page.request, context, '/api/recurring', {
      name: 'Demo salary',
      type: 'Income',
      amount: 1850,
      accountId: paid.accountId,
      frequency: 'Yearly',
      startOn: paid.bookedOn,
      categoryId: categories.find((c) => c.key === 'salary')?.id,
    });

    await page.goto('/inbox');
    const item = page.locator(`li[data-item="${paid.id}"]`);
    await expect(item.getByTestId('match-title')).toContainText('Demo salary for');
    await expect(item).toContainText('Same amount as expected');
    await item.scrollIntoViewIfNeeded();
    await screenshots(page, 'inbox-salary');
    await item.getByRole('button', { name: 'Confirm', exact: true }).click();
    await expect(item).toHaveCount(0);

    const filed = await ledger(`&search=${encodeURIComponent('Demo salary')}`);
    expect(filed.items.map((t) => [t.source, t.categoryKey])).toEqual([['Bank', 'salary']]);
    const pending = await get<{ name: string }[]>(page.request, '/api/expected');
    expect(pending.map((e) => e.name)).not.toContain('Demo salary');
  });

  await test.step('a repayment settles part of what a person owes', async () => {
    const { id: personId } = await post<{ id: string }>(page.request, context, '/api/accounts', {
      name: 'Pessoa Exemplo',
      kind: 'Person',
      currency: 'EUR',
      openingBalance: 30,
      openingBalanceOn: '2026-01-01',
    });
    await page.goto('/connections');
    const upload = await openStatement(page, 'Revolut demo', {
      name: 'repayment.csv',
      mimeType: 'text/csv',
      buffer: Buffer.from(REPAYMENT),
    });
    await upload.getByRole('button', { name: 'Send to inbox' }).click();
    await expect(upload).toHaveCount(0);

    await page.goto('/inbox');
    const item = await newest(page, 'Pessoa Exemplo');
    await expect(item.getByTestId('match-title')).toHaveText('Payment from Pessoa Exemplo');
    await item.getByRole('button', { name: 'Confirm', exact: true }).click();
    await expect(item).toHaveCount(0);

    const sharing = await get<{ people: { id: string; balance: number }[] }>(
      page.request,
      '/api/sharing',
    );
    expect(sharing.people.find((p) => p.id === personId)?.balance).toBe(10);
  });
});
