import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideTranslateService } from '@ngx-translate/core';
import { beforeAll, beforeEach, describe, expect, it } from 'vitest';
import { QuickAdd } from '../../core/data-events';
import { Transaction } from '../../core/models';
import { QuickAddComponent } from './quick-add';

const account = {
  id: 'acc-1',
  name: 'Conta Exemplo',
  kind: 'Checking',
  currency: 'EUR',
  isManual: true,
  archived: false,
};

function person(id: string, name: string) {
  return { id, name, balance: 0, owedSince: null, open: [], recent: [], isTemporary: false };
}

describe('sharing an expense in quick add', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<QuickAddComponent>;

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

  const settle = async () => {
    fixture.detectChanges();
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
  };

  async function open(people: ReturnType<typeof person>[]) {
    fixture = TestBed.createComponent(QuickAddComponent);
    TestBed.inject(QuickAdd).add();
    await settle();
    http.expectOne((r) => r.url === '/api/accounts').flush([account]);
    http.expectOne((r) => r.url === '/api/sharing').flush({ owedToYou: 0, youOwe: 0, people });
    for (const r of http.match(() => true))
      r.flush(
        r.request.url.includes('defaults')
          ? { accountId: 'acc-1', recentExpenseCategories: [], recentIncomeCategories: [] }
          : [],
      );
    await settle();
    await type('#qa-amount', '30');
    share().querySelector<HTMLInputElement>('input[type=checkbox]')?.click();
    await settle();
  }

  const share = (): HTMLElement => {
    const box = document.querySelector<HTMLElement>('[data-testid="qa-share"]');
    if (!box) throw new Error('No share picker');
    return box;
  };
  const chips = () =>
    [...share().querySelectorAll<HTMLButtonElement>('button.chip')].map((c) => ({
      name: c.textContent?.trim(),
      active: c.classList.contains('chip-active'),
    }));
  const type = async (selector: string, value: string) => {
    const input = document.querySelector<HTMLInputElement>(selector);
    if (!input) throw new Error(`No ${selector}`);
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await settle();
  };
  const add = async () => {
    share().querySelector<HTMLButtonElement>('[data-testid="qa-share-add"]')?.click();
    await settle();
  };
  const savedShares = async () => {
    document
      .querySelector<HTMLButtonElement>(
        'app-quick-add button[type=submit], form button[type=submit]',
      )
      ?.click();
    await settle();
    return http.expectOne((r) => r.method === 'POST' && r.url === '/api/transactions').request.body
      .shares;
  };

  it('turns a typed name into a chip and sends it as a new person', async () => {
    await open([]);

    await type('#qa-share-name', 'Pessoa Exemplo');
    await add();

    expect(chips()).toEqual([{ name: 'Pessoa Exemplo', active: true }]);
    expect(document.querySelector<HTMLInputElement>('#qa-share-name')?.value).toBe('');
    expect(await savedShares()).toEqual([{ newPersonName: 'Pessoa Exemplo', amount: 15 }]);
  });

  it('selects the person who already has the typed name', async () => {
    await open([person('p-1', 'Zé Exemplo'), person('p-2', 'Ana')]);

    await type('#qa-share-name', 'ze exemplo');
    await add();

    expect(chips()).toEqual([
      { name: 'Zé Exemplo', active: true },
      { name: 'Ana', active: false },
    ]);
    expect(await savedShares()).toEqual([{ personId: 'p-1', amount: 15 }]);
  });

  it('does not lose a name typed but not added when the expense is saved', async () => {
    await open([]);

    await type('#qa-share-name', 'Pessoa Exemplo');

    expect(await savedShares()).toEqual([{ newPersonName: 'Pessoa Exemplo', amount: 15 }]);
  });
});

const typed: Transaction = {
  id: 't-1',
  type: 'Expense',
  occurredOn: '2026-12-10',
  amount: 5,
  currency: 'EUR',
  fxRate: 1,
  baseAmount: 5,
  accountId: 'acc-fed',
  accountName: 'Conta Ligada',
  counterAccountId: null,
  counterAccountName: null,
  categoryId: null,
  categoryKey: null,
  categoryName: null,
  nature: 'Variable',
  bucketId: null,
  bucketName: null,
  goalId: null,
  description: null,
  notes: null,
  source: 'Manual',
  editable: true,
  createdAtUtc: '2026-12-10T10:00:00Z',
  updatedAtUtc: '2026-12-10T10:00:00Z',
  flow: 'Everyday',
  asset: null,
  splits: [],
};

describe('quick add on an account a bank feeds', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<QuickAddComponent>;
  const cash = { ...account, id: 'acc-cash', name: 'Carteira' };
  const fed = { ...account, id: 'acc-fed', name: 'Conta Ligada', fedByBank: true };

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

  const settle = async () => {
    fixture.detectChanges();
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
  };
  const notice = () => document.querySelector('[data-testid="bank-fed-notice"]');

  async function open(accountId: string, show: () => void = () => TestBed.inject(QuickAdd).add()) {
    fixture = TestBed.createComponent(QuickAddComponent);
    show();
    await settle();
    http.expectOne((r) => r.url === '/api/accounts').flush([cash, fed]);
    http.expectOne((r) => r.url === '/api/sharing').flush({ owedToYou: 0, youOwe: 0, people: [] });
    for (const r of http.match(() => true))
      r.flush(
        r.request.url.includes('defaults')
          ? { accountId, recentExpenseCategories: [], recentIncomeCategories: [] }
          : [],
      );
    await settle();
  }

  it('says the bank brings it, links to the inbox and still lets the owner save', async () => {
    await open('acc-fed');

    expect(notice()?.textContent).toContain('bankFed.notice');
    expect(notice()?.querySelector('a')?.getAttribute('href')).toBe('/inbox');
    const submit = document.querySelector<HTMLButtonElement>('form button[type=submit]');
    expect(submit?.disabled).toBe(false);
  });

  it('says nothing for cash', async () => {
    await open('acc-cash');

    expect(document.querySelector('#qa-amount')).not.toBeNull();
    expect(notice()).toBeNull();
  });

  it('says nothing while editing an entry', async () => {
    await open('acc-fed', () => TestBed.inject(QuickAdd).edit(typed));

    expect(document.querySelector('#qa-amount')).not.toBeNull();
    expect(notice()).toBeNull();
  });
});
