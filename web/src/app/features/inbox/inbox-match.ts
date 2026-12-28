import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import { TranslatePipe } from '@ngx-translate/core';
import { DayPipe, MoneyPipe, MonthPipe } from '../../core/format';
import { InboxConfirmRequest, InboxItem, InboxMatch } from '../../core/models';
import { APP_ICONS } from '../../shared/icons';

const ICONS: Record<InboxMatch['kind'], string> = {
  Recurring: 'lucideRepeat',
  AlreadyRecorded: 'lucideLink',
  Person: 'lucideUserRound',
};

/** How to confirm an item as `match`; null when it is linked to a transaction instead of booked. */
export function requestFor(match: InboxMatch): InboxConfirmRequest | null {
  switch (match.kind) {
    case 'Recurring':
      return { expectedId: match.id };
    case 'Person':
      return { type: 'Transfer', counterAccountId: match.id };
    case 'AlreadyRecorded':
      return null;
  }
}

/** One thing a movement can be, with the figures the backend worked out. */
@Component({
  selector: 'app-inbox-match-details',
  imports: [NgIcon, TranslatePipe, DayPipe, MoneyPipe, MonthPipe],
  providers: [APP_ICONS],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    @let m = match();
    <p class="flex items-start gap-1.5 text-sm font-medium">
      <ng-icon [name]="icon()" class="text-primary mt-0.5 shrink-0" aria-hidden="true" />
      <span class="min-w-0 break-words" data-testid="match-title">
        @if (m.kind === 'Person') {
          {{
            (incoming() ? 'inbox.match.personIn' : 'inbox.match.personOut')
              | translate: { name: m.name }
          }}
        } @else {
          @if (m.kind === 'AlreadyRecorded') {
            {{ 'inbox.match.recorded' | translate }}:
          }
          @if (m.showsMonth) {
            {{ 'inbox.match.month' | translate: { name: m.name, month: (m.dueOn | month) } }}
          } @else {
            {{ 'inbox.match.day' | translate: { name: m.name, date: (m.dueOn | day) } }}
          }
        }
      </span>
    </p>
    @if (m.kind === 'Person') {
      <dl class="mt-1 flex flex-wrap gap-x-4 gap-y-0.5 pl-5 text-xs">
        @for (line of balances(); track line.label) {
          <div class="flex gap-1">
            <dt class="text-muted-foreground">{{ line.label | translate }}:</dt>
            <dd class="num">
              {{
                (line.value > 0
                  ? 'inbox.match.owesYou'
                  : line.value < 0
                    ? 'inbox.match.youOwe'
                    : 'inbox.match.settled'
                ) | translate: { amount: (abs(line.value) | money: currency()) }
              }}
            </dd>
          </div>
        }
      </dl>
    } @else {
      <p class="text-muted-foreground mt-1 pl-5 text-xs">
        @if (m.difference === 0) {
          {{ 'inbox.match.same' | translate }}
        } @else {
          <span class="num">{{
            'inbox.match.expected'
              | translate: { amount: (m.expectedAmount | money: m.expectedCurrency ?? 'EUR') }
          }}</span>
          @if (m.difference !== null) {
            ·
            <span class="num font-medium text-amber-700 dark:text-amber-300">{{
              'inbox.match.difference'
                | translate: { amount: (m.difference | money: currency() : true) }
            }}</span>
          }
          @if (m.tolerancePercent !== null) {
            · {{ 'inbox.match.within' | translate: { percent: m.tolerancePercent } }}
          }
        }
        @if (m.showsMonth) {
          · {{ 'inbox.match.due' | translate: { date: (m.dueOn | day) } }}
        }
      </p>
      @if (m.kind === 'AlreadyRecorded') {
        <p class="text-muted-foreground mt-0.5 pl-5 text-xs">
          {{ 'inbox.match.recordedHint' | translate }}
        </p>
      }
    }
  `,
})
export class InboxMatchDetailsComponent {
  readonly match = input.required<InboxMatch>();
  readonly incoming = input.required<boolean>();
  readonly currency = input('EUR');

  protected readonly abs = Math.abs;
  protected readonly icon = computed(() => ICONS[this.match().kind]);
  protected readonly balances = computed(() => [
    { label: 'inbox.match.now', value: this.match().balance ?? 0 },
    { label: 'inbox.match.after', value: this.match().balanceAfter ?? 0 },
  ]);
}

/** What an inbox item is taken for: the one match, or the candidates the owner chooses from. */
@Component({
  selector: 'app-inbox-match',
  imports: [InboxMatchDetailsComponent, TranslatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block' },
  template: `
    @let m = item();
    @if (m.match; as match) {
      <div class="bg-primary/5 ring-primary/15 rounded-lg p-3 ring-1" data-testid="inbox-match">
        <app-inbox-match-details
          [match]="match"
          [incoming]="m.direction === 'In'"
          [currency]="m.currency"
        />
      </div>
    } @else {
      <fieldset class="rounded-lg border p-3" data-testid="inbox-candidates">
        <legend class="float-left mb-1 w-full text-sm font-medium">
          {{ 'inbox.needsChoice' | translate }}
        </legend>
        @for (c of m.matchCandidates ?? []; track c.id) {
          <label class="clear-both flex cursor-pointer items-start gap-2.5 py-2">
            <input
              type="radio"
              class="accent-primary mt-1"
              [name]="'inbox-candidate-' + m.id"
              [value]="c.id"
              [checked]="chosenId() === c.id"
              (change)="choose.emit(c)"
            />
            <app-inbox-match-details
              [match]="c"
              [incoming]="m.direction === 'In'"
              [currency]="m.currency"
            />
          </label>
        }
      </fieldset>
    }
  `,
})
export class InboxMatchComponent {
  readonly item = input.required<InboxItem>();
  readonly chosenId = input<string | null>(null);
  readonly choose = output<InboxMatch>();
}
