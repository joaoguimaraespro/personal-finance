import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideTranslateService } from '@ngx-translate/core';
import { beforeAll, beforeEach, describe, expect, it } from 'vitest';
import type { Transaction } from '../../core/models';
import { TransactionsComponent } from './transactions';

function adjustment(raisesBalance: boolean): Transaction {
  return {
    id: 'adjustment',
    type: 'BalanceAdjustment',
    raisesBalance,
    occurredOn: '2026-12-25',
    amount: 30,
    currency: 'EUR',
    fxRate: 1,
    baseAmount: 30,
    accountId: 'linked',
    accountName: 'Conta linked',
    counterAccountId: null,
    counterAccountName: null,
    categoryId: null,
    categoryKey: null,
    categoryName: null,
    nature: null,
    bucketId: null,
    bucketName: null,
    goalId: null,
    description: null,
    notes: null,
    source: 'Manual',
    editable: false,
    createdAtUtc: '2026-12-26T08:00:00Z',
    updatedAtUtc: '2026-12-26T08:00:00Z',
    flow: 'Movement',
    asset: null,
    splits: [],
  };
}

describe('Transactions: a balance adjustment', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<TransactionsComponent>;

  beforeAll(() => {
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

  async function open(t: Transaction): Promise<HTMLElement> {
    fixture = TestBed.createComponent(TransactionsComponent);
    for (let i = 0; i < 3; i++) {
      fixture.detectChanges();
      await new Promise((r) => setTimeout(r));
      http
        .match(() => true)
        .filter((r) => !r.cancelled)
        .forEach((r) =>
          r.flush(
            r.request.url === '/api/transactions'
              ? { items: [t], total: 1, page: 1, pageSize: 50 }
              : [],
          ),
        );
    }
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
    return fixture.nativeElement;
  }

  it.each([
    [true, /\+.*30[.,]00/],
    [false, /−.*30[.,]00/],
  ])('is labelled and signed by its direction (raises: %s)', async (raises, amount) => {
    const row = (await open(adjustment(raises))).querySelector('li');

    expect(row?.textContent).toContain('type.BalanceAdjustment');
    expect(row?.textContent).toMatch(amount);
  });

  it('can be deleted but not edited', async () => {
    const page = await open(adjustment(true));

    expect(page.querySelector('[aria-label="common.delete"]')).not.toBeNull();
    expect(page.querySelector('[aria-label="common.edit"]')).toBeNull();
  });
});
