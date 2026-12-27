import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideTranslateService, TranslateService } from '@ngx-translate/core';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { Confirm } from '../../core/confirm';
import type { Account } from '../../core/models';
import { AccountsComponent } from './accounts';

function account(id: string, over: Partial<Account> = {}): Account {
  return {
    id,
    name: `Conta ${id}`,
    kind: 'Bank',
    currency: 'EUR',
    institution: 'Banco Demo',
    identifierMasked: null,
    openingBalance: 0,
    openingBalanceOn: '2026-01-01',
    balance: 1250,
    isManual: true,
    isLiability: false,
    archived: false,
    bankBalanceOn: null,
    recordsDifference: null,
    ...over,
  };
}

const linked = account('linked', { bankBalanceOn: '2026-12-25', recordsDifference: 30 });

describe('Accounts: the bank balance of a linked account', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<AccountsComponent>;
  let listed: Account[];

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
    const i18n = TestBed.inject(TranslateService);
    i18n.setTranslation('en', {
      accounts: {
        bankBalanceOn: 'Bank balance on {{date}}',
        recordsDifference: 'Difference vs your records: {{amount}}',
        adjustAsk: '{{name}} {{amount}} {{date}}',
      },
    });
    i18n.use('en');
  });

  const el = (): HTMLElement => fixture.nativeElement;
  const text = (testId: string) =>
    el().querySelector(`[data-testid="${testId}"]`)?.textContent?.trim() ?? null;
  const adjust = () => el().querySelector<HTMLButtonElement>('[data-testid="adjust-to-bank"]');

  async function settle(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      fixture.detectChanges();
      await new Promise((r) => setTimeout(r));
      http
        .match((r) => r.method === 'GET')
        .filter((r) => !r.cancelled)
        .forEach((r) =>
          r.flush(
            r.request.url === '/api/accounts'
              ? listed
              : r.request.url === '/api/portfolio/summary'
                ? { accounts: [] }
                : [],
          ),
        );
    }
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
  }

  async function open(...accounts: Account[]): Promise<void> {
    listed = accounts;
    fixture = TestBed.createComponent(AccountsComponent);
    await settle();
  }

  it('shows no date, difference or Adjust on an account without a reading', async () => {
    await open(account('plain'));

    expect(el().textContent).toContain('Conta plain');
    expect(text('bank-balance-on')).toBeNull();
    expect(text('records-difference')).toBeNull();
    expect(adjust()).toBeNull();
  });

  it('shows only the date when the records agree with the bank', async () => {
    await open(account('agrees', { bankBalanceOn: '2026-12-25' }));

    expect(text('bank-balance-on')).toMatch(/^Bank balance on .*2026/);
    expect(text('records-difference')).toBeNull();
    expect(adjust()).toBeNull();
  });

  it('shows the signed difference and offers Adjust', async () => {
    await open(linked);

    expect(text('records-difference')).toMatch(/^Difference vs your records: \+.*30[.,]00/);
    expect(adjust()).not.toBeNull();
  });

  it('shows records above the bank as a negative difference', async () => {
    await open(account('over', { bankBalanceOn: '2026-12-25', recordsDifference: -9.45 }));

    expect(text('records-difference')).toMatch(/[-−].*9[.,]45/);
  });

  it('offers no Adjust on an archived account', async () => {
    await open({ ...linked, archived: true });
    el().querySelector<HTMLInputElement>('input[type="checkbox"]')?.click();
    await settle();

    expect(text('records-difference')).not.toBeNull();
    expect(adjust()).toBeNull();
  });

  it('keeps the sign and the amount on the same line, on the card and in the question', async () => {
    const ask = vi.spyOn(TestBed.inject(Confirm), 'ask').mockResolvedValue(false);
    await open(linked);
    adjust()?.click();
    await settle();

    expect(text('records-difference')).toContain('+\u2060');
    expect(ask.mock.calls[0]?.[0]).toContain('+\u2060');
  });

  it('books nothing when the confirmation is declined', async () => {
    const ask = vi.spyOn(TestBed.inject(Confirm), 'ask').mockResolvedValue(false);
    await open(linked);

    adjust()?.click();
    await settle();

    expect(ask.mock.calls[0]?.[0]).toMatch(/^Conta linked \+.*30[.,]00.*2026/);
    http.expectNone('/api/accounts/linked/adjust-to-bank');
  });

  it('adjusts after confirming, reloads the list and the difference is gone', async () => {
    vi.spyOn(TestBed.inject(Confirm), 'ask').mockResolvedValue(true);
    await open(linked);

    adjust()?.click();
    await settle();
    expect(adjust()?.disabled).toBe(true);
    listed = [{ ...linked, recordsDifference: null }];
    http
      .expectOne({ method: 'POST', url: '/api/accounts/linked/adjust-to-bank' })
      .flush({ id: 'adjustment' });
    await settle();

    expect(text('bank-balance-on')).not.toBeNull();
    expect(text('records-difference')).toBeNull();
    expect(adjust()).toBeNull();
  });
});

describe('Accounts: pending interest', () => {
  beforeAll(() => {
    globalThis.ResizeObserver ??= class {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  });

  it('leaves the interest months to confirm to the inbox', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideTranslateService(),
        provideRouter([]),
      ],
    });
    const fixture: ComponentFixture<AccountsComponent> = TestBed.createComponent(AccountsComponent);
    fixture.detectChanges();
    await new Promise((r) => setTimeout(r));

    const http = TestBed.inject(HttpTestingController);
    expect(http.match('/api/interest/pending')).toHaveLength(0);
    expect(http.match((r) => r.url === '/api/accounts')).not.toHaveLength(0);
  });
});
