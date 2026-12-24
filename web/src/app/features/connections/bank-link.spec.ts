import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { provideTranslateService } from '@ngx-translate/core';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { Confirm } from '../../core/confirm';
import { Account, BankConnection, BankInstitution, BankProvider } from '../../core/models';
import { BankCallbackComponent } from './bank-callback';
import { BankRedirect, BankSectionComponent } from './bank-link';

function account(id: string, name: string, over: Partial<Account> = {}): Account {
  return {
    id,
    name,
    kind: 'Bank',
    currency: 'EUR',
    institution: 'Banco Demo',
    identifierMasked: null,
    openingBalance: 0,
    openingBalanceOn: '2026-01-01',
    balance: 0,
    isManual: true,
    isLiability: false,
    archived: false,
    ...over,
  };
}

const appAccounts: Account[] = [
  account('acc-current', 'Conta à ordem'),
  account('acc-broker', 'Corretora', { kind: 'Broker' }),
];

function connection(id: string, over: Partial<BankConnection> = {}): BankConnection {
  return {
    id,
    displayName: 'Banco Demo',
    bank: 'Banco Demo',
    country: 'PT',
    provider: 'Demo',
    status: 'Active',
    consentExpiresOn: '2027-06-01',
    lastSync: '2026-12-19T08:00:00Z',
    lastError: null,
    accounts: [
      {
        id: 'ba-1',
        name: 'Conta Demo',
        maskedIban: '0001',
        currency: 'EUR',
        appAccountId: null,
        syncFrom: '2026-09-20',
        lastBookedOn: null,
      },
    ],
    ...over,
  };
}

const institutions: BankInstitution[] = [
  { name: 'Banco Demo', country: 'PT', logo: null, maxConsentDays: 180 },
  { name: 'Outro Banco Demo', country: 'PT', logo: null, maxConsentDays: 90 },
];

describe('Bank link', () => {
  let http: HttpTestingController;
  const redirect = { go: vi.fn<(url: string) => void>() };

  beforeAll(() => {
    Element.prototype.scrollIntoView ??= () => {};
    globalThis.ResizeObserver ??= class {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  });

  beforeEach(() => {
    redirect.go.mockReset();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideTranslateService(),
        provideRouter([]),
        { provide: BankRedirect, useValue: redirect },
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  const settle = async (fixture: ComponentFixture<unknown>) => {
    fixture.detectChanges();
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
  };

  const button = (scope: ParentNode, text: string) => {
    const found = [...scope.querySelectorAll<HTMLButtonElement>('button')].find(
      (b) => b.textContent?.trim() === text || b.getAttribute('aria-label') === text,
    );
    if (!found) throw new Error(`No button "${text}"`);
    return found;
  };

  const type = (input: HTMLInputElement | HTMLTextAreaElement | null, value: string) => {
    if (!input) throw new Error('No input');
    input.value = value;
    input.dispatchEvent(new Event('input'));
  };

  describe('BankSectionComponent', () => {
    let fixture: ComponentFixture<BankSectionComponent>;
    const el = (): HTMLElement => fixture.nativeElement;
    const card = (id: string) => el().querySelector<HTMLElement>(`[data-bank-connection="${id}"]`);

    const respondConnections = async (list: BankConnection[]) => {
      await settle(fixture);
      http.expectOne('/api/banks/connections').flush(list);
      await settle(fixture);
    };

    async function open(
      list: BankConnection[] = [connection('bc-1')],
      provider: BankProvider = { configured: true, applicationId: 'demo-app' },
      mapConnection?: string,
    ) {
      fixture = TestBed.createComponent(BankSectionComponent);
      if (mapConnection) fixture.componentRef.setInput('mapConnection', mapConnection);
      await settle(fixture);
      http.expectOne('/api/banks/provider').flush(provider);
      http.expectOne((r) => r.url === '/api/accounts').flush(appAccounts);
      await respondConnections(list);
    }

    const choose = async (selectId: string, label: string) => {
      document.querySelector<HTMLButtonElement>(`#${selectId}`)?.click();
      await settle(fixture);
      const option = [...document.querySelectorAll<HTMLElement>('[role=option]')].find((o) =>
        o.textContent?.trim().startsWith(label),
      );
      if (!option) throw new Error(`No option "${label}"`);
      option.click();
      await settle(fixture);
    };

    it('shows the setup guide open until a bank is linked', async () => {
      await open([], { configured: false, applicationId: null });

      expect(el().querySelector<HTMLDetailsElement>('app-bank-guide details')?.open).toBe(true);
    });

    it('keeps the setup guide collapsed once a bank is linked', async () => {
      await open();

      expect(el().querySelector<HTMLDetailsElement>('app-bank-guide details')?.open).toBe(false);
    });

    it('asks for the provider keys when they are not set and saves them write-only', async () => {
      await open([], { configured: false, applicationId: null });

      expect(el().textContent).toContain('banks.providerMissing');
      button(el(), 'banks.providerKeys').click();
      await settle(fixture);
      type(document.querySelector<HTMLInputElement>('#bank-app-id'), 'demo-application');
      type(document.querySelector<HTMLTextAreaElement>('#bank-key'), 'local-only-demo-key');
      await settle(fixture);
      expect(button(document, 'common.save').disabled).toBe(false);
      button(document, 'common.save').click();
      await settle(fixture);

      const req = http.expectOne('/api/banks/provider');
      expect(req.request.method).toBe('PUT');
      expect(req.request.body).toEqual({
        applicationId: 'demo-application',
        privateKeyPem: 'local-only-demo-key',
      });
      req.flush(null);
      await settle(fixture);
      http
        .expectOne('/api/banks/provider')
        .flush({ configured: true, applicationId: 'demo-application' });
      await settle(fixture);
      expect(el().textContent).not.toContain('banks.providerMissing');
    });

    it('chooses a bank and sends the owner to its consent page', async () => {
      await open([]);

      button(el(), 'banks.link').click();
      await settle(fixture);
      http.expectOne('/api/banks/institutions?country=PT').flush(institutions);
      await settle(fixture);
      document.querySelector<HTMLButtonElement>('[data-institution="Outro Banco Demo"]')?.click();
      await settle(fixture);
      expect(document.querySelector<HTMLInputElement>('#bank-name')?.value).toBe(
        'Outro Banco Demo',
      );
      type(document.querySelector<HTMLInputElement>('#bank-name'), 'Conta do dia a dia');
      button(document, 'banks.continue').click();
      await settle(fixture);

      const req = http.expectOne('/api/banks/connections');
      expect(req.request.method).toBe('POST');
      expect(req.request.body).toEqual({
        bank: 'Outro Banco Demo',
        country: 'PT',
        displayName: 'Conta do dia a dia',
      });
      req.flush({ id: 'bc-2', redirectUrl: 'https://consent.example.test/auth?x=1' });
      await settle(fixture);
      expect(redirect.go).toHaveBeenCalledWith('https://consent.example.test/auth?x=1');
    });

    it('opens the statement upload without any bank linked', async () => {
      await open([], { configured: false, applicationId: null });

      button(el(), 'banks.statement.open').click();
      await settle(fixture);

      expect(document.querySelector('#statement-account')).not.toBeNull();
    });

    it('shows each connection with its status, consent expiry and accounts', async () => {
      await open();

      const c = card('bc-1');
      expect(c?.textContent).toContain('Banco Demo');
      expect(c?.textContent).toContain('banks.status.Active');
      expect(c?.textContent).toContain('0001');
      expect(c?.textContent).toContain('banks.notMapped');
      expect(c?.querySelector('[data-expiring]')).toBeNull();
    });

    it('warns about a consent that expires within 14 days', async () => {
      const soon = new Date(Date.now() + 10 * 86_400_000).toISOString().slice(0, 10);
      await open([connection('bc-1', { consentExpiresOn: soon })]);

      expect(card('bc-1')?.querySelector('[data-expiring]')).not.toBeNull();
    });

    it('shows a connection needing attention with its error and a renew action', async () => {
      await open([
        connection('bc-1', {
          status: 'NeedsAttention',
          lastError: 'The bank consent has expired. Renew it to keep syncing.',
        }),
      ]);

      const c = card('bc-1')!;
      expect(c.textContent).toContain('banks.status.NeedsAttention');
      expect(c.textContent).toContain('The bank consent has expired.');
      expect(button(c, 'banks.syncNow').disabled).toBe(true);

      button(c, 'banks.renew').click();
      await settle(fixture);
      const req = http.expectOne('/api/banks/connections/bc-1/renew');
      expect(req.request.method).toBe('POST');
      req.flush({ redirectUrl: 'https://consent.example.test/renew' });
      await settle(fixture);
      expect(redirect.go).toHaveBeenCalledWith('https://consent.example.test/renew');
    });

    it('maps a bank account to an existing app account', async () => {
      await open();

      button(card('bc-1')!, 'banks.map').click();
      await settle(fixture);
      const options = document.querySelector('#bank-map-existing-ba-1');
      expect(options).not.toBeNull();
      await choose('bank-map-existing-ba-1', 'Conta à ordem');
      button(document, 'banks.saveMapping').click();
      await settle(fixture);

      const req = http.expectOne('/api/banks/accounts/ba-1');
      expect(req.request.method).toBe('PUT');
      expect(req.request.body).toEqual({ appAccountId: 'acc-current', syncFrom: '2026-09-20' });
      req.flush(null);
      await respondConnections([
        connection('bc-1', {
          accounts: [{ ...connection('bc-1').accounts[0], appAccountId: 'acc-current' }],
        }),
      ]);
      expect(card('bc-1')?.textContent).toContain('Conta à ordem');
    });

    it('offers only accounts a bank account can map to', async () => {
      await open();

      button(card('bc-1')!, 'banks.map').click();
      await settle(fixture);
      document.querySelector<HTMLButtonElement>('#bank-map-existing-ba-1')?.click();
      await settle(fixture);

      const labels = [...document.querySelectorAll<HTMLElement>('[role=option]')].map((o) =>
        o.textContent?.trim(),
      );
      expect(labels.some((l) => l?.startsWith('Conta à ordem'))).toBe(true);
      expect(labels.some((l) => l?.startsWith('Corretora'))).toBe(false);
    });

    it('creates a new app account from the bank account', async () => {
      await open();

      button(card('bc-1')!, 'banks.map').click();
      await settle(fixture);
      button(document, 'banks.mapNew').click();
      await settle(fixture);
      expect(document.querySelector<HTMLInputElement>('#bank-map-name-ba-1')?.value).toBe(
        'Conta Demo',
      );
      button(document, 'banks.saveMapping').click();
      await settle(fixture);

      const req = http.expectOne('/api/banks/accounts/ba-1');
      expect(req.request.body).toEqual({
        createAccount: { name: 'Conta Demo', type: 'Bank' },
        syncFrom: '2026-09-20',
      });
      req.flush(null);
      await settle(fixture);
      http
        .expectOne((r) => r.url === '/api/accounts')
        .flush([...appAccounts, account('acc-new', 'Conta Demo')]);
      await respondConnections([
        connection('bc-1', {
          accounts: [{ ...connection('bc-1').accounts[0], appAccountId: 'acc-new' }],
        }),
      ]);
      expect(card('bc-1')?.textContent).toContain('Conta Demo');
      expect(card('bc-1')?.textContent).not.toContain('banks.notMapped');
    });

    it('opens the mapping for the connection the owner just linked', async () => {
      await open([connection('bc-1')], undefined, 'bc-1');

      expect(document.querySelector('#bank-map-existing-ba-1')).not.toBeNull();
    });

    it('syncs an active connection on demand', async () => {
      await open();

      button(card('bc-1')!, 'banks.syncNow').click();
      await settle(fixture);

      const req = http.expectOne('/api/banks/connections/bc-1/sync');
      expect(req.request.method).toBe('POST');
      req.flush(null, { status: 202, statusText: 'Accepted' });
      await respondConnections([connection('bc-1')]);
    });

    it('shows the new status when a sync is refused', async () => {
      await open();

      button(card('bc-1')!, 'banks.syncNow').click();
      await settle(fixture);
      http
        .expectOne('/api/banks/connections/bc-1/sync')
        .flush({ title: 'BankConnection.NotActive' }, { status: 409, statusText: 'Conflict' });
      await respondConnections([connection('bc-1', { status: 'NeedsAttention' })]);

      expect(card('bc-1')?.textContent).toContain('banks.status.NeedsAttention');
    });

    it('pauses and resumes a connection', async () => {
      await open();

      button(card('bc-1')!, 'banks.pause').click();
      await settle(fixture);
      const pause = http.expectOne('/api/banks/connections/bc-1');
      expect(pause.request.method).toBe('PATCH');
      expect(pause.request.body).toEqual({ paused: true });
      pause.flush(null);
      await respondConnections([connection('bc-1', { status: 'Paused' })]);

      button(card('bc-1')!, 'banks.resume').click();
      await settle(fixture);
      const resume = http.expectOne('/api/banks/connections/bc-1');
      expect(resume.request.body).toEqual({ paused: false });
      resume.flush(null);
      await respondConnections([connection('bc-1')]);
    });

    it('removes a connection after confirmation', async () => {
      await open();

      button(card('bc-1')!, 'common.delete').click();
      await settle(fixture);
      TestBed.inject(Confirm).answer(true);
      await settle(fixture);

      const req = http.expectOne('/api/banks/connections/bc-1');
      expect(req.request.method).toBe('DELETE');
      req.flush(null);
      await respondConnections([]);
      expect(card('bc-1')).toBeNull();
    });

    it('keeps the connection when the removal is cancelled', async () => {
      await open();

      button(card('bc-1')!, 'common.delete').click();
      await settle(fixture);
      TestBed.inject(Confirm).answer(false);
      await settle(fixture);

      http.expectNone('/api/banks/connections/bc-1');
    });
  });

  describe('BankCallbackComponent', () => {
    let fixture: ComponentFixture<BankCallbackComponent>;
    const el = (): HTMLElement => fixture.nativeElement;

    async function open(params: { code?: string; state?: string; error?: string }) {
      fixture = TestBed.createComponent(BankCallbackComponent);
      for (const [name, value] of Object.entries(params)) {
        fixture.componentRef.setInput(name, value);
      }
      await settle(fixture);
    }

    it('posts the code and state, then opens the account mapping', async () => {
      const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
      await open({ code: 'demo-code', state: 'demo-state' });

      const req = http.expectOne('/api/banks/callback');
      expect(req.request.method).toBe('POST');
      expect(req.request.body).toEqual({ code: 'demo-code', state: 'demo-state' });
      req.flush({ id: 'bc-9' });
      await settle(fixture);

      expect(navigate).toHaveBeenCalledWith(['/connections'], {
        queryParams: { bank: 'bc-9' },
        replaceUrl: true,
      });
    });

    it('shows the error for a wrong or expired state', async () => {
      const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
      await open({ code: 'demo-code', state: 'reused-state' });

      http
        .expectOne('/api/banks/callback')
        .flush(
          { title: 'Validation', detail: 'This bank sign-in link is wrong.' },
          { status: 400, statusText: 'Bad Request' },
        );
      await settle(fixture);

      expect(el().textContent).toContain('banks.callback.invalidState');
      expect(el().querySelector('a[href="/connections"]')).not.toBeNull();
      expect(navigate).not.toHaveBeenCalled();
    });

    it('does not post when the bank sent the owner back without a code', async () => {
      await open({ error: 'access_denied', state: 'demo-state' });

      http.expectNone('/api/banks/callback');
      expect(el().textContent).toContain('banks.callback.cancelled');
    });
  });
});
