import type { FilterOp } from '../generated/protocol.ts';

/** Operators of the selector language (SPEC §5.1) as the panel offers them. */
export const OPERATORS: readonly { op: FilterOp; symbol: string; title: string }[] = [
  { op: 'eq', symbol: '=', title: 'equals' },
  { op: 'ne', symbol: '!=', title: 'does not equal' },
  { op: 'contains', symbol: '*=', title: 'contains' },
  { op: 'prefix', symbol: '^=', title: 'starts with' },
  { op: 'suffix', symbol: '$=', title: 'ends with' },
  { op: 'regex', symbol: '=~', title: 'matches the regular expression (.NET)' },
];

/** "col 12" (or "2:5" for multi-line text) for a UTF-16 offset. */
export function describePosition(text: string, offset: number): string {
  const before = text.slice(0, Math.max(0, offset));
  const lines = before.split('\n');
  const column = (lines.at(-1)?.length ?? 0) + 1;
  return text.includes('\n') ? `${String(lines.length)}:${String(column)}` : `col ${String(column)}`;
}
