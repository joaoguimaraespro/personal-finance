import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideTranslateService } from '@ngx-translate/core';
import { afterEach, beforeAll, beforeEach, describe, expect, it } from 'vitest';
import { Confirm } from '../../core/confirm';
import { Category, CategoryRule } from '../../core/models';
import { RulesComponent } from './rules';

function category(id: string, name: string, type: 'Expense' | 'Income'): Category {
  return {
    id,
    key: `custom-${id}`,
    name,
    type,
    defaultNature: null,
    parentId: null,
    isSystem: false,
    color: null,
    icon: null,
    archived: false,
    renamed: false,
  };
}

const categories: Category[] = [
  category('c-groceries', 'Supermercado', 'Expense'),
  category('c-restaurants', 'Restaurantes', 'Expense'),
  category('c-salary', 'Ordenado', 'Income'),
];

function rule(id: string, over: Partial<CategoryRule> = {}): CategoryRule {
  return {
    id,
    merchantKey: 'supermercado exemplo',
    type: 'Expense',
    categoryId: 'c-groceries',
    nature: 'Variable',
    counterAccountId: null,
    hits: 7,
    lastUsed: '2026-12-10T09:00:00Z',
    ...over,
  };
}

const rules: CategoryRule[] = [
  rule('r-1'),
  rule('r-2', {
    merchantKey: 'empresa exemplo',
    type: 'Income',
    categoryId: 'c-salary',
    nature: null,
    hits: 2,
  }),
];

describe('RulesComponent', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<RulesComponent>;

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

  afterEach(() => http.verify());

  const settle = async () => {
    fixture.detectChanges();
    await new Promise((r) => setTimeout(r));
    fixture.detectChanges();
  };

  const respondRules = async (list: CategoryRule[]) => {
    await settle();
    http.expectOne('/api/inbox/rules').flush(list);
    await settle();
  };

  const respondSettings = (aiSuggestionsEnabled = false) =>
    http
      .expectOne('/api/inbox/settings')
      .flush({ aiSuggestionsEnabled, amountTolerancePercent: 12.5, matchWindowDays: 5 });

  const respondAccounts = () => {
    const req = http.expectOne((r) => r.url === '/api/accounts');
    expect(req.request.params.get('includePeople')).toBe('true');
    req.flush([{ id: 'p-1', name: 'Pessoa Exemplo', kind: 'Person', archived: true }]);
  };

  async function open(list: CategoryRule[] = rules, aiSuggestionsEnabled = false) {
    fixture = TestBed.createComponent(RulesComponent);
    await settle();
    http.expectOne((r) => r.url === '/api/categories').flush(categories);
    respondSettings(aiSuggestionsEnabled);
    respondAccounts();
    await respondRules(list);
  }

  const aiToggle = () => el().querySelector<HTMLInputElement>('#inbox-ai-suggestions');

  const el = (): HTMLElement => fixture.nativeElement;
  const row = (id: string) => el().querySelector<HTMLElement>(`[data-rule="${id}"]`);
  const button = (scope: HTMLElement | null, text: string) => {
    const found = [...(scope ?? el()).querySelectorAll<HTMLButtonElement>('button')].find(
      (b) => b.textContent?.trim() === text || b.getAttribute('aria-label') === text,
    );
    if (!found) throw new Error(`No button "${text}"`);
    return found;
  };
  const choose = async (selectId: string, label: string) => {
    el().querySelector<HTMLButtonElement>(`#${selectId}`)?.click();
    await settle();
    const option = [...document.querySelectorAll<HTMLElement>('[role=option]')].find(
      (o) => o.textContent?.trim() === label,
    );
    if (!option) throw new Error(`No option "${label}"`);
    option.click();
    await settle();
  };

  it('lists each merchant with its type, category and use count', async () => {
    await open();

    expect(row('r-1')?.textContent).toContain('supermercado exemplo');
    expect(row('r-1')?.textContent).toContain('Supermercado');
    expect(row('r-1')?.textContent).toContain('type.Expense');
    expect(row('r-1')?.textContent).toContain('7');
    expect(row('r-2')?.textContent).toContain('Ordenado');
  });

  it('changes the category of a rule', async () => {
    await open();

    button(row('r-1'), 'common.edit').click();
    await settle();
    await choose('rule-category-r-1', 'Restaurantes');
    button(row('r-1'), 'common.save').click();
    await settle();

    const req = http.expectOne('/api/inbox/rules/r-1');
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({
      type: 'Expense',
      categoryId: 'c-restaurants',
      nature: 'Variable',
      counterAccountId: null,
    });
    req.flush(null);
    await respondRules([rule('r-1', { categoryId: 'c-restaurants' }), rules[1]]);
    expect(row('r-1')?.textContent).toContain('Restaurantes');
  });

  it('changing the type asks for a category of that type before saving', async () => {
    await open();

    button(row('r-1'), 'common.edit').click();
    await settle();
    await choose('rule-type-r-1', 'type.Income');

    expect(button(row('r-1'), 'common.save').disabled).toBe(true);
    await choose('rule-category-r-1', 'Ordenado');
    button(row('r-1'), 'common.save').click();
    await settle();

    const req = http.expectOne('/api/inbox/rules/r-1');
    expect(req.request.body).toEqual({
      type: 'Income',
      categoryId: 'c-salary',
      nature: null,
      counterAccountId: null,
    });
    req.flush(null);
    await respondRules(rules);
  });

  it('cancels an edit without saving', async () => {
    await open();

    button(row('r-1'), 'common.edit').click();
    await settle();
    button(row('r-1'), 'common.cancel').click();
    await settle();

    expect(() => button(row('r-1'), 'common.save')).toThrow();
  });

  it('deletes a rule after confirmation', async () => {
    await open();

    button(row('r-2'), 'rules.delete').click();
    await settle();
    TestBed.inject(Confirm).answer(true);
    await settle();

    const req = http.expectOne('/api/inbox/rules/r-2');
    expect(req.request.method).toBe('DELETE');
    req.flush(null);
    await respondRules([rules[0]]);
    expect(row('r-2')).toBeNull();
  });

  it('keeps the rule when the deletion is cancelled', async () => {
    await open();

    button(row('r-2'), 'rules.delete').click();
    await settle();
    TestBed.inject(Confirm).answer(false);
    await settle();

    http.expectNone('/api/inbox/rules/r-2');
  });

  it('explains where rules come from when there are none', async () => {
    await open([]);

    expect(el().textContent).toContain('rules.empty');
  });

  it('shows an error with a retry when the rules fail to load', async () => {
    fixture = TestBed.createComponent(RulesComponent);
    await settle();
    http.expectOne((r) => r.url === '/api/categories').flush(categories);
    respondSettings();
    respondAccounts();
    await settle();
    http.expectOne('/api/inbox/rules').flush(null, { status: 500, statusText: 'Server Error' });
    await settle();

    button(null, 'inbox.retry').click();
    await respondRules(rules);
    expect(row('r-1')).not.toBeNull();
  });

  it('names the person a rule points to', async () => {
    await open([
      rule('r-3', { type: 'Transfer', categoryId: null, nature: null, counterAccountId: 'p-1' }),
    ]);

    expect(row('r-3')?.textContent).toContain('Pessoa Exemplo');
  });

  describe('recognising recurring entries', () => {
    const field = (id: string) => {
      const input = el().querySelector<HTMLInputElement>(`#${id}`);
      if (!input) throw new Error(`No ${id}`);
      return input;
    };
    const type = async (id: string, value: string) => {
      field(id).value = value;
      field(id).dispatchEvent(new Event('input'));
      await settle();
    };
    const save = () =>
      button(el().querySelector('[data-testid="inbox-matching-settings"]'), 'common.save');

    it('shows the values in use and saves new ones, leaving the AI switch alone', async () => {
      await open(rules, true);
      expect(field('inbox-tolerance').value).toBe('12,5');
      expect(field('inbox-window').value).toBe('5');

      await type('inbox-tolerance', '7,5');
      await type('inbox-window', '0');
      save().click();
      await settle();

      const req = http.expectOne('/api/inbox/settings');
      expect(req.request.method).toBe('PUT');
      expect(req.request.body).toEqual({ amountTolerancePercent: 7.5, matchWindowDays: 0 });
      req.flush(null);
      await respondRules(rules);
      expect(aiToggle()?.checked).toBe(true);
    });

    it.each([
      ['inbox-tolerance', '50,1', 'rules.matching.toleranceError'],
      ['inbox-tolerance', '', 'rules.matching.toleranceError'],
      ['inbox-window', '8', 'rules.matching.windowError'],
      ['inbox-window', '2,5', 'rules.matching.windowError'],
    ])('refuses %s = "%s"', async (id, value, error) => {
      await open();

      await type(id, value);

      expect(el().textContent).toContain(error);
      expect(save().disabled).toBe(true);
    });
  });

  it('shows AI suggestions off by default with the privacy note', async () => {
    await open();

    expect(aiToggle()?.checked).toBe(false);
    expect(aiToggle()?.getAttribute('role')).toBe('switch');
    expect(el().textContent).toContain('rules.ai.title');
    expect(el().textContent).toContain('rules.ai.privacy');
  });

  it('shows AI suggestions on when the setting is on', async () => {
    await open(rules, true);

    expect(aiToggle()?.checked).toBe(true);
  });

  it('turning AI suggestions on writes the setting', async () => {
    await open();

    aiToggle()?.click();
    await settle();

    const req = http.expectOne('/api/inbox/settings');
    expect(req.request.method).toBe('PUT');
    expect(req.request.body).toEqual({ aiSuggestionsEnabled: true });
    req.flush({ aiSuggestionsEnabled: true });
    await settle();
    expect(aiToggle()?.checked).toBe(true);
  });

  it('turning AI suggestions off writes the setting', async () => {
    await open(rules, true);

    aiToggle()?.click();
    await settle();

    const req = http.expectOne('/api/inbox/settings');
    expect(req.request.body).toEqual({ aiSuggestionsEnabled: false });
    req.flush({ aiSuggestionsEnabled: false });
    await settle();
    expect(aiToggle()?.checked).toBe(false);
  });

  it('puts the toggle back when saving the setting fails', async () => {
    await open();

    aiToggle()?.click();
    await settle();
    http.expectOne('/api/inbox/settings').flush(null, { status: 500, statusText: 'Server Error' });
    await settle();

    expect(aiToggle()?.checked).toBe(false);
  });
});
