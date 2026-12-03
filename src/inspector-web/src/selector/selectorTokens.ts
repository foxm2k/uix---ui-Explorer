/**
 * Lexical highlighting of the selector language (SPEC §5.1; v2: `~=` with an optional threshold and the spatial pseudo-classes
 * `:right-of(…)` etc. with a nested anchor selector, SPEC-PHASE2 §4.1; v3: `tech::` switches mid-selector, dotted namespace keys
 * such as `attr.data-testid` and the presence filter `[key]`, SPEC-PHASE3 §4.1) for the editor. Purely visual and deliberately lenient:
 * it never rejects input (half-typed selectors still colour sensibly), and it knows no vocabulary – roles and keys are
 * open strings (CLAUDE.md invariant 2). Syntax and semantics come from the daemon (`selector.parse`).
 */

export type SelectorTokenType =
  | 'tech' // `uia` in `uia::button`
  | 'techSeparator' // `::`
  | 'role' // `button`
  | 'wildcard' // `*` as role
  | 'combinator' // `>` or `>>`
  | 'bracket' // `[` `]`
  | 'namespace' // `attr.` of a dotted key `attr.data-testid` (namespace plus the dot, SPEC-PHASE3 §4.3)
  | 'key' // `aid`, or the rest of a dotted key after its namespace (`data-testid`); alone in `[key]` it is a presence filter
  | 'operator' // `=` `!=` `=~` `*=` `^=` `$=` `~=`
  | 'string' // `"…"` including the quotes (an unterminated string runs to the end)
  | 'escape' // `\"` or `\\` inside a string (sub-range of a string token)
  | 'flag' // ` i` after a string (or after its threshold)
  | 'comma' // between filters, or before the max distance of a spatial pseudo-class
  | 'pseudo' // `:nth`, `:right-of`, `:left-of`, `:above`, `:below`, `:near`
  | 'paren' // `(` `)` of `:nth(…)` and of the spatial pseudo-classes
  | 'number' // n of `:nth(n)`, or the threshold after a string (`[name~="x" 0.7]`)
  | 'invalid';

export interface SelectorToken {
  type: SelectorTokenType;
  /** UTF-16 offset, inclusive. */
  from: number;
  /** UTF-16 offset, exclusive. */
  to: number;
}

const OPERATORS = ['=~', '~=', '!=', '*=', '^=', '$=', '='] as const;

/** Spatial anchor pseudo-classes (S12a), longest first so `:right-of` is not read as a shorter name. */
const RELATIONS = ['right-of', 'left-of', 'above', 'below', 'near'] as const;

function isIdentStart(c: string): boolean {
  return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c === '_';
}

function isIdentPart(c: string): boolean {
  return isIdentStart(c) || (c >= '0' && c <= '9') || c === '-';
}

function isDigit(c: string): boolean {
  return c >= '0' && c <= '9';
}

function isSpace(c: string): boolean {
  return c === ' ' || c === '\t' || c === '\r' || c === '\n';
}

/** Tokens in text order; escapes are reported as extra tokens inside their string token. Whitespace is not a token. */
export function tokenizeSelector(text: string): SelectorToken[] {
  const tokens: SelectorToken[] = [];
  const push = (type: SelectorTokenType, from: number, to: number): void => {
    tokens.push({ type, from, to });
  };
  const n = text.length;
  let i = 0;
  let inFilters = false;
  let expectKey = false;
  let afterString = false;
  let inNth = false;
  /** Open spatial pseudo-classes: their anchor selector is tokenized like a selector; `,` max distance `)` close it. */
  let anchorDepth = 0;

  const readIdent = (start: number, dotted: boolean): number => {
    let j = start + 1;
    while (j < n) {
      const c = text.charAt(j);
      if (isIdentPart(c)) {
        j++;
      } else if (dotted && c === '.' && j + 1 < n && isIdentStart(text.charAt(j + 1))) {
        j += 2;
      } else {
        break;
      }
    }
    return j;
  };

  const readString = (start: number): number => {
    let j = start + 1;
    while (j < n) {
      const c = text.charAt(j);
      if (c === '\\' && j + 1 < n && (text.charAt(j + 1) === '"' || text.charAt(j + 1) === '\\')) {
        push('escape', j, j + 2);
        j += 2;
      } else if (c === '"') {
        return j + 1;
      } else {
        j++;
      }
    }
    return n;
  };

  while (i < n) {
    const c = text.charAt(i);
    if (isSpace(c)) {
      i++;
      continue;
    }

    if (c === '"') {
      // Escapes are pushed while reading; the string token goes before them so the order stays by `from`.
      const at = tokens.length;
      const end = readString(i);
      tokens.splice(at, 0, { type: 'string', from: i, to: end });
      i = end;
      afterString = true;
      continue;
    }

    if (inNth) {
      if (isDigit(c)) {
        let j = i + 1;
        while (j < n && isDigit(text.charAt(j))) {
          j++;
        }
        push('number', i, j);
        i = j;
      } else if (c === ')') {
        push('paren', i, i + 1);
        inNth = false;
        i++;
      } else {
        push('invalid', i, i + 1);
        i++;
      }
      continue;
    }

    if (inFilters) {
      if (c === ']') {
        push('bracket', i, i + 1);
        inFilters = false;
        afterString = false;
        i++;
        continue;
      }
      if (c === ',') {
        push('comma', i, i + 1);
        expectKey = true;
        afterString = false;
        i++;
        continue;
      }
      if (afterString && isDigit(c)) {
        // Threshold after a string: digits with an optional fraction. Lenient: the daemon checks `~=` and the range.
        let j = i + 1;
        while (j < n && isDigit(text.charAt(j))) {
          j++;
        }
        if (text.charAt(j) === '.') {
          j++;
          while (j < n && isDigit(text.charAt(j))) {
            j++;
          }
        }
        push('number', i, j);
        i = j; // `afterString` stays set: ` i` may follow the threshold
        continue;
      }
      const op = OPERATORS.find((o) => text.startsWith(o, i));
      if (op) {
        push('operator', i, i + op.length);
        expectKey = false;
        afterString = false;
        i += op.length;
        continue;
      }
      if (isIdentStart(c)) {
        const end = readIdent(i, true);
        if (afterString && end - i === 1 && (c === 'i' || c === 'I')) {
          push('flag', i, end);
        } else if (expectKey) {
          const dot = text.indexOf('.', i);
          if (dot > i && dot < end) {
            push('namespace', i, dot + 1);
            push('key', dot + 1, end);
          } else {
            push('key', i, end);
          }
          expectKey = false;
        } else {
          push('invalid', i, end);
        }
        afterString = false;
        i = end;
        continue;
      }
      push('invalid', i, i + 1);
      afterString = false;
      i++;
      continue;
    }

    afterString = false;
    if (anchorDepth > 0) {
      if (c === ',') {
        push('comma', i, i + 1);
        i++;
        continue;
      }
      if (isDigit(c)) {
        let j = i + 1;
        while (j < n && isDigit(text.charAt(j))) {
          j++;
        }
        push('number', i, j);
        i = j;
        continue;
      }
      if (c === ')') {
        push('paren', i, i + 1);
        anchorDepth--;
        i++;
        continue;
      }
    }
    if (c === ':') {
      const relation = RELATIONS.find((r) => text.startsWith(r, i + 1) && !isIdentPart(text.charAt(i + 1 + r.length)));
      if (relation) {
        push('pseudo', i, i + 1 + relation.length);
        i += 1 + relation.length;
        if (text.charAt(i) === '(') {
          push('paren', i, i + 1);
          anchorDepth++;
          i++;
        }
        continue;
      }
    }
    if (c === '>') {
      const len = text.charAt(i + 1) === '>' ? 2 : 1;
      push('combinator', i, i + len);
      i += len;
      continue;
    }
    if (c === '[') {
      push('bracket', i, i + 1);
      inFilters = true;
      expectKey = true;
      i++;
      continue;
    }
    if (c === '*') {
      push('wildcard', i, i + 1);
      i++;
      continue;
    }
    if (c === ':' && text.startsWith('nth', i + 1)) {
      push('pseudo', i, i + 4);
      i += 4;
      if (text.charAt(i) === '(') {
        push('paren', i, i + 1);
        inNth = true;
        i++;
      }
      continue;
    }
    if (isIdentStart(c)) {
      const end = readIdent(i, false);
      if (text.startsWith('::', end)) {
        push('tech', i, end);
        push('techSeparator', end, end + 2);
        i = end + 2;
      } else {
        push('role', i, end);
        i = end;
      }
      continue;
    }
    push('invalid', i, i + 1);
    i++;
  }
  return tokens;
}
