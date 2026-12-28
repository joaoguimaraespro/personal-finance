import { ComponentFixture, TestBed } from '@angular/core/testing';
import { TranslateService, provideTranslateService } from '@ngx-translate/core';
import { describe, expect, it, beforeEach } from 'vitest';
import en from '../../../../public/i18n/en.json';
import { InboxMatch } from '../../core/models';
import { InboxMatchDetailsComponent } from './inbox-match';

const salary: InboxMatch = {
  kind: 'Recurring',
  id: 'e-1',
  name: 'Salary',
  dueOn: '2027-01-25',
  showsMonth: true,
  expectedAmount: 1850,
  expectedCurrency: 'EUR',
  difference: 0,
  tolerancePercent: 10,
  balance: null,
  balanceAfter: null,
};

describe('InboxMatchDetailsComponent', () => {
  let fixture: ComponentFixture<InboxMatchDetailsComponent>;

  beforeEach(() => {
    localStorage.setItem('pf.lang', 'en');
    TestBed.configureTestingModule({ providers: [provideTranslateService()] });
    const i18n = TestBed.inject(TranslateService);
    i18n.setTranslation('en', en);
    i18n.use('en');
  });

  const text = (match: Partial<InboxMatch>, incoming = true): string => {
    fixture = TestBed.createComponent(InboxMatchDetailsComponent);
    fixture.componentRef.setInput('match', { ...salary, ...match });
    fixture.componentRef.setInput('incoming', incoming);
    fixture.detectChanges();
    return (fixture.nativeElement as HTMLElement).textContent?.replace(/\s+/g, ' ').trim() ?? '';
  };

  it('names the entry and its month, with the amount as expected', () => {
    const shown = text({});

    expect(shown).toMatch(/^Salary for (January|janeiro) Same amount as expected/);
    expect(shown).not.toContain('Difference');
  });

  it('shows the expected amount, the difference and the tolerance when they differ', () => {
    const shown = text({ difference: 50 });

    expect(shown).toMatch(/Expected \D*1\D?850[.,]00/);
    expect(shown).toMatch(/Difference \+\D*50[.,]00/);
    expect(shown).toContain('within your ±10% tolerance');
  });

  it('leaves the tolerance out of an entry chosen by hand', () => {
    expect(text({ difference: -900, tolerancePercent: null })).not.toContain('tolerance');
  });

  it('shows the day of an entry that repeats within the month', () => {
    expect(text({ showsMonth: false })).toContain('Salary, due ');
  });

  it('says an entry recorded by hand is only linked', () => {
    expect(text({ kind: 'AlreadyRecorded' })).toContain('Nothing is booked twice.');
  });

  it.each([
    [true, 30, 10, 'Payment from Pessoa Exemplo', /owes you \D*30.*After this: owes you \D*10/],
    [true, 30, 0, 'Payment from Pessoa Exemplo', /owes you \D*30.*After this: settled/],
    [true, 30, -20, 'Payment from Pessoa Exemplo', /owes you \D*30.*After this: you owe \D*20/],
    [false, -12, 0, 'Payment to Pessoa Exemplo', /you owe \D*12.*After this: settled/],
  ])(
    'shows a payment (in: %s) from %d to %d',
    (incoming, balance, balanceAfter, title, figures) => {
      const shown = text(
        { kind: 'Person', name: 'Pessoa Exemplo', dueOn: null, balance, balanceAfter },
        incoming,
      );

      expect(shown).toContain(title);
      expect(shown).toMatch(figures);
    },
  );
});
