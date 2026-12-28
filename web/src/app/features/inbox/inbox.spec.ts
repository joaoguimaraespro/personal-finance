import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { TranslateService, provideTranslateService } from '@ngx-translate/core';
import { afterEach, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import { toIsoDate } from '../../core/format';
import {
  Category,
  Expected,
  InboxItem,
  InboxList,
  InboxMatch,
  InterestMonth,
} from '../../core/models';
import { NotificationItem, Notifications, inboxCount } from '../../core/notifications';
import { InboxComponent } from './inbox';

const categories: Category[] = [
  category('c-groceries', 'custom-groceries', 'Supermercado', 'Expense'),
  category('c-restaurants', 'custom-restaurants', 'Restaurantes', 'Expense'),
  category('c-salary', 'custom-salary', 'Ordenado', 'Income'),
];

function category(id: string, key: string, name: string, type: 'Expense' | 'Income'): Category {
  return {
    id,
    key,
    name,
    type,
    defaultNature: null,
    parentId: null,
    isSystem: false,
    color: null,
    icon: null,
    archived: false,
    renamed: false,
  };
}

function item(id: string, over: Partial<InboxItem> = {}): InboxItem {
  return {
    id,
    accountId: 'acc-1',
    accountName: 'Conta Exemplo',
    bookedOn: '2026-12-10',
    amount: 42.4,
    currency: 'EUR',
    direction: 'Out',
    description: 'COMPRA SUPERMERCADO EXEMPLO',
    counterparty: null,
    suggestedType: 'Expense',
    suggestedCategoryId: 'c-groceries',
    suggestedCounterAccountId: null,
    suggestionSource: 'Rule',
    isFlagged: false,
    duplicateCandidates: [],
    linkedTransaction: null,
    ...over,
  };
}

function match(over: Partial<InboxMatch> = {}): InboxMatch {
  return {
    kind: 'Recurring',
    id: 'e-1',
    name: 'Ordenado',
    dueOn: '2027-01-25',
    showsMonth: true,
    expectedAmount: 1850,
    expectedCurrency: 'EUR',
    difference: 0,
    tolerancePercent: 10,
    balance: null,
    balanceAfter: null,
    ...over,
  };
}

const waiting: InboxItem[] = [
  item('m-rule'),
  item('m-none', {
    description: 'CAFE EXEMPLO',
    amount: 2.4,
    suggestedCategoryId: null,
    suggestionSource: 'None',
  }),
  item('m-dup', {
    description: 'RESTAURANTE EXEMPLO',
    amount: 30,
    suggestedCategoryId: 'c-restaurants',
    isFlagged: true,
    duplicateCandidates: [
      { id: 't-1', occurredOn: '2026-12-09', description: 'Jantar', amount: 30 },
      { id: 't-2', occurredOn: '2026-12-11', description: 'Almoço', amount: 30 },
    ],
  }),
];

const daysFromToday = (days: number): string => {
  const now = new Date();
  return toIsoDate(new Date(now.getFullYear(), now.getMonth(), now.getDate() + days));
};

function recurring(id: string, dueInDays: number, over: Partial<Expected> = {}): Expected {
  return {
    id,
    recurringTransactionId: `r-${id}`,
    name: `Conta ${id}`,
    type: 'Expense',
    dueOn: daysFromToday(dueInDays),
    amount: 35.5,
    currency: 'EUR',
    status: 'Pending',
    transactionId: null,
    ...over,
  };
}

const interestMonth: InterestMonth = {
  id: 'i-1',
  accountId: 'acc-2',
  accountName: 'Poupança Exemplo',
  institution: 'Banco Exemplo',
  month: '2026-11',
  currency: 'EUR',
  estimatedAmount: 4.2,
  estimatedGross: 5.83,
  status: 'Estimated',
  actualAmount: null,
};

function instalment(loan: string, number: number, amount = 197.02): NotificationItem {
  return {
    id: `loan:${loan}:${number}`,
    kind: 'LoanInstalmentDue',
    severity: 'Warning',
    date: '2026-12-24',
    link: `/loans/${loan}`,
    targetId: loan,
    args: {
      name: `Crédito ${loan}`,
      number,
      amount,
      interest: 41.63,
      capital: 155.39,
      currency: 'EUR',
      overdue: true,
    },
    actions: ['confirm', 'skip'],
  };
}

interface Waiting {
  expected?: Expected[];
  interest?: InterestMonth[];
}

describe('InboxComponent', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<InboxComponent>;

  beforeAll(() => {
    Element.prototype.scrollIntoView ??= () => {};
    globalThis.ResizeObserver ??= class {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  });

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideTranslateService(),
        provideRouter([]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  const settle = async () => {
    fixture.detectChanges();
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
  };

  const respondSections = ({ expected = [], interest = [] }: Waiting = {}) => {
    http.expectOne('/api/expected').flush(expected);
    http.expectOne('/api/interest/pending').flush(interest);
  };

  const respondList = async (state: InboxList, items: InboxItem[], others: Waiting = {}) => {
    await settle();
    http.expectOne((r) => r.url === '/api/inbox' && r.params.get('state') === state).flush(items);
    if (state === 'New') respondSections(others);
    await settle();
  };

  async function open(items: InboxItem[] = waiting, others: Waiting = {}) {
    fixture = TestBed.createComponent(InboxComponent);
    await settle();
    http.expectOne((r) => r.url === '/api/categories').flush(categories);
    await respondList('New', items, others);
  }

  const el = (): HTMLElement => fixture.nativeElement;
  const row = (id: string) => el().querySelector<HTMLElement>(`[data-item="${id}"]`);
  const button = (scope: HTMLElement | null, text: string) => {
    const found = [...(scope ?? el()).querySelectorAll<HTMLButtonElement>('button')].find(
      (b) => b.textContent?.trim() === text || b.getAttribute('aria-label') === text,
    );
    if (!found) throw new Error(`No button "${text}"`);
    return found;
  };
  const tab = (list: InboxList) => button(null, `inbox.tabs.${list}`);

  it('lists waiting items with the source of each suggestion', async () => {
    await open();

    expect(row('m-rule')?.textContent).toContain('COMPRA SUPERMERCADO EXEMPLO');
    expect(row('m-rule')?.textContent).toContain('inbox.source.Rule');
    expect(row('m-none')?.textContent).toContain('inbox.source.None');
    expect(row('m-rule')?.textContent).toContain('Conta Exemplo');
  });

  describe('reason for a learned suggestion', () => {
    beforeEach(() => {
      const i18n = TestBed.inject(TranslateService);
      i18n.setTranslation('en', {
        inbox: { learned: 'You filed this merchant as {{category}}' },
      });
      i18n.use('en');
    });

    it('names the category the owner filed the merchant under', async () => {
      await open();

      expect(row('m-rule')?.textContent).toContain('You filed this merchant as Supermercado');
      expect(row('m-dup')?.textContent).toContain('You filed this merchant as Restaurantes');
    });

    it('keeps naming the learned category after another one is picked', async () => {
      await open();

      el().querySelector<HTMLButtonElement>('#inbox-category-m-rule')?.click();
      await settle();
      [...document.querySelectorAll<HTMLElement>('[role=option]')]
        .find((o) => o.textContent?.trim() === 'Restaurantes')
        ?.click();
      await settle();

      expect(row('m-rule')?.querySelector('#inbox-category-m-rule')?.textContent).toContain(
        'Restaurantes',
      );
      expect(row('m-rule')?.textContent).toContain('You filed this merchant as Supermercado');
    });

    it('is absent when the suggestion came from the AI, from nowhere, or has no category', async () => {
      await open([
        item('m-ai', { suggestionSource: 'Ai' }),
        item('m-none', { suggestionSource: 'None', suggestedCategoryId: null }),
        item('m-transfer', { suggestedType: 'Transfer', suggestedCategoryId: null }),
      ]);

      expect(row('m-ai')).not.toBeNull();
      expect(el().textContent).not.toContain('You filed this merchant');
    });
  });

  it('shows a flagged item with the transactions it may duplicate', async () => {
    await open();

    const flagged = row('m-dup');
    expect(flagged?.textContent).toContain('inbox.flagged');
    expect(flagged?.textContent).toContain('Jantar');
    expect(flagged?.textContent).toContain('Almoço');
  });

  it('confirms an item with its suggestion', async () => {
    await open();

    button(row('m-rule'), 'inbox.confirm').click();
    await settle();
    const req = http.expectOne('/api/inbox/m-rule/confirm');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({});
    req.flush({ transactionId: 't-new' });
    await respondList('New', waiting.slice(1));

    expect(row('m-rule')).toBeNull();
  });

  it('confirms with a category changed inline', async () => {
    await open();

    el().querySelector<HTMLButtonElement>('#inbox-category-m-rule')?.click();
    await settle();
    const option = [...document.querySelectorAll<HTMLElement>('[role=option]')].find(
      (o) => o.textContent?.trim() === 'Restaurantes',
    );
    option?.click();
    await settle();
    button(row('m-rule'), 'inbox.confirm').click();
    await settle();

    const req = http.expectOne('/api/inbox/m-rule/confirm');
    expect(req.request.body).toEqual({ categoryId: 'c-restaurants' });
    req.flush({ transactionId: 't-new' });
    await respondList('New', waiting.slice(1));
  });

  it('only offers categories of the movement direction', async () => {
    await open([
      item('m-in', { direction: 'In', suggestedType: 'Income', suggestedCategoryId: null }),
    ]);

    el().querySelector<HTMLButtonElement>('#inbox-category-m-in')?.click();
    await settle();
    const labels = [...document.querySelectorAll<HTMLElement>('[role=option]')].map((o) =>
      o.textContent?.trim(),
    );
    expect(labels).toContain('Ordenado');
    expect(labels).not.toContain('Supermercado');
  });

  it('shows a suggested refund with its expense category and the expense categories to pick', async () => {
    await open([item('m-refund', { direction: 'In', suggestionSource: 'None' }), item('m-rule')]);

    expect(row('m-refund')?.textContent).toContain('tx.refundBadge');
    expect(row('m-rule')?.textContent).not.toContain('tx.refundBadge');
    const trigger = el().querySelector<HTMLButtonElement>('#inbox-category-m-refund');
    expect(trigger?.textContent).toContain('Supermercado');
    trigger?.click();
    await settle();
    const options = [...document.querySelectorAll('[role=option]')].map((o) =>
      o.textContent?.trim(),
    );
    expect(options).toEqual(expect.arrayContaining(['Supermercado', 'Restaurantes']));
    expect(options).not.toContain('Ordenado');
  });

  it('cannot confirm an expense or income without a category', async () => {
    await open();

    expect(button(row('m-none'), 'inbox.confirm').disabled).toBe(true);
    expect(button(row('m-rule'), 'inbox.confirm').disabled).toBe(false);
  });

  it('asks for the exchange rate of a foreign-currency item and sends it', async () => {
    await open([item('m-usd', { amount: 10, currency: 'USD' }), waiting[0]]);
    const rate = row('m-usd')?.querySelector<HTMLInputElement>('#inbox-fx-m-usd');
    if (!rate) throw new Error('No exchange rate input');
    const type = async (value: string) => {
      rate.value = value;
      rate.dispatchEvent(new Event('input'));
      await settle();
    };

    expect(row('m-rule')?.querySelector('input')).toBeNull();
    expect(button(row('m-usd'), 'inbox.confirm').disabled).toBe(true);
    await type('0');
    expect(button(row('m-usd'), 'inbox.confirm').disabled).toBe(true);

    await type('0,91234');
    button(row('m-usd'), 'inbox.confirm').click();
    await settle();

    const req = http.expectOne('/api/inbox/m-usd/confirm');
    expect(req.request.body).toEqual({ fxRate: 0.91234 });
    req.flush({ transactionId: 't-new' });
    await respondList('New', [waiting[0]]);
  });

  it('confirms all suggested items at once', async () => {
    await open();

    button(null, 'inbox.confirmAll').click();
    await settle();
    const req = http.expectOne('/api/inbox/confirm-all');
    expect(req.request.method).toBe('POST');
    req.flush({ confirmed: 1, skipped: 2 });
    await respondList('New', waiting.slice(1));
  });

  it('links a flagged item to the candidate the owner picks', async () => {
    await open();

    const candidate = row('m-dup')?.querySelector<HTMLElement>('[data-candidate="t-2"]') ?? null;
    button(candidate, 'inbox.linkThis').click();
    await settle();

    const req = http.expectOne('/api/inbox/m-dup/link');
    expect(req.request.body).toEqual({ transactionId: 't-2' });
    req.flush(null);
    await respondList('New', waiting.slice(0, 2));
  });

  it('ignores an item', async () => {
    await open();

    button(row('m-none'), 'inbox.ignore').click();
    await settle();

    const req = http.expectOne('/api/inbox/m-none/ignore');
    expect(req.request.method).toBe('POST');
    req.flush(null);
    await respondList('New', [waiting[0], waiting[2]]);
  });

  it('restores an ignored item from the ignored tab', async () => {
    await open();

    tab('Ignored').click();
    await respondList('Ignored', [item('m-ignored', { description: 'TAXA EXEMPLO' })]);
    expect(row('m-ignored')?.textContent).toContain('TAXA EXEMPLO');

    button(row('m-ignored'), 'inbox.restore').click();
    await settle();
    http.expectOne('/api/inbox/m-ignored/restore').flush(null);
    await respondList('Ignored', []);

    expect(el().textContent).toContain('inbox.empty.Ignored');
  });

  it('undoes an automatic link from the linked tab', async () => {
    await open();

    tab('AutoLinked').click();
    await respondList('AutoLinked', [
      item('m-auto', {
        linkedTransaction: {
          id: 't-9',
          occurredOn: '2026-12-08',
          description: 'Ginásio',
          amount: 42.4,
        },
      }),
    ]);
    expect(row('m-auto')?.textContent).toContain('Ginásio');

    button(row('m-auto'), 'inbox.undoLink').click();
    await settle();
    http.expectOne('/api/inbox/m-auto/unlink').flush(null);
    await respondList('AutoLinked', []);
  });

  it('shows the empty state when nothing waits', async () => {
    await open([]);

    expect(el().textContent).toContain('inbox.empty.New');
    expect(() => button(null, 'inbox.confirmAll')).toThrow();
  });

  it('shows an error with a retry when the list fails to load', async () => {
    fixture = TestBed.createComponent(InboxComponent);
    await settle();
    http.expectOne((r) => r.url === '/api/categories').flush(categories);
    await settle();
    http
      .expectOne((r) => r.url === '/api/inbox')
      .flush({ title: 'boom' }, { status: 500, statusText: 'Server Error' });
    respondSections();
    await settle();

    button(null, 'inbox.retry').click();
    await settle();
    http.expectOne((r) => r.url === '/api/inbox').flush(waiting);
    await settle();
    expect(row('m-rule')).not.toBeNull();
  });

  describe('recognised items', () => {
    const confirmed = async (id: string, url: string) => {
      button(row(id), 'inbox.confirm').click();
      await settle();
      const req = http.expectOne(url);
      req.flush({ transactionId: 't-new' });
      await respondList('New', []);
      return req.request.body;
    };

    it('confirms a salary as its entry with one press, asking for no category', async () => {
      await open([item('m-pay', { direction: 'In', suggestedCategoryId: null, match: match() })]);

      expect(row('m-pay')?.querySelector('[data-testid="inbox-match"]')).not.toBeNull();
      expect(row('m-pay')?.querySelector('#inbox-category-m-pay')).toBeNull();
      expect(await confirmed('m-pay', '/api/inbox/m-pay/confirm')).toEqual({ expectedId: 'e-1' });
    });

    it('confirms a payment as a transfer with the person', async () => {
      const person = match({ kind: 'Person', id: 'p-1', balance: 30, balanceAfter: 10 });
      await open([item('m-p', { direction: 'In', suggestedCategoryId: null, match: person })]);

      expect(await confirmed('m-p', '/api/inbox/m-p/confirm')).toEqual({
        type: 'Transfer',
        counterAccountId: 'p-1',
      });
    });

    it('links an entry already recorded by hand', async () => {
      await open([item('m-r', { match: match({ kind: 'AlreadyRecorded', id: 't-7' }) })]);

      expect(await confirmed('m-r', '/api/inbox/m-r/link')).toEqual({ transactionId: 't-7' });
    });

    it('waits for a choice between several candidates', async () => {
      const candidates = [match({ id: 'e-1' }), match({ id: 'e-2', name: 'Prémio' })];
      await open([item('m-two', { match: null, matchCandidates: candidates })]);
      expect(button(row('m-two'), 'inbox.confirm').disabled).toBe(true);

      row('m-two')?.querySelector<HTMLInputElement>('input[value="e-2"]')?.click();
      await settle();

      expect(await confirmed('m-two', '/api/inbox/m-two/confirm')).toEqual({ expectedId: 'e-2' });
    });

    it('asks for the exchange rate of a recognised item in another currency', async () => {
      await open([item('m-fx', { currency: 'USD', match: match() })]);
      expect(button(row('m-fx'), 'inbox.confirm').disabled).toBe(true);

      type(row('m-fx'), '0,9');
      await settle();

      expect(await confirmed('m-fx', '/api/inbox/m-fx/confirm')).toEqual({
        expectedId: 'e-1',
        fxRate: 0.9,
      });
    });

    it('opens and closes Change', async () => {
      await open([item('m-c', { match: match() })]);
      const change = button(row('m-c'), 'inbox.change');
      expect(change.getAttribute('aria-expanded')).toBe('false');

      change.click();
      await settle();
      http.expectOne('/api/inbox/m-c/options').flush({ entries: [], people: [] });
      http.expectOne((r) => r.url === '/api/accounts').flush([]);
      await settle();
      expect(change.getAttribute('aria-expanded')).toBe('true');
      button(row('m-c'), 'common.cancel').click();
      await settle();

      expect(row('m-c')?.querySelector('app-inbox-change')).toBeNull();
    });
  });

  const recurringRow = (id: string) => el().querySelector<HTMLElement>(`[data-expected="${id}"]`);
  const interestRow = (id: string) => el().querySelector<HTMLElement>(`[data-interest="${id}"]`);
  const type = (scope: HTMLElement | null, value: string) => {
    const input = scope?.querySelector('input');
    if (!input) throw new Error('No amount input');
    input.value = value;
    input.dispatchEvent(new Event('input'));
  };

  describe('recurring section', () => {
    it('lists entries due today or before, then the ones coming up', async () => {
      await open([], {
        expected: [recurring('late', -3), recurring('today', 0), recurring('soon', 1)],
      });

      const due = el().querySelector('[data-section="recurring-due"]');
      const upcoming = el().querySelector('[data-section="recurring-upcoming"]');
      const ids = (scope: Element | null) =>
        [...(scope?.querySelectorAll('[data-expected]') ?? [])].map((r) =>
          r.getAttribute('data-expected'),
        );
      expect(due?.textContent).toContain('inbox.sections.recurring');
      expect(ids(due)).toEqual(['late', 'today']);
      expect(upcoming?.textContent).toContain('inbox.sections.upcoming');
      expect(ids(upcoming)).toEqual(['soon']);
    });

    it('confirms an entry with the amount typed', async () => {
      await open([], { expected: [recurring('water', 0)] });

      type(recurringRow('water'), '41,20');
      button(recurringRow('water'), 'recurring.confirm').click();
      await settle();

      const req = http.expectOne('/api/expected/water/confirm');
      expect(req.request.body).toEqual({ amount: 41.2 });
      req.flush({ transactionId: 't-new' });
      await respondList('New', []);
      expect(recurringRow('water')).toBeNull();
    });

    it('confirms and skips an entry that is only coming up', async () => {
      await open([], { expected: [recurring('a', 2), recurring('b', 4)] });

      button(recurringRow('a'), 'recurring.confirm').click();
      await settle();
      http.expectOne('/api/expected/a/confirm').flush({ transactionId: 't-new' });
      await respondList('New', [], { expected: [recurring('b', 4)] });

      button(recurringRow('b'), 'recurring.skip').click();
      await settle();
      http.expectOne('/api/expected/b/skip').flush(null);
      await respondList('New', []);
      expect(recurringRow('b')).toBeNull();
    });
  });

  describe('entries the bank brings', () => {
    it('lets a waiting entry only be skipped', async () => {
      await open([], { expected: [recurring('rent', 0, { state: 'WaitingForBank' })] });

      const section = el().querySelector('[data-section="recurring-waiting"]');
      expect(section?.textContent).toContain('inbox.sections.waiting');
      expect(section?.querySelector('input')).toBeNull();
      expect(section?.querySelectorAll('button')).toHaveLength(1);
      expect(el().querySelector('[data-section="recurring-due"]')).toBeNull();
      expect(el().textContent).not.toContain('inbox.empty.New');

      button(recurringRow('rent'), 'recurring.skip').click();
      await settle();
      http.expectOne('/api/expected/rent/skip').flush(null);
      await respondList('New', []);
      expect(el().textContent).toContain('inbox.empty.New');
    });

    it('lets an entry the bank never brought be recorded by hand', async () => {
      const late = recurring('gym', -9, { state: 'NotSeen', bankLastReadOn: '2026-12-24' });
      await open([], { expected: [late, recurring('tax', -9, { state: 'NotSeen' })] });

      const section = el().querySelector('[data-section="recurring-not-seen"]');
      expect(section?.textContent).toContain('inbox.sections.notSeen');
      expect(recurringRow('gym')?.textContent).toContain('inbox.bankLastRead');
      expect(recurringRow('tax')?.textContent).toContain('inbox.bankNeverRead');
      button(recurringRow('gym'), 'inbox.recordByHand').click();
      await settle();

      const req = http.expectOne('/api/expected/gym/confirm');
      expect(req.request.body).toEqual({ amount: 35.5 });
      req.flush({ transactionId: 't-new' });
      await respondList('New', []);
    });
  });

  describe('interest section', () => {
    it('confirms the estimate as it is', async () => {
      await open([], { interest: [interestMonth] });
      expect(el().textContent).toContain('interest.pendingTitle');

      button(interestRow('i-1'), 'interest.confirm').click();
      await settle();

      const req = http.expectOne('/api/interest/i-1/reconcile');
      expect(req.request.body).toEqual({});
      req.flush({ transactionId: null });
      await respondList('New', []);
      expect(interestRow('i-1')).toBeNull();
    });

    it('sends the real amount when another one is typed', async () => {
      await open([], { interest: [interestMonth] });

      type(interestRow('i-1'), '3,99');
      button(interestRow('i-1'), 'interest.confirm').click();
      await settle();

      const req = http.expectOne('/api/interest/i-1/reconcile');
      expect(req.request.body).toEqual({ amount: 3.99 });
      req.flush({ transactionId: null });
      await respondList('New', []);
    });
  });

  describe('loan instalments section', () => {
    const loanRow = (id: string) => el().querySelector<HTMLElement>(`[data-instalment="${id}"]`);
    const due = (...items: NotificationItem[]) => TestBed.inject(Notifications).items.set(items);

    it('lists each instalment due with its loan, number, date and amount', async () => {
      const i18n = TestBed.inject(TranslateService);
      i18n.setTranslation('en', { inbox: { instalment: 'Instalment {{number}}' } });
      i18n.use('en');
      due(instalment('car', 7), instalment('house', 31, 421.6));
      await open([]);

      expect(el().textContent).toContain('inbox.sections.loans');
      const car = loanRow('loan:car:7')?.textContent;
      expect(car).toContain('Crédito car');
      expect(car).toContain('Instalment 7');
      expect(car).toContain('24');
      expect(car).toContain('197');
      expect(loanRow('loan:house:31')?.textContent).toContain('421');
      expect(el().textContent).not.toContain('inbox.empty.New');
    });

    it('books an instalment and lowers the badge by one', async () => {
      due(instalment('car', 7), instalment('house', 31));
      await open([]);
      const notifications = TestBed.inject(Notifications);
      expect(notifications.inboxCount()).toBe(2);

      button(loanRow('loan:car:7'), 'loans.book').click();
      await settle();

      const req = http.expectOne('/api/loans/car/instalments/7/book');
      expect(req.request.method).toBe('POST');
      req.flush(null);
      await respondList('New', []);
      expect(loanRow('loan:car:7')).toBeNull();
      expect(loanRow('loan:house:31')).not.toBeNull();
      expect(notifications.inboxCount()).toBe(1);
    });

    it('skips an instalment, and hides when none is left', async () => {
      due(instalment('car', 7));
      await open([]);

      button(loanRow('loan:car:7'), 'loans.skip').click();
      await settle();

      http.expectOne('/api/loans/car/instalments/7/skip').flush(null);
      await respondList('New', []);
      expect(el().querySelector('[data-section="loans"]')).toBeNull();
      expect(el().textContent).toContain('inbox.empty.New');
    });
  });

  it('hides the sections that have nothing', async () => {
    await open(waiting);

    expect(el().querySelector('[data-section^="recurring"]')).toBeNull();
    expect(el().querySelector('[data-section="interest"]')).toBeNull();
    expect(el().querySelector('[data-section="loans"]')).toBeNull();
    expect(el().textContent).not.toContain('inbox.empty.New');
  });

  it.each<[string, Waiting]>([
    ['a due recurring entry', { expected: [recurring('due', 0)] }],
    ['a recurring entry coming up', { expected: [recurring('soon', 5)] }],
    ['an interest month', { interest: [interestMonth] }],
  ])('does not say the inbox is empty while there is %s', async (_, others) => {
    await open([], others);

    expect(el().textContent).not.toContain('inbox.empty.New');
  });

  it('shows the other sections only in the tab to review', async () => {
    await open([], { expected: [recurring('due', 0)], interest: [interestMonth] });

    tab('Ignored').click();
    await respondList('Ignored', []);

    expect(recurringRow('due')).toBeNull();
    expect(interestRow('i-1')).toBeNull();
    expect(el().textContent).toContain('inbox.empty.Ignored');
  });

  it('offers a retry instead of an empty inbox when a section fails to load', async () => {
    fixture = TestBed.createComponent(InboxComponent);
    await settle();
    http.expectOne((r) => r.url === '/api/categories').flush(categories);
    http.expectOne((r) => r.url === '/api/inbox').flush([]);
    http.expectOne('/api/interest/pending').flush([]);
    http
      .expectOne('/api/expected')
      .flush({ title: 'boom' }, { status: 500, statusText: 'Server Error' });
    await settle();
    expect(el().textContent).not.toContain('inbox.empty.New');

    button(null, 'inbox.retry').click();
    await settle();
    http.expectOne('/api/expected').flush([recurring('due', 0)]);
    await settle();
    expect(recurringRow('due')).not.toBeNull();
  });
});

describe('inbox notification', () => {
  const note = (over: Partial<NotificationItem>): NotificationItem => ({
    id: 'inbox:abc',
    kind: 'InboxItems',
    severity: 'Info',
    date: '2026-12-10',
    link: '/inbox',
    targetId: null,
    args: { count: 3 },
    actions: [],
    ...over,
  });

  it('gives the menu badge the number of waiting movements', () => {
    expect(inboxCount([note({})])).toBe(3);
    expect(inboxCount([note({ kind: 'GoalReached', args: { name: 'x' } })])).toBe(0);
    expect(inboxCount([])).toBe(0);
  });

  it('describes the waiting movements', () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideTranslateService()],
    });
    const [title, detail] = TestBed.inject(Notifications).describe(note({}), (key, params) =>
      params ? `${key} ${JSON.stringify(params)}` : key,
    );
    expect(title).toBe('notifications.inboxItems {"count":3}');
    expect(detail).toBe('notifications.inboxDetail');
  });
});
