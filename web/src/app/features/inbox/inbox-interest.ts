import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { firstValueFrom } from 'rxjs';
import { NgIcon } from '@ng-icons/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { HlmInputImports } from '@spartan-ng/helm/input';
import { Api } from '../../core/api';
import { DataEvents } from '../../core/data-events';
import { MoneyPipe, MonthNamePipe } from '../../core/format';
import { InterestMonth } from '../../core/models';
import { liveResource } from '../../core/resource';
import { Toasts } from '../../core/toast';
import { APP_ICONS } from '../../shared/icons';
import { parseAmount } from '../../shared/parse-amount';
import { InboxLoadErrorComponent } from './inbox-load-error';

/**
 * Monthly reconciliation of estimated interest: once a month closes, ask whether the bank paid the estimate.
 * Confirming books the estimate as real; typing another amount replaces it (0 = nothing was paid).
 * Unanswered months simply stay estimated.
 */
@Component({
  selector: 'app-inbox-interest',
  imports: [
    NgIcon,
    HlmButtonImports,
    HlmInputImports,
    TranslatePipe,
    MoneyPipe,
    MonthNamePipe,
    InboxLoadErrorComponent,
  ],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (pending.error()) {
      <app-inbox-load-error class="mb-6" (retry)="pending.reload()" />
    }
    @if ((pending.value() ?? []).length) {
      <section
        data-section="interest"
        class="card mb-6 border-amber-200 bg-amber-50/60 dark:border-amber-500/30 dark:bg-amber-500/5"
      >
        <h2 class="card-title !text-amber-700 dark:!text-amber-300">
          <ng-icon name="lucidePercent" class="!text-amber-600 dark:!text-amber-300" />{{
            'interest.pendingTitle' | translate
          }}
        </h2>
        <p class="-mt-1 mb-2 text-xs text-muted-foreground">
          {{ 'interest.pendingHint' | translate }}
        </p>
        <ul class="divide-y divide-amber-100 dark:divide-amber-500/10">
          @for (m of pending.value(); track m.id) {
            <li
              class="flex flex-wrap items-center gap-x-3 gap-y-2 py-2.5"
              [attr.data-interest]="m.id"
            >
              <span class="min-w-0 basis-full text-sm sm:flex-1 sm:basis-0">
                {{
                  'interest.question'
                    | translate
                      : {
                          bank: m.institution || m.accountName,
                          amount: (m.estimatedAmount | money: m.currency),
                          month: (monthNumber(m) | monthName) + ' ' + m.month.slice(0, 4),
                        }
                }}
              </span>
              <label class="sr-only" [for]="'int-' + m.id">{{
                'interest.realAmount' | translate
              }}</label>
              <input
                [id]="'int-' + m.id"
                hlmInput
                class="num h-8 w-28 text-right"
                inputmode="decimal"
                [value]="m.estimatedAmount"
                #amt
              />
              <button hlmBtn size="sm" class="ml-auto sm:ml-0" (click)="reconcile(m, amt.value)">
                <ng-icon name="lucideCheck" />{{ 'interest.confirm' | translate }}
              </button>
            </li>
          }
        </ul>
      </section>
    }
  `,
})
export class InboxInterestComponent {
  private readonly api = inject(Api);
  private readonly events = inject(DataEvents);
  private readonly toasts = inject(Toasts);
  private readonly i18n = inject(TranslateService);

  protected readonly pending = liveResource({
    params: () => this.events.version(),
    stream: () => this.api.interestPending(),
  });

  /** Loaded, with no month to confirm. */
  readonly isEmpty = computed(() => this.pending.value()?.length === 0);

  protected monthNumber(m: InterestMonth): number {
    return Number(m.month.slice(5, 7));
  }

  protected async reconcile(m: InterestMonth, amountText: string) {
    const amount = parseAmount(amountText);
    if (amount === null || amount < 0) {
      this.toasts.show(this.i18n.instant('interest.invalidAmount'), 'error');
      return;
    }
    try {
      // Unchanged amount = the estimate was right; anything else replaces it with the real figure.
      await firstValueFrom(
        this.api.reconcileInterest(m.id, amount === m.estimatedAmount ? {} : { amount }),
      );
      this.events.bump();
      this.toasts.show(this.i18n.instant('interest.reconciled'));
    } catch (err) {
      this.toasts.error(err);
    }
  }
}
