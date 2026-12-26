import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ApplicationRef } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideTranslateService } from '@ngx-translate/core';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { BACKGROUND } from './activity';
import { DataEvents } from './data-events';
import {
  NotificationItem,
  Notifications,
  NotificationsResponse,
  allocationPrefill,
  arrivals,
  brokerMovementPrefill,
  inboxCount,
  pruneSeen,
  unseenItems,
} from './notifications';

function item(id: string, over: Partial<NotificationItem> = {}): NotificationItem {
  return {
    id,
    kind: 'RecurringDue',
    severity: 'Info',
    date: '2026-10-05',
    link: '/recurring',
    targetId: id.split(':')[1] ?? null,
    args: { name: id, amount: 10, currency: 'EUR', overdue: false },
    actions: ['confirm', 'skip'],
    ...over,
  };
}

describe('notification seen logic', () => {
  const a = item('recurring:a');
  const b = item('recurring:b');

  it('counts only items not seen yet', () => {
    expect(unseenItems([a, b], new Set()).length).toBe(2);
    expect(unseenItems([a, b], new Set(['recurring:a'])).map((i) => i.id)).toEqual(['recurring:b']);
  });

  it('forgets seen ids of resolved items so a recurrence counts as new', () => {
    const pruned = pruneSeen(new Set(['recurring:a', 'recurring:gone']), [a, b]);
    expect([...pruned]).toEqual(['recurring:a']);
  });

  it('reports arrivals only after the first load', () => {
    expect(arrivals(null, [a, b])).toEqual([]);
    expect(arrivals(new Set(['recurring:a']), [a, b])).toEqual([b]);
  });
});

describe('inbox badge', () => {
  const bank = item('inbox:x', { kind: 'InboxItems', args: { count: 2 }, actions: [] });
  const interest = item('interest:m1', { kind: 'InterestToReconcile', actions: ['confirm'] });
  const instalment = item('loan:l1:7', { kind: 'LoanInstalmentDue' });

  it('counts each loan instalment due', () => {
    expect(inboxCount([bank, item('recurring:a'), interest, instalment])).toBe(5);
    expect(inboxCount([instalment, item('loan:l2:1', { kind: 'LoanInstalmentDue' })])).toBe(2);
  });

  it('adds up bank movements, recurring entries due and interest months', () => {
    expect(inboxCount([bank, item('recurring:a'), interest])).toBe(4);
    expect(inboxCount([item('recurring:a'), item('recurring:b')])).toBe(2);
  });

  it('leaves out what is not decided in the inbox', () => {
    expect(inboxCount([bank, item('goal:g', { kind: 'GoalReached' })])).toBe(2);
  });
});

describe('allocation prefill', () => {
  const due = (month: string, investment: boolean) =>
    item(`allocation:${month}:b1:Partial`, {
      kind: 'AllocationDue',
      targetId: 'b1',
      args: { bucket: 'ETFs', investment, month, remaining: 179.6, target: 300, partial: true },
      actions: ['record', 'skip'],
    });

  it('records what is left of an investment bucket today', () => {
    expect(
      allocationPrefill(due('2026-10', true), 'Allocation: ETFs', new Date(2026, 9, 6)),
    ).toEqual({
      type: 'InvestmentContribution',
      amount: 179.6,
      bucketId: 'b1',
      occurredOn: '2026-10-06',
      description: 'Allocation: ETFs',
    });
  });

  it("dates a past month's savings on its last day", () => {
    const p = allocationPrefill(due('2026-09', false), 'x', new Date(2026, 9, 6));
    expect(p.type).toBe('Savings');
    expect(p.occurredOn).toBe('2026-09-30');
  });
});

describe('brokerMovementPrefill', () => {
  const movement = {
    id: 'm1',
    accountId: 't212',
    broker: 'Trading 212',
    bucketId: 'b1',
    on: '2026-10-14',
  };

  it('records a deposit as a transfer from an account, the broker on the other side', () => {
    expect(
      brokerMovementPrefill({ ...movement, amount: 500, baseAmount: 500 }, 'Deposit to T212'),
    ).toEqual({
      type: 'Transfer',
      amount: 500,
      bucketId: 'b1',
      counterAccountId: 't212',
      occurredOn: '2026-10-14',
      description: 'Deposit to T212',
      brokerMovementId: 'm1',
      broker: { accountId: 't212', name: 'Trading 212', withdrawal: false },
    });
  });

  it('records a withdrawal as money moved out of the broker, in EUR', () => {
    const p = brokerMovementPrefill({ ...movement, amount: -50, baseAmount: -46.2 }, 'x');
    expect(p.type).toBe('Transfer');
    expect(p.amount).toBe(46.2);
    expect(p.broker?.withdrawal).toBe(true);
  });
});

describe('Notifications', () => {
  let http: HttpTestingController;
  let service: Notifications;

  const respond = (items: NotificationItem[]) => {
    const req = http.expectOne('/api/notifications');
    // Background polling never flashes the global loading bar.
    expect(req.request.context.get(BACKGROUND)).toBe(true);
    req.flush({ items, partial: false, generatedAtUtc: '' } satisfies NotificationsResponse);
  };
  const settle = () => new Promise((r) => setTimeout(r));

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideTranslateService()],
    });
    http = TestBed.inject(HttpTestingController);
    service = TestBed.inject(Notifications);
  });

  afterEach(() => {
    service.stop();
    http.verify();
  });

  it('badges unseen items, clears on open and remembers it across reloads', async () => {
    service.start();
    respond([
      item('recurring:a'),
      item('broker:x:needsAttention:0', {
        severity: 'Error',
        kind: 'BrokerAttention',
        actions: [],
      }),
    ]);
    await settle();
    expect(service.unseenCount()).toBe(2);
    expect(service.hasError()).toBe(true);

    service.markAllSeen();
    expect(service.unseenCount()).toBe(0);
    expect(JSON.parse(localStorage.getItem('pf.notifications.seen')!)).toHaveLength(2);

    // A new item arrives: only it counts.
    void service.refresh();
    respond([item('recurring:a'), item('recurring:b')]);
    await settle();
    expect(service.unseen().map((i) => i.id)).toEqual(['recurring:b']);
    expect(service.hasError()).toBe(false);
    // The resolved broker item is forgotten.
    expect(JSON.parse(localStorage.getItem('pf.notifications.seen')!)).toEqual(['recurring:a']);
  });

  it('refreshes when data changes', async () => {
    service.start();
    respond([]);
    await settle();
    TestBed.inject(DataEvents).bump();
    TestBed.inject(ApplicationRef).tick();
    respond([item('recurring:a')]);
    await settle();
    expect(service.items().length).toBe(1);
  });

  it('confirms inline: the item leaves at once and data views refresh', async () => {
    service.start();
    respond([item('recurring:a'), item('recurring:b')]);
    await settle();
    const version = TestBed.inject(DataEvents).version();

    const done = service.act(service.items()[0], 'confirm');
    expect(service.items().map((i) => i.id)).toEqual(['recurring:b']);
    const req = http.expectOne('/api/expected/a/confirm');
    expect(req.request.method).toBe('POST');
    req.flush({ transactionId: 't' });
    await done;
    expect(TestBed.inject(DataEvents).version()).toBe(version + 1);
    TestBed.inject(ApplicationRef).tick();
    respond([item('recurring:b')]);
  });

  it('puts the item back when the server refuses', async () => {
    service.start();
    respond([item('recurring:a')]);
    await settle();

    const done = service.act(service.items()[0], 'skip');
    expect(service.items()).toEqual([]);
    http
      .expectOne('/api/expected/a/skip')
      .flush({ title: 'Already resolved' }, { status: 409, statusText: 'Conflict' });
    await done;
    expect(service.items().map((i) => i.id)).toEqual(['recurring:a']);
  });

  it('describes a bank connection that needs attention with its reason', () => {
    const format = (key: string, params?: object) => `${key} ${JSON.stringify(params ?? {})}`;
    const bank = (reason: string) =>
      item(`bank:c1:${reason}`, {
        kind: 'BankAttention',
        severity: reason === 'expiring' ? 'Warning' : 'Error',
        link: '/connections',
        args: { name: 'Banco Demo', bank: 'Banco Demo', reason, error: null, expiresOn: null },
        actions: [],
      });

    const [title, detail] = service.describe(bank('expiring'), format);
    expect(title).toBe('notifications.bank.expiring {"name":"Banco Demo"}');
    expect(detail).toBe('notifications.bankDetail {}');
    expect(service.describe(bank('revoked'), format)[0]).toContain('notifications.bank.revoked');
  });

  it('confirms an interest estimate through reconcile', async () => {
    service.start();
    respond([item('interest:m1', { kind: 'InterestToReconcile', actions: ['confirm'] })]);
    await settle();
    const done = service.act(service.items()[0], 'confirm');
    http.expectOne('/api/interest/m1/reconcile').flush({ transactionId: null });
    await done;
    TestBed.inject(ApplicationRef).tick();
    respond([]);
  });
});
