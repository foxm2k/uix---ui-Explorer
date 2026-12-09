import type { FilterOp, ModelSegment, SpatialRelation } from '../generated/protocol.ts';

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
  { op: 'exists', symbol: 'exists', title: 'has the attribute, also with an empty value (presence filter [key]; no value)' },
];

/** Threshold of `~=` when none is set (SPEC-PHASE2 §4.2); shown as the placeholder of the empty field. */
export const DEFAULT_FUZZY_THRESHOLD = 0.8;

/**
 * Operators for one attribute: `~=` only when the daemon reports the `fuzzy` capability (SPEC-PHASE2 §2), `exists` (the
 * presence filter `[key]`) only with `multitech` (SPEC-PHASE3 §4.4) – or when the attribute already uses it (e.g. after
 * relinking a text). An operator this client does not know (a newer daemon) is kept as an extra entry, so the selection
 * never silently changes.
 */
export function operatorChoices(current: FilterOp, fuzzySupported: boolean, existsSupported = false): readonly OperatorChoice[] {
  const choices = OPERATORS.filter(
    (o) => (o.op !== 'fuzzy' || fuzzySupported || current === 'fuzzy') && (o.op !== 'exists' || existsSupported || current === 'exists'),
  );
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

export interface RelationChoice {
  relation: SpatialRelation;
  /** The pseudo-class as written in the selector. */
  symbol: string;
  title: string;
}

/** Spatial relations of the anchor pseudo-classes (SPEC-PHASE2 §4.3) as the panel offers them. */
export const RELATIONS: readonly RelationChoice[] = [
  { relation: 'rightOf', symbol: ':right-of', title: 'to the right of the anchor (overlapping vertically), nearest first' },
  { relation: 'leftOf', symbol: ':left-of', title: 'to the left of the anchor (overlapping vertically), nearest first' },
  { relation: 'below', symbol: ':below', title: 'below the anchor (overlapping horizontally), nearest first' },
  { relation: 'above', symbol: ':above', title: 'above the anchor (overlapping horizontally), nearest first' },
  { relation: 'near', symbol: ':near', title: `within the maximum distance of the anchor (default ${String(100)} px), nearest first` },
];

/** Distance of `:near` without `maxDistance` (SPEC-PHASE2 §4.3); placeholder of the empty field. */
export const DEFAULT_NEAR_DISTANCE = 100;

/** Relations for one anchor; a relation of a newer daemon stays as an extra entry (like `operatorChoices`). */
export function relationChoices(current: SpatialRelation): readonly RelationChoice[] {
  return RELATIONS.some((r) => r.relation === current) ? RELATIONS : [...RELATIONS, { relation: current, symbol: current, title: 'relation of a newer daemon' }];
}

/** Text of the max-distance field → model: `undefined` when empty, `'invalid'` unless a whole number ≥ 1. */
export function parseMaxDistance(text: string): number | undefined | 'invalid' {
  const trimmed = text.trim();
  if (trimmed === '') {
    return undefined;
  }
  if (!/^\d+$/.test(trimmed)) {
    return 'invalid';
  }
  const value = Number(trimmed);
  return Number.isSafeInteger(value) && value >= 1 ? value : 'invalid';
}

/**
 * `role · name` of a model segment (name, else labeledby, else aid, else a few common `attr.*` keys) for labels such as
 * "Picking anchor for …"; segments of other drivers carry their tech in front (`cdp · button · Speichern`).
 */
export function segmentLabel(segment: Pick<ModelSegment, 'role' | 'attributes'> & { tech?: string }): string {
  const value = (key: string): string | undefined => segment.attributes.find((a) => a.key === key && a.value !== '')?.value;
  const name = value('name') ?? value('labeledby') ?? value('vname') ?? value('aid') ?? value('attr.data-testid') ?? value('attr.id');
  const label = name === undefined ? segment.role : `${segment.role} · ${name}`;
  return segment.tech === undefined || segment.tech === 'uia' ? label : `${segment.tech} · ${label}`;
}

/** The host technology (SPEC-PHASE3 §3.1): nodes and segments without a badge. */
export const HOST_TECH = 'uia';

/** Technologies the Inspector knows how to describe (badge colours, picker choice); others still work as plain text. */
export const KNOWN_TECHS: readonly { tech: string; title: string }[] = [
  { tech: 'uia', title: 'UI Automation (the default driver)' },
  { tech: 'cdp', title: 'Chromium DevTools Protocol: DOM of Edge/Chrome/WebView2 pages (browser started with a remote debugging port)' },
  { tech: 'msaa', title: 'MSAA / IAccessible2: classic Win32 and IA2 applications' },
  { tech: 'java', title: 'Java Access Bridge: Swing/AWT windows' },
  { tech: 'ocr', title: 'Local text recognition (Windows.Media.Ocr): words and lines on screen, only on request' },
  { tech: 'web', title: 'Uix browser extension: DOM of Edge/Chrome pages without a debugging port (only sites the extension may access)' },
  { tech: 'sap', title: 'SAP GUI Scripting: SAP GUI for Windows screens, only on request (scripting must be enabled)' },
];

/** Tooltip for a tech badge. */
export function techTitle(tech: string): string {
  return KNOWN_TECHS.find((t) => t.tech === tech)?.title ?? `Driver '${tech}'`;
}

/** What to do about a diagnostic, for codes that need more than the daemon's message (spatial anchors, S12b). */
export function diagnosticHint(code: string): string | undefined {
  switch (code) {
    case 'AnchorNotFound':
      return 'Check the anchor selector (it is evaluated inside the previous segment), pick the anchor again, or remove it.';
    case 'AmbiguousAnchor':
      return 'Several elements match the anchor; the nearest one counts. Add an attribute to the anchor selector to make it unique.';
    case 'MissingBounds':
      return 'Elements without a rectangle (e.g. scrolled out of view or hidden) cannot be compared spatially.';
    default:
      return undefined;
  }
}
