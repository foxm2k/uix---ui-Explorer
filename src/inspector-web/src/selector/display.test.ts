import { describe, expect, it } from 'vitest';
import { OPERATORS, describePosition, operatorChoices, parseThreshold } from './display.ts';

describe('operatorChoices (S11)', () => {
  it('offers ~= only with the fuzzy capability', () => {
    expect(operatorChoices('eq', false).map((o) => o.symbol)).toEqual(['=', '!=', '*=', '^=', '$=', '=~']);
    expect(operatorChoices('eq', true).map((o) => o.symbol)).toEqual(['=', '!=', '*=', '^=', '$=', '=~', '~=']);
    expect(OPERATORS.find((o) => o.op === 'fuzzy')?.title).toContain('0.8');
  });

  it('keeps ~= for an attribute that already uses it', () => {
    expect(operatorChoices('fuzzy', false).map((o) => o.op)).toContain('fuzzy');
  });

  it('keeps an operator of a newer daemon instead of silently changing it', () => {
    // SPEC-PHASE2 §2: clients tolerate unknown enum values in results.
    const unknown = 'soundex' as unknown as Parameters<typeof operatorChoices>[0];
    expect(operatorChoices(unknown, true).at(-1)).toMatchObject({ op: 'soundex', symbol: 'soundex' });
  });
});

describe('parseThreshold (S11)', () => {
  it.each([
    ['', undefined],
    ['  ', undefined],
    ['0.8', 0.8],
    ['0.75', 0.75],
    ['1', 1],
    ['1.0', 1],
    ['0.001', 0.001],
    [' 0.5 ', 0.5],
  ])('%j → %j', (text, expected) => {
    expect(parseThreshold(text)).toBe(expected);
  });

  it.each(['0', '0.', '0.0', '1.5', '2', '10', '00.5', '01', '-0.5', '0.1234', '.5', '1e-1', 'abc', '0,75'])('%j is invalid', (text) => {
    expect(parseThreshold(text)).toBe('invalid');
  });
});

describe('describePosition', () => {
  it('names the column, or line:column in multi-line text', () => {
    expect(describePosition('window button', 7)).toBe('col 8');
    expect(describePosition('a\nbc', 3)).toBe('2:2');
  });
});
