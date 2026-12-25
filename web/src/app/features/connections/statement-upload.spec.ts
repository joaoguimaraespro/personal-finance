import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideTranslateService } from '@ngx-translate/core';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { StatementPreview } from '../../core/models';
import { StatementUploadComponent } from './statement-upload';

const PREVIEW = '/api/banks/statements/preview';
const IMPORT = '/api/banks/statements/import';

const row = (description: string, status: StatementPreview['rows'][number]['status']) => ({
  bookedOn: '2026-03-02',
  description,
  amount: 23.45,
  currency: 'EUR',
  direction: 'Out' as const,
  status,
});

const preview: StatementPreview = {
  bank: 'Revolut',
  rows: [row('Supermercado Exemplo', 'New'), row('Cafe Exemplo', 'Known')],
  new: 1,
  alreadyKnown: 1,
};

describe('StatementUploadComponent', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<StatementUploadComponent>;
  const closed = vi.fn<() => void>();

  beforeAll(() => {
    Element.prototype.scrollIntoView ??= () => {};
    globalThis.ResizeObserver ??= class {
      observe() {}
      unobserve() {}
      disconnect() {}
    };
  });

  const settle = async () => {
    fixture.detectChanges();
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
  };

  beforeEach(async () => {
    closed.mockReset();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideTranslateService()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(StatementUploadComponent);
    fixture.componentRef.setInput('open', true);
    fixture.componentRef.setInput('accounts', [
      { value: 'acc-current', label: 'Conta à ordem' },
      { value: 'acc-savings', label: 'Poupança' },
    ]);
    fixture.componentInstance.closed.subscribe(closed);
    await settle();
  });

  afterEach(() => http.verify());

  const text = () => document.querySelector('hlm-dialog-content')?.textContent ?? '';

  const submit = () => {
    const button = document.querySelector<HTMLButtonElement>('[data-testid="statement-import"]');
    if (!button) throw new Error('No import button');
    return button;
  };

  const pickAccount = async (label: string) => {
    document.querySelector<HTMLButtonElement>('#statement-account')?.click();
    await settle();
    const option = [...document.querySelectorAll<HTMLElement>('[role=option]')].find((o) =>
      o.textContent?.trim().startsWith(label),
    );
    if (!option) throw new Error(`No option "${label}"`);
    option.click();
    await settle();
  };

  const pickFile = async (name = 'statement.csv') => {
    const input = document.querySelector<HTMLInputElement>('input[type=file]');
    if (!input) throw new Error('No file input');
    const file = new File(['Type,Product'], name, { type: 'text/csv' });
    Object.defineProperty(input, 'files', { value: [file], configurable: true });
    input.dispatchEvent(new Event('change'));
    await settle();
    return file;
  };

  it('previews the file for the chosen account, new against already known', async () => {
    const file = await pickFile();
    expect(text()).toContain('statement.csv');
    http.expectNone(PREVIEW);
    expect(submit().disabled).toBe(true);

    await pickAccount('Conta à ordem');
    const req = http.expectOne(PREVIEW);
    const form: unknown = req.request.body;
    if (!(form instanceof FormData)) throw new Error('Not a form');
    expect(form.get('appAccountId')).toBe('acc-current');
    expect(form.get('file')).toEqual(file);
    req.flush(preview);
    await settle();

    expect(text()).toContain('Revolut');
    const rows = [...document.querySelectorAll('[data-statement-row]')];
    expect(rows.map((r) => r.getAttribute('data-statement-row'))).toEqual(['New', 'Known']);
    expect(rows[0].textContent).toContain('Supermercado Exemplo');
    expect(rows[1].textContent).toContain('banks.statement.status.Known');
    expect(submit().disabled).toBe(false);
  });

  it('sends the same file and account to the inbox and closes', async () => {
    await pickFile();
    await pickAccount('Conta à ordem');
    http.expectOne(PREVIEW).flush(preview);
    await settle();

    submit().click();
    await settle();
    const req = http.expectOne(IMPORT);
    const form: unknown = req.request.body;
    if (!(form instanceof FormData)) throw new Error('Not a form');
    expect(form.get('appAccountId')).toBe('acc-current');
    req.flush({ added: 1, linked: 0, skipped: 1 });
    await settle();

    expect(closed).toHaveBeenCalledOnce();
  });

  it('has nothing to import when every movement is already known', async () => {
    await pickFile();
    await pickAccount('Conta à ordem');
    http
      .expectOne(PREVIEW)
      .flush({ ...preview, rows: [row('Cafe Exemplo', 'Known')], new: 0, alreadyKnown: 1 });
    await settle();

    expect(text()).toContain('banks.statement.nothingNew');
    expect(submit().disabled).toBe(true);
  });

  it('explains an unsupported file and lets the owner choose another', async () => {
    await pickAccount('Conta à ordem');
    await pickFile('outro-banco.csv');
    http.expectOne(PREVIEW).flush(
      {
        title: 'BankStatement.UnsupportedFormat',
        detail: 'This statement format is not supported yet.',
        code: 'BankStatement.UnsupportedFormat',
      },
      { status: 400, statusText: 'Bad Request' },
    );
    await settle();

    const alert = document.querySelector('hlm-dialog-content [role=alert]');
    expect(alert?.textContent).toContain('banks.statement.errors.unsupported');
    expect(submit().disabled).toBe(true);

    await pickFile('revolut.csv');
    http.expectOne(PREVIEW).flush(preview);
    await settle();
    expect(document.querySelector('hlm-dialog-content [role=alert]')).toBeNull();
    expect(submit().disabled).toBe(false);
  });

  it('previews again when the account changes', async () => {
    await pickFile();
    await pickAccount('Conta à ordem');
    http.expectOne(PREVIEW).flush(preview);
    await settle();

    await pickAccount('Poupança');
    const req = http.expectOne(PREVIEW);
    expect(submit().disabled).toBe(true);
    const form: unknown = req.request.body;
    if (!(form instanceof FormData)) throw new Error('Not a form');
    expect(form.get('appAccountId')).toBe('acc-savings');
    req.flush(preview);
    await settle();
  });

  it('keeps the dialog open when the import fails', async () => {
    await pickFile();
    await pickAccount('Conta à ordem');
    http.expectOne(PREVIEW).flush(preview);
    await settle();

    submit().click();
    await settle();
    http
      .expectOne(IMPORT)
      .flush({ detail: 'Try again' }, { status: 503, statusText: 'Unavailable' });
    await settle();

    expect(closed).not.toHaveBeenCalled();
    expect(document.querySelector('hlm-dialog-content [role=alert]')?.textContent).toContain(
      'Try again',
    );
  });
});
