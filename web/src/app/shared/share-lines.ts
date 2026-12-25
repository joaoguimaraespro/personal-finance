import { ShareRequest, TransactionShare } from '../core/models';

export interface SharePerson {
  id: string;
  name: string;
}

export interface ShareLine {
  personId: string;
  amount: number;
}

const NEW_PERSON_PREFIX = 'new:';

function nameKey(name: string): string {
  return name
    .trim()
    .normalize('NFD')
    .replace(/\p{Mn}/gu, '')
    .toUpperCase();
}

/**
 * Who a typed name means: the one of `people` already called that (case and accents ignored), or someone new, whose id
 * only lasts until the expense is saved. Null for a blank name.
 */
export function personForName(people: SharePerson[], typed: string): SharePerson | null {
  const key = nameKey(typed);
  if (!key) return null;
  return (
    people.find((p) => nameKey(p.name) === key) ?? {
      id: NEW_PERSON_PREFIX + key,
      name: typed.trim(),
    }
  );
}

/** The shares as the API takes them: people in `added` do not exist yet, so they go by name. */
export function toShareRequests(shares: ShareLine[], added: SharePerson[]): ShareRequest[] {
  return shares.map(({ personId, amount }) => {
    const person = added.find((p) => p.id === personId);
    return person ? { newPersonName: person.name, amount } : { personId, amount };
  });
}

/** The people something that repeats can be shared with: one-off people leave once they settle. */
export function lastingPeople<T extends { isTemporary: boolean }>(people: T[]): T[] {
  return people.filter((p) => !p.isTemporary);
}

/**
 * Splits `amount` equally between the owner and `people` (in cents): each person gets the same part, rounded down,
 * and the owner keeps whatever the rounding leaves, so the parts always add up to the amount.
 */
export function equalShares(amount: number, people: string[]): ShareLine[] {
  if (!(amount > 0) || people.length === 0) return [];
  const cents = Math.round(amount * 100);
  const each = Math.floor(cents / (people.length + 1));
  return people.map((personId) => ({ personId, amount: each / 100 }));
}

/** The owner's own part once the shares are taken out (never below zero). */
export function ownerPart(amount: number, shares: ShareLine[]): number {
  const cents =
    Math.round(amount * 100) - shares.reduce((s, x) => s + Math.round(x.amount * 100), 0);
  return cents / 100;
}

/** Why a set of shares cannot be saved, or null. */
export function shareError(amount: number, shares: ShareLine[]): 'none' | 'amount' | null {
  if (shares.length === 0) return 'none';
  if (shares.some((s) => !(s.amount > 0)) || ownerPart(amount, shares) < 0) return 'amount';
  return null;
}

/**
 * Who an expense can be shared with: the active people, plus anyone already sharing the expense being edited — archived
 * since, or not loaded yet — so saving the expense never drops their part.
 */
export function shareablePeople(
  active: { id: string; name: string }[],
  onExpense: Pick<TransactionShare, 'personId' | 'personName'>[],
): { id: string; name: string }[] {
  const missing = onExpense
    .filter((s) => !active.some((p) => p.id === s.personId))
    .map((s) => ({ id: s.personId, name: s.personName }));
  return [...active.map((p) => ({ id: p.id, name: p.name })), ...missing];
}
