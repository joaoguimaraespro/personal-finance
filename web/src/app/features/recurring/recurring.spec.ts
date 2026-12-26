import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideTranslateService } from '@ngx-translate/core';
import { beforeAll, beforeEach, describe, expect, it } from 'vitest';
import { RecurringComponent } from './recurring';

function person(id: string, name: string, isTemporary: boolean) {
  return { id, name, balance: 0, owedSince: null, open: [], recent: [], isTemporary };
}

describe('RecurringComponent', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<RecurringComponent>;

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
    fixture = TestBed.createComponent(RecurringComponent);
    await settle();
    http.expectOne((r) => r.url === '/api/sharing').flush({ owedToYou: 0, youOwe: 0, people });
    for (const r of http.match(() => true)) r.flush([]);
    await settle();
  }

  const click = async (text: string) => {
    const found = [...document.querySelectorAll<HTMLButtonElement>('button')].find((b) =>
      b.textContent?.includes(text),
    );
    if (!found) throw new Error(`No button "${text}"`);
    found.click();
    await settle();
  };
  const chips = () =>
    [...document.querySelectorAll('button.chip')].map((c) => c.textContent?.trim());

  it('leaves what waits for confirmation to the inbox', async () => {
    fixture = TestBed.createComponent(RecurringComponent);
    await settle();

    expect(http.match('/api/expected')).toHaveLength(0);
    expect(http.match('/api/interest/pending')).toHaveLength(0);
    expect(http.match('/api/recurring')).toHaveLength(1);
  });

  it('offers only lasting people to share a recurring expense with', async () => {
    await open([person('p-1', 'Ana', false), person('p-2', 'Pessoa Exemplo', true)]);

    await click('recurring.new');

    expect(chips()).toContain('Ana');
    expect(chips()).not.toContain('Pessoa Exemplo');
  });
});
