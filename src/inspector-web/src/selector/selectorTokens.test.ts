import { describe, expect, it } from 'vitest';
import { tokenizeSelector, type SelectorTokenType } from './selectorTokens.ts';

function pieces(text: string): [SelectorTokenType, string][] {
  return tokenizeSelector(text).map((t) => [t.type, text.slice(t.from, t.to)]);
}

describe('tokenizeSelector', () => {
  it('colours roles, combinators, keys, operators, strings and the case flag', () => {
    expect(pieces('window[process="a.exe"] >> button[aid="Save", name^="Sa" i]')).toEqual([
      ['role', 'window'],
      ['bracket', '['],
      ['key', 'process'],
      ['operator', '='],
      ['string', '"a.exe"'],
      ['bracket', ']'],
      ['combinator', '>>'],
      ['role', 'button'],
      ['bracket', '['],
      ['key', 'aid'],
      ['operator', '='],
      ['string', '"Save"'],
      ['comma', ','],
      ['key', 'name'],
      ['operator', '^='],
      ['string', '"Sa"'],
      ['flag', 'i'],
      ['bracket', ']'],
    ]);
  });

  it.each(['=', '!=', '=~', '*=', '^=', '$=', '~='])('knows the operator %s', (op) => {
    expect(pieces(`x[k${op}"v"]`)[3]).toEqual(['operator', op]);
  });

  it('colours the fuzzy operator with its threshold and the case flag (S11)', () => {
    expect(pieces('b[name~="Speichern" 0.75 i, aid~="x"0.7i]')).toEqual([
      ['role', 'b'],
      ['bracket', '['],
      ['key', 'name'],
      ['operator', '~='],
      ['string', '"Speichern"'],
      ['number', '0.75'],
      ['flag', 'i'],
      ['comma', ','],
      ['key', 'aid'],
      ['operator', '~='],
      ['string', '"x"'],
      ['number', '0.7'],
      ['flag', 'i'],
      ['bracket', ']'],
    ]);
    // Half-typed thresholds and digits outside that position stay lenient.
    expect(pieces('b[name~="x" 0.')).toContainEqual(['number', '0.']);
    expect(pieces('b[name~="x" 1]')).toContainEqual(['number', '1']);
    expect(pieces('b[7')).toContainEqual(['invalid', '7']);
  });

  it('colours spatial pseudo-classes with their nested anchor selector and max distance (S12a)', () => {
    expect(pieces('edit:right-of(text[name="Vorname:"]):near(> text, 40):nth(1)')).toEqual([
      ['role', 'edit'],
      ['pseudo', ':right-of'],
      ['paren', '('],
      ['role', 'text'],
      ['bracket', '['],
      ['key', 'name'],
      ['operator', '='],
      ['string', '"Vorname:"'],
      ['bracket', ']'],
      ['paren', ')'],
      ['pseudo', ':near'],
      ['paren', '('],
      ['combinator', '>'],
      ['role', 'text'],
      ['comma', ','],
      ['number', '40'],
      ['paren', ')'],
      ['pseudo', ':nth'],
      ['paren', '('],
      ['number', '1'],
      ['paren', ')'],
    ]);
    // Lenient while typing: an open anchor still colours, an unknown pseudo-class is invalid.
    expect(pieces('edit:below(group >> te')).toContainEqual(['role', 'te']);
    expect(pieces('edit:under(x)')[1]).toEqual(['invalid', ':']);
    expect(pieces('edit:left-ofx')[1]).toEqual(['invalid', ':']);
  });

  it('recognises the tech prefix, the wildcard, the child combinator and :nth', () => {
    expect(pieces('>> uia::* > listitem:nth(12)')).toEqual([
      ['combinator', '>>'],
      ['tech', 'uia'],
      ['techSeparator', '::'],
      ['wildcard', '*'],
      ['combinator', '>'],
      ['role', 'listitem'],
      ['pseudo', ':nth'],
      ['paren', '('],
      ['number', '12'],
      ['paren', ')'],
    ]);
  });

  it('keeps regex backslashes inside the string and marks only \\" and \\\\ as escapes', () => {
    const text = String.raw`a[name=~"^R \d+ \"x\" \\"]`;
    const string = tokenizeSelector(text).filter((t) => t.type === 'string' || t.type === 'escape');
    expect(string.map((t) => [t.type, text.slice(t.from, t.to)])).toEqual([
      ['string', String.raw`"^R \d+ \"x\" \\"`],
      ['escape', String.raw`\"`],
      ['escape', String.raw`\"`],
      ['escape', String.raw`\\`],
    ]);
  });

  it('allows raw newlines in strings and dotted keys', () => {
    expect(pieces('a[attr.data-testid="x\ny"]')).toEqual([
      ['role', 'a'],
      ['bracket', '['],
      ['namespace', 'attr.'],
      ['key', 'data-testid'],
      ['operator', '='],
      ['string', '"x\ny"'],
      ['bracket', ']'],
    ]);
  });

  it('colours tech switches, namespace keys and presence filters (SPEC-PHASE3 §4)', () => {
    expect(pieces('window >> cdp::input[attr.type="checkbox", attr.disabled] > msaa::*[childid="2"]')).toEqual([
      ['role', 'window'],
      ['combinator', '>>'],
      ['tech', 'cdp'],
      ['techSeparator', '::'],
      ['role', 'input'],
      ['bracket', '['],
      ['namespace', 'attr.'],
      ['key', 'type'],
      ['operator', '='],
      ['string', '"checkbox"'],
      ['comma', ','],
      ['namespace', 'attr.'],
      ['key', 'disabled'],
      ['bracket', ']'],
      ['combinator', '>'],
      ['tech', 'msaa'],
      ['techSeparator', '::'],
      ['wildcard', '*'],
      ['bracket', '['],
      ['key', 'childid'],
      ['operator', '='],
      ['string', '"2"'],
      ['bracket', ']'],
    ]);
    // A presence filter alone, and a tech prefix inside a spatial anchor.
    expect(pieces('>> cdp::input[aid]:right-of(cdp::label[attr.for="email"])').map(([t]) => t)).toEqual([
      'combinator', 'tech', 'techSeparator', 'role', 'bracket', 'key', 'bracket', 'pseudo', 'paren',
      'tech', 'techSeparator', 'role', 'bracket', 'namespace', 'key', 'operator', 'string', 'bracket', 'paren',
    ]);
  });

  it('is lenient with half-typed input (unterminated string, open bracket, stray characters)', () => {
    expect(pieces('button[aid="Sa')).toEqual([
      ['role', 'button'],
      ['bracket', '['],
      ['key', 'aid'],
      ['operator', '='],
      ['string', '"Sa'],
    ]);
    expect(pieces('a ? b')).toEqual([
      ['role', 'a'],
      ['invalid', '?'],
      ['role', 'b'],
    ]);
    expect(pieces('a[="x" y]').map(([t]) => t)).toEqual(['role', 'bracket', 'operator', 'string', 'invalid', 'bracket']);
  });

  it('produces sorted, non-empty ranges for any input', () => {
    for (const text of ['', '   ', '[[[', '"', ':nth(', 'a::', '>>>', 'x[a="\\', 'ä€']) {
      const tokens = tokenizeSelector(text);
      for (const t of tokens) {
        expect(t.to).toBeGreaterThan(t.from);
        expect(t.to).toBeLessThanOrEqual(text.length);
      }
      const starts = tokens.map((t) => t.from);
      expect([...starts].sort((a, b) => a - b)).toEqual(starts);
    }
  });
});
