import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  HostListener,
  computed,
  inject,
  signal,
} from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { toSignal } from '@angular/core/rxjs-interop';
import { catchError, filter, map, of } from 'rxjs';
import { HttpClient, HttpContext } from '@angular/common/http';
import { BACKGROUND } from '../core/activity';
import { SETTINGS_ROUTES } from '../shared/settings-tabs';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe } from '@ngx-translate/core';
import { HlmButtonImports } from '@spartan-ng/helm/button';
import { HlmKbdImports } from '@spartan-ng/helm/kbd';
import { HlmToggleGroupImports } from '@spartan-ng/helm/toggle-group';
import { HlmTooltipImports } from '@spartan-ng/helm/tooltip';
import { Activity } from '../core/activity';
import { SessionMonitor } from '../core/session';
import { CategoryNames } from '../shared/category-label';
import { AuthService } from '../core/auth';
import { QuickAdd } from '../core/data-events';
import { Prefs } from '../core/prefs';
import { QuickAddComponent } from '../features/transactions/quick-add';
import { CardPaymentDialogComponent } from '../features/broker-movements/card-payment-dialog';
import { Notifications } from '../core/notifications';
import { NotificationBellComponent } from './notification-bell';
import { APP_ICONS, PAGE_ICONS } from '../shared/icons';
import { LogoComponent } from '../shared/logo';

interface NavItem {
  path: string;
  label: string;
  icon: string;
  /** Other routes that highlight this entry. */
  also?: string[];
  /** Items waiting behind this entry (shown as a count when above zero). */
  badge?: number;
}

@Component({
  selector: 'app-shell',
  imports: [
    LogoComponent,
    RouterOutlet,
    RouterLink,
    RouterLinkActive,
    TranslatePipe,
    QuickAddComponent,
    CardPaymentDialogComponent,
    NotificationBellComponent,
    NgIcon,
    HlmButtonImports,
    HlmKbdImports,
    HlmToggleGroupImports,
    HlmTooltipImports,
  ],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="loading-bar" [class.active]="activity.busy()" aria-hidden="true"></div>
    <div class="flex min-h-dvh">
      <aside
        class="bg-sidebar text-sidebar-foreground fixed inset-y-0 left-0 z-30 flex w-64 -translate-x-full flex-col border-r border-sidebar-border transition-transform lg:sticky lg:top-0 lg:h-dvh lg:translate-x-0"
        [class.translate-x-0]="menuOpen()"
      >
        <div class="flex h-16 items-center gap-2.5 px-5">
          <app-logo [size]="36" />
          <div class="leading-tight">
            <div class="text-sm font-semibold">Personal Finance</div>
            <div class="text-muted-foreground text-[11px]">self-hosted</div>
          </div>
        </div>
        <nav class="flex-1 space-y-5 overflow-y-auto px-3 py-3">
          @for (section of nav(); track section.title) {
            <div>
              <p
                class="text-muted-foreground px-3 pb-1.5 text-[11px] font-semibold tracking-wider uppercase"
              >
                {{ section.title | translate }}
              </p>
              <div class="space-y-1">
                @for (item of section.items; track item.path) {
                  <a
                    [routerLink]="item.path"
                    [class.nav-active]="isActive(item)"
                    [attr.aria-current]="isActive(item) ? 'page' : null"
                    class="nav-link text-sidebar-foreground/80 hover:bg-sidebar-accent hover:text-sidebar-accent-foreground flex items-center gap-3 rounded-lg px-3 py-1.5 text-sm transition-colors duration-150"
                    (click)="menuOpen.set(false)"
                  >
                    <ng-icon [name]="item.icon" class="text-base opacity-80" aria-hidden="true" />{{
                      item.label | translate
                    }}
                    @if (item.badge) {
                      <span
                        class="bg-primary text-primary-foreground num ml-auto min-w-5 rounded-full px-1.5 text-center text-[11px] leading-5 font-semibold"
                        [attr.aria-label]="'inbox.waiting' | translate: { count: item.badge }"
                        >{{ item.badge }}</span
                      >
                    }
                  </a>
                }
              </div>
            </div>
          }
        </nav>
      </aside>

      @if (menuOpen()) {
        <div class="fixed inset-0 z-20 bg-black/40 lg:hidden" (click)="menuOpen.set(false)"></div>
      }

      <div class="flex min-w-0 flex-1 flex-col">
        <header
          class="bg-background/80 sticky top-0 z-10 flex h-14 items-center gap-1.5 border-b px-3 backdrop-blur sm:h-16 sm:gap-2 sm:px-4 lg:px-8"
        >
          <button
            hlmBtn
            variant="ghost"
            size="icon"
            class="hidden md:inline-flex lg:hidden"
            (click)="menuOpen.set(true)"
            aria-label="Menu"
            hlmTooltip="Menu"
          >
            <ng-icon name="lucideMenu" />
          </button>
          <app-logo [size]="28" class="md:hidden" />
          <div class="flex-1"></div>
          <!-- Phones add from the bottom bar; the header keeps only icon actions there. -->
          <button
            hlmBtn
            class="hidden md:inline-flex"
            (click)="quick.add()"
            [attr.aria-label]="'tx.add' | translate"
          >
            <ng-icon name="lucidePlus" /><span class="hidden sm:inline">{{
              'tx.add' | translate
            }}</span>
            <kbd hlmKbd class="ml-1 hidden bg-black/15 text-inherit lg:inline-flex">N</kbd>
          </button>
          <app-notification-bell />
          <hlm-toggle-group
            class="hidden sm:flex"
            type="single"
            variant="outline"
            size="sm"
            [value]="prefs.lang()"
            (valueChange)="$event && prefs.lang.set($any($event))"
            aria-label="Language"
          >
            <button hlmToggleGroupItem value="en">EN</button>
            <button hlmToggleGroupItem value="pt-PT">PT</button>
          </hlm-toggle-group>
          <hlm-toggle-group
            class="hidden sm:flex"
            type="single"
            variant="outline"
            size="sm"
            [value]="prefs.displayCurrency()"
            (valueChange)="$event && prefs.displayCurrency.set($any($event))"
            [attr.aria-label]="'settings.currency' | translate"
          >
            <button hlmToggleGroupItem value="EUR" [attr.aria-label]="'EUR'">€</button>
            <button hlmToggleGroupItem value="USD" [attr.aria-label]="'USD'">$</button>
          </hlm-toggle-group>
          <button
            hlmBtn
            variant="ghost"
            size="icon"
            (click)="toggleTheme()"
            [attr.aria-label]="
              ('settings.theme' | translate) +
              ': ' +
              ('settings.themes.' + prefs.theme() | translate)
            "
            [hlmTooltip]="
              ('settings.theme' | translate) +
              ': ' +
              ('settings.themes.' + prefs.theme() | translate)
            "
          >
            <ng-icon
              [name]="
                prefs.theme() === 'dark'
                  ? 'lucideMoon'
                  : prefs.theme() === 'light'
                    ? 'lucideSun'
                    : 'lucideMonitor'
              "
            />
          </button>
          <button
            hlmBtn
            variant="ghost"
            size="icon"
            (click)="logout()"
            [attr.aria-label]="'auth.logout' | translate"
            [hlmTooltip]="'auth.logout' | translate"
          >
            <ng-icon name="lucideLogOut" />
          </button>
        </header>
        <main
          class="mx-auto w-full max-w-7xl min-w-0 flex-1 px-4 pt-5 pb-24 sm:px-6 sm:pt-6 md:pb-6 lg:px-8"
        >
          <router-outlet />
        </main>
      </div>
    </div>

    <!-- Phones: the places used every day within thumb reach; everything else is under More. -->
    <nav
      class="bg-background/95 fixed inset-x-0 bottom-0 z-20 grid grid-cols-5 border-t pb-[env(safe-area-inset-bottom)] backdrop-blur md:hidden"
      [attr.aria-label]="'nav.main' | translate"
    >
      @for (tab of tabs; track tab.path; let i = $index) {
        @if (i === 2) {
          <div class="flex items-center justify-center">
            <button
              hlmBtn
              class="size-12 -translate-y-3 rounded-full shadow-lg"
              (click)="quick.add()"
              [attr.aria-label]="'tx.add' | translate"
            >
              <ng-icon name="lucidePlus" class="text-xl" />
            </button>
          </div>
        }
        <a
          [routerLink]="tab.path"
          routerLinkActive="!text-primary"
          class="text-muted-foreground flex flex-col items-center justify-center gap-0.5 py-2 text-[11px] font-medium"
          (click)="menuOpen.set(false)"
        >
          <ng-icon [name]="tab.icon" class="text-xl" aria-hidden="true" />{{
            tab.label | translate
          }}
        </a>
      }
      <button
        type="button"
        class="text-muted-foreground flex flex-col items-center justify-center gap-0.5 py-2 text-[11px] font-medium"
        [class.!text-primary]="menuOpen()"
        [attr.aria-expanded]="menuOpen()"
        (click)="menuOpen.set(!menuOpen())"
      >
        <ng-icon name="lucideMenu" class="text-xl" aria-hidden="true" />{{ 'nav.more' | translate }}
      </button>
    </nav>
    <app-quick-add />
    <app-card-payment-dialog />
    @if (session.secondsLeft(); as left) {
      <div
        class="fixed inset-x-4 bottom-4 z-50 mx-auto max-w-sm space-y-3 rounded-xl border bg-popover p-4 text-sm shadow-lg"
        role="alert"
      >
        <p>
          {{ 'session.warning' | translate: { time: countdown(left) } }}
        </p>
        <div class="flex justify-end gap-2">
          <button hlmBtn variant="ghost" size="sm" (click)="logout()">
            {{ 'session.signOut' | translate }}
          </button>
          <button hlmBtn size="sm" (click)="session.extend()">
            {{ 'session.stay' | translate }}
          </button>
        </div>
      </div>
    }
  `,
})
export class ShellComponent {
  protected readonly quick = inject(QuickAdd);
  protected readonly activity = inject(Activity);
  protected readonly session = inject(SessionMonitor);
  private readonly notifications = inject(Notifications);

  constructor() {
    // The shell only exists for a full MFA session: watch it while the shell is on screen.
    this.session.start();
    inject(CategoryNames).start();
    this.notifications.start();
    inject(DestroyRef).onDestroy(() => {
      this.session.stop();
      this.notifications.stop();
    });
  }
  protected readonly prefs = inject(Prefs);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly url = toSignal(
    this.router.events.pipe(
      filter((e): e is NavigationEnd => e instanceof NavigationEnd),
      map((e) => e.urlAfterRedirects),
    ),
    { initialValue: this.router.url },
  );

  protected isActive(item: NavItem): boolean {
    const path = this.url().split(/[?#]/)[0];
    return [item.path, ...(item.also ?? [])].some((p) => path === p || path.startsWith(p + '/'));
  }
  protected readonly menuOpen = signal(false);

  /** Bottom bar on phones (the add button sits between the second and third). */
  protected readonly tabs: NavItem[] = [
    { path: '/dashboard', label: 'nav.dashboard', icon: PAGE_ICONS.dashboard },
    { path: '/transactions', label: 'nav.transactions', icon: PAGE_ICONS.transactions },
    { path: '/portfolio', label: 'nav.portfolio', icon: PAGE_ICONS.portfolio },
  ];

  /** The assistant appears only when it is configured (an Anthropic API key on the server). */
  private readonly assistantEnabled = toSignal(
    inject(HttpClient)
      .get<{ enabled: boolean }>('/api/assistant/status', {
        context: new HttpContext().set(BACKGROUND, true),
      })
      .pipe(
        map((s) => s.enabled),
        catchError(() => of(false)),
      ),
    { initialValue: false },
  );

  /**
   * Overview (read), Money (what flows), Wealth (what you have and owe: accounts, portfolio, loans, net worth),
   * Setup (rarely touched). Import, export and AI access are tabs inside Settings.
   */
  protected readonly nav = computed<{ title: string; items: NavItem[] }[]>(() => [
    {
      title: 'nav.overview',
      items: [
        { path: '/dashboard', label: 'nav.dashboard', icon: PAGE_ICONS.dashboard },
        { path: '/monthly', label: 'nav.monthly', icon: PAGE_ICONS.monthly },
        { path: '/annual', label: 'nav.annual', icon: PAGE_ICONS.annual },
        ...(this.assistantEnabled()
          ? [{ path: '/assistant', label: 'nav.assistant', icon: PAGE_ICONS.assistant }]
          : []),
      ],
    },
    {
      title: 'nav.money',
      items: [
        { path: '/transactions', label: 'nav.transactions', icon: PAGE_ICONS.transactions },
        {
          path: '/inbox',
          label: 'nav.inbox',
          icon: PAGE_ICONS.inbox,
          badge: this.notifications.inboxCount(),
        },
        { path: '/recurring', label: 'nav.recurring', icon: PAGE_ICONS.recurring },
        { path: '/budgets', label: 'nav.budgets', icon: PAGE_ICONS.budgets },
        { path: '/goals', label: 'nav.goals', icon: PAGE_ICONS.goals },
        { path: '/sharing', label: 'nav.sharing', icon: PAGE_ICONS.sharing },
      ],
    },
    {
      title: 'nav.wealth',
      items: [
        { path: '/accounts', label: 'nav.accounts', icon: PAGE_ICONS.accounts },
        { path: '/connections', label: 'nav.connections', icon: PAGE_ICONS.connections },
        { path: '/portfolio', label: 'nav.portfolio', icon: PAGE_ICONS.portfolio },
        { path: '/loans', label: 'nav.loans', icon: PAGE_ICONS.loans },
        { path: '/net-worth', label: 'nav.netWorth', icon: PAGE_ICONS.netWorth },
      ],
    },
    {
      title: 'nav.setup',
      items: [
        { path: '/categories', label: 'nav.categories', icon: PAGE_ICONS.categories },
        {
          path: '/settings',
          label: 'nav.settings',
          icon: PAGE_ICONS.settings,
          also: SETTINGS_ROUTES,
        },
      ],
    },
  ]);

  /** "N" opens quick-add from anywhere, unless the user is typing in a field. */
  @HostListener('document:keydown', ['$event'])
  onKey(event: KeyboardEvent) {
    const target = event.target as HTMLElement;
    const typing =
      ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName) || target.isContentEditable;
    if (
      !typing &&
      !event.ctrlKey &&
      !event.metaKey &&
      !event.altKey &&
      event.key.toLowerCase() === 'n'
    ) {
      event.preventDefault();
      this.quick.add();
    }
  }

  protected toggleTheme() {
    const order = ['system', 'light', 'dark'] as const;
    this.prefs.theme.set(order[(order.indexOf(this.prefs.theme()) + 1) % order.length]);
  }

  protected countdown(seconds: number): string {
    return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
  }

  protected async logout() {
    this.session.stop();
    this.notifications.stop();
    await this.auth.logout();
    await this.router.navigateByUrl('/login');
  }
}
