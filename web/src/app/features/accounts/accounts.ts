import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { FORM_ERRORS, FormState, rules } from '../../shared/form-errors';
import { rxResource } from '@angular/core/rxjs-interop';
import { liveResource } from '../../core/resource';
import { RouterLink } from '@angular/router';
import { BrokerLogoComponent } from '../../shared/broker-logo';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { bucketLabel } from '../../shared/bucket-label';
import { firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { Confirm } from '../../core/confirm';
import { deleteAccountConfirmed } from '../../shared/account-deletion';
import { DataEvents } from '../../core/data-events';
import { DayPipe, MoneyPipe, PercentPipe, today, unbroken } from '../../core/format';
import { Account, AccountKind, Broker, InterestPayout, InterestRate } from '../../core/models';
import { Prefs } from '../../core/prefs';
import { Toasts } from '../../core/toast';
import { ModalComponent } from '../../shared/modal';
import { parseAmount } from '../transactions/quick-add';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { HlmInputImports } from '@spartan-ng/helm/input';
import { SelectComponent, SelectOption } from '../../shared/select';
import { DateFieldComponent } from '../../shared/date-field';
import { NgIcon } from '@ng-icons/core';
import { APP_ICONS, PAGE_ICONS } from '../../shared/icons';
import { PageHeaderComponent } from '../../shared/page-header';
import { EmptyStateComponent } from '../../shared/empty-state';
import { StatusBadgeComponent } from '../../shared/status-badge';

interface AccountForm {
  name: string;
  kind: AccountKind;
  currency: string;
  openingBalance: string;
  openingBalanceOn: string;
  institution: string;
  identifier: string;
  interestPayout: InterestPayout;
  /** Ticked: the interest section shows and a rate can be set (a savings account starts ticked). */
  earnsInterest: boolean;
  /** Money that can only be spent on one thing (meal card, benefits). */
  restrictedUse: boolean;
  /** A new rate period to add (empty = keep the current rate). */
  rate: string;
  rateFrom: string;
  withholding: string;
}

/** Portuguese "taxa liberatória" on deposit interest. */
const DEFAULT_WITHHOLDING = '28';

const EMPTY: AccountForm = {
  name: '',
  kind: 'Bank',
  currency: 'EUR',
  openingBalance: '0',
  openingBalanceOn: today(),
  institution: '',
  identifier: '',
  interestPayout: 'Monthly',
  earnsInterest: false,
  restrictedUse: false,
  rate: '',
  rateFrom: today(),
  withholding: DEFAULT_WITHHOLDING,
};

/** Only savings and current accounts can carry a rate (TANB). */
export const supportsInterest = (kind: AccountKind) => kind === 'Savings' || kind === 'Bank';

/** Accounts holding money of yours that may be restricted to one use (not cards, loans or brokers). */
export const canBeRestricted = (kind: AccountKind) =>
  kind === 'Other' || kind === 'Bank' || kind === 'Cash' || kind === 'Savings';

@Component({
  selector: 'app-accounts',
  imports: [
    ...FORM_ERRORS,
    BrokerLogoComponent,
    RouterLink,
    PageHeaderComponent,
    EmptyStateComponent,
    StatusBadgeComponent,
    NgIcon,
    DateFieldComponent,
    SelectComponent,
    HlmInputImports,
    HlmButtonImports,
    TranslatePipe,
    MoneyPipe,
    PercentPipe,
    DayPipe,
    ModalComponent,
  ],
  providers: [APP_ICONS, MoneyPipe, DayPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-page-header [icon]="icons.accounts" [title]="'nav.accounts' | translate">
      <div class="flex flex-wrap items-center gap-3">
        <div
          class="segmented text-xs"
          role="group"
          [attr.aria-label]="'accounts.groupBy' | translate"
        >
          <button [class.active]="groupBy() === 'kind'" (click)="setGroupBy('kind')">
            {{ 'accounts.byKind' | translate }}
          </button>
          <button [class.active]="groupBy() === 'institution'" (click)="setGroupBy('institution')">
            {{ 'accounts.byInstitution' | translate }}
          </button>
        </div>
        <label class="flex items-center gap-2 text-sm text-muted-foreground">
          <input
            type="checkbox"
            [checked]="showArchived()"
            (change)="showArchived.set($any($event.target).checked)"
          />
          {{ 'common.showArchived' | translate }}
        </label>
        <button hlmBtn (click)="openNew()">
          <ng-icon name="lucidePlus" />{{ 'accounts.new' | translate }}
        </button>
      </div>
    </app-page-header>

    <!-- Grouped: money you have, savings, investments, then what you owe. -->
    @for (g of groups(); track g.key; let first = $first) {
      <h2
        class="text-muted-foreground mb-3 flex items-baseline gap-2 text-xs font-semibold tracking-wider uppercase"
        [class.mt-8]="!first"
      >
        @if (groupBy() === 'institution') {
          @if (g.title) {
            <span
              class="flex size-5 items-center justify-center self-center rounded-md text-[10px] font-semibold tracking-normal text-white"
              [style.background-color]="institutionColor(g.title)"
              aria-hidden="true"
              >{{ monogram(g.title) }}</span
            >
          }
          {{ g.title ?? ('accounts.noInstitution' | translate) }}
        } @else {
          {{ 'accounts.group.' + g.key | translate }}
        }
        <span class="num font-normal normal-case">· {{ g.accounts.length }}</span>
        @if (g.total !== null && g.accounts.length > 1) {
          <span class="num ml-auto font-medium normal-case text-foreground">{{
            g.total | money
          }}</span>
        }
      </h2>
      <div class="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
        @for (a of g.accounts; track a.id) {
          <div class="card card-hover flex flex-col" [class.opacity-60]="a.archived">
            <div class="flex items-start justify-between gap-3">
              <div class="flex min-w-0 items-center gap-3">
                @if (brokerOf(a); as broker) {
                  <app-broker-logo
                    [broker]="broker"
                    [name]="a.name"
                    [size]="40"
                    aria-hidden="true"
                  />
                } @else if (a.institution?.trim()) {
                  <!-- The bank's monogram, in a colour of its own; the kind of account sits on its corner. -->
                  <span class="relative shrink-0" aria-hidden="true">
                    <span
                      class="flex size-10 items-center justify-center rounded-xl text-sm font-semibold text-white shadow-sm"
                      [style.background-color]="institutionColor(a.institution)"
                      >{{ monogram(a.institution) }}</span
                    >
                    <span
                      class="bg-card text-muted-foreground absolute -right-1.5 -bottom-1.5 flex size-5 items-center justify-center rounded-full border"
                    >
                      <ng-icon [name]="kindIcon[a.kind] ?? 'lucideWallet'" class="text-[11px]" />
                    </span>
                  </span>
                } @else {
                  <span
                    class="bg-primary/10 text-primary dark:bg-primary/20 flex size-10 shrink-0 items-center justify-center rounded-full"
                    aria-hidden="true"
                  >
                    <ng-icon [name]="kindIcon[a.kind] ?? 'lucideWallet'" class="text-lg" />
                  </span>
                }
                <div class="min-w-0">
                  @if (a.institution?.trim() && !brokerOf(a) && groupBy() !== 'institution') {
                    <p
                      class="text-muted-foreground truncate text-[11px] font-medium tracking-wide uppercase"
                    >
                      {{ a.institution }}
                    </p>
                  }
                  <p class="truncate font-semibold">{{ a.name }}</p>
                  <p class="text-xs text-muted-foreground">
                    {{ 'accountKind.' + a.kind | translate }}
                    @if (a.identifierMasked) {
                      · <span class="font-mono">{{ a.identifierMasked }}</span>
                    }
                    @if (a.restrictedUse) {
                      <span
                        class="badge ml-1 bg-amber-500/10 !px-1.5 !py-0 text-[10px] text-amber-700 dark:text-amber-400"
                        >{{ 'accounts.restrictedBadge' | translate }}</span
                      >
                    }
                  </p>
                </div>
              </div>
              @if (!a.isManual) {
                <app-status-badge tone="info" icon="lucideLock">{{
                  'accounts.readOnly' | translate
                }}</app-status-badge>
              } @else if (a.archived) {
                <app-status-badge icon="lucideArchive">{{
                  'common.archive' | translate
                }}</app-status-badge>
              }
            </div>
            @if (a.kind === 'Broker') {
              <!-- A broker account's worth is its synced portfolio (positions + cash), not a ledger balance. -->
              <p class="num mt-5 text-2xl font-semibold tracking-tight">
                {{ brokerValue(a.id) | money }}
              </p>
              <a
                routerLink="/portfolio"
                class="mt-1 inline-flex items-center gap-1 text-xs text-muted-foreground hover:text-foreground"
              >
                {{ 'accounts.brokerValue' | translate }}
                <ng-icon name="lucideArrowRight" aria-hidden="true" />
              </a>
              @if (brokerOf(a) !== 'Manual' && !a.archived) {
                <!-- Deposits made at this broker count towards a bucket's monthly allocation. -->
                <div class="mt-4 border-t pt-3">
                  <label class="label" [for]="'alloc-' + a.id">{{
                    'accounts.countsTowards' | translate
                  }}</label>
                  <app-select
                    size="sm"
                    triggerClass="text-xs"
                    [inputId]="'alloc-' + a.id"
                    [options]="bucketOptions()"
                    [value]="a.allocationBucketId ?? ''"
                    (valueChange)="setAllocationBucket(a, $event)"
                  />
                  <p class="mt-1 text-[11px] text-muted-foreground">
                    {{ 'accounts.countsTowardsHint' | translate }}
                  </p>
                </div>
              }
            } @else {
              <p
                class="num mt-5 text-2xl font-semibold tracking-tight"
                [class.tone-neg]="a.balance < 0"
                [attr.title]="
                  a.interest?.estimatedInBalance
                    ? ('interest.balanceIncludes'
                      | translate: { amount: (a.interest!.estimatedInBalance | money: a.currency) })
                    : null
                "
              >
                @if (a.interest?.estimatedInBalance) {
                  <span class="text-muted-foreground" aria-hidden="true">≈</span>
                }
                {{ a.balance | money: a.currency }}
              </p>
              @if (a.bankBalanceOn) {
                <p class="text-muted-foreground mt-1 text-xs" data-testid="bank-balance-on">
                  {{ 'accounts.bankBalanceOn' | translate: { date: (a.bankBalanceOn | day) } }}
                </p>
                @if (a.recordsDifference) {
                  <div class="mt-2 flex flex-wrap items-center justify-between gap-2">
                    <p class="num text-xs" data-testid="records-difference">
                      {{
                        'accounts.recordsDifference'
                          | translate: { amount: signedAmount(a.recordsDifference, a.currency) }
                      }}
                    </p>
                    @if (!a.archived) {
                      <button
                        hlmBtn
                        variant="outline"
                        size="sm"
                        data-testid="adjust-to-bank"
                        [attr.aria-label]="('accounts.adjust' | translate) + ' · ' + a.name"
                        [disabled]="adjusting() === a.id"
                        (click)="adjustToBank(a)"
                      >
                        <ng-icon name="lucideScale" />{{ 'accounts.adjust' | translate }}
                      </button>
                    }
                  </div>
                }
              }
              @if (a.kind === 'Loan') {
                <!-- Loans: where the credit stands, from its plan; the terms live on the loan page. -->
                @if (loanFor(a.id); as l) {
                  <p class="text-muted-foreground num mt-1 text-xs">
                    {{ 'loans.ends' | translate }} {{ l.endDate | day }} ·
                    {{ 'loans.nextPayment' | translate }}
                    {{ l.next ? (l.next.total ?? l.next.payment | money) : '—' }}
                  </p>
                }
                <a
                  [routerLink]="['/loans', a.id]"
                  class="text-primary mt-2 inline-flex items-center gap-1 text-xs font-medium hover:underline"
                >
                  <ng-icon name="lucideHandCoins" aria-hidden="true" />{{
                    (loanFor(a.id) ? 'loans.details' : 'loans.setupShort') | translate
                  }}
                </a>
              }
              @if (a.interest; as i) {
                @if (i.annualRatePercent !== null || i.yearToDate) {
                  <!-- As the bank shows it: per day gross; the app books net of withholding. -->
                  <p class="mt-1 flex flex-wrap items-center gap-x-1 text-xs text-muted-foreground">
                    @if (i.annualRatePercent !== null) {
                      <span class="num"
                        >{{ 'interest.tanb' | translate }}
                        {{ i.annualRatePercent / 100 | pct: 2 }}</span
                      >
                      @if (dailyGross(a); as d) {
                        ·
                        <span
                          class="num cursor-help"
                          [attr.title]="
                            'interest.perDayHint'
                              | translate: { withholding: i.withholdingPercent ?? 28 }
                          "
                          >{{
                            'interest.perDay'
                              | translate
                                : {
                                    gross: (d | money: a.currency),
                                    net:
                                      (d * (1 - (i.withholdingPercent ?? 28) / 100)
                                      | money: a.currency),
                                  }
                          }}</span
                        >
                      }
                    }
                  </p>
                  <p
                    class="mt-0.5 flex flex-wrap items-center gap-x-1 text-xs text-muted-foreground"
                  >
                    <span
                      class="num tone-pos cursor-help"
                      [attr.title]="'interest.thisYearHint' | translate"
                      >{{
                        'interest.thisYearNet'
                          | translate: { amount: (i.yearToDate | money: a.currency : true) }
                      }}</span
                    >
                    @if (sinceThisYear(i.accruingSince); as since) {
                      <span>{{
                        'interest.since' | translate: { date: (since | day: 'short') }
                      }}</span>
                    }
                    @if (i.yearToDateEstimated) {
                      <span
                        class="badge bg-muted !px-1.5 !py-0"
                        [attr.title]="'interest.estimatedHint' | translate"
                      >
                        ≈ {{ 'interest.estimated' | translate }}
                      </span>
                    }
                  </p>
                }
              }
            }
            <div class="flex-1"></div>
            @if (a.isManual) {
              <div class="mt-4 flex gap-2 border-t pt-4">
                <button hlmBtn variant="outline" size="sm" (click)="openEdit(a)">
                  <ng-icon name="lucidePencil" />{{ 'common.edit' | translate }}
                </button>
                <button hlmBtn variant="ghost" size="sm" (click)="toggleArchive(a)">
                  <ng-icon [name]="a.archived ? 'lucideArchiveRestore' : 'lucideArchive'" />{{
                    (a.archived ? 'common.restore' : 'common.archive') | translate
                  }}
                </button>
                <button
                  hlmBtn
                  variant="ghost"
                  size="sm"
                  class="text-destructive ml-auto"
                  [attr.aria-label]="('common.delete' | translate) + ' · ' + a.name"
                  (click)="remove(a)"
                >
                  <ng-icon name="lucideTrash2" />
                </button>
              </div>
            }
          </div>
        }
      </div>
    } @empty {
      <div class="card !p-0">
        <app-empty-state [icon]="icons.accounts" [text]="'accounts.empty' | translate">
          <button hlmBtn size="sm" (click)="openNew()">
            <ng-icon name="lucidePlus" />{{ 'accounts.new' | translate }}
          </button>
        </app-empty-state>
      </div>
    }

    <app-modal
      [open]="formOpen()"
      [title]="(editingId() ? 'accounts.edit' : 'accounts.new') | translate"
      (closed)="formOpen.set(false)"
    >
      <form novalidate class="form-grid" (submit)="$event.preventDefault(); save()">
        <div class="col-span-2">
          <label class="label" for="a-name">{{ 'common.name' | translate }}</label>
          <input
            id="a-name"
            hlmInput
            required
            maxlength="80"
            [value]="form().name"
            (input)="fs.touch('name'); patch({ name: $any($event.target).value })"
            [attr.aria-invalid]="!!fs.errors().name || null"
          />
          <app-field-error [error]="fs.errors().name" />
        </div>
        <div>
          <label class="label" for="a-kind">{{ 'accounts.kind' | translate }}</label>
          <app-select
            inputId="a-kind"
            [disabled]="!!editingId()"
            [options]="kindOptions()"
            [value]="form().kind"
            (valueChange)="patch({ kind: $any($event) })"
          />
        </div>
        <div>
          <label class="label" for="a-cur">{{ 'tx.currency' | translate }}</label>
          <input
            id="a-cur"
            hlmInput
            class="uppercase"
            maxlength="3"
            [disabled]="!!editingId()"
            [value]="form().currency"
            (input)="
              fs.touch('currency'); patch({ currency: $any($event.target).value.toUpperCase() })
            "
            [attr.aria-invalid]="!!fs.errors().currency || null"
          />
          <app-field-error [error]="fs.errors().currency" />
        </div>
        <div>
          <label class="label" for="a-ob">{{ 'accounts.openingBalance' | translate }}</label>
          <input
            id="a-ob"
            hlmInput
            class="num"
            inputmode="decimal"
            [value]="form().openingBalance"
            (input)="
              fs.touch('openingBalance'); patch({ openingBalance: $any($event.target).value })
            "
            [attr.aria-invalid]="!!fs.errors().openingBalance || null"
          />
          <app-field-error [error]="fs.errors().openingBalance" />
        </div>
        <div>
          <label class="label" for="a-obd">{{ 'accounts.openingBalanceOn' | translate }}</label>
          <app-date-field
            inputId="a-obd"
            [value]="form().openingBalanceOn"
            (valueChange)="patch({ openingBalanceOn: $event })"
          />
        </div>
        <div>
          <label class="label" for="a-inst">{{ 'accounts.institution' | translate }}</label>
          <input
            id="a-inst"
            hlmInput
            maxlength="80"
            [value]="form().institution"
            (input)="patch({ institution: $any($event.target).value })"
          />
        </div>
        <div>
          <label class="label" for="a-id">{{ 'accounts.identifier' | translate }}</label>
          <input
            id="a-id"
            hlmInput
            class="font-mono"
            maxlength="64"
            autocomplete="off"
            [placeholder]="editingId() ? ('accounts.identifierKeep' | translate) : 'PT50…'"
            (input)="patch({ identifier: $any($event.target).value })"
          />
          <p class="mt-1 text-[11px] text-muted-foreground">
            {{ 'accounts.identifierNote' | translate }}
          </p>
        </div>
        @if (canRestrict()) {
          <label class="col-span-2 mt-2 flex items-start gap-2 border-t pt-4 text-sm">
            <input
              type="checkbox"
              class="mt-0.5"
              data-testid="restricted-use"
              [checked]="form().restrictedUse"
              (change)="patch({ restrictedUse: $any($event.target).checked })"
            />
            <span
              >{{ 'accounts.restricted' | translate }}
              <span class="text-muted-foreground block text-xs">{{
                'accounts.restrictedHint' | translate
              }}</span></span
            >
          </label>
        }
        @if (canEarnInterest()) {
          <label class="col-span-2 flex items-start gap-2 text-sm">
            <input
              type="checkbox"
              class="mt-0.5"
              data-testid="earns-interest"
              [checked]="form().earnsInterest"
              (change)="patch({ earnsInterest: $any($event.target).checked })"
            />
            <span
              >{{ 'interest.earns' | translate }}
              <span class="text-muted-foreground block text-xs">{{
                'interest.earnsHint' | translate
              }}</span></span
            >
          </label>
        }
        @if (showInterest()) {
          <fieldset class="col-span-2 grid grid-cols-2 gap-3">
            <legend class="sr-only">{{ 'interest.section' | translate }}</legend>
            <div class="col-span-2 flex items-center gap-2 text-sm font-semibold">
              <ng-icon name="lucidePercent" class="text-primary" />{{
                'interest.section' | translate
              }}
            </div>
            <p class="col-span-2 -mt-2 text-[11px] text-muted-foreground">
              {{ 'interest.sectionHint' | translate }}
            </p>
            <div>
              <label class="label" for="a-rate">{{
                (editingId() && currentRate() ? 'interest.newRate' : 'interest.rate') | translate
              }}</label>
              <input
                id="a-rate"
                hlmInput
                class="num"
                inputmode="decimal"
                placeholder="2,25"
                [value]="form().rate"
                (input)="fs.touch('rate'); patch({ rate: $any($event.target).value })"
                [attr.aria-invalid]="!!fs.errors().rate || null"
              />
              <app-field-error [error]="fs.errors().rate" />
            </div>
            <div>
              <label class="label" for="a-rate-from">{{ 'interest.from' | translate }}</label>
              <app-date-field
                inputId="a-rate-from"
                [value]="form().rateFrom"
                (valueChange)="patch({ rateFrom: $event })"
              />
            </div>
            <div>
              <label class="label" for="a-wh">{{ 'interest.withholding' | translate }}</label>
              <input
                id="a-wh"
                hlmInput
                class="num"
                inputmode="decimal"
                [value]="form().withholding"
                (input)="patch({ withholding: $any($event.target).value })"
              />
            </div>
            <div>
              <label class="label" for="a-payout">{{ 'interest.payout' | translate }}</label>
              <app-select
                inputId="a-payout"
                [options]="payoutOptions()"
                [value]="form().interestPayout"
                (valueChange)="patch({ interestPayout: $any($event) })"
              />
            </div>
            @if (editingId() && (rates.value() ?? []).length) {
              <div class="col-span-2">
                <p class="label">{{ 'interest.history' | translate }}</p>
                <ul class="divide-y rounded-md border text-sm">
                  @for (r of rates.value(); track r.id; let first = $first) {
                    <li class="flex items-center gap-3 px-3 py-1.5">
                      <span class="text-muted-foreground w-28">{{
                        r.effectiveFrom | day: 'short'
                      }}</span>
                      <span class="num flex-1 font-medium">
                        {{ r.annualRatePercent / 100 | pct: 2 }}
                        <span class="text-xs font-normal text-muted-foreground">
                          ·
                          {{
                            'interest.withheld'
                              | translate: { pct: (r.withholdingPercent / 100 | pct: 0) }
                          }}
                        </span>
                      </span>
                      @if (first) {
                        <button
                          type="button"
                          hlmBtn
                          variant="ghost"
                          size="icon-sm"
                          class="text-destructive hover:text-destructive"
                          (click)="removeRate(r)"
                          [attr.aria-label]="'interest.removeLatest' | translate"
                          [attr.title]="'interest.removeLatest' | translate"
                        >
                          <ng-icon name="lucideTrash2" />
                        </button>
                      }
                    </li>
                  }
                </ul>
              </div>
            }
          </fieldset>
        }
        <app-form-alert class="col-span-2" [message]="fs.message()" />
        <div class="col-span-2 flex justify-end gap-2 pt-2">
          <button type="button" hlmBtn variant="outline" (click)="formOpen.set(false)">
            {{ 'common.cancel' | translate }}
          </button>
          <button hlmBtn><ng-icon name="lucideSave" />{{ 'common.save' | translate }}</button>
        </div>
      </form>
    </app-modal>
  `,
})
export class AccountsComponent {
  protected readonly icons = PAGE_ICONS;
  protected readonly fs = new FormState<'name' | 'currency' | 'openingBalance' | 'rate'>();
  protected readonly kindIcon: Record<AccountKind, string> = {
    Bank: 'lucideLandmark',
    Cash: 'lucideBanknote',
    CreditCard: 'lucideCreditCard',
    Savings: 'lucidePiggyBank',
    Broker: 'lucideBriefcase',
    Loan: 'lucideHandCoins',
    Other: 'lucideWallet',
    Person: 'lucideUsers',
  };
  private readonly api = inject(Api);
  private readonly confirm = inject(Confirm);
  private readonly events = inject(DataEvents);
  private readonly toasts = inject(Toasts);
  private readonly money = inject(MoneyPipe);
  private readonly day = inject(DayPipe);
  private readonly i18n = inject(TranslateService);
  private readonly prefs = inject(Prefs);
  protected readonly kinds: AccountKind[] = [
    'Bank',
    'Cash',
    'CreditCard',
    'Savings',
    'Loan',
    'Other',
  ];
  protected readonly kindOptions = computed<SelectOption[]>(() => {
    this.prefs.translations();
    return this.kinds.map((k) => ({ value: k, label: this.i18n.instant(`accountKind.${k}`) }));
  });
  protected readonly showArchived = signal(false);
  protected readonly formOpen = signal(false);
  protected readonly editingId = signal<string | null>(null);
  protected readonly form = signal<AccountForm>(EMPTY);
  protected readonly canEarnInterest = computed(() => supportsInterest(this.form().kind));
  protected readonly canRestrict = computed(() => canBeRestricted(this.form().kind));
  protected readonly showInterest = computed(
    () => this.canEarnInterest() && this.form().earnsInterest,
  );
  protected readonly payoutOptions = computed<SelectOption[]>(() => {
    this.prefs.translations();
    return (['Monthly', 'Daily'] as InterestPayout[]).map((p) => ({
      value: p,
      label: this.i18n.instant(`interest.payouts.${p}`),
    }));
  });
  /** Rate history of the account being edited, newest first. */
  protected readonly rates = rxResource({
    params: () => {
      const id = this.editingId();
      return id ? { id, v: this.events.version() } : undefined;
    },
    stream: ({ params }) => this.api.interestRates(params.id),
  });
  protected readonly currentRate = computed(() => {
    const id = this.editingId();
    return (
      (this.accounts.value() ?? []).find((a) => a.id === id)?.interest?.annualRatePercent ?? null
    );
  });
  protected readonly accounts = liveResource({
    params: () => this.events.version(),
    stream: () => this.api.accounts(true),
  });
  private readonly loans = liveResource({
    params: () => this.events.version(),
    stream: () => this.api.loans(),
  });
  protected loanFor = (accountId: string) =>
    (this.loans.value() ?? []).find((l) => l.accountId === accountId) ?? null;
  private readonly buckets = liveResource({
    params: () => this.events.version(),
    stream: () => this.api.buckets(),
  });
  /** Today's gross interest: balance × TANB / 365 (the app's and the banks' day count). */
  protected dailyGross(a: Account): number | null {
    const rate = a.interest?.annualRatePercent;
    if (rate == null || a.balance <= 0) return null;
    return Math.round(((a.balance * rate) / 100 / 365) * 100) / 100;
  }

  /** When this year's interest only starts later than 1 January (the account or its rate is newer). */
  protected sinceThisYear(since: string | null | undefined): string | null {
    return since && !since.endsWith('-01-01') ? since : null;
  }

  protected readonly bucketOptions = computed<SelectOption[]>(() => {
    this.prefs.translations();
    return [
      { value: '', label: this.i18n.instant('accounts.noBucket') },
      ...(this.buckets.value() ?? [])
        .filter((b) => !b.archived)
        .map((b) => ({ value: b.id, label: bucketLabel(this.i18n, b.name) })),
    ];
  });
  private readonly portfolio = liveResource({
    params: () => this.events.version(),
    stream: () => this.api.portfolioSummary(),
  });

  /** Up to two letters for a bank's badge: "Santander" → "S", "Caixa Geral" → "CG". */
  protected monogram(institution: string | null | undefined): string {
    const words = (institution ?? '')
      .trim()
      .split(/\s+/)
      .filter((w) => /^\p{L}/u.test(w));
    return words
      .slice(0, 2)
      .map((w) => w[0].toUpperCase())
      .join('');
  }

  /** A stable colour per bank, readable with white text in both themes. */
  protected institutionColor(institution: string | null | undefined): string {
    const name = (institution ?? '').trim().toLowerCase();
    let hash = 0;
    for (const c of name) hash = (hash * 31 + c.charCodeAt(0)) >>> 0;
    return `oklch(0.58 0.13 ${hash % 360})`;
  }

  /** Which broker a synced account belongs to (its institution is the provider's name). */
  protected brokerOf(a: Account): Broker | null {
    if (a.kind !== 'Broker') return null;
    const institution = a.institution ?? '';
    if (institution.startsWith('Trading 212')) return 'Trading212';
    if (institution.startsWith('Interactive Brokers')) return 'InteractiveBrokers';
    if (institution.startsWith('Binance')) return 'Binance';
    if (institution.startsWith('Manual')) return 'Manual';
    return null;
  }

  /** Market value + cash of a synced broker account; null until the portfolio has loaded. */
  protected brokerValue(accountId: string): number | null {
    const account = this.portfolio.value()?.accounts.find((x) => x.accountId === accountId);
    return account ? account.marketValue + account.cash : null;
  }
  /** People live on the Sharing page. */
  protected readonly visible = computed(() =>
    (this.accounts.value() ?? []).filter(
      (a) => a.kind !== 'Person' && (this.showArchived() || !a.archived),
    ),
  );

  /** "kind": everyday money, savings, investments, debts. "institution": each bank with its sub-accounts. */
  protected readonly groupBy = signal<'kind' | 'institution'>(readGroupBy());

  protected setGroupBy(mode: 'kind' | 'institution') {
    this.groupBy.set(mode);
    try {
      localStorage.setItem('pf.accountsGroupBy', mode);
    } catch {
      // Private mode or blocked storage: the choice lasts for this visit only.
    }
  }

  /** Accounts by what they are: everyday money, savings, investments, debts (cards and loans). */
  protected readonly groups = computed<
    { key: string; title: string | null; total: number | null; accounts: Account[] }[]
  >(() => {
    if (this.groupBy() === 'institution') {
      // One block per institution (Revolut: main account, vaults and savings together) with its total.
      const byName = new Map<string, Account[]>();
      for (const a of this.visible()) {
        const name = a.institution?.trim() || '';
        byName.set(name.toLowerCase(), [...(byName.get(name.toLowerCase()) ?? []), a]);
      }
      return [...byName.values()]
        .map((accounts) => ({
          key: 'i:' + (accounts[0].institution?.trim().toLowerCase() || '-'),
          title: accounts[0].institution?.trim() || null,
          total: accounts.reduce((sum, a) => sum + a.balance, 0),
          accounts,
        }))
        .sort((x, y) =>
          x.title === null ? 1 : y.title === null ? -1 : (y.total ?? 0) - (x.total ?? 0),
        );
    }
    const groupOf = (a: Account) =>
      a.kind === 'Savings'
        ? 'savings'
        : a.kind === 'Broker'
          ? 'investments'
          : a.kind === 'CreditCard' || a.kind === 'Loan'
            ? 'debts'
            : 'money';
    return ['money', 'savings', 'investments', 'debts']
      .map((key) => ({
        key,
        title: null,
        total: null,
        accounts: this.visible().filter((a) => groupOf(a) === key),
      }))
      .filter((g) => g.accounts.length > 0);
  });

  protected patch(p: Partial<AccountForm>) {
    // Choosing "savings" on a new account usually means it pays interest: tick it (it can be unticked).
    const tick = p.kind === 'Savings' && !this.editingId() ? { earnsInterest: true } : {};
    this.form.update((f) => ({ ...f, ...p, ...tick }));
  }

  protected openNew() {
    this.editingId.set(null);
    this.form.set({ ...EMPTY, openingBalanceOn: today(), rateFrom: today() });
    this.fs.reset();
    this.formOpen.set(true);
  }

  protected openEdit(a: Account) {
    this.editingId.set(a.id);
    this.form.set({
      name: a.name,
      kind: a.kind,
      currency: a.currency,
      openingBalance: String(a.openingBalance),
      openingBalanceOn: a.openingBalanceOn,
      institution: a.institution ?? '',
      identifier: '',
      interestPayout: a.interest?.payout ?? 'Monthly',
      earnsInterest: (a.interest?.annualRatePercent ?? 0) > 0,
      restrictedUse: a.restrictedUse ?? false,
      rate: '',
      rateFrom: today(),
      withholding: String(a.interest?.withholdingPercent ?? DEFAULT_WITHHOLDING),
    });
    this.fs.reset();
    this.formOpen.set(true);
  }

  protected async save() {
    const f = this.form();
    const body = {
      name: f.name,
      kind: f.kind,
      currency: f.currency,
      openingBalance: parseAmount(f.openingBalance) ?? 0,
      openingBalanceOn: f.openingBalanceOn,
      institution: f.institution || null,
      identifier: f.identifier || null,
      interestPayout: supportsInterest(f.kind) ? f.interestPayout : null,
      restrictedUse: canBeRestricted(f.kind) && f.restrictedUse,
    };
    const earns = supportsInterest(f.kind) && f.earnsInterest;
    const rate = earns && f.rate.trim() ? parseAmount(f.rate) : null;
    // Unticked on an account that paid interest: a 0 % rate from today stops the estimate (history stays).
    const stops = !earns && !!this.editingId() && (this.currentRate() ?? 0) > 0;
    const valid = this.fs.check({
      name: rules.required(f.name),
      currency: /^[A-Za-z]{3}$/.test(f.currency) ? undefined : 'validation.currency',
      openingBalance: rules.number(f.openingBalance, parseAmount(f.openingBalance)),
      rate:
        f.rate.trim() && earns && (rate === null || rate < 0 || rate > 100)
          ? 'validation.percent'
          : undefined,
    });
    if (!valid) return;
    try {
      let id = this.editingId();
      if (id) await firstValueFrom(this.api.updateAccount(id, body));
      else id = (await firstValueFrom(this.api.createAccount(body))).id;
      if (stops) {
        await firstValueFrom(
          this.api.addInterestRate(id, {
            annualRatePercent: 0,
            effectiveFrom: today(),
            withholdingPercent: parseAmount(f.withholding),
          }),
        );
      }
      if (rate !== null) {
        // A rate change adds a new period from its date; earlier periods are never rewritten.
        await firstValueFrom(
          this.api.addInterestRate(id, {
            annualRatePercent: rate,
            effectiveFrom: f.rateFrom || f.openingBalanceOn,
            withholdingPercent: parseAmount(f.withholding),
          }),
        );
      }
      this.formOpen.set(false);
      this.events.bump();
      this.toasts.show(this.i18n.instant('common.saved'));
    } catch (err) {
      this.fs.fail(err);
    }
  }

  protected async removeRate(r: InterestRate) {
    const id = this.editingId();
    if (!id) return;
    try {
      await firstValueFrom(this.api.deleteInterestRate(id, r.id));
      this.events.bump();
    } catch (err) {
      this.toasts.error(err);
    }
  }

  protected async setAllocationBucket(a: Account, bucketId: string) {
    try {
      await firstValueFrom(this.api.setAccountAllocationBucket(a.id, bucketId || null));
      this.toasts.show(this.i18n.instant('accounts.countsTowardsSaved'));
      this.events.bump(); // monthly figures and the notification centre follow
    } catch (err) {
      this.toasts.error(err);
    }
  }

  protected readonly adjusting = signal<string | null>(null);

  protected signedAmount(value: number | null | undefined, currency: string): string {
    return unbroken(this.money.transform(value, currency, true));
  }

  protected async adjustToBank(a: Account): Promise<void> {
    const ok = await this.confirm.ask(
      this.i18n.instant('accounts.adjustAsk', {
        name: a.name,
        amount: this.signedAmount(a.recordsDifference, a.currency),
        date: this.day.transform(a.bankBalanceOn),
      }),
      { confirmLabel: this.i18n.instant('accounts.adjust') },
    );
    if (!ok) return;
    this.adjusting.set(a.id);
    try {
      await firstValueFrom(this.api.adjustToBank(a.id));
      this.toasts.show(this.i18n.instant('accounts.adjusted'));
    } catch (err) {
      this.toasts.error(err);
    } finally {
      this.adjusting.set(null);
      this.events.bump();
    }
  }

  protected async remove(a: Account) {
    try {
      if (await deleteAccountConfirmed(this.api, this.confirm, this.i18n, a.id)) {
        this.events.bump();
        this.toasts.show(this.i18n.instant('deletion.done'));
      }
    } catch (err) {
      this.toasts.error(err);
    }
  }

  protected async toggleArchive(a: Account) {
    try {
      await firstValueFrom(
        a.archived ? this.api.restoreAccount(a.id) : this.api.archiveAccount(a.id),
      );
      this.events.bump();
    } catch (err) {
      this.toasts.error(err);
    }
  }
}

/** The remembered grouping of the accounts page (by kind unless the owner chose institutions). */
function readGroupBy(): 'kind' | 'institution' {
  try {
    return localStorage.getItem('pf.accountsGroupBy') === 'institution' ? 'institution' : 'kind';
  } catch {
    return 'kind';
  }
}
