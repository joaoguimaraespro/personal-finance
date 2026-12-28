import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideTranslateService } from '@ngx-translate/core';
import { afterEach, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import {
  InboxConfirmRequest,
  InboxItem,
  InboxMatch,
  InboxOptions,
  MovementDirection,
} from '../../core/models';
import { InboxChangeComponent } from './inbox-change';

const entry: InboxMatch = {
  kind: 'Recurring',
  id: 'e-1',
  name: 'Renda',
  dueOn: '2027-01-05',
  showsMonth: true,
  expectedAmount: 600,
  expectedCurrency: 'EUR',
  difference: 20,
  tolerancePercent: null,
  balance: null,
  balanceAfter: null,
};
const person: InboxMatch = {
  ...entry,
  kind: 'Person',
  id: 'p-1',
  name: 'Pessoa Exemplo',
  dueOn: null,
  balance: 30,
  balanceAfter: 10,
};

const item = (direction: MovementDirection): InboxItem => ({
  id: 'm-1',
  accountId: 'acc-1',
  accountName: 'Conta Exemplo',
  bookedOn: '2027-01-06',
  amount: 20,
  currency: 'EUR',
  direction,
  description: null,
  counterparty: null,
  suggestedType: direction === 'In' ? 'Income' : 'Expense',
  suggestedCategoryId: null,
  suggestedCounterAccountId: null,
  suggestionSource: 'None',
  isFlagged: false,
  duplicateCandidates: [],
  linkedTransaction: null,
});

const accounts = [
  { id: 'acc-1', name: 'Conta Exemplo', kind: 'Bank', archived: false },
  { id: 'acc-2', name: 'Poupança', kind: 'Savings', archived: false },
  { id: 'acc-3', name: 'Antiga', kind: 'Bank', archived: true },
];

describe('InboxChangeComponent', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<InboxChangeComponent>;
  let sent: InboxConfirmRequest[];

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
      providers: [provideHttpClient(), provideHttpClientTesting(), provideTranslateService()],
    });
    http = TestBed.inject(HttpTestingController);
    sent = [];
  });

  afterEach(() => http.verify());

  const settle = async () => {
    fixture.detectChanges();
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
  };

  async function start(direction: MovementDirection) {
    fixture = TestBed.createComponent(InboxChangeComponent);
    fixture.componentRef.setInput('item', item(direction));
    fixture.componentRef.setInput('categories', {
      Income: [{ value: 'c-gift', label: 'Presentes' }],
      Expense: [{ value: 'c-home', label: 'Casa' }],
    });
    fixture.componentInstance.confirmed.subscribe((r) => sent.push(r));
    await settle();
  }

  async function open(
    direction: MovementDirection = 'In',
    options: InboxOptions = { entries: [entry], people: [person] },
  ) {
    await start(direction);
    http.expectOne('/api/inbox/m-1/options').flush(options);
    http.expectOne((r) => r.url === '/api/accounts').flush(accounts);
    await settle();
  }

  const el = (): HTMLElement => fixture.nativeElement;
  const labels = async (selectId: string) => {
    const options = () => [...document.querySelectorAll<HTMLElement>('[role=option]')];
    if (!options().length) el().querySelector<HTMLButtonElement>(`#${selectId}`)?.click();
    await settle();
    return options();
  };
  const choose = async (selectId: string, label: string) => {
    const option = (await labels(selectId)).find((o) => o.textContent?.includes(label));
    if (!option) throw new Error(`No option "${label}"`);
    option.click();
    await settle();
  };
  const confirm = () => {
    const found = [...el().querySelectorAll('button')].find((b) =>
      b.textContent?.includes('inbox.file.confirm'),
    );
    if (!found) throw new Error('No confirm button');
    return found;
  };

  it.each<[MovementDirection, string, string, InboxConfirmRequest]>([
    ['In', 'inbox.file.entry', 'Renda', { expectedId: 'e-1' }],
    ['In', 'inbox.file.person', 'Pessoa', { type: 'Transfer', counterAccountId: 'p-1' }],
    ['In', 'inbox.file.plainIn', 'Presentes', { type: 'Income', categoryId: 'c-gift' }],
    ['In', 'inbox.file.refund', 'Casa', { type: 'Expense', categoryId: 'c-home' }],
    ['Out', 'inbox.file.plainOut', 'Casa', { type: 'Expense', categoryId: 'c-home' }],
    ['Out', 'inbox.file.transfer', 'Poupança', { type: 'Transfer', counterAccountId: 'acc-2' }],
  ])('files money %s as %s', async (direction, kind, target, request) => {
    await open(direction);
    expect(confirm().disabled).toBe(true);

    await choose('inbox-file-m-1', kind);
    expect(confirm().disabled).toBe(true);
    await choose('inbox-target-m-1', target);
    confirm().click();

    expect(sent).toEqual([request]);
  });

  it('shows the difference or the balance before confirming', async () => {
    await open();

    await choose('inbox-file-m-1', 'inbox.file.entry');
    await choose('inbox-target-m-1', 'Renda');
    expect(el().textContent).toContain('inbox.match.difference');

    await choose('inbox-file-m-1', 'inbox.file.person');
    expect(el().textContent).not.toContain('inbox.match.difference');
    await choose('inbox-target-m-1', 'Pessoa');
    expect(el().textContent).toContain('inbox.match.after');
  });

  it('offers no refund for money out, and only other open accounts for a transfer', async () => {
    await open('Out');

    const kinds = (await labels('inbox-file-m-1')).map((o) => o.textContent?.trim());
    expect(kinds).not.toContain('inbox.file.refund');
    await choose('inbox-file-m-1', 'inbox.file.transfer');
    const targets = (await labels('inbox-target-m-1')).map((o) => o.textContent?.trim());
    expect(targets).toEqual(['Poupança']);
  });

  it('says when there is no entry to choose', async () => {
    await open('In', { entries: [], people: [] });

    await choose('inbox-file-m-1', 'inbox.file.entry');

    expect(el().textContent).toContain('inbox.file.noEntries');
    expect(confirm().disabled).toBe(true);
  });

  it('can be retried when the options do not load', async () => {
    await start('In');
    http.expectOne('/api/inbox/m-1/options').flush(null, { status: 500, statusText: 'Error' });
    http.expectOne((r) => r.url === '/api/accounts').flush(accounts);
    await settle();

    [...el().querySelectorAll('button')]
      .find((b) => b.textContent?.includes('inbox.retry'))
      ?.click();
    await settle();
    http.expectOne('/api/inbox/m-1/options').flush({ entries: [entry], people: [] });
    http.expectOne((r) => r.url === '/api/accounts').flush(accounts);
    await settle();

    expect(el().querySelector('#inbox-file-m-1')).not.toBeNull();
  });
});
