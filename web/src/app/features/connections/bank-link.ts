import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  Injectable,
  computed,
  inject,
  input,
  linkedSignal,
  signal,
} from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { HlmInputImports } from '@spartan-ng/helm/input';
import { HlmTooltipImports } from '@spartan-ng/helm/tooltip';
import { Observable, firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { Confirm } from '../../core/confirm';
import { DateTimePipe, DayPipe } from '../../core/format';
import {
  AccountKind,
  BankAccount,
  BankConnection,
  BankInstitution,
  MapBankAccountRequest,
} from '../../core/models';
import { Prefs } from '../../core/prefs';
import { liveResource } from '../../core/resource';
import { Toasts } from '../../core/toast';
import { accountOption } from '../../shared/account-option';
import { DateFieldComponent } from '../../shared/date-field';
import { APP_ICONS } from '../../shared/icons';
import { ModalComponent } from '../../shared/modal';
import { SelectComponent, SelectOption } from '../../shared/select';
import { StatusBadgeComponent, StatusTone } from '../../shared/status-badge';
import { consentExpiresSoon } from './bank-consent';
import { BankGuideComponent } from './bank-guide';
import { StatementUploadComponent } from './statement-upload';

const BANK_COUNTRY = 'PT';
const MAPPABLE_KINDS: AccountKind[] = ['Bank', 'Savings', 'CreditCard', 'Cash', 'Other'];

interface MappingDraft {
  mode: 'existing' | 'new';
  appAccountId: string;
  name: string;
  type: AccountKind;
  syncFrom: string;
}

/** Leaves the app for the bank's consent page. */
@Injectable({ providedIn: 'root' })
export class BankRedirect {
  private readonly document = inject(DOCUMENT);

  go(url: string): void {
    const target = new URL(url, this.document.location.href);
    if (target.protocol !== 'https:' && target.protocol !== 'http:') {
      throw new Error('The bank sign-in link is not a web address.');
    }
    this.document.location.assign(target.href);
  }
}

/**
 * The owner's bank connections: provider keys (write-only), linking a bank through its consent page, mapping each
 * shared account to an app account, and keeping the consent alive. Synced movements go to the inbox only.
 */
@Component({
  selector: 'app-bank-section',
  imports: [
    NgIcon,
    TranslatePipe,
    DayPipe,
    DateTimePipe,
    HlmButtonImports,
    HlmInputImports,
    HlmTooltipImports,
    ModalComponent,
    SelectComponent,
    DateFieldComponent,
    StatusBadgeComponent,
    StatementUploadComponent,
    BankGuideComponent,
  ],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="mt-8" aria-labelledby="banks-title">
      <div class="mb-3 flex flex-wrap items-center justify-between gap-2">
        <div>
          <h2 id="banks-title" class="flex items-center gap-2 text-lg font-semibold">
            <ng-icon name="lucideLandmark" aria-hidden="true" />{{ 'banks.title' | translate }}
          </h2>
          <p class="text-muted-foreground text-sm">{{ 'banks.subtitle' | translate }}</p>
        </div>
        <div class="flex flex-wrap gap-2">
          <button hlmBtn variant="outline" (click)="openProvider()">
            <ng-icon name="lucideKeyRound" />{{ 'banks.providerKeys' | translate }}
          </button>
          <button hlmBtn variant="outline" (click)="statementOpen.set(true)">
            <ng-icon name="lucideFileUp" />{{ 'banks.statement.open' | translate }}
          </button>
          <button hlmBtn (click)="openLink()">
            <ng-icon name="lucidePlus" />{{ 'banks.link' | translate }}
          </button>
        </div>
      </div>

      @if (provider.value(); as keys) {
        @if (connections.hasValue()) {
          <app-bank-guide
            class="mb-4 block"
            [configured]="keys.configured"
            [connections]="list()"
          />
        }
      }

      @if (provider.hasValue() && !provider.value()?.configured) {
        <p
          class="mb-3 flex gap-2 rounded-xl bg-muted p-3 text-xs text-muted-foreground"
          role="status"
        >
          <ng-icon name="lucideInfo" class="mt-px shrink-0" aria-hidden="true" />{{
            'banks.providerMissing' | translate
          }}
        </p>
      }

      @if (connections.error()) {
        <section class="card flex flex-wrap items-center gap-3" role="alert">
          <ng-icon name="lucideCircleAlert" class="text-destructive" aria-hidden="true" />
          <span class="flex-1 text-sm">{{ 'banks.loadError' | translate }}</span>
          <button hlmBtn variant="outline" size="sm" (click)="connections.reload()">
            <ng-icon name="lucideRotateCcw" />{{ 'inbox.retry' | translate }}
          </button>
        </section>
      } @else if (!connections.hasValue()) {
        <section class="card text-sm text-muted-foreground" aria-busy="true">
          {{ 'banks.loading' | translate }}
        </section>
      } @else {
        <div class="grid gap-4 lg:grid-cols-2">
          @for (c of list(); track c.id) {
            <section class="card flex flex-col" [attr.data-bank-connection]="c.id">
              <div class="flex items-start justify-between gap-3">
                <div class="min-w-0">
                  <p class="truncate font-semibold">{{ c.displayName }}</p>
                  <p class="flex flex-wrap items-center gap-x-1 text-xs text-muted-foreground">
                    <span>{{ c.bank }} ·</span>
                    <span class="inline-flex items-center gap-1 whitespace-nowrap"
                      ><ng-icon name="lucideLock" class="text-[11px]" aria-hidden="true" />{{
                        'connections.readOnly' | translate
                      }}</span
                    >
                  </p>
                </div>
                <app-status-badge [tone]="statusTone(c)">{{
                  'banks.status.' + c.status | translate
                }}</app-status-badge>
              </div>

              <dl class="mt-4 grid grid-cols-2 gap-2 text-sm">
                <div>
                  <dt class="flex items-center gap-1 text-xs text-muted-foreground">
                    <ng-icon name="lucideClock" aria-hidden="true" />{{
                      'connections.lastSync' | translate
                    }}
                  </dt>
                  <dd class="mt-0.5">{{ c.lastSync | dateTime }}</dd>
                </div>
                @if (c.consentExpiresOn) {
                  @let expiring = expiresSoon(c);
                  <div
                    [class]="expiring ? 'text-amber-700 dark:text-amber-300' : ''"
                    [attr.data-expiring]="expiring ? '' : null"
                  >
                    <dt class="flex items-center gap-1 text-xs text-muted-foreground">
                      <ng-icon name="lucideCalendarClock" aria-hidden="true" />{{
                        'banks.consentExpires' | translate
                      }}
                    </dt>
                    <dd class="mt-0.5 flex items-center gap-1">
                      @if (expiring) {
                        <ng-icon name="lucideTriangleAlert" aria-hidden="true" />
                      }
                      {{ c.consentExpiresOn | day }}
                    </dd>
                  </div>
                }
              </dl>

              <ul class="mt-3 divide-y rounded-xl border border-border text-sm">
                @for (a of c.accounts; track a.id) {
                  <li class="flex flex-wrap items-center gap-2 px-3 py-2">
                    <span class="min-w-0 flex-1">
                      <span class="font-medium">{{ a.name ?? c.bank }}</span>
                      <span class="num text-xs text-muted-foreground">
                        @if (a.maskedIban) {
                          · •••• {{ a.maskedIban }}
                        }
                        · {{ a.currency }}</span
                      >
                    </span>
                    @if (a.appAccountId) {
                      <span class="flex items-center gap-1 text-xs">
                        <ng-icon name="lucideLink" aria-hidden="true" />{{
                          accountName(a.appAccountId)
                        }}
                      </span>
                    } @else {
                      <app-status-badge tone="warning">{{
                        'banks.notMapped' | translate
                      }}</app-status-badge>
                    }
                  </li>
                } @empty {
                  <li class="px-3 py-2 text-xs text-muted-foreground">
                    {{ 'banks.noAccounts' | translate }}
                  </li>
                }
              </ul>

              @if (c.lastError) {
                <p
                  class="mt-3 flex gap-2 rounded-lg bg-rose-50 p-3 text-xs text-rose-700 ring-1 ring-rose-600/10 ring-inset dark:bg-rose-500/10 dark:text-rose-300 dark:ring-rose-400/20"
                  role="alert"
                >
                  <ng-icon name="lucideCircleAlert" class="mt-px shrink-0" aria-hidden="true" />{{
                    c.lastError
                  }}
                </p>
              }

              <div class="flex-1"></div>
              <div class="mt-4 flex flex-wrap items-center gap-2 border-t pt-4">
                <button
                  hlmBtn
                  size="sm"
                  [disabled]="busy() || c.status !== 'Active'"
                  (click)="sync(c)"
                >
                  <ng-icon name="lucideRefreshCw" />{{ 'banks.syncNow' | translate }}
                </button>
                @if (c.accounts.length) {
                  <button hlmBtn variant="outline" size="sm" (click)="openMapping(c.id)">
                    <ng-icon name="lucideLink" />{{ 'banks.map' | translate }}
                  </button>
                }
                @if (c.status !== 'Active' && c.status !== 'Paused') {
                  <button hlmBtn variant="outline" size="sm" [disabled]="busy()" (click)="renew(c)">
                    <ng-icon name="lucideRotateCcw" />{{ 'banks.renew' | translate }}
                  </button>
                } @else if (expiresSoon(c)) {
                  <button hlmBtn variant="outline" size="sm" [disabled]="busy()" (click)="renew(c)">
                    <ng-icon name="lucideRotateCcw" />{{ 'banks.renew' | translate }}
                  </button>
                }
                <div class="ml-auto flex items-center gap-1">
                  @if (c.status === 'Active' || c.status === 'Paused') {
                    @let paused = c.status === 'Paused';
                    <button
                      hlmBtn
                      variant="ghost"
                      size="icon-sm"
                      [disabled]="busy()"
                      (click)="setPaused(c, !paused)"
                      [attr.aria-label]="(paused ? 'banks.resume' : 'banks.pause') | translate"
                      [hlmTooltip]="(paused ? 'banks.resume' : 'banks.pause') | translate"
                    >
                      <ng-icon [name]="paused ? 'lucideCirclePlay' : 'lucideCirclePause'" />
                    </button>
                  }
                  <button
                    hlmBtn
                    variant="ghost"
                    size="icon-sm"
                    class="text-destructive hover:text-destructive"
                    [disabled]="busy()"
                    (click)="remove(c)"
                    [attr.aria-label]="'common.delete' | translate"
                    [hlmTooltip]="'common.delete' | translate"
                  >
                    <ng-icon name="lucideTrash2" />
                  </button>
                </div>
              </div>
            </section>
          } @empty {
            <section class="card col-span-full text-sm text-muted-foreground">
              {{ 'banks.empty' | translate }}
            </section>
          }
        </div>
      }
    </section>

    <app-statement-upload
      [open]="statementOpen()"
      [accounts]="accountOptions()"
      (closed)="statementOpen.set(false)"
    />

    <app-modal
      [open]="providerOpen()"
      [title]="'banks.providerKeys' | translate"
      width="36rem"
      (closed)="providerOpen.set(false)"
    >
      <form
        class="space-y-3"
        (submit)="$event.preventDefault(); saveProvider()"
        autocomplete="off"
        novalidate
      >
        <p class="flex gap-2 rounded-xl bg-muted p-3 text-xs text-muted-foreground">
          <ng-icon name="lucideInfo" class="mt-px shrink-0" aria-hidden="true" />{{
            'banks.providerGuide' | translate
          }}
        </p>
        <div>
          <label class="label" for="bank-app-id">{{ 'banks.applicationId' | translate }}</label>
          <input
            id="bank-app-id"
            hlmInput
            class="font-mono"
            maxlength="100"
            spellcheck="false"
            [value]="applicationId()"
            (input)="applicationId.set($any($event.target).value)"
          />
        </div>
        <div>
          <label class="label" for="bank-key">{{ 'banks.privateKey' | translate }}</label>
          <textarea
            id="bank-key"
            hlmInput
            class="h-32 w-full font-mono text-xs"
            spellcheck="false"
            [placeholder]="'banks.privateKeyHint' | translate"
            (input)="privateKey.set($any($event.target).value)"
          ></textarea>
        </div>
        <p class="flex gap-1.5 text-[11px] text-muted-foreground">
          <ng-icon
            name="lucideShieldCheck"
            class="mt-px shrink-0 text-primary"
            aria-hidden="true"
          />
          {{ 'banks.keysNote' | translate }}
        </p>
        <div class="flex justify-end gap-2">
          <button type="button" hlmBtn variant="outline" (click)="providerOpen.set(false)">
            {{ 'common.cancel' | translate }}
          </button>
          <button hlmBtn [disabled]="busy() || !applicationId().trim() || !privateKey().trim()">
            <ng-icon name="lucideCheck" />{{ 'common.save' | translate }}
          </button>
        </div>
      </form>
    </app-modal>

    <app-modal
      [open]="linkOpen()"
      [title]="'banks.link' | translate"
      width="36rem"
      (closed)="linkOpen.set(false)"
    >
      @if (chosen(); as bank) {
        <form class="space-y-3" (submit)="$event.preventDefault(); startLink(bank)" novalidate>
          <p class="text-sm">{{ 'banks.consentExplained' | translate: { bank: bank.name } }}</p>
          <div>
            <label class="label" for="bank-name">{{ 'common.name' | translate }}</label>
            <input
              id="bank-name"
              hlmInput
              maxlength="80"
              [value]="linkName()"
              (input)="linkName.set($any($event.target).value)"
            />
          </div>
          <div class="flex flex-wrap justify-end gap-2">
            <button type="button" hlmBtn variant="outline" (click)="chosen.set(null)">
              <ng-icon name="lucideChevronLeft" />{{ 'banks.chooseAnother' | translate }}
            </button>
            <button hlmBtn [disabled]="busy() || !linkName().trim()">
              {{ 'banks.continue' | translate }}<ng-icon name="lucideArrowRight" />
            </button>
          </div>
        </form>
      } @else if (institutions(); as banks) {
        <p class="mb-3 text-sm text-muted-foreground">{{ 'banks.chooseBank' | translate }}</p>
        <ul class="grid gap-2 sm:grid-cols-2">
          @for (b of banks; track b.name) {
            <li>
              <button
                type="button"
                class="card card-hover flex w-full items-center gap-2 !p-3 text-left text-sm font-medium"
                [attr.data-institution]="b.name"
                (click)="choose(b)"
              >
                <ng-icon name="lucideLandmark" class="text-primary" aria-hidden="true" />{{
                  b.name
                }}
              </button>
            </li>
          } @empty {
            <li class="text-sm text-muted-foreground">{{ 'banks.noInstitutions' | translate }}</li>
          }
        </ul>
      } @else {
        <p class="text-sm text-muted-foreground" aria-busy="true">
          {{ 'banks.loadingBanks' | translate }}
        </p>
      }
    </app-modal>

    <app-modal
      [open]="!!mapping()"
      [title]="'banks.mapTitle' | translate"
      width="40rem"
      (closed)="mappingId.set(null)"
    >
      @if (mapping(); as c) {
        <p class="mb-3 text-sm text-muted-foreground">{{ 'banks.mapIntro' | translate }}</p>
        <ul class="space-y-3">
          @for (a of c.accounts; track a.id) {
            @let d = drafts()[a.id];
            <li class="rounded-xl border border-border p-3">
              <p class="font-medium">
                {{ a.name ?? c.bank }}
                <span class="num text-xs font-normal text-muted-foreground">
                  @if (a.maskedIban) {
                    · •••• {{ a.maskedIban }}
                  }
                  · {{ a.currency }}</span
                >
              </p>
              @if (a.appAccountId && !editing().has(a.id)) {
                <div class="mt-2 flex items-center justify-between gap-2 text-sm">
                  <span class="flex items-center gap-1">
                    <ng-icon name="lucideLink" aria-hidden="true" />{{
                      accountName(a.appAccountId)
                    }}
                  </span>
                  <button hlmBtn variant="ghost" size="sm" (click)="edit(a.id)">
                    {{ 'banks.changeMapping' | translate }}
                  </button>
                </div>
              } @else if (d) {
                <div class="mt-2 space-y-3">
                  <div
                    class="segmented flex w-full sm:inline-flex sm:w-auto [&>button]:flex-1"
                    role="radiogroup"
                    [attr.aria-label]="'banks.map' | translate"
                  >
                    <button
                      type="button"
                      role="radio"
                      [class.active]="d.mode === 'existing'"
                      [attr.aria-checked]="d.mode === 'existing'"
                      (click)="patch(a.id, { mode: 'existing' })"
                    >
                      {{ 'banks.mapExisting' | translate }}
                    </button>
                    <button
                      type="button"
                      role="radio"
                      [class.active]="d.mode === 'new'"
                      [attr.aria-checked]="d.mode === 'new'"
                      (click)="patch(a.id, { mode: 'new' })"
                    >
                      {{ 'banks.mapNew' | translate }}
                    </button>
                  </div>
                  @if (d.mode === 'existing') {
                    <div>
                      <label class="label" [for]="'bank-map-existing-' + a.id">{{
                        'banks.appAccount' | translate
                      }}</label>
                      <app-select
                        [inputId]="'bank-map-existing-' + a.id"
                        [placeholder]="'banks.pickAccount' | translate"
                        [options]="accountOptions()"
                        [value]="d.appAccountId || null"
                        (valueChange)="patch(a.id, { appAccountId: $event })"
                      />
                    </div>
                  } @else {
                    <div class="grid gap-3 sm:grid-cols-2">
                      <div>
                        <label class="label" [for]="'bank-map-name-' + a.id">{{
                          'common.name' | translate
                        }}</label>
                        <input
                          [id]="'bank-map-name-' + a.id"
                          hlmInput
                          maxlength="80"
                          [value]="d.name"
                          (input)="patch(a.id, { name: $any($event.target).value })"
                        />
                      </div>
                      <div>
                        <label class="label" [for]="'bank-map-type-' + a.id">{{
                          'banks.accountType' | translate
                        }}</label>
                        <app-select
                          [inputId]="'bank-map-type-' + a.id"
                          [options]="kindOptions()"
                          [value]="d.type"
                          (valueChange)="setKind(a.id, $event)"
                        />
                      </div>
                    </div>
                  }
                  <div>
                    <label class="label" [for]="'bank-map-from-' + a.id">{{
                      'banks.syncFrom' | translate
                    }}</label>
                    <app-date-field
                      [inputId]="'bank-map-from-' + a.id"
                      [value]="d.syncFrom"
                      (valueChange)="patch(a.id, { syncFrom: $event })"
                    />
                    <p class="mt-1 text-[11px] text-muted-foreground">
                      {{ 'banks.syncFromHint' | translate }}
                    </p>
                  </div>
                  <div class="flex justify-end">
                    <button
                      hlmBtn
                      size="sm"
                      [disabled]="busy() || !canSave(d)"
                      (click)="saveMapping(a, d)"
                    >
                      <ng-icon name="lucideCheck" />{{ 'banks.saveMapping' | translate }}
                    </button>
                  </div>
                </div>
              }
            </li>
          }
        </ul>
      }
    </app-modal>
  `,
})
export class BankSectionComponent {
  /** A connection whose consent just completed: its account mapping opens right away. */
  readonly mapConnection = input<string | null | undefined>(null);

  private readonly api = inject(Api);
  private readonly toasts = inject(Toasts);
  private readonly confirm = inject(Confirm);
  private readonly i18n = inject(TranslateService);
  private readonly prefs = inject(Prefs);
  private readonly redirect = inject(BankRedirect);

  private readonly refresh = signal(0);
  private readonly accountsVersion = signal(0);
  private readonly providerVersion = signal(0);
  protected readonly provider = liveResource({
    params: () => this.providerVersion(),
    stream: () => this.api.bankProvider(),
  });
  protected readonly connections = liveResource({
    params: () => this.refresh(),
    stream: () => this.api.bankConnections(),
  });
  private readonly appAccounts = liveResource({
    params: () => this.accountsVersion(),
    stream: () => this.api.accounts(),
  });
  protected readonly list = computed(() => this.connections.value() ?? []);
  protected readonly busy = signal(false);

  protected readonly statementOpen = signal(false);
  protected readonly providerOpen = signal(false);
  protected readonly applicationId = signal('');
  protected readonly privateKey = signal('');

  protected readonly linkOpen = signal(false);
  protected readonly institutions = signal<BankInstitution[] | null>(null);
  protected readonly chosen = signal<BankInstitution | null>(null);
  protected readonly linkName = signal('');

  protected readonly mappingId = linkedSignal<string | null>(() => this.mapConnection() ?? null);
  protected readonly mapping = computed(() => {
    const id = this.mappingId();
    return id ? (this.list().find((c) => c.id === id) ?? null) : null;
  });
  protected readonly editing = signal<ReadonlySet<string>>(new Set());
  protected readonly drafts = linkedSignal<Record<string, MappingDraft>>(() => {
    const c = this.mapping();
    return Object.fromEntries(
      (c?.accounts ?? []).map((a) => [
        a.id,
        {
          mode: 'existing',
          appAccountId: a.appAccountId ?? '',
          name: a.name ?? c?.bank ?? '',
          type: 'Bank',
          syncFrom: a.syncFrom,
        } satisfies MappingDraft,
      ]),
    );
  });

  protected readonly accountOptions = computed<SelectOption[]>(() =>
    (this.appAccounts.value() ?? [])
      .filter((a) => !a.archived && MAPPABLE_KINDS.includes(a.kind))
      .map(accountOption),
  );

  protected readonly kindOptions = computed<SelectOption[]>(() => {
    this.prefs.translations();
    return MAPPABLE_KINDS.map((k) => ({ value: k, label: this.i18n.instant(`accountKind.${k}`) }));
  });

  protected statusTone(c: BankConnection): StatusTone {
    switch (c.status) {
      case 'Active':
        return 'success';
      case 'NeedsAttention':
        return 'danger';
      case 'Pending':
        return 'warning';
      case 'Paused':
        return 'neutral';
    }
  }

  protected readonly expiresSoon = consentExpiresSoon;

  protected accountName(id: string): string {
    return (
      this.appAccounts.value()?.find((a) => a.id === id)?.name ?? this.i18n.instant('banks.mapped')
    );
  }

  protected openProvider() {
    this.applicationId.set(this.provider.value()?.applicationId ?? '');
    this.privateKey.set('');
    this.providerOpen.set(true);
  }

  protected async saveProvider() {
    const ok = await this.run(
      this.api.saveBankProvider({
        applicationId: this.applicationId().trim(),
        privateKeyPem: this.privateKey().trim(),
      }),
      'banks.providerSaved',
      false,
    );
    if (!ok) return;
    this.privateKey.set('');
    this.providerOpen.set(false);
    this.providerVersion.update((v) => v + 1);
  }

  protected async openLink() {
    this.chosen.set(null);
    this.institutions.set(null);
    this.linkOpen.set(true);
    try {
      this.institutions.set(await firstValueFrom(this.api.bankInstitutions(BANK_COUNTRY)));
    } catch (err) {
      this.linkOpen.set(false);
      this.toasts.error(err);
    }
  }

  protected choose(bank: BankInstitution) {
    this.chosen.set(bank);
    this.linkName.set(bank.name);
  }

  protected async startLink(bank: BankInstitution) {
    this.busy.set(true);
    try {
      const started = await firstValueFrom(
        this.api.startBankConnection({
          bank: bank.name,
          country: bank.country,
          displayName: this.linkName().trim(),
        }),
      );
      this.redirect.go(started.redirectUrl);
    } catch (err) {
      this.toasts.error(err);
    } finally {
      this.busy.set(false);
    }
  }

  protected openMapping(id: string) {
    this.editing.set(new Set());
    this.mappingId.set(id);
  }

  protected edit(accountId: string) {
    this.editing.update((s) => new Set([...s, accountId]));
  }

  protected patch(accountId: string, change: Partial<MappingDraft>) {
    this.drafts.update((all) => {
      const current = all[accountId];
      return current ? { ...all, [accountId]: { ...current, ...change } } : all;
    });
  }

  protected setKind(accountId: string, value: string) {
    const type = MAPPABLE_KINDS.find((k) => k === value);
    if (type) this.patch(accountId, { type });
  }

  protected canSave(d: MappingDraft): boolean {
    return !!d.syncFrom && (d.mode === 'existing' ? !!d.appAccountId : !!d.name.trim());
  }

  protected async saveMapping(a: BankAccount, d: MappingDraft) {
    const body: MapBankAccountRequest =
      d.mode === 'existing'
        ? { appAccountId: d.appAccountId, syncFrom: d.syncFrom }
        : { createAccount: { name: d.name.trim(), type: d.type }, syncFrom: d.syncFrom };
    const ok = await this.run(this.api.mapBankAccount(a.id, body), 'banks.mappingSaved');
    if (!ok) return;
    this.editing.update((s) => new Set([...s].filter((id) => id !== a.id)));
    if (d.mode === 'new') this.accountsVersion.update((v) => v + 1);
  }

  protected async sync(c: BankConnection) {
    const started = await this.run(this.api.syncBankConnection(c.id), 'banks.syncStarted');
    if (!started) this.refresh.update((v) => v + 1);
  }

  protected async renew(c: BankConnection) {
    this.busy.set(true);
    try {
      const { redirectUrl } = await firstValueFrom(this.api.renewBankConnection(c.id));
      this.redirect.go(redirectUrl);
    } catch (err) {
      this.toasts.error(err);
    } finally {
      this.busy.set(false);
    }
  }

  protected setPaused(c: BankConnection, paused: boolean) {
    void this.run(
      this.api.updateBankConnection(c.id, { paused }),
      paused ? 'banks.paused' : 'banks.resumed',
    );
  }

  protected async remove(c: BankConnection) {
    const ok = await this.confirm.ask(
      this.i18n.instant('banks.confirmDelete', { name: c.displayName }),
      { confirmLabel: this.i18n.instant('common.delete'), destructive: true },
    );
    if (ok) await this.run(this.api.deleteBankConnection(c.id), 'banks.deleted');
  }

  private async run(request: Observable<unknown>, done: string, reload = true): Promise<boolean> {
    this.busy.set(true);
    try {
      await firstValueFrom(request);
      if (reload) this.refresh.update((v) => v + 1);
      this.toasts.show(this.i18n.instant(done));
      return true;
    } catch (err) {
      this.toasts.error(err);
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}
