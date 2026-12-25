import { BankConnection } from '../../core/models';

const EXPIRY_WARNING_DAYS = 14;
const DAY_MS = 86_400_000;

/** The bank consent ends within the days the app warns ahead, or has already ended. */
export function consentExpiresSoon(c: BankConnection): boolean {
  if (!c.consentExpiresOn) return false;
  const today = new Date();
  const startOfToday = Date.UTC(today.getFullYear(), today.getMonth(), today.getDate());
  return Date.parse(c.consentExpiresOn) - startOfToday <= EXPIRY_WARNING_DAYS * DAY_MS;
}
