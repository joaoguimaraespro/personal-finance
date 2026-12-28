import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  linkedSignal,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { HlmInputImports } from '@spartan-ng/helm/input';
import { HlmTooltipImports } from '@spartan-ng/helm/tooltip';
import { Observable, firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { Confirm } from '../../core/confirm';
import { DataEvents } from '../../core/data-events';
import { DateTimePipe } from '../../core/format';
import { CategoryRule, CategoryRuleRequest, TransactionType } from '../../core/models';
import { Prefs } from '../../core/prefs';
import { liveResource } from '../../core/resource';
import { Toasts } from '../../core/toast';
import { categoryLabel } from '../../shared/category-label';
import { EmptyStateComponent } from '../../shared/empty-state';
import { APP_ICONS, PAGE_ICONS } from '../../shared/icons';
import { PageHeaderComponent } from '../../shared/page-header';
import { parseDecimal } from '../../shared/parse-amount';
import { SelectComponent, SelectOption } from '../../shared/select';

type RuleType = Extract<TransactionType, 'Expense' | 'Income' | 'Transfer'>;
const RULE_TYPES: RuleType[] = ['Expense', 'Income', 'Transfer'];

interface Draft {
  id: string;
  type: TransactionType;
  categoryId: string | null;
}

const MAX_TOLERANCE = 50;
const MAX_WINDOW_DAYS = 7;

const asTyped = (value: number | undefined): string => String(value ?? '').replace('.', ',');

function within(text: string, max: number): number | null {
  const value = parseDecimal(text);
  return value !== null && value >= 0 && value <= max ? value : null;
}

/** Types whose rules point at a category of the same kind. */
function categoryKind(type: TransactionType): 'Expense' | 'Income' | null {
  return type === 'Expense' || type === 'Income' ? type : null;
}

/**
 * What the inbox learned from confirmations: one rule per merchant, used to suggest the type and category of its
 * next movements. The owner can correct a rule or delete it.
 */
@Component({
  selector: 'app-rules',
  imports: [
    PageHeaderComponent,
    EmptyStateComponent,
    SelectComponent,
    HlmButtonImports,
    HlmInputImports,
    HlmTooltipImports,
    NgIcon,
    RouterLink,
    TranslatePipe,
    DateTimePipe,
  ],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-page-header
      [icon]="icons.inbox"
      [title]="'rules.title' | translate"
      [subtitle]="'rules.subtitle' | translate"
    >
      <a hlmBtn variant="outline" class="self-start sm:self-auto" routerLink="/inbox">
        <ng-icon name="lucideChevronLeft" />{{ 'rules.back' | translate }}
      </a>
    </app-page-header>

    <section class="card mb-4 flex items-start gap-3" data-testid="inbox-ai-settings">
      <input
        id="inbox-ai-suggestions"
        type="checkbox"
        role="switch"
        class="mt-1"
        aria-describedby="inbox-ai-privacy"
        [checked]="aiEnabled()"
        [disabled]="!settings.hasValue() || savingAi()"
        (change)="setAi($event)"
      />
      <div class="min-w-0 flex-1">
        <label for="inbox-ai-suggestions" class="flex items-center gap-1.5 font-medium">
          <ng-icon name="lucideSparkles" aria-hidden="true" />{{ 'rules.ai.title' | translate }}
        </label>
        <p id="inbox-ai-privacy" class="text-muted-foreground mt-0.5 text-xs">
          {{ 'rules.ai.privacy' | translate }}
        </p>
      </div>
    </section>

    <form
      class="card mb-4"
      data-testid="inbox-matching-settings"
      novalidate
      (submit)="$event.preventDefault(); saveMatching()"
    >
      <h2 class="flex items-center gap-1.5 font-medium">
        <ng-icon name="lucideRepeat" aria-hidden="true" />{{ 'rules.matching.title' | translate }}
      </h2>
      <p id="inbox-matching-hint" class="text-muted-foreground mt-0.5 text-xs">
        {{ 'rules.matching.hint' | translate }}
      </p>
      <div class="mt-3 grid grid-cols-2 items-start gap-3 sm:flex">
        <div class="sm:w-44">
          <label class="label" for="inbox-tolerance">{{
            'rules.matching.tolerance' | translate
          }}</label>
          <input
            id="inbox-tolerance"
            hlmInput
            class="num w-full"
            inputmode="decimal"
            autocomplete="off"
            aria-describedby="inbox-matching-hint inbox-tolerance-error"
            [disabled]="!settings.hasValue()"
            [value]="toleranceText()"
            [attr.aria-invalid]="toleranceInvalid() || null"
            (input)="toleranceText.set($any($event.target).value)"
          />
          <p id="inbox-tolerance-error" class="text-destructive mt-1 text-xs" aria-live="polite">
            @if (toleranceInvalid()) {
              {{ 'rules.matching.toleranceError' | translate }}
            }
          </p>
        </div>
        <div class="sm:w-44">
          <label class="label" for="inbox-window">{{ 'rules.matching.window' | translate }}</label>
          <input
            id="inbox-window"
            hlmInput
            class="num w-full"
            inputmode="numeric"
            autocomplete="off"
            aria-describedby="inbox-matching-hint inbox-window-error"
            [disabled]="!settings.hasValue()"
            [value]="windowText()"
            [attr.aria-invalid]="windowInvalid() || null"
            (input)="windowText.set($any($event.target).value)"
          />
          <p id="inbox-window-error" class="text-destructive mt-1 text-xs" aria-live="polite">
            @if (windowInvalid()) {
              {{ 'rules.matching.windowError' | translate }}
            }
          </p>
        </div>
        <button
          hlmBtn
          variant="outline"
          class="col-span-2 justify-self-end sm:mt-6"
          [disabled]="!canSaveMatching()"
        >
          <ng-icon name="lucideSave" />{{ 'common.save' | translate }}
        </button>
      </div>
    </form>

    @if (rules.error()) {
      <section class="card flex flex-wrap items-center gap-3" role="alert">
        <ng-icon name="lucideCircleAlert" class="text-destructive" aria-hidden="true" />
        <span class="flex-1 text-sm">{{ 'rules.loadError' | translate }}</span>
        <button hlmBtn variant="outline" size="sm" (click)="rules.reload()">
          <ng-icon name="lucideRotateCcw" />{{ 'inbox.retry' | translate }}
        </button>
      </section>
    } @else if (!rules.hasValue()) {
      <section class="card text-muted-foreground text-sm" aria-busy="true">
        {{ 'rules.loading' | translate }}
      </section>
    } @else if (!list().length) {
      <app-empty-state
        icon="lucideBookOpen"
        [title]="'rules.empty' | translate"
        [text]="'rules.emptyHint' | translate"
      />
    } @else {
      <ul class="card divide-y !p-0">
        @for (r of list(); track r.id) {
          <li class="flex flex-wrap items-center gap-x-4 gap-y-2 px-4 py-3" [attr.data-rule]="r.id">
            <div class="min-w-0 flex-1 basis-56">
              <p class="truncate font-medium" [title]="r.merchantKey">{{ r.merchantKey }}</p>
              <p class="text-muted-foreground text-xs">
                {{ 'rules.used' | translate }} <span class="num">{{ r.hits }}×</span> ·
                {{ 'rules.lastUsed' | translate: { date: (r.lastUsed | dateTime) } }}
              </p>
            </div>

            @if (draft()?.id === r.id) {
              @let d = draft()!;
              <div class="grid w-full grid-cols-2 gap-2 sm:flex sm:w-auto sm:items-center">
                <app-select
                  size="sm"
                  triggerClass="w-full sm:w-36"
                  [inputId]="'rule-type-' + r.id"
                  [ariaLabel]="'rules.type' | translate"
                  [options]="typeOptions()"
                  [value]="d.type"
                  (valueChange)="setType($event)"
                />
                @if (needsCategory(d.type)) {
                  <app-select
                    size="sm"
                    triggerClass="w-full sm:w-48"
                    [inputId]="'rule-category-' + r.id"
                    [ariaLabel]="'rules.category' | translate"
                    [placeholder]="'inbox.pickCategory' | translate"
                    [options]="categoryOptions()[d.type === 'Income' ? 'Income' : 'Expense']"
                    [value]="d.categoryId"
                    (valueChange)="setCategory($event)"
                  />
                }
                <div class="col-span-2 flex justify-end gap-2">
                  <button hlmBtn variant="ghost" size="sm" (click)="draft.set(null)">
                    {{ 'common.cancel' | translate }}
                  </button>
                  <button hlmBtn size="sm" [disabled]="busy() || !canSave()" (click)="save(r)">
                    <ng-icon name="lucideCheck" />{{ 'common.save' | translate }}
                  </button>
                </div>
              </div>
            } @else {
              <div class="flex items-center gap-2">
                <span class="text-sm">
                  <span class="text-muted-foreground">{{ 'type.' + r.type | translate }}</span>
                  @if (r.categoryId) {
                    · <span class="font-medium">{{ categoryName(r.categoryId) }}</span>
                  }
                  @if (r.counterAccountId && accountNames().get(r.counterAccountId); as name) {
                    · <span class="font-medium">{{ name }}</span>
                  }
                </span>
                <button
                  hlmBtn
                  variant="ghost"
                  size="icon"
                  [attr.aria-label]="'common.edit' | translate"
                  [hlmTooltip]="'common.edit' | translate"
                  (click)="edit(r)"
                >
                  <ng-icon name="lucidePencil" />
                </button>
                <button
                  hlmBtn
                  variant="ghost"
                  size="icon"
                  [attr.aria-label]="'rules.delete' | translate"
                  [hlmTooltip]="'rules.delete' | translate"
                  [disabled]="busy()"
                  (click)="remove(r)"
                >
                  <ng-icon name="lucideTrash2" />
                </button>
              </div>
            }
          </li>
        }
      </ul>
    }
  `,
})
export class RulesComponent {
  private readonly api = inject(Api);
  private readonly events = inject(DataEvents);
  private readonly toasts = inject(Toasts);
  private readonly confirm = inject(Confirm);
  private readonly i18n = inject(TranslateService);
  private readonly prefs = inject(Prefs);
  protected readonly icons = PAGE_ICONS;

  protected readonly rules = liveResource({
    params: () => this.events.version(),
    stream: () => this.api.inboxRules(),
  });
  private readonly categories = liveResource({ stream: () => this.api.categories() });
  protected readonly settings = liveResource({ stream: () => this.api.inboxSettings() });
  protected readonly aiEnabled = linkedSignal(
    () => this.settings.value()?.aiSuggestionsEnabled ?? false,
  );
  protected readonly savingAi = signal(false);
  private readonly accounts = liveResource({ stream: () => this.api.accountsAndPeople() });
  protected readonly accountNames = computed(
    () => new Map((this.accounts.value() ?? []).map((a) => [a.id, a.name])),
  );
  protected readonly toleranceText = linkedSignal(() =>
    asTyped(this.settings.value()?.amountTolerancePercent),
  );
  protected readonly windowText = linkedSignal(() =>
    asTyped(this.settings.value()?.matchWindowDays),
  );
  private readonly tolerance = computed(() => within(this.toleranceText(), MAX_TOLERANCE));
  private readonly window = computed(() => {
    const days = within(this.windowText(), MAX_WINDOW_DAYS);
    return days !== null && Number.isInteger(days) ? days : null;
  });
  protected readonly toleranceInvalid = computed(
    () => this.settings.hasValue() && this.tolerance() === null,
  );
  protected readonly windowInvalid = computed(
    () => this.settings.hasValue() && this.window() === null,
  );
  protected readonly savingMatching = signal(false);
  protected readonly canSaveMatching = computed(
    () => this.tolerance() !== null && this.window() !== null && !this.savingMatching(),
  );
  protected readonly list = computed(() => this.rules.value() ?? []);
  protected readonly draft = signal<Draft | null>(null);
  protected readonly busy = signal(false);

  protected readonly typeOptions = computed<SelectOption[]>(() => {
    this.prefs.translations();
    return RULE_TYPES.map((t) => ({ value: t, label: this.i18n.instant(`type.${t}`) }));
  });

  protected readonly categoryOptions = computed<Record<'Expense' | 'Income', SelectOption[]>>(
    () => {
      this.prefs.translations();
      const active = (this.categories.value() ?? []).filter((c) => !c.archived);
      const options = (kind: 'Expense' | 'Income') =>
        active
          .filter((c) => c.type === kind)
          .map((c) => ({ value: c.id, label: categoryLabel(this.i18n, c) }));
      return { Expense: options('Expense'), Income: options('Income') };
    },
  );

  protected readonly canSave = computed(() => {
    const d = this.draft();
    return !!d && (!this.needsCategory(d.type) || !!d.categoryId);
  });

  protected needsCategory(type: TransactionType): boolean {
    return categoryKind(type) !== null;
  }

  protected categoryName(id: string): string {
    this.prefs.translations();
    const c = this.categories.value()?.find((x) => x.id === id) ?? null;
    return categoryLabel(this.i18n, c);
  }

  protected edit(r: CategoryRule) {
    this.draft.set({ id: r.id, type: r.type, categoryId: r.categoryId });
  }

  protected setType(value: string) {
    const type = RULE_TYPES.find((t) => t === value);
    if (!type) return;
    this.draft.update((d) => (d && d.type !== type ? { ...d, type, categoryId: null } : d));
  }

  protected setCategory(categoryId: string) {
    this.draft.update((d) => (d ? { ...d, categoryId: categoryId || null } : d));
  }

  protected save(r: CategoryRule) {
    const d = this.draft();
    if (!d) return;
    const body: CategoryRuleRequest = {
      type: d.type,
      categoryId: this.needsCategory(d.type) ? d.categoryId : null,
      nature: d.type === 'Expense' && r.type === 'Expense' ? r.nature : null,
      counterAccountId: d.type === 'Transfer' ? r.counterAccountId : null,
    };
    void this.run(this.api.updateInboxRule(r.id, body), 'rules.saved');
  }

  protected async remove(r: CategoryRule) {
    const ok = await this.confirm.ask(
      this.i18n.instant('rules.deleteConfirm', { merchant: r.merchantKey }),
      { confirmLabel: this.i18n.instant('rules.delete'), destructive: true },
    );
    if (ok) await this.run(this.api.deleteInboxRule(r.id), 'rules.deleted');
  }

  protected async setAi(event: Event) {
    if (!(event.target instanceof HTMLInputElement)) return;
    const input = event.target;
    const enabled = input.checked;
    const previous = this.aiEnabled();
    this.aiEnabled.set(enabled);
    this.savingAi.set(true);
    try {
      await firstValueFrom(this.api.updateInboxSettings({ aiSuggestionsEnabled: enabled }));
      this.toasts.show(this.i18n.instant(enabled ? 'rules.ai.on' : 'rules.ai.off'));
    } catch (err) {
      this.aiEnabled.set(previous);
      input.checked = previous;
      this.toasts.error(err);
    } finally {
      this.savingAi.set(false);
    }
  }

  protected async saveMatching() {
    const amountTolerancePercent = this.tolerance();
    const matchWindowDays = this.window();
    if (amountTolerancePercent === null || matchWindowDays === null) return;
    this.savingMatching.set(true);
    try {
      await firstValueFrom(
        this.api.updateInboxSettings({ amountTolerancePercent, matchWindowDays }),
      );
      this.events.bump();
      this.toasts.show(this.i18n.instant('rules.matching.saved'));
    } catch (err) {
      this.toasts.error(err);
    } finally {
      this.savingMatching.set(false);
    }
  }

  private async run(request: Observable<unknown>, done: string) {
    this.busy.set(true);
    try {
      await firstValueFrom(request);
      this.draft.set(null);
      this.events.bump();
      this.toasts.show(this.i18n.instant(done));
    } catch (err) {
      this.toasts.error(err);
    } finally {
      this.busy.set(false);
    }
  }
}
