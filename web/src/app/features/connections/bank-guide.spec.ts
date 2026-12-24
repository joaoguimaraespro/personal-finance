import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideTranslateService } from '@ngx-translate/core';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { BankAccount, BankConnection } from '../../core/models';
import { Toasts } from '../../core/toast';
import { BankGuideComponent } from './bank-guide';

const DAY_MS = 86_400_000;
const inDays = (days: number) => new Date(Date.now() + days * DAY_MS).toISOString().slice(0, 10);

const bankAccount = (id: string, appAccountId: string | null): BankAccount => ({
  id,
  name: 'Conta Demo',
  maskedIban: '0001',
  currency: 'EUR',
  appAccountId,
  syncFrom: '2026-09-20',
  lastBookedOn: null,
});

const connection = (over: Partial<BankConnection> = {}): BankConnection => ({
  id: 'bc-1',
  displayName: 'Banco Demo',
  bank: 'Banco Demo',
  country: 'PT',
  provider: 'EnableBanking',
  status: 'Active',
  consentExpiresOn: inDays(120),
  lastSync: null,
  lastError: null,
  accounts: [bankAccount('ba-1', 'acc-1')],
  ...over,
});

const KEY_STEPS = ['account', 'application', 'privateKey', 'keys'];

describe('BankGuideComponent', () => {
  let fixture: ComponentFixture<BankGuideComponent>;
  const writeText = vi.fn<(text: string) => Promise<void>>();
  const toasts = { show: vi.fn(), error: vi.fn() };
  const el = (): HTMLElement => fixture.nativeElement;

  beforeEach(() => {
    writeText.mockReset().mockResolvedValue();
    toasts.show.mockReset();
    vi.stubGlobal('navigator', { clipboard: { writeText } });
    TestBed.configureTestingModule({
      providers: [provideTranslateService(), { provide: Toasts, useValue: toasts }],
    });
  });

  afterEach(() => vi.unstubAllGlobals());

  const show = (configured: boolean, connections: BankConnection[]) => {
    fixture.componentRef.setInput('configured', configured);
    fixture.componentRef.setInput('connections', connections);
    fixture.detectChanges();
  };

  const open = (configured: boolean, connections: BankConnection[] = []) => {
    fixture = TestBed.createComponent(BankGuideComponent);
    show(configured, connections);
  };

  const steps = () => [...el().querySelectorAll<HTMLElement>('[data-step]')];
  const done = () =>
    steps()
      .filter((s) => s.dataset['done'] === 'true')
      .map((s) => s.dataset['step']);
  const isOpen = () => el().querySelector('details')?.open;

  it('lists every step in order, none done, on a fresh installation', () => {
    open(false);

    expect(steps().map((s) => s.dataset['step'])).toEqual([
      'account',
      'application',
      'privateKey',
      'activate',
      'keys',
      'link',
      'map',
      'renew',
      'statement',
    ]);
    expect(done()).toEqual([]);
    expect(isOpen()).toBe(true);
  });

  it('ticks the steps the saved keys prove, and not the activation', () => {
    open(true);

    expect(done()).toEqual(KEY_STEPS);
    expect(isOpen()).toBe(true);
  });

  it('does not count a consent that was never completed as a linked bank', () => {
    open(true, [connection({ status: 'Pending', consentExpiresOn: null, accounts: [] })]);

    expect(done()).toEqual(KEY_STEPS);
    expect(isOpen()).toBe(true);
  });

  it('ticks every step once a real bank is linked and mapped, and collapses', () => {
    open(true, [connection()]);

    expect(done()).toEqual([
      'account',
      'application',
      'privateKey',
      'activate',
      'keys',
      'link',
      'map',
      'renew',
    ]);
    expect(isOpen()).toBe(false);
  });

  it('keeps the mapping step open while one account has no app account', () => {
    open(true, [
      connection({ accounts: [bankAccount('ba-1', 'acc-1'), bankAccount('ba-2', null)] }),
    ]);

    expect(done()).toContain('link');
    expect(done()).not.toContain('map');
  });

  it('does not take the demo bank as proof of an activated application', () => {
    open(false, [connection({ provider: 'Demo' })]);

    expect(done()).toEqual(['link', 'map', 'renew']);
  });

  it('asks for the renewal again when a consent is about to expire or needs attention', () => {
    open(true, [connection({ consentExpiresOn: inDays(10) })]);
    expect(done()).not.toContain('renew');

    show(true, [connection({ status: 'NeedsAttention' })]);
    expect(done()).not.toContain('renew');
  });

  it('collapses when the first bank is linked, and stays open when opened again', () => {
    open(true);
    show(true, [connection()]);
    expect(isOpen()).toBe(false);

    const details = el().querySelector('details');
    if (!details) throw new Error('No guide');
    details.open = true;
    details.dispatchEvent(new Event('toggle'));
    show(true, [connection({ displayName: 'Renamed' })]);

    expect(isOpen()).toBe(true);
  });

  it('copies the redirect URL of this installation', async () => {
    open(false);
    const url = `${location.origin}/connections/bank-callback`;

    expect(el().querySelector('[data-redirect-url]')?.textContent?.trim()).toBe(url);
    el().querySelector<HTMLButtonElement>('[data-copy-redirect]')?.click();
    await new Promise((r) => setTimeout(r));

    expect(writeText).toHaveBeenCalledWith(url);
    expect(toasts.show).toHaveBeenCalledWith('ai.copied', 'info');
  });

  it('says so when the browser refuses the copy', async () => {
    writeText.mockRejectedValue(new Error('denied'));
    open(false);

    el().querySelector<HTMLButtonElement>('[data-copy-redirect]')?.click();
    await new Promise((r) => setTimeout(r));

    expect(toasts.show).toHaveBeenCalledWith('ai.copyFailed', 'error');
  });
});
