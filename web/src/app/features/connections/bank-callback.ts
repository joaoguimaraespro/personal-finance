import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { firstValueFrom } from 'rxjs';
import { Api } from '../../core/api';
import { problemMessage } from '../../core/toast';
import { APP_ICONS } from '../../shared/icons';

type CallbackState =
  | { status: 'working' }
  | { status: 'cancelled' }
  | { status: 'invalidState' }
  | { status: 'failed'; message: string };

/**
 * Where the bank sends the owner back after consent. The session cookie is not sent on that cross-site redirect, so
 * this page loads first and then posts the code and state from inside the owner's session.
 */
@Component({
  selector: 'app-bank-callback',
  imports: [NgIcon, TranslatePipe, RouterLink, HlmButtonImports],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="card mx-auto mt-8 max-w-md text-center" aria-live="polite">
      @switch (view().status) {
        @case ('working') {
          <ng-icon
            name="lucideLoaderCircle"
            class="text-primary text-3xl motion-safe:animate-spin"
            aria-hidden="true"
          />
          <p class="mt-3 font-medium">{{ 'banks.callback.working' | translate }}</p>
        }
        @default {
          <ng-icon name="lucideCircleAlert" class="text-destructive text-3xl" aria-hidden="true" />
          <p class="mt-3 font-medium" role="alert">
            @switch (view().status) {
              @case ('cancelled') {
                {{ 'banks.callback.cancelled' | translate }}
              }
              @case ('invalidState') {
                {{ 'banks.callback.invalidState' | translate }}
              }
              @default {
                {{ failure() }}
              }
            }
          </p>
          <a hlmBtn class="mt-4" routerLink="/connections">
            <ng-icon name="lucideChevronLeft" />{{ 'banks.callback.back' | translate }}
          </a>
        }
      }
    </section>
  `,
})
export class BankCallbackComponent implements OnInit {
  readonly code = input<string>();
  readonly stateParam = input<string>(undefined, { alias: 'state' });
  readonly error = input<string>();

  private readonly api = inject(Api);
  private readonly router = inject(Router);
  protected readonly view = signal<CallbackState>({ status: 'working' });

  protected failure(): string {
    const s = this.view();
    return s.status === 'failed' ? s.message : '';
  }

  ngOnInit() {
    void this.complete();
  }

  private async complete() {
    const code = this.code()?.trim();
    const state = this.stateParam()?.trim();
    if (this.error() || !code || !state) {
      this.view.set({ status: 'cancelled' });
      return;
    }
    try {
      const { id } = await firstValueFrom(this.api.completeBankConsent({ code, state }));
      await this.router.navigate(['/connections'], {
        queryParams: { bank: id },
        replaceUrl: true,
      });
    } catch (err) {
      this.view.set(
        err instanceof HttpErrorResponse && err.status === 400
          ? { status: 'invalidState' }
          : { status: 'failed', message: problemMessage(err) },
      );
    }
  }
}
