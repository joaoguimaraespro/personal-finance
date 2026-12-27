import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { HlmInputImports } from '@spartan-ng/helm/input';
import { Observable, firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { DataEvents } from '../../core/data-events';
import { DayPipe, today } from '../../core/format';
import { Expected } from '../../core/models';
import { liveResource } from '../../core/resource';
import { Toasts } from '../../core/toast';
import { APP_ICONS } from '../../shared/icons';
import { parseAmount } from '../../shared/parse-amount';
import { InboxLoadErrorComponent } from './inbox-load-error';

@Component({
  selector: 'app-inbox-recurring',
  imports: [
    NgTemplateOutlet,
    NgIcon,
    HlmButtonImports,
    HlmInputImports,
    TranslatePipe,
    DayPipe,
    InboxLoadErrorComponent,
  ],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (expected.error()) {
      <app-inbox-load-error class="mb-6" (retry)="expected.reload()" />
    }
    @if (due().length) {
      <section
        data-section="recurring-due"
        class="card mb-6 border-amber-200 bg-amber-50/60 dark:border-amber-500/30 dark:bg-amber-500/5"
      >
        <h2 class="card-title !text-amber-700 dark:!text-amber-300">
          <ng-icon name="lucideCalendarClock" class="!text-amber-600 dark:!text-amber-300" />{{
            'inbox.sections.recurring' | translate
          }}
        </h2>
        <ul class="divide-y divide-amber-100 dark:divide-amber-500/10">
          @for (e of due(); track e.id) {
            <ng-container
              [ngTemplateOutlet]="entry"
              [ngTemplateOutletContext]="{ $implicit: e, variant: 'default' }"
            />
          }
        </ul>
      </section>
    }
    @if (upcoming().length) {
      <section data-section="recurring-upcoming" class="card mb-6">
        <h2 class="card-title !text-muted-foreground">
          <ng-icon name="lucideCalendarDays" />{{ 'inbox.sections.upcoming' | translate }}
        </h2>
        <ul class="divide-y">
          @for (e of upcoming(); track e.id) {
            <ng-container
              [ngTemplateOutlet]="entry"
              [ngTemplateOutletContext]="{ $implicit: e, variant: 'outline' }"
            />
          }
        </ul>
      </section>
    }

    <ng-template #entry let-e let-variant="variant">
      <li class="flex flex-wrap items-center gap-x-3 gap-y-2 py-2.5" [attr.data-expected]="e.id">
        <span class="min-w-0 basis-full sm:flex-1 sm:basis-0">
          <span class="block truncate text-sm font-medium" [title]="e.name">{{ e.name }}</span>
          <span class="text-muted-foreground block text-xs">{{ e.dueOn | day }}</span>
        </span>
        <input
          hlmInput
          class="num h-8 w-28 text-right"
          inputmode="decimal"
          autocomplete="off"
          [attr.aria-label]="'recurring.confirmValue' | translate: { name: e.name }"
          [value]="e.amount"
          #amount
        />
        <div class="ml-auto flex gap-2">
          <button hlmBtn variant="outline" size="sm" [disabled]="busy()" (click)="skip(e)">
            <ng-icon name="lucideSkipForward" />{{ 'recurring.skip' | translate }}
          </button>
          <button
            hlmBtn
            [variant]="variant"
            size="sm"
            [disabled]="busy()"
            (click)="confirm(e, amount.value)"
          >
            <ng-icon name="lucideCheck" />{{ 'recurring.confirm' | translate }}
          </button>
        </div>
      </li>
    </ng-template>
  `,
})
export class InboxRecurringComponent {
  private readonly api = inject(Api);
  private readonly events = inject(DataEvents);
  private readonly toasts = inject(Toasts);
  private readonly i18n = inject(TranslateService);

  protected readonly busy = signal(false);
  protected readonly expected = liveResource({
    params: () => this.events.version(),
    stream: () => this.api.expected(),
  });
  protected readonly due = computed(() =>
    (this.expected.value() ?? []).filter((e) => e.dueOn <= today()),
  );
  protected readonly upcoming = computed(() =>
    (this.expected.value() ?? []).filter((e) => e.dueOn > today()),
  );
  /** Loaded, with nothing due or coming up. */
  readonly isEmpty = computed(() => this.expected.value()?.length === 0);

  protected confirm(e: Expected, amountText: string) {
    const amount = parseAmount(amountText) ?? e.amount;
    void this.run(this.api.confirmExpected(e.id, { amount }), 'recurring.confirmed');
  }

  protected skip(e: Expected) {
    void this.run(this.api.skipExpected(e.id), 'notifications.skipped');
  }

  private async run(request: Observable<unknown>, done: string) {
    this.busy.set(true);
    try {
      await firstValueFrom(request);
      this.events.bump();
      this.toasts.show(this.i18n.instant(done));
    } catch (err) {
      this.toasts.error(err);
    } finally {
      this.busy.set(false);
    }
  }
}
