import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { TranslateService, provideTranslateService } from '@ngx-translate/core';
import { beforeAll, beforeEach, describe, expect, it } from 'vitest';
import { NotificationItem, NotificationKind, Notifications } from '../../core/notifications';
import { DashboardComponent } from './dashboard';

function note(id: string, kind: NotificationKind, args: NotificationItem['args'] = {}) {
  return {
    id,
    kind,
    severity: 'Info',
    date: '2026-12-20',
    link: '/',
    targetId: id,
    args,
    actions: [],
  } satisfies NotificationItem;
}

describe('DashboardComponent', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<DashboardComponent>;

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

  function open(items: NotificationItem[]) {
    TestBed.inject(Notifications).items.set(items);
    fixture = TestBed.createComponent(DashboardComponent);
    fixture.detectChanges();
  }
  const card = () =>
    (fixture.nativeElement as HTMLElement).querySelector<HTMLElement>('[data-testid=inbox-card]');

  it('shows how many decisions wait and leads to the inbox', () => {
    const i18n = TestBed.inject(TranslateService);
    i18n.setTranslation('en', { dashboard: { waiting: '{{count}} waiting for you' } });
    i18n.use('en');
    open([
      note('inbox', 'InboxItems', { count: 2 }),
      note('recurring', 'RecurringDue'),
      note('interest', 'InterestToReconcile'),
      note('loan', 'LoanInstalmentDue'),
      note('goal', 'GoalReached'),
    ]);

    expect(card()?.textContent).toContain('5 waiting for you');
    expect(card()?.querySelector('a')?.getAttribute('href')).toBe('/inbox');
  });

  it('has no such card when nothing waits', () => {
    open([note('goal', 'GoalReached')]);

    expect(card()).toBeNull();
  });

  it('does not list the recurring entries itself', () => {
    open([note('recurring', 'RecurringDue', { name: 'Ginásio' })]);

    expect(http.match('/api/expected')).toHaveLength(0);
    expect(card()?.textContent).not.toContain('Ginásio');
  });
});
