import type { FilterOp } from '../generated/protocol.ts';

export interface OperatorChoice {
  op: FilterOp;
  symbol: string;
  title: string;
}

/** Operators of the selector language (SPEC §5.1, `~=` from SPEC-PHASE2 §4.1) as the panel offers them. */
export const OPERATORS: readonly OperatorChoice[] = [
  { op: 'eq', symbol: '=', title: 'equals' },
  { op: 'ne', symbol: '!=', title: 'does not equal' },
  { op: 'contains', symbol: '*=', title: 'contains' },
  { op: 'prefix', symbol: '^=', title: 'starts with' },
  { op: 'suffix', symbol: '$=', title: 'ends with' },
  { op: 'regex', symbol: '=~', title: 'matches the regular expression (.NET)' },
  { op: 'fuzzy', symbol: '~=', title: 'is similar to (tolerates typos; similarity at least the threshold, default 0.8)' },
];

/** Threshold of `~=` when none is set (SPEC-PHASE2 §4.2); shown as the placeholder of the empty field. */
export const DEFAULT_FUZZY_THRESHOLD = 0.8;

/**
 * Operators for one attribute: `~=` only when the daemon reports the `fuzzy` capability (SPEC-PHASE2 §2) – or when the
 * attribute already uses it (e.g. after relinking a text). An operator this client does not know (a newer daemon) is
 * kept as an extra entry, so the selection never silently changes.
 */
export function operatorChoices(current: FilterOp, fuzzySupported: boolean): readonly OperatorChoice[] {
  const choices = OPERATORS.filter((o) => o.op !== 'fuzzy' || fuzzySupported || current === 'fuzzy');
  return choices.some((o) => o.op === current) ? choices : [...choices, { op: current, symbol: current, title: 'operator of a newer daemon' }];
}

/**
 * Text of the threshold field → value for the model: `undefined` for an empty field (= default 0.8), `'invalid'` for
 * anything else than `0 < t ≤ 1` written as `digit ['.' digit{1,3}]` (e.g. half-typed "0" or "0."), which is kept only in the field.
 */
export function parseThreshold(text: string): number | undefined | 'invalid' {
  const trimmed = text.trim();
  if (trimmed === '') {
    return undefined;
  }
  if (!/^\d(\.\d{1,3})?$/.test(trimmed)) {
    return 'invalid';
  }
  const value = Number(trimmed);
  return value > 0 && value <= 1 ? value : 'invalid';
}

/** "col 12" (or "2:5" for multi-line text) for a UTF-16 offset. */
export function describePosition(text: string, offset: number): string {
  const before = text.slice(0, Math.max(0, offset));
  const lines = before.split('\n');
  const column = (lines.at(-1)?.length ?? 0) + 1;
  return text.includes('\n') ? `${String(lines.length)}:${String(column)}` : `col ${String(column)}`;
}
