import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  linkedSignal,
} from '@angular/core';
import { NgIcon, provideIcons } from '@ng-icons/core';
import {
  lucideArrowUpRight,
  lucideBookOpen,
  lucideCheck,
  lucideChevronDown,
  lucideCopy,
  lucideShieldCheck,
} from '@ng-icons/lucide';
import { TranslatePipe, TranslateService } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { BankConnection } from '../../core/models';
import { Toasts } from '../../core/toast';
import { consentExpiresSoon } from './bank-consent';

const CALLBACK_PATH = '/connections/bank-callback';

interface GuideStep {
  key: string;
  /** Null for a step the app cannot see: the optional statement file. */
  done: boolean | null;
  link?: string;
}

/**
 * How to set up bank sync from nothing, with a tick on each step this installation already shows as done. All copy
 * lives in the i18n files (banks.guide.*) and mirrors docs/bank-integrations.md.
 */
@Component({
  selector: 'app-bank-guide',
  imports: [NgIcon, TranslatePipe, HlmButtonImports],
  providers: [
    provideIcons({
      lucideArrowUpRight,
      lucideBookOpen,
      lucideCheck,
      lucideChevronDown,
      lucideCopy,
      lucideShieldCheck,
    }),
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <details
      class="card group"
      [open]="expanded()"
      (toggle)="expanded.set($any($event.target).open)"
    >
      <summary class="flex cursor-pointer flex-wrap items-center gap-2 text-sm font-medium">
        <ng-icon name="lucideBookOpen" class="text-primary" aria-hidden="true" />
        {{ 'banks.guide.title' | translate }}
        <span class="num ml-auto text-xs font-normal text-muted-foreground">{{
          'banks.guide.progress' | translate: progress()
        }}</span>
        <ng-icon
          name="lucideChevronDown"
          class="text-muted-foreground group-open:rotate-180 motion-safe:transition-transform"
          aria-hidden="true"
        />
      </summary>

      <p class="mt-3 text-sm text-muted-foreground">{{ 'banks.guide.intro' | translate }}</p>

      <ol class="mt-4 space-y-4" [attr.aria-label]="'banks.guide.stepsLabel' | translate">
        @for (s of steps(); track s.key; let n = $index) {
          <li class="flex gap-3" [attr.data-step]="s.key" [attr.data-done]="s.done">
            @if (s.done) {
              <span
                class="flex size-6 shrink-0 items-center justify-center rounded-full bg-primary text-primary-foreground"
              >
                <ng-icon name="lucideCheck" class="text-sm" aria-hidden="true" />
                <span class="sr-only">{{ 'banks.guide.done' | translate }}</span>
              </span>
            } @else {
              <span
                class="flex size-6 shrink-0 items-center justify-center rounded-full bg-primary/10 text-xs font-semibold text-primary"
                aria-hidden="true"
                >{{ n + 1 }}</span
              >
            }
            <div class="min-w-0 flex-1 text-sm">
              <p class="font-medium">
                {{ 'banks.guide.steps.' + s.key + '.title' | translate }}
                @if (s.done === null) {
                  <span class="text-xs font-normal text-muted-foreground"
                    >· {{ 'banks.guide.optional' | translate }}</span
                  >
                }
              </p>
              <p class="mt-0.5 text-muted-foreground">
                {{ 'banks.guide.steps.' + s.key + '.body' | translate }}
              </p>
              @if (s.key === 'application') {
                <div class="mt-2 rounded-xl bg-muted p-3">
                  <p class="text-xs text-muted-foreground">
                    {{ 'banks.guide.redirectUrl' | translate }}
                  </p>
                  <div class="mt-1 flex flex-wrap items-center gap-2">
                    <code class="min-w-0 font-mono text-xs break-all" data-redirect-url>{{
                      redirectUrl
                    }}</code>
                    <button
                      type="button"
                      hlmBtn
                      variant="outline"
                      size="sm"
                      data-copy-redirect
                      (click)="copyRedirectUrl()"
                    >
                      <ng-icon name="lucideCopy" aria-hidden="true" />{{
                        'banks.guide.copy' | translate
                      }}
                    </button>
                  </div>
                </div>
              }
              @if (s.link) {
                <a
                  class="mt-1 inline-flex items-center gap-1 text-xs font-medium text-primary underline underline-offset-2"
                  [href]="s.link"
                  target="_blank"
                  rel="noopener noreferrer"
                  >{{ 'banks.guide.links.' + s.key | translate
                  }}<ng-icon name="lucideArrowUpRight" aria-hidden="true"
                /></a>
              }
            </div>
          </li>
        }
      </ol>

      <p class="mt-5 flex gap-2 rounded-xl bg-muted p-3 text-xs text-muted-foreground">
        <ng-icon
          name="lucideShieldCheck"
          class="mt-px shrink-0 text-base text-primary"
          aria-hidden="true"
        />
        {{ 'banks.guide.security' | translate }}
      </p>
    </details>
  `,
})
export class BankGuideComponent {
  /** The owner's provider keys are saved. */
  readonly configured = input.required<boolean>();
  readonly connections = input.required<BankConnection[]>();

  private readonly toasts = inject(Toasts);
  private readonly i18n = inject(TranslateService);
  protected readonly redirectUrl = inject(DOCUMENT).location.origin + CALLBACK_PATH;

  private readonly linked = computed(() =>
    this.connections().filter((c) => c.status !== 'Pending'),
  );
  private readonly hasLinkedBank = computed(() => this.linked().length > 0);

  /** Open until a bank is linked; after that the owner decides. */
  protected readonly expanded = linkedSignal(() => !this.hasLinkedBank());

  protected readonly steps = computed<GuideStep[]>(() => {
    const keys = this.configured();
    const linked = this.linked();
    const accounts = linked.flatMap((c) => c.accounts);
    return [
      { key: 'account', done: keys, link: 'https://enablebanking.com' },
      { key: 'application', done: keys },
      { key: 'privateKey', done: keys },
      {
        key: 'activate',
        done: linked.some((c) => c.provider === 'EnableBanking'),
        link: 'https://enablebanking.com/docs/faq',
      },
      { key: 'keys', done: keys },
      { key: 'link', done: this.hasLinkedBank() },
      { key: 'map', done: accounts.length > 0 && accounts.every((a) => !!a.appAccountId) },
      {
        key: 'renew',
        done:
          this.hasLinkedBank() &&
          linked.every((c) => c.status !== 'NeedsAttention' && !consentExpiresSoon(c)),
      },
      { key: 'statement', done: null },
    ];
  });

  protected readonly progress = computed(() => {
    const tracked = this.steps().filter((s) => s.done !== null);
    return { done: tracked.filter((s) => s.done).length, total: tracked.length };
  });

  protected async copyRedirectUrl(): Promise<void> {
    try {
      await navigator.clipboard.writeText(this.redirectUrl);
      this.toasts.show(this.i18n.instant('ai.copied'), 'info');
    } catch {
      this.toasts.show(this.i18n.instant('ai.copyFailed'), 'error');
    }
  }
}
