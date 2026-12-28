import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { accountOption } from '../../shared/account-option';
import { liveResource } from '../../core/resource';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { firstValueFrom, of } from 'rxjs';
import { Api } from '../../core/api';
import { DataEvents, QuickAdd } from '../../core/data-events';
import { MoneyPipe, today } from '../../core/format';
import {
  AssetClass,
  AssetPriceSource,
  ExpenseNature,
  FLOW_TYPES,
  InstrumentMatch,
  InvestmentAsset,
  InvestmentAssetKind,
  TransactionFlow,
  TransactionRequest,
  TransactionShare,
  TransactionType,
  flowOf,
} from '../../core/models';
import { Prefs } from '../../core/prefs';
import { Toasts } from '../../core/toast';
import { BankFedNoticeComponent } from '../../shared/bank-fed-notice';
import { ModalComponent } from '../../shared/modal';
import { CategoryLabelPipe, categoryLabel } from '../../shared/category-label';
import { bucketLabel } from '../../shared/bucket-label';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { HlmInputImports } from '@spartan-ng/helm/input';
import { HlmTextareaImports } from '@spartan-ng/helm/textarea';
import { SelectComponent, SelectOption } from '../../shared/select';
import { DateFieldComponent } from '../../shared/date-field';
import { InstrumentSearchComponent } from './instrument-search';
import { APP_ICONS } from '../../shared/icons';
import { parseAmount, parseDecimal } from '../../shared/parse-amount';
import {
  SplitDraftLine,
  SplitLinesComponent,
  fromSplits,
  splitError,
  startSplit,
  toSplitRequests,
} from '../../shared/split-lines';
import {
  SharePerson,
  equalShares,
  ownerPart,
  personForName,
  shareError,
  shareablePeople,
  toShareRequests,
} from '../../shared/share-lines';

export { parseAmount, parseDecimal } from '../../shared/parse-amount';

const FLOWS: TransactionFlow[] = ['Everyday', 'Investment', 'Movement'];
const ASSET_KINDS: InvestmentAssetKind[] = ['Stock', 'Etf', 'Crypto', 'Fund', 'Bond', 'Other'];

/** Default allocation bucket (by system key) for each asset type. */
const BUCKET_FOR_KIND: Record<InvestmentAssetKind, string> = {
  Stock: 'stocks-etfs',
  Etf: 'stocks-etfs',
  Fund: 'stocks-etfs',
  Other: 'stocks-etfs',
  Crypto: 'crypto',
  Bond: 'bonds',
};

@Component({
  selector: 'app-quick-add',
  imports: [
    NgIcon,
    DateFieldComponent,
    SelectComponent,
    HlmTextareaImports,
    HlmInputImports,
    HlmButtonImports,
    BankFedNoticeComponent,
    ModalComponent,
    TranslatePipe,
    CategoryLabelPipe,
    MoneyPipe,
    InstrumentSearchComponent,
    SplitLinesComponent,
  ],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-modal
      [open]="quick.open()"
      [title]="(quick.editing() ? 'tx.edit' : 'tx.add') | translate"
      width="34rem"
      (closed)="quick.close()"
    >
      <form
        class="space-y-4"
        (submit)="$event.preventDefault(); save(false)"
        (keydown.control.enter)="save(true)"
      >
        <!-- Two levels: everyday money, investments and transfers are different things and reported apart. -->
        <div class="space-y-2">
          <!-- Labels may wrap on phones: the pill stretches to the bar's full height instead of hugging the text. -->
          <div class="segmented flex h-auto min-h-9 w-full items-stretch">
            @for (f of flows; track f) {
              <button
                type="button"
                class="min-w-0 flex-1 !h-auto !whitespace-normal py-1.5 text-center leading-tight"
                [class.active]="flow() === f"
                (click)="setFlow(f)"
              >
                {{ 'flow.' + f | translate }}
              </button>
            }
          </div>
          <div class="flex flex-wrap gap-2">
            @for (t of flowTypes(); track t) {
              <button
                type="button"
                class="chip"
                [class.chip-active]="type() === t"
                (click)="setType(t)"
              >
                {{ 'type.' + t | translate }}
              </button>
            }
          </div>
        </div>

        @if (broker(); as b) {
          <!-- Recording a broker's deposit or withdrawal: what each type means for what counts as invested. -->
          <p class="text-muted-foreground text-xs" data-testid="broker-movement-hint">
            {{
              (type() !== 'Transfer'
                ? 'brokerMovements.investHint'
                : b.withdrawal
                  ? 'brokerMovements.transferOutHint'
                  : 'brokerMovements.transferInHint'
              ) | translate: { broker: b.name }
            }}
          </p>
        }

        @if (isInvestment()) {
          <section class="space-y-3 rounded-xl border border-dashed p-3">
            <div>
              <span class="label">{{ 'asset.kind' | translate }}</span>
              <div class="flex flex-wrap gap-2">
                @for (k of assetKinds; track k) {
                  <button
                    type="button"
                    class="chip"
                    [class.chip-active]="assetKind() === k"
                    (click)="setAssetKind(k)"
                  >
                    {{ 'investmentKind.' + k | translate }}
                  </button>
                }
              </div>
            </div>

            @if (assetKind() === 'Crypto') {
              <p class="text-muted-foreground text-xs">{{ 'asset.cryptoManual' | translate }}</p>
            } @else {
              <app-instrument-search (picked)="pickInstrument($event)" />
            }

            <div class="grid grid-cols-1 gap-3 sm:grid-cols-[8rem_1fr]">
              <div>
                <label class="label" for="qa-symbol">{{ 'asset.symbol' | translate }}</label>
                <input
                  id="qa-symbol"
                  hlmInput
                  class="uppercase"
                  maxlength="32"
                  autocomplete="off"
                  [value]="symbol()"
                  (input)="symbol.set($any($event.target).value); markManual()"
                />
              </div>
              <div>
                <label class="label" for="qa-asset-name">{{ 'asset.name' | translate }}</label>
                <input
                  id="qa-asset-name"
                  hlmInput
                  maxlength="200"
                  autocomplete="off"
                  [value]="assetName()"
                  (input)="assetName.set($any($event.target).value)"
                />
              </div>
            </div>

            <div class="grid grid-cols-2 gap-3">
              <div>
                <label class="label" for="qa-qty">{{ 'asset.quantity' | translate }}</label>
                <input
                  id="qa-qty"
                  hlmInput
                  class="num"
                  inputmode="decimal"
                  autocomplete="off"
                  [value]="quantity()"
                  (input)="quantity.set($any($event.target).value); recalcAmount()"
                />
              </div>
              <div>
                <label class="label" for="qa-price">{{ 'asset.unitPrice' | translate }}</label>
                <input
                  id="qa-price"
                  hlmInput
                  class="num"
                  inputmode="decimal"
                  autocomplete="off"
                  [value]="unitPrice()"
                  (input)="
                    unitPrice.set($any($event.target).value); priceNote.set(''); recalcAmount()
                  "
                />
              </div>
            </div>
            @if (priceNote()) {
              <p class="text-muted-foreground text-xs" aria-live="polite">{{ priceNote() }}</p>
            }
            @if (isin()) {
              <p class="text-muted-foreground text-xs">ISIN {{ isin() }}</p>
            }
          </section>
        }

        <div class="grid grid-cols-[minmax(0,1fr)_auto] gap-3">
          <div>
            <label class="label" for="qa-amount">{{ 'tx.amount' | translate }}</label>
            <input
              #amountInput
              id="qa-amount"
              hlmInput
              class="num h-12 text-2xl font-semibold md:text-2xl"
              inputmode="decimal"
              autocomplete="off"
              placeholder="0,00"
              [value]="amount()"
              (input)="amount.set($any($event.target).value); amountTouched.set(true)"
            />
          </div>
          <div>
            <label class="label" for="qa-currency">{{ 'tx.currency' | translate }}</label>
            <app-select
              inputId="qa-currency"
              class="w-24"
              triggerClass="data-[size=default]:h-12"
              [options]="currencyOptions"
              [value]="currency()"
              (valueChange)="currency.set($event)"
            />
          </div>
        </div>

        @if (currency() !== 'EUR') {
          <div>
            <label class="label" for="qa-fx">{{
              'tx.fxRate' | translate: { currency: currency() }
            }}</label>
            <input
              id="qa-fx"
              hlmInput
              class="num"
              inputmode="decimal"
              [value]="fxRate()"
              (input)="fxRate.set($any($event.target).value)"
            />
          </div>
        }

        @if ((type() === 'Expense' || type() === 'Income') && splitMode()) {
          <div>
            <div class="mb-1 flex items-center justify-between gap-2">
              <span class="label !mb-0">{{ 'split.title' | translate }}</span>
              <button
                type="button"
                hlmBtn
                variant="ghost"
                size="sm"
                data-testid="split-cancel"
                (click)="cancelSplit()"
              >
                {{ 'split.single' | translate }}
              </button>
            </div>
            <app-split-lines
              idPrefix="qa-split"
              [(lines)]="splitLines"
              [options]="splitCategoryOptions()"
              [total]="parsedAmount()"
              [currency]="currency()"
            />
          </div>
        } @else if (type() === 'Expense' || type() === 'Income') {
          <div>
            <div class="mb-1 flex items-center justify-between gap-2">
              <span class="label !mb-0">{{ 'tx.category' | translate }}</span>
              <button
                type="button"
                hlmBtn
                variant="ghost"
                size="sm"
                data-testid="split-start"
                (click)="startSplitMode()"
              >
                <ng-icon name="lucideChartPie" />{{ 'split.action' | translate }}
              </button>
            </div>
            <div class="flex flex-wrap gap-2">
              @for (c of suggested(); track c.id) {
                <button
                  type="button"
                  class="chip"
                  [class.chip-active]="categoryId() === c.id"
                  (click)="pickCategory(c.id)"
                >
                  <span class="h-2 w-2 rounded-full" [style.background]="c.color"></span
                  >{{ c | categoryLabel }}
                </button>
              }
            </div>
            <app-select
              class="mt-2"
              [options]="categorySelectOptions()"
              [value]="categoryId() ?? ''"
              [ariaLabel]="'tx.category' | translate"
              (valueChange)="pickCategory($event)"
            />
          </div>
        }

        @if (type() === 'Expense') {
          <div class="segmented">
            @if (splitMode()) {
              <button type="button" [class.active]="nature() === null" (click)="nature.set(null)">
                {{ 'split.naturePerCategory' | translate }}
              </button>
            }
            @for (n of natures; track n) {
              <button type="button" [class.active]="nature() === n" (click)="nature.set(n)">
                {{ 'nature.' + n | translate }}
              </button>
            }
          </div>
        }

        @if (type() === 'Savings' || isInvestment()) {
          <div>
            <label class="label" for="qa-bucket">{{ 'tx.bucket' | translate }}</label>
            <app-select
              inputId="qa-bucket"
              [options]="bucketSelectOptions()"
              [value]="bucketId() ?? ''"
              (valueChange)="bucketId.set($event || null)"
            />
          </div>
        }

        <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <div>
            <label class="label" for="qa-account">{{ accountLabel() | translate }}</label>
            <app-select
              inputId="qa-account"
              [options]="accountOptions()"
              [value]="accountId() ?? ''"
              (valueChange)="accountId.set($event)"
            />
          </div>
          <div>
            <label class="label" for="qa-date">{{ 'tx.date' | translate }}</label>
            <app-date-field inputId="qa-date" [value]="date()" (valueChange)="setDate($event)" />
          </div>
        </div>

        @if (isMovement() || isInvestment()) {
          <div>
            <label class="label" for="qa-to">{{
              (isInvestment() ? 'tx.brokerAccount' : 'tx.toAccount') | translate
            }}</label>
            <app-select
              inputId="qa-to"
              [options]="counterAccountOptions()"
              [value]="counterAccountId() ?? ''"
              (valueChange)="counterAccountId.set($event || null)"
            />
          </div>
        }

        @if (fedByBank()) {
          <app-bank-fed-notice (followed)="quick.close()" />
        }

        @if (type() === 'Savings' && (goals.value() ?? []).length) {
          <!-- Recording a month's savings allocation asks which goal it is for (the goal's account, if any, becomes
               the destination, so the goal that follows it moves). -->
          <div [class]="askGoal() ? 'rounded-xl bg-primary/5 p-3 ring-1 ring-primary/30' : ''">
            <label class="label" for="qa-goal">{{
              (askGoal() ? 'tx.goalQuestion' : 'tx.goal') | translate
            }}</label>
            <app-select
              inputId="qa-goal"
              [options]="goalOptions()"
              [value]="goalId() ?? ''"
              (valueChange)="pickGoal($event || null)"
            />
          </div>
        }

        @if (type() === 'Expense' && !splitMode()) {
          <!-- Money given back for a cost: it lowers the category's spending instead of counting as income. -->
          <label class="flex items-start gap-2 text-sm">
            <input
              type="checkbox"
              class="mt-0.5"
              data-testid="qa-refund"
              [checked]="isRefund()"
              (change)="isRefund.set($any($event.target).checked)"
            />
            <span
              >{{ 'tx.refund' | translate }}
              <span class="text-muted-foreground block text-xs">{{
                'tx.refundHint' | translate
              }}</span></span
            >
          </label>
        }

        @if (canShare()) {
          <!-- Shared with people: the account pays it all, spending counts only the owner's part (ADR-0011). -->
          <div class="rounded-lg border p-3" data-testid="qa-share">
            <label class="flex items-start gap-2 text-sm">
              <input
                type="checkbox"
                class="mt-0.5"
                [checked]="shareMode()"
                (change)="setShareMode($any($event.target).checked)"
              />
              <span
                >{{ 'tx.share' | translate }}
                <span class="text-muted-foreground block text-xs">{{
                  'tx.shareHint' | translate
                }}</span></span
              >
            </label>
            @if (shareMode()) {
              <div class="mt-3 flex flex-wrap gap-1.5">
                @for (p of people(); track p.id) {
                  <button
                    type="button"
                    class="chip"
                    [class.chip-active]="sharePeople().includes(p.id)"
                    (click)="togglePerson(p.id)"
                  >
                    {{ p.name }}
                  </button>
                }
              </div>
              <div class="mt-3">
                <label class="label" for="qa-share-name">{{ 'tx.shareName' | translate }}</label>
                <div class="flex gap-2">
                  <input
                    id="qa-share-name"
                    hlmInput
                    class="min-w-0 flex-1"
                    maxlength="80"
                    autocomplete="off"
                    [placeholder]="'tx.shareNamePlaceholder' | translate"
                    [value]="typedName()"
                    (input)="typedName.set($any($event.target).value)"
                    (keydown.enter)="$event.preventDefault(); addTypedPerson()"
                  />
                  <button
                    type="button"
                    hlmBtn
                    variant="outline"
                    data-testid="qa-share-add"
                    [disabled]="!typedName().trim()"
                    (click)="addTypedPerson()"
                  >
                    <ng-icon name="lucidePlus" />{{ 'tx.shareAdd' | translate }}
                  </button>
                </div>
                @if (newPeople().length) {
                  <p class="text-muted-foreground mt-1 text-xs">
                    {{ 'tx.shareOneOff' | translate }}
                  </p>
                }
              </div>
              <div
                class="segmented mt-3 text-xs"
                role="group"
                [attr.aria-label]="'tx.share' | translate"
              >
                <button type="button" [class.active]="shareEqual()" (click)="shareEqual.set(true)">
                  {{ 'tx.shareEqual' | translate }}
                </button>
                <button type="button" [class.active]="!shareEqual()" (click)="customShares()">
                  {{ 'tx.shareCustom' | translate }}
                </button>
              </div>
              @if (!shareEqual()) {
                <div class="mt-3 space-y-2">
                  @for (p of selectedPeople(); track p.id) {
                    <div class="flex items-center gap-2 text-sm">
                      <span class="min-w-0 flex-1 truncate">{{ p.name }}</span>
                      <input
                        hlmInput
                        class="num h-8 w-28"
                        inputmode="decimal"
                        [attr.aria-label]="p.name"
                        [value]="shareAmounts()[p.id] ?? ''"
                        (input)="setShareAmount(p.id, $any($event.target).value)"
                      />
                    </div>
                  }
                </div>
              }
              @if (shares().length) {
                <p class="text-muted-foreground mt-3 text-xs">
                  {{ 'tx.yourPart' | translate: { amount: (yourPart() | money) } }}
                  @if (shareEqual()) {
                    · {{ 'tx.eachPart' | translate: { amount: (shares()[0].amount | money) } }}
                  }
                </p>
              }
            }
          </div>
        }

        <div>
          <label class="label" for="qa-desc">{{ 'tx.description' | translate }}</label>
          <input
            id="qa-desc"
            hlmInput
            maxlength="200"
            [value]="description()"
            (input)="description.set($any($event.target).value)"
          />
        </div>

        <details class="text-sm" [open]="!!notes()">
          <summary class="cursor-pointer text-muted-foreground">
            {{ 'tx.notes' | translate }}
          </summary>
          <textarea
            hlmTextarea
            class="mt-2"
            rows="2"
            maxlength="2000"
            [value]="notes()"
            (input)="notes.set($any($event.target).value)"
          ></textarea>
        </details>

        @if (error()) {
          <p
            class="rounded-xl bg-rose-50 px-3 py-2 text-sm text-rose-700 dark:bg-rose-500/10 dark:text-rose-300"
          >
            {{ error() }}
          </p>
        }

        @if (isInvestment()) {
          <p class="text-muted-foreground text-xs">{{ 'tx.investmentHint' | translate }}</p>
        }

        <div
          class="flex flex-col-reverse gap-2 pt-2 sm:flex-row sm:items-center sm:justify-between"
        >
          <span class="hidden text-xs text-muted-foreground sm:inline">{{
            'tx.shortcuts' | translate
          }}</span>
          <div class="grid auto-cols-fr grid-flow-col gap-2 sm:flex">
            @if (!quick.editing()) {
              <button
                type="button"
                hlmBtn
                variant="outline"
                class="whitespace-nowrap"
                [disabled]="saving()"
                (click)="save(true)"
              >
                <ng-icon name="lucidePlus" />{{ 'tx.saveAndNew' | translate }}
              </button>
            }
            <button type="submit" hlmBtn [disabled]="saving()">
              <ng-icon
                [name]="saving() ? 'lucideLoaderCircle' : 'lucideSave'"
                [class]="saving() ? 'motion-safe:animate-spin' : ''"
              />{{ 'common.save' | translate }}
            </button>
          </div>
        </div>
      </form>
    </app-modal>
  `,
})
export class QuickAddComponent {
  protected readonly quick = inject(QuickAdd);
  private readonly api = inject(Api);
  private readonly events = inject(DataEvents);
  private readonly prefs = inject(Prefs);
  private readonly toasts = inject(Toasts);
  private readonly i18n = inject(TranslateService);
  private readonly amountInput = viewChild<ElementRef<HTMLInputElement>>('amountInput');

  protected readonly flows = FLOWS;
  protected readonly assetKinds = ASSET_KINDS;
  protected readonly natures: ExpenseNature[] = ['Variable', 'Fixed'];
  protected readonly currencies = [
    'EUR',
    'USD',
    'GBP',
    'CHF',
    'JPY',
    'CAD',
    'AUD',
    'SEK',
    'NOK',
    'DKK',
    'PLN',
    'BRL',
  ];
  protected readonly currencyOptions: SelectOption[] = this.currencies.map((c) => ({
    value: c,
    label: c,
  }));

  protected readonly type = signal<TransactionType>('Expense');
  protected readonly amount = signal('');
  protected readonly currency = signal('EUR');
  protected readonly fxRate = signal('');
  protected readonly accountId = signal<string | null>(null);
  protected readonly counterAccountId = signal<string | null>(null);
  protected readonly categoryId = signal<string | null>(null);
  /** null only while split: each line then takes its category's default nature. */
  protected readonly nature = signal<ExpenseNature | null>('Variable');
  /** "Dividir por categorias": one movement spread over several category lines. */
  protected readonly splitMode = signal(false);
  protected readonly isRefund = signal(false);
  /** Shared with people (ADR-0011): equal parts with the owner, or an amount per person. */
  protected readonly shareMode = signal(false);
  protected readonly sharePeople = signal<string[]>([]);
  protected readonly shareEqual = signal(true);
  protected readonly shareAmounts = signal<Record<string, string>>({});
  /** The expense being edited had shares: saving without them removes them. */
  private readonly hadShares = signal(false);
  protected readonly splitLines = signal<SplitDraftLine[]>([]);
  protected readonly parsedAmount = computed(() => parseAmount(this.amount()));
  protected readonly bucketId = signal<string | null>(null);
  protected readonly goalId = signal<string | null>(null);
  /** Opened to record a savings allocation: the goal question is highlighted. */
  protected readonly askGoal = signal(false);

  /** A goal that follows an account sends the money there: its balance is the goal's progress. */
  protected pickGoal(id: string | null) {
    this.goalId.set(id);
    const account = (this.goals.value() ?? []).find((g) => g.id === id)?.accountId;
    if (account && account !== this.accountId()) this.counterAccountId.set(account);
  }
  protected readonly date = signal(today());
  protected readonly description = signal('');
  protected readonly notes = signal('');
  protected readonly saving = signal(false);
  protected readonly error = signal('');

  // Investment entries: what was bought or sold.
  protected readonly assetKind = signal<InvestmentAssetKind>('Etf');
  protected readonly symbol = signal('');
  protected readonly assetName = signal('');
  protected readonly isin = signal<string | null>(null);
  protected readonly quantity = signal('');
  protected readonly unitPrice = signal('');
  protected readonly priceSource = signal<AssetPriceSource>('Manual');
  protected readonly priceNote = signal('');
  /** Once the user types an amount, quantity × price no longer overwrites it. */
  protected readonly amountTouched = signal(false);
  /** The instrument picked from the search, kept to refresh its price when the date changes. */
  private readonly picked = signal<InstrumentMatch | null>(null);
  private quoteRequest = 0;

  private readonly active = computed(() => this.quick.open());
  protected readonly accounts = liveResource({
    params: () => this.active() || undefined,
    stream: () => this.api.accounts(),
  });
  protected readonly categories = liveResource({
    params: () => this.active() || undefined,
    stream: () => this.api.categories(),
  });
  protected readonly buckets = liveResource({
    params: () => this.active() || undefined,
    stream: () => this.api.buckets(),
  });
  protected readonly goals = liveResource({
    params: () => this.active() || undefined,
    stream: () => this.api.goals(),
  });
  protected readonly defaults = liveResource({
    params: () => (this.active() && !this.quick.editing()) || undefined,
    stream: () => this.api.quickAddDefaults(),
  });

  protected readonly manualAccounts = computed(() =>
    (this.accounts.value() ?? []).filter((a) => a.isManual && !a.archived),
  );
  private readonly sharing = liveResource({
    params: () => (this.active() ? { version: this.events.version() } : undefined),
    stream: () => this.api.sharing(),
  });
  /** The people sharing the expense being edited, kept even if archived or the list is still loading. */
  private readonly expensePeople = signal<TransactionShare[]>([]);
  protected readonly newPeople = signal<SharePerson[]>([]);
  protected readonly typedName = signal('');
  protected readonly people = computed(() => [
    ...shareablePeople(this.sharing.value()?.people ?? [], this.expensePeople()),
    ...this.newPeople(),
  ]);
  protected readonly selectedPeople = computed(() =>
    this.people().filter((p) => this.sharePeople().includes(p.id)),
  );
  /** Only an expense with one category, paid from the owner's own account, can be shared. */
  protected readonly canShare = computed(
    () =>
      this.type() === 'Expense' &&
      !this.splitMode() &&
      !this.isRefund() &&
      this.people().every((p) => p.id !== this.accountId()) &&
      !(this.accounts.value() ?? []).some((a) => a.id === this.accountId() && a.kind === 'Person'),
  );
  protected readonly shares = computed(() => {
    const amount = this.parsedAmount() ?? 0;
    const ids = this.selectedPeople().map((p) => p.id);
    if (this.shareEqual()) return equalShares(amount, ids);
    return ids.map((personId) => ({
      personId,
      amount: parseAmount(this.shareAmounts()[personId] ?? '') ?? 0,
    }));
  });
  protected readonly yourPart = computed(() => ownerPart(this.parsedAmount() ?? 0, this.shares()));

  protected setShareMode(on: boolean) {
    this.shareMode.set(on);
    if (on && this.sharePeople().length === 0 && this.people().length === 1) {
      this.sharePeople.set([this.people()[0].id]);
    }
  }

  protected togglePerson(id: string) {
    this.sharePeople.update((ids) =>
      ids.includes(id) ? ids.filter((x) => x !== id) : [...ids, id],
    );
  }

  protected addTypedPerson() {
    const person = personForName(this.people(), this.typedName());
    if (!person) return;
    if (!this.people().some((p) => p.id === person.id))
      this.newPeople.update((added) => [...added, person]);
    if (!this.sharePeople().includes(person.id)) this.togglePerson(person.id);
    this.typedName.set('');
  }

  /** Switching to amounts starts from the equal split, to adjust. */
  protected customShares() {
    if (this.shareEqual()) {
      const start: Record<string, string> = {};
      for (const s of this.shares()) start[s.personId] = formatInput(s.amount);
      this.shareAmounts.set(start);
    }
    this.shareEqual.set(false);
  }

  protected setShareAmount(id: string, value: string) {
    this.shareAmounts.update((a) => ({ ...a, [id]: value }));
  }
  protected readonly flow = computed(() => flowOf(this.type()));
  protected readonly flowTypes = computed(() => FLOW_TYPES[this.flow()]);
  protected readonly isMovement = computed(() => this.flow() === 'Movement');
  protected readonly isInvestment = computed(() => this.flow() === 'Investment');
  /** A new entry that moves money on an account a bank feeds. */
  protected readonly fedByBank = computed(() => {
    if (this.quick.editing()) return false;
    const other = this.isMovement() || this.isInvestment() ? this.counterAccountId() : null;
    if (this.type() === 'Savings' && !other) return false;
    return (this.accounts.value() ?? []).some(
      (a) => a.fedByBank && (a.id === this.accountId() || a.id === other),
    );
  });
  protected readonly accountLabel = computed(() =>
    this.isInvestment() ? 'tx.cashAccount' : this.isMovement() ? 'tx.fromAccount' : 'tx.account',
  );
  protected readonly categoryOptions = computed(() => {
    const wanted = this.type() === 'Income' ? 'Income' : 'Expense';
    return (this.categories.value() ?? []).filter((c) => c.type === wanted && !c.archived);
  });
  protected readonly bucketOptions = computed(() => {
    const group = this.type() === 'Savings' ? 'Savings' : 'Investment';
    return (this.buckets.value() ?? []).filter((b) => b.group === group && !b.archived);
  });
  protected readonly categorySelectOptions = computed<SelectOption[]>(() => {
    this.prefs.translations();
    return [
      { value: '', label: this.i18n.instant('tx.allCategories') },
      ...this.categoryOptions().map((c) => ({
        value: c.id,
        label: (c.parentId ? '— ' : '') + categoryLabel(this.i18n, c),
      })),
    ];
  });
  protected readonly splitCategoryOptions = computed<SelectOption[]>(() => {
    this.prefs.translations();
    return [
      { value: '', label: this.i18n.instant('split.pickCategory') },
      ...this.categoryOptions().map((c) => ({
        value: c.id,
        label: (c.parentId ? '— ' : '') + categoryLabel(this.i18n, c),
      })),
    ];
  });
  protected readonly bucketSelectOptions = computed<SelectOption[]>(() => {
    this.prefs.translations();
    return [
      { value: '', label: '—' },
      ...this.bucketOptions().map((b) => ({ value: b.id, label: bucketLabel(this.i18n, b.name) })),
    ];
  });
  /** A transfer may also start at a broker account (money moved to its card's spending pot, or to the bank). */
  protected readonly accountOptions = computed<SelectOption[]>(() =>
    (this.type() === 'Transfer'
      ? (this.accounts.value() ?? []).filter((a) => !a.archived)
      : this.manualAccounts()
    ).map(accountOption),
  );
  protected readonly counterAccountOptions = computed<SelectOption[]>(() => {
    this.prefs.translations();
    const none = this.type() === 'Transfer' ? '—' : this.i18n.instant('tx.external');
    return [
      { value: '', label: none },
      ...(this.accounts.value() ?? [])
        .filter((a) => a.id !== this.accountId() && !a.archived)
        .map(accountOption),
    ];
  });
  protected readonly goalOptions = computed<SelectOption[]>(() => [
    { value: '', label: '—' },
    ...(this.goals.value() ?? []).map((g) => ({ value: g.id, label: g.name })),
  ]);
  protected readonly suggested = computed(() => {
    const d = this.defaults.value();
    const recent =
      this.type() === 'Income'
        ? (d?.recentIncomeCategories ?? [])
        : (d?.recentExpenseCategories ?? []);
    const options = this.categoryOptions();
    const byId = new Map(options.map((c) => [c.id, c]));
    const picks = recent.map((id) => byId.get(id)).filter((c) => !!c);
    // First-time use: offer the most common top-level categories.
    const fallback = options.filter((c) => !c.parentId && !picks.includes(c));
    return [...picks, ...fallback].slice(0, 8);
  });

  constructor() {
    effect(() => {
      if (!this.quick.open()) return;
      const t = this.quick.editing();
      this.error.set('');
      if (t) {
        this.type.set(t.type);
        this.amount.set(String(t.amount).replace('.', ','));
        this.currency.set(t.currency);
        this.fxRate.set(t.currency === 'EUR' ? '' : String(t.fxRate));
        this.accountId.set(t.accountId);
        this.counterAccountId.set(t.counterAccountId);
        this.categoryId.set(t.categoryId);
        const split = (t.splits ?? []).length > 0;
        this.splitMode.set(split);
        this.splitLines.set(split ? fromSplits(t.splits) : []);
        this.nature.set(split ? t.nature : (t.nature ?? 'Variable'));
        this.isRefund.set(t.isRefund ?? false);
        const shares = t.shares ?? [];
        const equal =
          shares.length > 0 &&
          equalShares(
            t.amount,
            shares.map((x) => x.personId),
          ).every((e, i) => e.amount === shares[i].amount);
        this.hadShares.set(shares.length > 0);
        this.expensePeople.set(shares);
        this.newPeople.set([]);
        this.typedName.set('');
        this.shareMode.set(shares.length > 0);
        this.sharePeople.set(shares.map((x) => x.personId));
        this.shareEqual.set(shares.length === 0 || equal);
        this.shareAmounts.set(
          Object.fromEntries(shares.map((x) => [x.personId, formatInput(x.amount)])),
        );
        this.bucketId.set(t.bucketId);
        this.goalId.set(t.goalId);
        this.date.set(t.occurredOn);
        this.description.set(t.description ?? '');
        this.notes.set(t.notes ?? '');
        this.resetAsset();
        this.amountTouched.set(true);
        if (t.asset) {
          this.assetKind.set(t.asset.kind);
          this.symbol.set(t.asset.symbol);
          this.assetName.set(t.asset.name ?? '');
          this.isin.set(t.asset.isin);
          this.quantity.set(formatInput(t.asset.quantity));
          this.unitPrice.set(formatInput(t.asset.unitPrice));
          this.priceSource.set(t.asset.priceSource ?? 'Manual');
        }
      } else {
        this.reset(true);
        const p = untracked(this.quick.prefill);
        this.askGoal.set(p?.type === 'Savings');
        if (p) {
          this.type.set(p.type);
          if (p.amount) this.amount.set(formatInput(Math.round(p.amount * 100) / 100));
          this.bucketId.set(p.bucketId ?? null);
          this.counterAccountId.set(p.counterAccountId ?? null);
          if (p.occurredOn) this.date.set(p.occurredOn);
          this.description.set(p.description ?? '');
          this.amountTouched.set(!!p.amount);
          const b = p.broker;
          if (b)
            untracked(() =>
              this.placeBroker(this.accountId() === b.accountId ? null : this.accountId()),
            );
        }
      }
      setTimeout(() => this.amountInput()?.nativeElement.focus(), 50);
    });

    // Default account: last used on this device, else the server's most recent, else the first manual one.
    effect(() => {
      if (this.quick.editing() || this.accountId()) return;
      const manual = this.manualAccounts();
      const preferred = [
        this.prefs.lastAccountId(),
        this.defaults.value()?.accountId,
        manual[0]?.id,
      ];
      const id = preferred.find((p) => p && manual.some((a) => a.id === p));
      if (id) this.accountId.set(id);
    });

    // Investment entries need a bucket; pick the one matching the asset type once buckets have loaded.
    effect(() => {
      if (this.isInvestment() && !this.bucketId() && this.bucketOptions().length)
        this.defaultBucket();
    });
  }

  protected setFlow(f: TransactionFlow) {
    if (this.flow() !== f) this.setType(FLOW_TYPES[f][0]);
  }

  protected setType(t: TransactionType) {
    const own = this.ownSide();
    const wasInvestment = this.isInvestment();
    this.type.set(t);
    this.categoryId.set(null);
    // Expense and income categories differ: a split starts again from one category.
    this.cancelSplit();
    this.counterAccountId.set(null);
    // Buy ↔ sell keeps the instrument and bucket; anything else starts clean.
    if (!(wasInvestment && this.isInvestment())) {
      this.bucketId.set(null);
      this.resetAsset();
    }
    if (this.isInvestment()) this.defaultBucket();
    this.placeBroker(own);
  }

  /** Recording a synced broker deposit or withdrawal: the broker stays on its side whatever the type. */
  protected readonly broker = computed(() =>
    this.quick.editing() ? null : (this.quick.prefill()?.broker ?? null),
  );

  /** The owner's side of that movement, wherever the form shows it. */
  private ownSide() {
    const b = this.broker();
    if (!b) return null;
    return this.accountId() === b.accountId ? this.counterAccountId() : this.accountId();
  }

  /** A withdrawal moved out starts at the broker; anything else goes from the owner's account to it. */
  private placeBroker(own: string | null) {
    const b = this.broker();
    if (!b) return;
    if (this.type() === 'Transfer' && b.withdrawal) {
      this.accountId.set(b.accountId);
      this.counterAccountId.set(own);
    } else {
      // Empty: the usual default account fills it.
      this.accountId.set(own);
      this.counterAccountId.set(b.accountId);
    }
  }

  protected setAssetKind(kind: InvestmentAssetKind) {
    const wasCrypto = this.assetKind() === 'Crypto';
    this.assetKind.set(kind);
    // Switching to/from crypto: provider-filled details no longer apply (crypto is always manual).
    if (wasCrypto !== (kind === 'Crypto')) this.clearInstrument();
    this.bucketId.set(null);
    this.defaultBucket();
  }

  /** Autofill from a search suggestion: identity, currency and — when the provider has one — the price that day. */
  protected pickInstrument(m: InstrumentMatch) {
    this.picked.set(m);
    this.symbol.set(m.symbol);
    this.assetName.set(m.name);
    this.isin.set(m.isin);
    this.priceSource.set(m.provider);
    const kind = KIND_FOR_CLASS[m.assetClass];
    if (kind && kind !== this.assetKind()) {
      this.assetKind.set(kind);
      this.bucketId.set(null);
      this.defaultBucket();
    }
    if (this.currencies.includes(m.currency)) this.currency.set(m.currency);
    if (!this.description()) this.description.set(m.name);
    void this.fetchQuote();
  }

  /** Typing the symbol by hand means the details no longer come from a provider. */
  protected markManual() {
    if (this.picked()) {
      this.picked.set(null);
      this.isin.set(null);
    }
    this.priceSource.set('Manual');
    this.priceNote.set('');
  }

  protected setDate(value: string) {
    this.date.set(value);
    if (this.picked()) void this.fetchQuote();
  }

  protected recalcAmount() {
    if (this.amountTouched()) return;
    const qty = parseDecimal(this.quantity());
    const price = parseDecimal(this.unitPrice());
    if (qty && price !== null) {
      this.amount.set(formatInput(Math.round(qty * price * 100) / 100));
    }
  }

  private async fetchQuote() {
    const m = this.picked();
    if (!m || this.assetKind() === 'Crypto') return;
    const request = ++this.quoteRequest;
    this.priceNote.set(this.i18n.instant('asset.fetchingPrice'));
    try {
      const result = await firstValueFrom(
        this.api.instrumentQuote(m.provider, m.brokerSymbol, this.date(), m.isin),
      );
      if (request !== this.quoteRequest) return; // a newer pick or date change won
      const q = result.quote;
      if (!q) {
        this.priceNote.set(result.message ?? this.i18n.instant('asset.priceMissing'));
        return;
      }
      this.unitPrice.set(formatInput(q.price));
      if (this.currencies.includes(q.currency)) this.currency.set(q.currency);
      this.priceNote.set(
        this.i18n.instant('asset.priceFrom', {
          provider: this.i18n.instant('asset.provider.' + q.provider),
          basis: this.i18n.instant('asset.basis.' + q.basis),
          date: q.date,
        }),
      );
      this.recalcAmount();
    } catch {
      if (request === this.quoteRequest)
        this.priceNote.set(this.i18n.instant('asset.priceMissing'));
    }
  }

  private defaultBucket() {
    if (this.bucketId()) return;
    const key = BUCKET_FOR_KIND[this.assetKind()];
    const bucket = this.bucketOptions().find((b) => b.key === key) ?? this.bucketOptions()[0];
    if (bucket) this.bucketId.set(bucket.id);
  }

  private clearInstrument() {
    this.picked.set(null);
    this.quoteRequest++;
    this.symbol.set('');
    this.assetName.set('');
    this.isin.set(null);
    this.unitPrice.set('');
    this.priceSource.set('Manual');
    this.priceNote.set('');
  }

  private resetAsset() {
    this.clearInstrument();
    this.quantity.set('');
    this.amountTouched.set(false);
  }

  protected startSplitMode() {
    this.splitLines.set(startSplit(this.categoryId()));
    this.splitMode.set(true);
    // Each line takes its category's nature unless the user picks one for the whole movement.
    if (this.type() === 'Expense') this.nature.set(null);
    setTimeout(() => document.getElementById('qa-split-amt-0')?.focus());
  }

  protected cancelSplit() {
    if (!this.splitMode()) return;
    const first = this.splitLines().find((l) => l.categoryId)?.categoryId ?? null;
    this.splitMode.set(false);
    this.splitLines.set([]);
    this.categoryId.set(null);
    this.nature.set('Variable');
    if (first) this.pickCategory(first);
  }

  protected pickCategory(id: string) {
    this.categoryId.set(id || null);
    const category = this.categoryOptions().find((c) => c.id === id);
    if (category?.defaultNature) this.nature.set(category.defaultNature);
  }

  protected async save(addAnother: boolean) {
    const amount = parseAmount(this.amount());
    if (!amount || amount <= 0) {
      this.error.set(this.i18n.instant('tx.errors.amount'));
      return;
    }
    if (!this.accountId()) {
      this.error.set(this.i18n.instant('tx.errors.account'));
      return;
    }
    const split = this.splitMode() && (this.type() === 'Expense' || this.type() === 'Income');
    if (split) {
      const problem = splitError(amount, this.splitLines());
      if (problem) {
        this.error.set(this.i18n.instant('split.errors.' + problem));
        return;
      }
    }
    const sharing = this.canShare() && this.shareMode();
    if (sharing) {
      this.addTypedPerson();
      const problem = shareError(amount, this.shares());
      if (problem) {
        this.error.set(this.i18n.instant('tx.errors.share.' + problem));
        return;
      }
    }
    const asset = this.isInvestment() ? this.assetBody() : null;
    if (asset === undefined) {
      this.error.set(this.i18n.instant('tx.errors.symbol'));
      return;
    }

    const body: TransactionRequest = {
      type: this.type(),
      occurredOn: this.date(),
      amount,
      currency: this.currency(),
      fxRate: this.currency() === 'EUR' ? null : parseAmount(this.fxRate()),
      accountId: this.accountId()!,
      categoryId: split ? null : this.categoryId(),
      nature: this.type() === 'Expense' ? this.nature() : null,
      splits: split ? toSplitRequests(this.splitLines()) : null,
      counterAccountId: this.counterAccountId(),
      bucketId: this.bucketId(),
      goalId: this.type() === 'Savings' ? this.goalId() : null,
      isRefund: this.type() === 'Expense' && !split && this.isRefund(),
      description: this.description() || null,
      notes: this.notes() || null,
      asset,
      // null keeps an edited expense's shares as they are only if it never had any.
      shares: sharing
        ? toShareRequests(this.shares(), this.newPeople())
        : this.hadShares()
          ? []
          : null,
    };

    this.saving.set(true);
    this.error.set('');
    try {
      const editing = this.quick.editing();
      const movement = editing ? undefined : this.quick.prefill()?.brokerMovementId;
      if (editing) await firstValueFrom(this.api.updateTransaction(editing.id, body));
      else if (movement) await firstValueFrom(this.api.recordBrokerMovement(movement, body));
      else await firstValueFrom(this.api.createTransaction(body));
      this.prefs.lastAccountId.set(body.accountId);
      this.events.bump();
      this.toasts.show(this.i18n.instant(editing ? 'tx.updated' : 'tx.saved'));
      if (addAnother && !editing) {
        this.reset(false);
        this.amountInput()?.nativeElement.focus();
      } else {
        this.quick.close();
      }
    } catch (err) {
      const e = err as { error?: { detail?: string; errors?: Record<string, string[]> } };
      this.error.set(
        Object.values(e.error?.errors ?? {})[0]?.[0] ??
          e.error?.detail ??
          this.i18n.instant('common.error'),
      );
    } finally {
      this.saving.set(false);
    }
  }

  /** null = no instrument details given (allowed); undefined = details given without a symbol (invalid). */
  private assetBody(): InvestmentAsset | null | undefined {
    const symbol = this.symbol().trim();
    const quantity = parseDecimal(this.quantity());
    const unitPrice = parseDecimal(this.unitPrice());
    const name = this.assetName().trim();
    if (!symbol) return quantity !== null || unitPrice !== null || name ? undefined : null;
    const kind = this.assetKind();
    return {
      kind,
      symbol,
      name: name || null,
      isin: kind === 'Crypto' ? null : this.isin(),
      quantity,
      unitPrice,
      // Crypto never has a provider; the server enforces this too.
      priceSource: kind === 'Crypto' ? 'Manual' : this.priceSource(),
    };
  }

  /** Keeps type, account, currency and date between entries so a batch of receipts is fast to type in. */
  private reset(full: boolean) {
    this.resetAsset();
    this.amount.set('');
    this.description.set('');
    this.notes.set('');
    this.categoryId.set(null);
    this.isRefund.set(false);
    this.shareMode.set(false);
    this.sharePeople.set([]);
    this.shareEqual.set(true);
    this.shareAmounts.set({});
    this.hadShares.set(false);
    this.expensePeople.set([]);
    this.newPeople.set([]);
    this.typedName.set('');
    this.splitMode.set(false);
    this.splitLines.set([]);
    // untracked: reset runs inside the open/edit effect, which must not re-run when the nature changes.
    if (untracked(this.nature) === null) this.nature.set('Variable');
    this.goalId.set(null);
    this.fxRate.set('');
    if (full) {
      this.type.set('Expense');
      this.currency.set('EUR');
      this.date.set(today());
      this.bucketId.set(null);
      this.counterAccountId.set(null);
      this.nature.set('Variable');
    }
  }
}

/** Number → input text with a decimal comma, as the fields accept it. */
function formatInput(value: number | null): string {
  return value === null ? '' : String(value).replace('.', ',');
}

const KIND_FOR_CLASS: Partial<Record<AssetClass, InvestmentAssetKind>> = {
  Stock: 'Stock',
  Etf: 'Etf',
  Fund: 'Fund',
  Bond: 'Bond',
};
