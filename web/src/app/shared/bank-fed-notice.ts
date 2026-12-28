import { ChangeDetectionStrategy, Component, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe } from '@ngx-translate/core';
import { APP_ICONS } from './icons';

/** Shown while typing an entry on an account a bank feeds: the same movement will reach the inbox by itself. */
@Component({
  selector: 'app-bank-fed-notice',
  imports: [NgIcon, RouterLink, TranslatePipe],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  template: `
    <div
      class="flex gap-2 rounded-lg border border-amber-200 bg-amber-50/60 p-3 text-sm dark:border-amber-500/30 dark:bg-amber-500/5"
      role="status"
      data-testid="bank-fed-notice"
    >
      <ng-icon
        name="lucideLandmark"
        class="mt-0.5 shrink-0 text-amber-700 dark:text-amber-300"
        aria-hidden="true"
      />
      <div class="min-w-0">
        <p class="font-medium">{{ 'bankFed.notice' | translate }}</p>
        <p class="text-muted-foreground mt-0.5 text-xs">{{ 'bankFed.detail' | translate }}</p>
        <a
          routerLink="/inbox"
          class="text-primary mt-1 inline-block text-xs font-medium underline-offset-4 hover:underline"
          (click)="followed.emit()"
          >{{ 'bankFed.link' | translate }}</a
        >
      </div>
    </div>
  `,
})
export class BankFedNoticeComponent {
  /** The owner left for the inbox: whoever shows the notice closes its dialog. */
  readonly followed = output();
}
