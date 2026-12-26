import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { DayPipe, MoneyPipe } from '../../core/format';
import { NotificationAction, NotificationItem, Notifications } from '../../core/notifications';
import { APP_ICONS } from '../../shared/icons';

@Component({
  selector: 'app-inbox-loans',
  imports: [NgIcon, HlmButtonImports, TranslatePipe, DayPipe, MoneyPipe],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (due().length) {
      <section
        data-section="loans"
        class="card mb-6 border-amber-200 bg-amber-50/60 dark:border-amber-500/30 dark:bg-amber-500/5"
      >
        <h2 class="card-title !text-amber-700 dark:!text-amber-300">
          <ng-icon name="lucideHandCoins" class="!text-amber-600 dark:!text-amber-300" />{{
            'inbox.sections.loans' | translate
          }}
        </h2>
        <ul class="divide-y divide-amber-100 dark:divide-amber-500/10">
          @for (i of due(); track i.item.id) {
            <li
              class="flex flex-wrap items-center gap-x-3 gap-y-2 py-2.5"
              [attr.data-instalment]="i.item.id"
            >
              <span class="min-w-0 basis-full sm:flex-1 sm:basis-0">
                <span class="block truncate text-sm font-medium" [title]="i.loan">{{
                  i.loan
                }}</span>
                <span class="text-muted-foreground block text-xs"
                  >{{ 'inbox.instalment' | translate: { number: i.number } }} ·
                  {{ i.item.date | day }}</span
                >
              </span>
              <span class="num text-sm font-semibold">{{ i.amount | money: i.currency }}</span>
              <div class="ml-auto flex gap-2 sm:ml-0">
                <button
                  hlmBtn
                  variant="outline"
                  size="sm"
                  [disabled]="i.busy"
                  (click)="act(i.item, 'skip')"
                >
                  <ng-icon name="lucideSkipForward" />{{ 'loans.skip' | translate }}
                </button>
                <button hlmBtn size="sm" [disabled]="i.busy" (click)="act(i.item, 'confirm')">
                  <ng-icon name="lucideCheck" />{{ 'loans.book' | translate }}
                </button>
              </div>
            </li>
          }
        </ul>
      </section>
    }
  `,
})
export class InboxLoansComponent {
  private readonly notifications = inject(Notifications);

  protected readonly due = computed(() => {
    const busy = this.notifications.busy();
    return this.notifications
      .items()
      .filter((item) => item.kind === 'LoanInstalmentDue')
      .map((item) => ({
        item,
        loan: String(item.args['name'] ?? ''),
        number: Number(item.args['number']),
        amount: Number(item.args['amount']),
        currency: String(item.args['currency'] ?? 'EUR'),
        busy: busy.has(item.id),
      }));
  });
  /** No instalment is due. */
  readonly isEmpty = computed(() => this.due().length === 0);

  protected act(item: NotificationItem, action: NotificationAction) {
    void this.notifications.act(item, action);
  }
}
