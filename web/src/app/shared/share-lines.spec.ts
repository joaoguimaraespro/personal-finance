import {
  equalShares,
  lastingPeople,
  ownerPart,
  personForName,
  shareError,
  shareablePeople,
  toShareRequests,
} from './share-lines';

describe('share lines', () => {
  it('splits equally between the owner and the people, the owner keeping the rounding', () => {
    const shares = equalShares(17.99, ['ana', 'rui']);
    expect(shares).toEqual([
      { personId: 'ana', amount: 5.99 },
      { personId: 'rui', amount: 5.99 },
    ]);
    expect(ownerPart(17.99, shares)).toBe(6.01);
  });

  it('has nothing to split without people or an amount', () => {
    expect(equalShares(10, [])).toEqual([]);
    expect(equalShares(0, ['ana'])).toEqual([]);
  });

  it('rejects no shares, empty parts and parts above the amount', () => {
    expect(shareError(10, [])).toBe('none');
    expect(shareError(10, [{ personId: 'ana', amount: 0 }])).toBe('amount');
    expect(shareError(10, [{ personId: 'ana', amount: 10.01 }])).toBe('amount');
    expect(shareError(10, [{ personId: 'ana', amount: 10 }])).toBeNull();
  });

  it('keeps the people already sharing an edited expense, even if archived or not loaded yet', () => {
    const active = [{ id: 'ana', name: 'Ana' }];
    const onExpense = [
      { personId: 'ana', personName: 'Ana' },
      { personId: 'rui', personName: 'Rui' },
    ];
    expect(shareablePeople(active, onExpense)).toEqual([
      { id: 'ana', name: 'Ana' },
      { id: 'rui', name: 'Rui' },
    ]);
    expect(shareablePeople([], onExpense)).toEqual([
      { id: 'ana', name: 'Ana' },
      { id: 'rui', name: 'Rui' },
    ]);
    expect(shareablePeople(active, [])).toEqual(active);
  });
});

describe('sharing with a typed name', () => {
  const people = [
    { id: 'ana', name: 'Ana' },
    { id: 'ze', name: 'Zé Exemplo' },
  ];

  it('selects the existing person when the name matches, whatever the case, accents or spaces', () => {
    expect(personForName(people, '  ze exemplo ')).toEqual(people[1]);
    expect(personForName(people, 'ANA')).toEqual(people[0]);
  });

  it('makes a new person out of a name nobody has', () => {
    const person = personForName(people, ' Pessoa Exemplo ');
    expect(person?.name).toBe('Pessoa Exemplo');
    expect(people.map((p) => p.id)).not.toContain(person?.id);
  });

  it('gives the same new person for the same name typed twice', () => {
    const first = personForName(people, 'Pessoa Exemplo');
    expect(personForName(people, 'pessoa exemplo')?.id).toBe(first?.id);
  });

  it('has nobody for a blank name', () => {
    expect(personForName(people, '   ')).toBeNull();
  });

  it('sends the name of a new person and the id of an existing one', () => {
    const typed = personForName(people, 'Pessoa Exemplo');
    if (!typed) throw new Error('No person');
    const lines = equalShares(30, ['ana', typed.id]);
    expect(toShareRequests(lines, [typed])).toEqual([
      { personId: 'ana', amount: 10 },
      { newPersonName: 'Pessoa Exemplo', amount: 10 },
    ]);
  });

  it('keeps one-off people out of what repeats', () => {
    const kept = { id: 'ana', name: 'Ana', isTemporary: false };
    const oneOff = { id: 'x', name: 'Pessoa Exemplo', isTemporary: true };
    expect(lastingPeople([kept, oneOff])).toEqual([kept]);
  });
});
