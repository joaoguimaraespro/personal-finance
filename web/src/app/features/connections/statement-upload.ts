import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { DataEvents } from '../../core/data-events';
import { DayPipe, MoneyPipe } from '../../core/format';
import { InboxAdmission } from '../../core/models';
import { Toasts, problemMessage } from '../../core/toast';
import { APP_ICONS } from '../../shared/icons';
import { ModalComponent } from '../../shared/modal';
import { SelectComponent, SelectOption } from '../../shared/select';
import { StatusBadgeComponent, StatusTone } from '../../shared/status-badge';

const MAX_VISIBLE_ROWS = 100;

const STATUS_TONES: Record<InboxAdmission, StatusTone> = {
  New: 'success',
  Known: 'neutral',
  Pending: 'neutral',
  Invalid: 'warning',
};

const ERROR_KEYS: Record<string, string> = {
  'BankStatement.UnsupportedFormat': 'banks.statement.errors.unsupported',
  'BankStatement.Unreadable': 'banks.statement.errors.unreadable',
  'BankStatement.File': 'banks.statement.errors.file',
};

/** Uploads a bank's statement file: a preview of what is new, then its movements go to the inbox. */
@Component({
  selector: 'app-statement-upload',
  imports: [
    NgIcon,
    TranslatePipe,
    DayPipe,
    MoneyPipe,
    HlmButtonImports,
    ModalComponent,
    SelectComponent,
    StatusBadgeComponent,
  ],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-modal
      [open]="open()"
      [title]="'banks.statement.title' | translate"
      width="40rem"
      (closed)="close()"
    >
      <form class="space-y-4" (submit)="$event.preventDefault(); import()" novalidate>
        <p class="flex gap-2 rounded-xl bg-muted p-3 text-xs text-muted-foreground">
          <ng-icon name="lucideInfo" class="mt-px shrink-0" aria-hidden="true" />{{
            'banks.statement.intro' | translate
          }}
        </p>

        <div>
          <label class="label" for="statement-account">{{ 'banks.appAccount' | translate }}</label>
          <app-select
            inputId="statement-account"
            [placeholder]="'banks.pickAccount' | translate"
            [options]="accounts()"
            [value]="accountId() || null"
            [disabled]="busy()"
            (valueChange)="chooseAccount($event)"
          />
        </div>

        <div>
          <p class="label" id="statement-file-label">{{ 'banks.statement.file' | translate }}</p>
          <div class="flex flex-wrap items-center gap-2">
            <button
              type="button"
              hlmBtn
              variant="outline"
              aria-describedby="statement-file-label statement-file-name"
              [disabled]="busy()"
              (click)="picker.click()"
            >
              <ng-icon name="lucideFileUp" />{{
                (file() ? 'banks.statement.chooseAnother' : 'banks.statement.choose') | translate
              }}
            </button>
            <span
              id="statement-file-name"
              class="min-w-0 flex-1 truncate text-sm text-muted-foreground"
              >{{ file()?.name ?? ('banks.statement.noFile' | translate) }}</span
            >
            <input
              #picker
              type="file"
              accept=".csv,text/csv"
              class="hidden"
              (change)="chooseFile($any($event.target).files?.[0]); $any($event.target).value = ''"
            />
          </div>
        </div>

        <div aria-live="polite">
          @if (error(); as problem) {
            <p
              class="flex gap-2 rounded-lg bg-rose-50 p-3 text-sm text-rose-700 ring-1 ring-rose-600/10 ring-inset dark:bg-rose-500/10 dark:text-rose-300 dark:ring-rose-400/20"
              role="alert"
            >
              <ng-icon name="lucideCircleAlert" class="mt-0.5 shrink-0" aria-hidden="true" />{{
                problem | translate
              }}
            </p>
          } @else if (preview.isLoading()) {
            <p class="text-sm text-muted-foreground" aria-busy="true">
              {{ 'banks.statement.reading' | translate }}
            </p>
          } @else if (result(); as p) {
            <div class="mb-2 flex flex-wrap items-center gap-2 text-sm">
              <span class="font-medium">{{ p.bank }}</span>
              <span class="text-muted-foreground">{{
                'banks.statement.summary' | translate: { new: p.new, known: p.alreadyKnown }
              }}</span>
            </div>
            @if (!p.new) {
              <p class="mb-2 text-sm">{{ 'banks.statement.nothingNew' | translate }}</p>
            }
            @if (visibleRows().length) {
              <ul
                class="max-h-72 divide-y overflow-y-auto rounded-xl border border-border text-sm"
                tabindex="0"
                [attr.aria-label]="'banks.statement.movements' | translate"
              >
                @for (r of visibleRows(); track $index) {
                  <li
                    class="flex flex-wrap items-center gap-x-3 gap-y-1 px-3 py-2"
                    [attr.data-statement-row]="r.status"
                  >
                    <span class="min-w-0 basis-full sm:flex-1 sm:basis-0">
                      <span class="block truncate font-medium" [title]="r.description ?? ''">{{
                        r.description || ('inbox.noDescription' | translate)
                      }}</span>
                      <span class="text-xs text-muted-foreground">{{ r.bookedOn | day }}</span>
                    </span>
                    <app-status-badge [tone]="tones[r.status]">{{
                      'banks.statement.status.' + r.status | translate
                    }}</app-status-badge>
                    <span
                      class="num ml-auto whitespace-nowrap sm:w-28 sm:text-right"
                      [class]="r.direction === 'In' ? 'text-emerald-700 dark:text-emerald-300' : ''"
                    >
                      <span class="sr-only">{{
                        'inbox.direction.' + r.direction | translate
                      }}</span>
                      <span aria-hidden="true">{{ r.direction === 'In' ? '+' : '−' }}</span>{{
                        r.amount | money: r.currency
                      }}
                    </span>
                  </li>
                }
              </ul>
            }
            @if (hiddenRows(); as n) {
              <p class="mt-1 text-xs text-muted-foreground">
                {{ 'banks.statement.moreRows' | translate: { n } }}
              </p>
            }
          }
        </div>

        <div class="flex justify-end gap-2">
          <button type="button" hlmBtn variant="outline" (click)="close()">
            {{ 'common.cancel' | translate }}
          </button>
          <button hlmBtn data-testid="statement-import" [disabled]="busy() || !result()?.new">
            <ng-icon name="lucideInbox" />{{ 'banks.statement.import' | translate }}
          </button>
        </div>
      </form>
    </app-modal>
  `,
})
export class StatementUploadComponent {
  readonly open = input(false);
  readonly accounts = input.required<SelectOption[]>();
  readonly closed = output<void>();

  private readonly api = inject(Api);
  private readonly events = inject(DataEvents);
  private readonly toasts = inject(Toasts);
  private readonly i18n = inject(TranslateService);

  protected readonly tones = STATUS_TONES;
  protected readonly file = signal<File | null>(null);
  protected readonly accountId = signal('');
  protected readonly busy = signal(false);
  private readonly importError = signal<string | null>(null);

  private readonly upload = computed(() => {
    const file = this.file();
    const accountId = this.accountId();
    return file && accountId ? { file, accountId } : undefined;
  });
  protected readonly preview = rxResource({
    params: () => this.upload(),
    stream: ({ params }) => this.api.previewStatement(params.file, params.accountId),
  });
  protected readonly result = computed(() =>
    this.preview.hasValue() ? this.preview.value() : undefined,
  );
  protected readonly visibleRows = computed(() =>
    (this.result()?.rows ?? []).slice(0, MAX_VISIBLE_ROWS),
  );
  protected readonly hiddenRows = computed(
    () => (this.result()?.rows.length ?? 0) - this.visibleRows().length,
  );
  protected readonly error = computed(() => {
    const failed = this.preview.error();
    return this.importError() ?? (failed ? describe(failed) : null);
  });

  protected chooseFile(file: File | undefined) {
    if (!file) return;
    this.importError.set(null);
    this.file.set(file);
  }

  protected chooseAccount(id: string) {
    this.importError.set(null);
    this.accountId.set(id);
  }

  protected close() {
    this.file.set(null);
    this.accountId.set('');
    this.importError.set(null);
    this.closed.emit();
  }

  protected async import() {
    const upload = this.upload();
    if (!upload || this.busy() || !this.result()?.new) return;
    this.busy.set(true);
    this.importError.set(null);
    try {
      const done = await firstValueFrom(this.api.importStatement(upload.file, upload.accountId));
      this.toasts.show(
        this.i18n.instant(done.linked ? 'banks.statement.doneLinked' : 'banks.statement.done', {
          added: done.added,
          linked: done.linked,
        }),
      );
      this.events.bump();
      this.close();
    } catch (err) {
      this.importError.set(describe(err));
    } finally {
      this.busy.set(false);
    }
  }
}

/** A translation key for the problems the owner can act on, otherwise the server's own message. */
function describe(err: unknown): string {
  const body: unknown = err instanceof HttpErrorResponse ? err.error : null;
  const code = body && typeof body === 'object' && 'code' in body ? body.code : null;
  return (typeof code === 'string' ? ERROR_KEYS[code] : undefined) ?? problemMessage(err);
}
