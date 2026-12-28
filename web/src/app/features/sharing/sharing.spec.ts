import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideTranslateService } from '@ngx-translate/core';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { SharedPerson, SharingOverview } from '../../core/models';
import { SharingComponent } from './sharing';

function person(id: string, name: string, isTemporary: boolean): SharedPerson {
  return { id, name, balance: 12.5, owedSince: '2026-12-10', open: [], recent: [], isTemporary };
}

function overview(...people: SharedPerson[]): SharingOverview {
  return { owedToYou: 25, youOwe: 0, people };
}

describe('SharingComponent', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<SharingComponent>;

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

  const respond = async (value: SharingOverview, accounts: unknown[] = []) => {
    await settle();
    http.expectOne('/api/sharing').flush(value);
    http.expectOne((r) => r.url === '/api/accounts').flush(accounts);
    await settle();
  };

  async function open(value: SharingOverview, accounts: unknown[] = []) {
    fixture = TestBed.createComponent(SharingComponent);
    await settle();
    http.expectOne((r) => r.url === '/api/categories').flush([]);
    await respond(value, accounts);
  }

  const card = (name: string): HTMLElement => {
    const cards = (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLElement>(
      '[data-testid="person-card"]',
    );
    const found = [...cards].find((c) => c.textContent?.includes(name));
    if (!found) throw new Error(`No card for ${name}`);
    return found;
  };
  const keep = (name: string) =>
    [...card(name).querySelectorAll('button')].find((b) => b.textContent?.includes('sharing.keep'));

  it('marks only one-off people, and offers to keep only them', async () => {
    await open(overview(person('p-1', 'Pessoa Exemplo', true), person('p-2', 'Ana', false)));

    expect(card('Pessoa Exemplo').textContent).toContain('sharing.oneOff');
    expect(keep('Pessoa Exemplo')).toBeDefined();
    expect(card('Ana').textContent).not.toContain('sharing.oneOff');
    expect(keep('Ana')).toBeUndefined();
  });

  it('keeps a one-off person, and the badge goes away', async () => {
    await open(overview(person('p-1', 'Pessoa Exemplo', true)));

    keep('Pessoa Exemplo')?.click();
    await settle();
    const req = http.expectOne('/api/sharing/p-1/keep');
    expect(req.request.method).toBe('POST');
    req.flush(null);
    await respond(overview(person('p-1', 'Pessoa Exemplo', false)));

    expect(card('Pessoa Exemplo').textContent).not.toContain('sharing.oneOff');
    expect(keep('Pessoa Exemplo')).toBeUndefined();
  });

  it.each([
    [true, 'sharing.received'],
    [true, 'sharing.paid'],
    [false, 'sharing.received'],
  ])('says the bank brings it when the account is fed (%s, %s)', async (fedByBank, action) => {
    const account = { id: 'acc-1', name: 'Conta Exemplo', kind: 'Bank', isManual: true, fedByBank };
    await open(overview(person('p-1', 'Pessoa Exemplo', false)), [account]);

    [...card('Pessoa Exemplo').querySelectorAll('button')]
      .find((b) => b.textContent?.includes(action))
      ?.click();
    await settle();

    expect(document.querySelector('#settle-amount')).not.toBeNull();
    expect(!!document.querySelector('[data-testid="bank-fed-notice"]')).toBe(fedByBank);
  });

  it('leaves the person as they were when keeping fails', async () => {
    await open(overview(person('p-1', 'Pessoa Exemplo', true)));

    keep('Pessoa Exemplo')?.click();
    await settle();
    http
      .expectOne('/api/sharing/p-1/keep')
      .flush({ title: 'boom' }, { status: 500, statusText: 'Server Error' });
    await settle();

    expect(card('Pessoa Exemplo').textContent).toContain('sharing.oneOff');
    expect(keep('Pessoa Exemplo')?.disabled).toBe(false);
  });
});
