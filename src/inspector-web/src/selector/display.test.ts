import { describe, expect, it } from 'vitest';
import { nodeLabel } from '../inspector/requests.ts';
import { OPERATORS, RELATIONS, describePosition, diagnosticHint, operatorChoices, parseMaxDistance, parseThreshold, relationChoices, segmentLabel } from './display.ts';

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

describe('operatorChoices: exists (S18)', () => {
  it('offers the presence operator only with multitech, or when the attribute already uses it', () => {
    expect(operatorChoices('eq', true, true).map((o) => o.symbol)).toEqual(['=', '!=', '*=', '^=', '$=', '=~', '~=', 'exists']);
    expect(operatorChoices('eq', true, false).map((o) => o.op)).not.toContain('exists');
    expect(operatorChoices('exists', false, false).map((o) => o.op)).toContain('exists');
  });
});

describe('segmentLabel and nodeLabel with techs (S18)', () => {
  it('puts a foreign tech in front and finds names of foreign drivers', () => {
    expect(segmentLabel({ role: 'button', tech: 'uia', attributes: [{ key: 'name', op: 'eq', value: 'OK', included: false, caseInsensitive: false }] })).toBe('button · OK');
    expect(segmentLabel({ role: 'input', tech: 'cdp', attributes: [{ key: 'attr.data-testid', op: 'eq', value: 'email', included: false, caseInsensitive: false }] })).toBe(
      'cdp · input · email',
    );
    expect(segmentLabel({ role: 'text', tech: 'java', attributes: [{ key: 'vname', op: 'eq', value: 'Kunde', included: false, caseInsensitive: false }] })).toBe('java · text · Kunde');
    expect(nodeLabel({ role: 'push-button', name: 'OK', tech: 'java' })).toBe('java · push-button · OK');
    expect(nodeLabel({ role: 'button', name: 'OK', tech: 'uia' })).toBe('button · OK');
    expect(nodeLabel({ role: 'button' })).toBe('button');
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

describe('anchor helpers (S12b)', () => {
  it('offers the five relations in generator order and keeps one of a newer daemon', () => {
    expect(RELATIONS.map((r) => r.symbol)).toEqual([':right-of', ':left-of', ':below', ':above', ':near']);
    expect(relationChoices('near')).toBe(RELATIONS);
    const newer = relationChoices('inside' as never);
    expect(newer).toHaveLength(6);
    expect(newer.at(-1)?.title).toContain('newer daemon');
  });

  it('accepts only whole pixel distances ≥ 1 for maxDistance; empty = none', () => {
    expect(parseMaxDistance('')).toBeUndefined();
    expect(parseMaxDistance(' 40 ')).toBe(40);
    expect(parseMaxDistance('1')).toBe(1);
    for (const bad of ['0', '-3', '2.5', '1e3', 'abc', '99999999999999999999']) {
      expect(parseMaxDistance(bad)).toBe('invalid');
    }
  });

  it('labels a segment by name, else labeledby, else aid', () => {
    const attr = (key: string, value: string) => ({ key, op: 'eq' as const, value, included: false, caseInsensitive: false });
    expect(segmentLabel({ role: 'edit', attributes: [] })).toBe('edit');
    expect(segmentLabel({ role: 'edit', attributes: [attr('aid', 'UserName'), attr('labeledby', 'Benutzername:')] })).toBe('edit · Benutzername:');
    expect(segmentLabel({ role: 'button', attributes: [attr('aid', 'Ok'), attr('name', 'OK')] })).toBe('button · OK');
    expect(segmentLabel({ role: 'edit', attributes: [attr('name', ''), attr('aid', 'X')] })).toBe('edit · X');
  });

  it('explains the anchor warnings; other codes need no hint', () => {
    expect(diagnosticHint('AnchorNotFound')).toContain('anchor selector');
    expect(diagnosticHint('AmbiguousAnchor')).toContain('unique');
    expect(diagnosticHint('MissingBounds')).toContain('rectangle');
    expect(diagnosticHint('UnknownKey')).toBeUndefined();
  });
});
