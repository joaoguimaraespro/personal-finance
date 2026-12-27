import { ChangeDetectionStrategy, Component, output } from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { APP_ICONS } from '../../shared/icons';

@Component({
  selector: 'app-inbox-load-error',
  imports: [NgIcon, HlmButtonImports, TranslatePipe],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  template: `
    <section class="card flex flex-wrap items-center gap-3" role="alert">
      <ng-icon name="lucideCircleAlert" class="text-destructive" aria-hidden="true" />
      <span class="flex-1 text-sm">{{ 'inbox.loadError' | translate }}</span>
      <button hlmBtn variant="outline" size="sm" (click)="retry.emit()">
        <ng-icon name="lucideRotateCcw" />{{ 'inbox.retry' | translate }}
      </button>
    </section>
  `,
})
export class InboxLoadErrorComponent {
  readonly retry = output();
}
