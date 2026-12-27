import { describe, expect, it } from 'vitest';
import { unbroken } from './format';

describe('unbroken', () => {
  it.each([
    ['+€30.00', '+\u2060€30.00'],
    ['-€9.45', '-\u2060€9.45'],
    ['−€9.45', '−\u2060€9.45'],
    ['€30.00', '€30.00'],
    ['—', '—'],
  ])('joins the sign of %s to its amount', (amount, joined) => {
    expect(unbroken(amount)).toBe(joined);
  });
});
