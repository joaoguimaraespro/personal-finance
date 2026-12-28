import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { Api } from '../../core/api';
import { InboxConfirmRequest, InboxItem, InboxMatch } from '../../core/models';
import { DayPipe, MoneyPipe } from '../../core/format';
import { Prefs } from '../../core/prefs';
import { liveResource } from '../../core/resource';
import { accountOption } from '../../shared/account-option';
import { APP_ICONS } from '../../shared/icons';
import { SelectComponent, SelectOption } from '../../shared/select';
import { InboxLoadErrorComponent } from './inbox-load-error';
import { InboxMatchDetailsComponent, requestFor } from './inbox-match';

type FileAs = 'entry' | 'person' | 'plain' | 'refund' | 'transfer';

/** Files an inbox item as something else than what was suggested, showing its effect before confirming. */
@Component({
  selector: 'app-inbox-change',
  imports: [
    NgIcon,
    HlmButtonImports,
    TranslatePipe,
    SelectComponent,
    InboxLoadErrorComponent,
    InboxMatchDetailsComponent,
  ],
  providers: [APP_ICONS, DayPipe, MoneyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  template: `
    @if (options.error() || accounts.error()) {
      <app-inbox-load-error (retry)="reload()" />
    } @else if (!options.hasValue() || !accounts.hasValue()) {
      <p class="text-muted-foreground text-sm" aria-busy="true">
        {{ 'inbox.file.loading' | translate }}
      </p>
    } @else {
      <div class="grid gap-3 rounded-lg border p-3 sm:grid-cols-2" data-testid="inbox-change">
        <div class="min-w-0">
          <label class="label" [for]="'inbox-file-' + item().id">{{
            'inbox.file.title' | translate
          }}</label>
          <app-select
            [inputId]="'inbox-file-' + item().id"
            [placeholder]="'inbox.file.pick' | translate"
            [options]="kindOptions()"
            [value]="kind()"
            (valueChange)="setKind($event)"
          />
        </div>
        @if (kind(); as k) {
          <div class="min-w-0">
            @if (targetOptions().length) {
              <label class="label" [for]="'inbox-target-' + item().id">{{
                targetLabel() | translate
              }}</label>
              <app-select
                [inputId]="'inbox-target-' + item().id"
                [placeholder]="targetLabel() | translate"
                [options]="targetOptions()"
                [value]="target()"
                (valueChange)="target.set($event || null)"
              />
            } @else if (k === 'entry' || k === 'person') {
              <p class="text-muted-foreground text-sm sm:pt-7">
                {{ (k === 'entry' ? 'inbox.file.noEntries' : 'inbox.file.noPeople') | translate }}
              </p>
            }
          </div>
        }
        @if (chosenMatch(); as match) {
          <app-inbox-match-details
            class="sm:col-span-2"
            [match]="match"
            [incoming]="incoming()"
            [currency]="item().currency"
          />
        }
        <div class="flex justify-end gap-2 sm:col-span-2">
          <button type="button" hlmBtn variant="ghost" size="sm" (click)="cancelled.emit()">
            {{ 'common.cancel' | translate }}
          </button>
          <button
            type="button"
            hlmBtn
            size="sm"
            [disabled]="blocked() || !request()"
            (click)="confirm()"
          >
            <ng-icon name="lucideCheck" />{{ 'inbox.file.confirm' | translate }}
          </button>
        </div>
      </div>
    }
  `,
})
export class InboxChangeComponent {
  readonly item = input.required<InboxItem>();
  readonly categories = input.required<Partial<Record<string, SelectOption[]>>>();
  /** Something else keeps the item from being confirmed: a request running, or no exchange rate yet. */
  readonly blocked = input(false);
  readonly confirmed = output<InboxConfirmRequest>();
  readonly cancelled = output();

  private readonly api = inject(Api);
  private readonly i18n = inject(TranslateService);
  private readonly prefs = inject(Prefs);
  private readonly day = inject(DayPipe);
  private readonly money = inject(MoneyPipe);

  protected readonly options = liveResource({
    params: () => this.item().id,
    stream: ({ params }) => this.api.inboxOptions(params),
  });
  protected readonly accounts = liveResource({ stream: () => this.api.accounts() });

  protected readonly kind = signal<FileAs | null>(null);
  protected readonly target = signal<string | null>(null);
  protected readonly incoming = computed(() => this.item().direction === 'In');

  protected readonly kindOptions = computed<SelectOption[]>(() => {
    this.prefs.translations();
    const kinds: [FileAs, string][] = [
      ['entry', 'entry'],
      ['person', 'person'],
      ['plain', this.incoming() ? 'plainIn' : 'plainOut'],
      ...(this.incoming() ? ([['refund', 'refund']] satisfies [FileAs, string][]) : []),
      ['transfer', 'transfer'],
    ];
    return kinds.map(([value, key]) => ({
      value,
      label: this.i18n.instant(`inbox.file.${key}`),
    }));
  });

  protected readonly targetLabel = computed(() => {
    switch (this.kind()) {
      case 'entry':
        return 'inbox.file.pickEntry';
      case 'person':
        return 'inbox.file.pickPerson';
      case 'transfer':
        return 'inbox.file.pickAccount';
      default:
        return 'inbox.pickCategory';
    }
  });

  protected readonly targetOptions = computed<SelectOption[]>(() => {
    const options = this.options.value();
    switch (this.kind()) {
      case 'entry':
        return (options?.entries ?? []).map((e) => ({
          value: e.id,
          label: e.name,
          hint: `${this.day.transform(e.dueOn)} · ${this.money.transform(e.expectedAmount, e.expectedCurrency ?? 'EUR')}`,
        }));
      case 'person':
        return (options?.people ?? []).map((p) => ({ value: p.id, label: p.name }));
      case 'transfer':
        return (this.accounts.value() ?? [])
          .filter((a) => !a.archived && a.kind !== 'Person' && a.id !== this.item().accountId)
          .map(accountOption);
      case 'plain':
        return this.categories()[this.incoming() ? 'Income' : 'Expense'] ?? [];
      case 'refund':
        return this.categories()['Expense'] ?? [];
      default:
        return [];
    }
  });

  protected readonly chosenMatch = computed<InboxMatch | null>(() => {
    const options = this.options.value();
    const among =
      this.kind() === 'entry' ? options?.entries : this.kind() === 'person' ? options?.people : [];
    return among?.find((m) => m.id === this.target()) ?? null;
  });

  protected readonly request = computed<InboxConfirmRequest | null>(() => {
    const id = this.target();
    if (!id) return null;
    switch (this.kind()) {
      case 'entry':
      case 'person': {
        const match = this.chosenMatch();
        return match && requestFor(match);
      }
      case 'transfer':
        return { type: 'Transfer', counterAccountId: id };
      case 'plain':
        return { type: this.incoming() ? 'Income' : 'Expense', categoryId: id };
      case 'refund':
        return { type: 'Expense', categoryId: id };
      default:
        return null;
    }
  });

  protected setKind(value: string) {
    this.kind.set(this.kindOptions().some((k) => k.value === value) ? (value as FileAs) : null);
    this.target.set(null);
  }

  protected reload() {
    this.options.reload();
    this.accounts.reload();
  }

  protected confirm() {
    const request = this.request();
    if (request) this.confirmed.emit(request);
  }
}
