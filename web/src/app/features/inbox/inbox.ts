import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { HlmInputImports } from '@spartan-ng/helm/input';
import { Observable, firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { DataEvents } from '../../core/data-events';
import { DayPipe, MoneyPipe } from '../../core/format';
import {
  InboxConfirmRequest,
  InboxItem,
  InboxList,
  InboxMatch,
  SuggestionSource,
} from '../../core/models';
import { Prefs } from '../../core/prefs';
import { liveResource } from '../../core/resource';
import { Toasts } from '../../core/toast';
import { categoryLabel } from '../../shared/category-label';
import { EmptyStateComponent } from '../../shared/empty-state';
import { APP_ICONS, PAGE_ICONS } from '../../shared/icons';
import { PageHeaderComponent } from '../../shared/page-header';
import { parseDecimal } from '../../shared/parse-amount';
import { SelectComponent, SelectOption } from '../../shared/select';
import { StatusBadgeComponent, StatusTone } from '../../shared/status-badge';
import { InboxChangeComponent } from './inbox-change';
import { InboxInterestComponent } from './inbox-interest';
import { InboxLoadErrorComponent } from './inbox-load-error';
import { InboxLoansComponent } from './inbox-loans';
import { InboxMatchComponent, requestFor } from './inbox-match';
import { InboxRecurringComponent } from './inbox-recurring';

const SOURCE_BADGES: Record<SuggestionSource, { tone: StatusTone; icon: string }> = {
  Rule: { tone: 'info', icon: 'lucideBookOpen' },
  Ai: { tone: 'info', icon: 'lucideSparkles' },
  None: { tone: 'neutral', icon: 'lucideCircleHelp' },
};

const BASE_CURRENCY = 'EUR';

/** Types that need a category before they can be confirmed. */
const NEEDS_CATEGORY = new Set(['Expense', 'Income']);

/**
 * Booked bank movements wait here until the owner confirms them (a new transaction), links them to a transaction
 * typed by hand, or ignores them. Nothing in this list counts in reports, budgets or balances. The tab to review
 * also gathers the other decisions that wait: recurring entries, interest months and loan instalments.
 */
@Component({
  selector: 'app-inbox',
  imports: [
    PageHeaderComponent,
    EmptyStateComponent,
    StatusBadgeComponent,
    SelectComponent,
    InboxChangeComponent,
    InboxInterestComponent,
    InboxLoadErrorComponent,
    InboxLoansComponent,
    InboxMatchComponent,
    InboxRecurringComponent,
    HlmButtonImports,
    HlmInputImports,
    NgIcon,
    RouterLink,
    TranslatePipe,
    MoneyPipe,
    DayPipe,
  ],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-page-header
      [icon]="icons.inbox"
      [title]="'nav.inbox' | translate"
      [subtitle]="'inbox.subtitle' | translate"
    >
      <div class="flex flex-wrap gap-2 self-start sm:self-auto">
        <a hlmBtn variant="outline" routerLink="/inbox/rules">
          <ng-icon name="lucideBookOpen" />{{ 'inbox.rules' | translate }}
        </a>
        @if (list() === 'New' && items().length) {
          <button hlmBtn [disabled]="busy()" (click)="run(api.confirmAllInbox(), 'confirmAll')">
            <ng-icon name="lucideCheckCheck" />{{ 'inbox.confirmAll' | translate }}
          </button>
        }
      </div>
    </app-page-header>

    <div class="-mx-4 mb-4 overflow-x-auto px-4 sm:mx-0 sm:px-0">
      <div class="segmented" role="tablist" [attr.aria-label]="'nav.inbox' | translate">
        @for (t of lists; track t) {
          <button
            type="button"
            role="tab"
            [attr.aria-selected]="list() === t"
            [class.active]="list() === t"
            (click)="list.set(t)"
          >
            {{ 'inbox.tabs.' + t | translate }}
          </button>
        }
      </div>
    </div>

    @if (list() === 'New') {
      <app-inbox-recurring />
      <app-inbox-interest />
      <app-inbox-loans />
    }

    @if (inbox.error()) {
      <app-inbox-load-error (retry)="inbox.reload()" />
    } @else if (!inbox.hasValue()) {
      <section class="card text-muted-foreground text-sm" aria-busy="true">
        {{ 'inbox.loading' | translate }}
      </section>
    } @else if (!items().length) {
      @if (nothingElseWaits()) {
        <app-empty-state
          [icon]="icons.inbox"
          [title]="'inbox.empty.' + list() | translate"
          [text]="'inbox.emptyHint.' + list() | translate"
        >
          @if (list() === 'New') {
            <a hlmBtn variant="outline" routerLink="/connections">
              <ng-icon name="lucideLink" />{{ 'inbox.linkBank' | translate }}
            </a>
          }
        </app-empty-state>
      }
    } @else {
      @if (list() === 'New') {
        <h2 class="card-title">
          <ng-icon name="lucideLandmark" />{{ 'inbox.sections.bank' | translate }}
        </h2>
      }
      <ul class="space-y-3">
        @for (m of items(); track m.id) {
          <li class="card !p-4" [attr.data-item]="m.id">
            <div class="flex items-start gap-3">
              <div class="min-w-0 flex-1">
                <p class="truncate font-medium" [title]="m.description ?? ''">
                  {{ m.description || ('inbox.noDescription' | translate) }}
                </p>
                <p class="text-muted-foreground mt-0.5 truncate text-xs">
                  {{ m.bookedOn | day }} · {{ m.accountName }}
                  @if (m.counterparty) {
                    · {{ m.counterparty }}
                  }
                </p>
              </div>
              <span
                class="num shrink-0 text-right font-semibold whitespace-nowrap"
                [class]="m.direction === 'In' ? 'text-emerald-700 dark:text-emerald-300' : ''"
              >
                <span class="sr-only">{{ 'inbox.direction.' + m.direction | translate }}</span>
                <span aria-hidden="true">{{ m.direction === 'In' ? '+' : '−' }}</span>{{
                  m.amount | money: m.currency
                }}
              </span>
            </div>

            @switch (list()) {
              @case ('New') {
                @if (m.isFlagged) {
                  <div
                    class="mt-3 rounded-lg border border-amber-200 bg-amber-50/60 p-3 dark:border-amber-500/30 dark:bg-amber-500/5"
                  >
                    <p
                      class="flex items-center gap-1.5 text-sm font-medium text-amber-800 dark:text-amber-300"
                    >
                      <ng-icon name="lucideTriangleAlert" aria-hidden="true" />{{
                        'inbox.flagged' | translate
                      }}
                    </p>
                    <p class="text-muted-foreground mt-0.5 text-xs">
                      {{ 'inbox.flaggedHint' | translate }}
                    </p>
                    <ul class="mt-2 divide-y divide-amber-100 dark:divide-amber-500/10">
                      @for (c of m.duplicateCandidates; track c.id) {
                        <li
                          class="flex flex-wrap items-center gap-2 py-2"
                          [attr.data-candidate]="c.id"
                        >
                          <span class="min-w-0 basis-full truncate text-sm sm:flex-1 sm:basis-0">{{
                            c.description || ('inbox.noDescription' | translate)
                          }}</span>
                          <span class="text-muted-foreground ml-auto text-xs sm:ml-0">{{
                            c.occurredOn | day
                          }}</span>
                          <span class="num text-sm">{{ c.amount | money: m.currency }}</span>
                          <button
                            hlmBtn
                            variant="outline"
                            size="sm"
                            [disabled]="busy()"
                            (click)="run(api.linkInboxItem(m.id, c.id), 'linked')"
                          >
                            <ng-icon name="lucideLink" />{{ 'inbox.linkThis' | translate }}
                          </button>
                        </li>
                      }
                    </ul>
                  </div>
                }

                @if (isRecognised(m)) {
                  <app-inbox-match
                    class="mt-3"
                    [item]="m"
                    [chosenId]="chosen()[m.id]?.id ?? null"
                    (choose)="choose(m, $event)"
                  />
                }

                <div class="mt-3 flex flex-wrap items-center gap-2">
                  @if (!isRecognised(m)) {
                    <span class="text-muted-foreground text-xs"
                      >{{ 'type.' + m.suggestedType | translate }}
                      @if (isRefund(m)) {
                        · {{ 'tx.refundBadge' | translate }}
                      }
                    </span>
                    @if (needsCategory(m)) {
                      <app-select
                        size="sm"
                        triggerClass="w-48 max-w-full"
                        [inputId]="'inbox-category-' + m.id"
                        [ariaLabel]="'inbox.category' | translate"
                        [placeholder]="'inbox.pickCategory' | translate"
                        [options]="categoryOptions()[m.suggestedType] ?? []"
                        [value]="categoryOf(m) || null"
                        (valueChange)="pick(m, $event)"
                      />
                    }
                  }
                  @if (needsRate(m)) {
                    <label class="text-muted-foreground text-xs" [for]="'inbox-fx-' + m.id">{{
                      'tx.fxRate' | translate: { currency: m.currency }
                    }}</label>
                    <input
                      [id]="'inbox-fx-' + m.id"
                      hlmInput
                      class="num h-8 w-28"
                      inputmode="decimal"
                      autocomplete="off"
                      [value]="rates()[m.id] ?? ''"
                      (input)="setRate(m, $any($event.target).value)"
                    />
                  }
                  @if (!isRecognised(m)) {
                    <app-status-badge
                      [tone]="sourceBadges[m.suggestionSource].tone"
                      [icon]="sourceBadges[m.suggestionSource].icon"
                      >{{ 'inbox.source.' + m.suggestionSource | translate }}</app-status-badge
                    >
                    @if (learnedCategories()[m.id]; as category) {
                      <span class="text-muted-foreground min-w-0 text-xs break-words">{{
                        'inbox.learned' | translate: { category }
                      }}</span>
                    }
                  }
                  <div class="ml-auto flex flex-wrap justify-end gap-2">
                    <button
                      hlmBtn
                      variant="ghost"
                      size="sm"
                      [attr.aria-expanded]="changing() === m.id"
                      [disabled]="busy()"
                      (click)="changing.set(changing() === m.id ? null : m.id)"
                    >
                      <ng-icon name="lucidePencil" />{{ 'inbox.change' | translate }}
                    </button>
                    <button
                      hlmBtn
                      variant="ghost"
                      size="sm"
                      [disabled]="busy()"
                      (click)="run(api.ignoreInboxItem(m.id), 'ignored')"
                    >
                      <ng-icon name="lucideEyeOff" />{{ 'inbox.ignore' | translate }}
                    </button>
                    <button
                      hlmBtn
                      size="sm"
                      [disabled]="busy() || !canConfirm(m)"
                      (click)="confirm(m)"
                    >
                      <ng-icon name="lucideCheck" />{{ 'inbox.confirm' | translate }}
                    </button>
                  </div>
                </div>

                @if (changing() === m.id) {
                  <app-inbox-change
                    class="mt-3"
                    [item]="m"
                    [categories]="categoryOptions()"
                    [blocked]="busy() || !hasRate(m)"
                    (confirmed)="book(m, $event)"
                    (cancelled)="changing.set(null)"
                  />
                }
              }
              @case ('Ignored') {
                <div class="mt-3 flex justify-end">
                  <button
                    hlmBtn
                    variant="outline"
                    size="sm"
                    [disabled]="busy()"
                    (click)="run(api.restoreInboxItem(m.id), 'restored')"
                  >
                    <ng-icon name="lucideRotateCcw" />{{ 'inbox.restore' | translate }}
                  </button>
                </div>
              }
              @case ('AutoLinked') {
                <div class="mt-3 flex flex-wrap items-center gap-2">
                  @if (m.linkedTransaction; as t) {
                    <ng-icon
                      name="lucideLink"
                      class="text-muted-foreground shrink-0"
                      aria-hidden="true"
                    />
                    <span class="min-w-0 flex-1 text-sm">
                      {{ 'inbox.linkedTo' | translate }}
                      <span class="font-medium">{{
                        t.description || ('inbox.noDescription' | translate)
                      }}</span>
                      · {{ t.occurredOn | day }}
                    </span>
                  }
                  <button
                    hlmBtn
                    variant="outline"
                    size="sm"
                    class="ml-auto"
                    [disabled]="busy()"
                    (click)="run(api.unlinkInboxItem(m.id), 'unlinked')"
                  >
                    <ng-icon name="lucideUndo2" />{{ 'inbox.undoLink' | translate }}
                  </button>
                </div>
              }
            }
          </li>
        }
      </ul>
    }
  `,
})
export class InboxComponent {
  protected readonly api = inject(Api);
  private readonly events = inject(DataEvents);
  private readonly toasts = inject(Toasts);
  private readonly i18n = inject(TranslateService);
  private readonly prefs = inject(Prefs);
  protected readonly icons = PAGE_ICONS;
  protected readonly sourceBadges = SOURCE_BADGES;
  protected readonly lists: InboxList[] = ['New', 'Ignored', 'AutoLinked'];

  protected readonly list = signal<InboxList>('New');
  protected readonly busy = signal(false);
  /** Categories the owner picked inline, by item id, before confirming. */
  private readonly picked = signal<Record<string, string>>({});
  /** Exchange rates to the base currency as typed, by item id. */
  protected readonly rates = signal<Record<string, string>>({});

  /** The candidate the owner chose, by item id. */
  protected readonly chosen = signal<Record<string, InboxMatch>>({});
  /** The item being filed as something else. */
  protected readonly changing = signal<string | null>(null);

  protected readonly inbox = liveResource({
    params: () => ({ list: this.list(), version: this.events.version() }),
    stream: ({ params }) => this.api.inbox(params.list),
  });
  private readonly categories = liveResource({ stream: () => this.api.categories() });

  protected readonly items = computed(() => this.inbox.value() ?? []);

  private readonly recurring = viewChild(InboxRecurringComponent);
  private readonly interest = viewChild(InboxInterestComponent);
  private readonly loans = viewChild(InboxLoansComponent);
  protected readonly nothingElseWaits = computed(
    () =>
      this.list() !== 'New' ||
      [this.recurring(), this.interest(), this.loans()].every(
        (section) => section?.isEmpty() ?? false,
      ),
  );

  protected readonly categoryOptions = computed<Partial<Record<string, SelectOption[]>>>(() => {
    this.prefs.translations();
    const active = (this.categories.value() ?? []).filter((c) => !c.archived);
    const options = (type: 'Income' | 'Expense') =>
      active
        .filter((c) => c.type === type)
        .map((c) => ({ value: c.id, label: categoryLabel(this.i18n, c) }));
    return { Income: options('Income'), Expense: options('Expense') };
  });

  /** The category name each learned suggestion came with, by item id. */
  protected readonly learnedCategories = computed<Record<string, string>>(() => {
    this.prefs.translations();
    const byId = new Map((this.categories.value() ?? []).map((c) => [c.id, c]));
    return Object.fromEntries(
      this.items().flatMap((m) => {
        const category =
          m.suggestionSource === 'Rule' && m.suggestedCategoryId
            ? byId.get(m.suggestedCategoryId)
            : undefined;
        return category ? [[m.id, categoryLabel(this.i18n, category)]] : [];
      }),
    );
  });

  protected needsCategory(m: InboxItem): boolean {
    return NEEDS_CATEGORY.has(m.suggestedType);
  }

  protected isRefund(m: InboxItem): boolean {
    return m.direction === 'In' && m.suggestedType === 'Expense';
  }

  protected categoryOf(m: InboxItem): string {
    return this.picked()[m.id] ?? m.suggestedCategoryId ?? '';
  }

  /** The app knows what it is, or a few things it could be: no category is asked. */
  protected isRecognised(m: InboxItem): boolean {
    return !!m.match || !!m.matchCandidates?.length;
  }

  private matchOf(m: InboxItem): InboxMatch | null {
    const chosen = this.chosen()[m.id];
    return m.match ?? m.matchCandidates?.find((c) => c.id === chosen?.id) ?? null;
  }

  protected choose(m: InboxItem, match: InboxMatch) {
    this.chosen.update((c) => ({ ...c, [m.id]: match }));
  }

  protected canConfirm(m: InboxItem): boolean {
    if (this.isRecognised(m)) {
      const match = this.matchOf(m);
      return match !== null && (match.kind === 'AlreadyRecorded' || this.hasRate(m));
    }
    return (!this.needsCategory(m) || this.categoryOf(m) !== '') && this.hasRate(m);
  }

  protected hasRate(m: InboxItem): boolean {
    return !this.needsRate(m) || this.rateOf(m) !== null;
  }

  protected needsRate(m: InboxItem): boolean {
    return m.currency !== BASE_CURRENCY;
  }

  private rateOf(m: InboxItem): number | null {
    const rate = parseDecimal(this.rates()[m.id] ?? '');
    return rate !== null && rate > 0 ? rate : null;
  }

  protected setRate(m: InboxItem, text: string) {
    this.rates.update((r) => ({ ...r, [m.id]: text }));
  }

  protected pick(m: InboxItem, categoryId: string) {
    this.picked.update((p) => ({ ...p, [m.id]: categoryId }));
  }

  protected confirm(m: InboxItem) {
    const match = this.matchOf(m);
    if (match) {
      const request = requestFor(match);
      if (request) this.book(m, request);
      else void this.run(this.api.linkInboxItem(m.id, match.id), 'linked');
      return;
    }
    const category = this.picked()[m.id];
    this.book(m, category && category !== m.suggestedCategoryId ? { categoryId: category } : {});
  }

  protected book(m: InboxItem, request: InboxConfirmRequest) {
    const body = this.needsRate(m) ? { ...request, fxRate: this.rateOf(m) } : request;
    void this.run(this.api.confirmInboxItem(m.id, body), 'confirmed');
  }

  protected async run(request: Observable<unknown>, done: string) {
    this.busy.set(true);
    try {
      const result = await firstValueFrom(request);
      this.changing.set(null);
      this.events.bump();
      this.toasts.show(this.i18n.instant(`inbox.done.${done}`, result ?? {}));
    } catch (err) {
      this.toasts.error(err);
    } finally {
      this.busy.set(false);
    }
  }
}
