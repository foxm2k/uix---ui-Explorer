// Selector methods of the fake daemon (selector.parse/validate/generate/model/build). Test code only: a small, readable
// imitation of the daemon's semantics on the FakeElement tree, so the editor logic can be tested without the real engine.
// (Product code never formats selectors itself – only the daemon does, via selector.build.)
import type {
  AnchorResult,
  Diagnostic,
  FilterOp,
  ModelAnchor,
  ModelAttribute,
  ModelSegment,
  SegmentResult,
  SelectorAnchorResult,
  SelectorBuildResult,
  SelectorGenerateResult,
  SelectorModel,
  SelectorModelResult,
  SelectorParseResult,
  SelectorValidateResult,
  SpatialRelation,
} from '../generated/protocol.ts';
import { RpcError } from '../rpc/errors.ts';
import { tokenizeSelector } from '../selector/selectorTokens.ts';
import { summary, type FakeElement, type FakeRect } from './fakeDaemon.ts';

const KNOWN_KEYS = ['aid', 'name', 'labeledby', 'class', 'fw', 'process'];
/** Fixed keys of the foreign drivers the fake knows (SPEC-PHASE3 §6–§8), plus their namespace `attr.*`. */
const FOREIGN_KEYS = ['name', 'description', 'vname', 'childid', 'process'];
const HOST = 'uia';

function isKnownKey(key: string, tech: string): boolean {
  if (tech === HOST) {
    return KNOWN_KEYS.includes(key);
  }
  return FOREIGN_KEYS.includes(key) || (key.startsWith('attr.') && key.length > 'attr.'.length);
}

// `exists` (presence filter `[key]`, S14) has no operator text; the fake parser never produces it.
const OP_TEXT: Record<FilterOp, string> = { eq: '=', ne: '!=', regex: '=~', contains: '*=', prefix: '^=', suffix: '$=', fuzzy: '~=', exists: '' };
const OP_BY_TEXT = new Map(
  Object.entries(OP_TEXT)
    .filter(([, text]) => text !== '')
    .map(([op, text]) => [text, op as FilterOp]),
);

/** Spatial pseudo-classes (SPEC-PHASE2 §4.1) ↔ model relations. */
export const RELATION_TEXT: Record<SpatialRelation, string> = { rightOf: 'right-of', leftOf: 'left-of', above: 'above', below: 'below', near: 'near' };
const RELATION_BY_TEXT = new Map(Object.entries(RELATION_TEXT).map(([relation, text]) => [`:${text}`, relation as SpatialRelation]));

/** `near` without maxDistance (SPEC-PHASE2 §4.3). */
const DEFAULT_NEAR = 100;

export interface FakeSelectorTree {
  root: FakeElement;
  /** Root → element (raw-only elements skipped). */
  chain(id: string): FakeElement[];
}

interface FakeFilter {
  key: string;
  op: FilterOp;
  value: string;
  ci: boolean;
  threshold?: number;
}

interface FakeSpatial {
  relation: SpatialRelation;
  anchor: FakeSelector;
  /** The anchor selector as written (between the parentheses, without the max distance). */
  anchorText: string;
  anchorFrom: number;
  anchorTo: number;
  maxDistance: number | undefined;
}

interface FakeSegment {
  combinator: '>' | '>>' | undefined;
  /** Explicit `tech::` prefix; `undefined` = inherited (SPEC-PHASE3 §4.2). */
  tech: string | undefined;
  role: string;
  filters: FakeFilter[];
  spatial: FakeSpatial[];
  nth: number | undefined;
  text: string;
  from: number;
  to: number;
}

interface FakeSelector {
  /** Leading combinator: '>>' (top level, or default of an anchor) or '>' (anchor only: children of the context). */
  leading: '>' | '>>' | undefined;
  segments: FakeSegment[];
}

type Parsed = ({ ok: true } & FakeSelector) | { ok: false; diagnostic: Diagnostic };

function error(code: string, message: string, start: number, end: number): Diagnostic {
  return { severity: 'error', code, message, start, end };
}

function warning(code: string, message: string, start: number, end: number): Diagnostic {
  return { severity: 'warning', code, message, start, end };
}

function unescape(raw: string): string {
  return raw.replace(/\\(["\\])/g, '$1');
}

class FakeSyntaxError extends Error {
  readonly diagnostic: Diagnostic;
  constructor(diagnostic: Diagnostic) {
    super(diagnostic.message);
    this.diagnostic = diagnostic;
  }
}

/** Parses with the editor's tokenizer; anything the tokenizer marks invalid or leaves open is a syntax error. */
export function fakeParse(text: string): Parsed {
  const tokens = tokenizeSelector(text).filter((t) => t.type !== 'escape');
  if (tokens.length === 0) {
    return { ok: false, diagnostic: error('SyntaxError', 'Expected a role.', 0, 0) };
  }
  try {
    const cursor = { k: 0 };
    const selector = parseSelector(text, tokens, cursor, false);
    return { ok: true, ...selector };
  } catch (e) {
    if (e instanceof FakeSyntaxError) {
      return { ok: false, diagnostic: e.diagnostic };
    }
    throw e;
  }
}

type Token = ReturnType<typeof tokenizeSelector>[number];

function fail(message: string, token: Token | undefined, text: string): never {
  const at = token?.from ?? text.length;
  throw new FakeSyntaxError(error('SyntaxError', message, at, token?.to ?? at));
}

/** A selector, or (`inAnchor`) the relative anchor selector of a spatial pseudo-class, which ends before `,` or `)`. */
function parseSelector(text: string, tokens: Token[], cursor: { k: number }, inAnchor: boolean): FakeSelector {
  const segments: FakeSegment[] = [];
  let leading: '>' | '>>' | undefined;
  let combinator: '>' | '>>' | undefined;
  const first = tokens[cursor.k];
  if (first?.type === 'combinator') {
    leading = text.slice(first.from, first.to) as '>' | '>>';
    if (!inAnchor && leading !== '>>') {
      fail("Expected '>>' or a role.", first, text);
    }
    cursor.k++;
  }
  for (;;) {
    const techToken = tokens[cursor.k];
    if (techToken?.type === 'tech') {
      cursor.k += 2; // tech + '::'
    }
    const role = tokens[cursor.k];
    if (!role || (role.type !== 'role' && role.type !== 'wildcard')) {
      fail('Expected a role.', role, text);
    }
    const segment: FakeSegment = {
      combinator,
      tech: techToken?.type === 'tech' ? text.slice(techToken.from, techToken.to) : undefined,
      role: text.slice(role.from, role.to),
      filters: [],
      spatial: [],
      nth: undefined,
      text: '',
      from: techToken?.type === 'tech' ? techToken.from : role.from,
      to: role.to,
    };
    cursor.k++;
    if (tokens[cursor.k]?.type === 'bracket' && text.charAt(tokens[cursor.k]?.from ?? 0) === '[') {
      cursor.k++;
      for (;;) {
        // A dotted key comes as namespace + key tokens (`attr.` `data-testid`).
        const namespace = tokens[cursor.k]?.type === 'namespace' ? tokens[cursor.k] : undefined;
        if (namespace) {
          cursor.k++;
        }
        const keyText = (token: Token): string => text.slice(namespace?.from ?? token.from, token.to).toLowerCase();
        const presence = tokens[cursor.k + 1];
        if (tokens[cursor.k]?.type === 'key' && (presence?.type === 'comma' || presence?.type === 'bracket')) {
          // Presence filter `[key]` (SPEC-PHASE3 §4.4).
          segment.filters.push({ key: keyText(tokens[cursor.k] as Token), op: 'exists', value: '', ci: false });
          cursor.k++;
          if (presence.type === 'comma') {
            cursor.k++;
            continue;
          }
          segment.to = presence.to;
          cursor.k++;
          break;
        }
        const [key, op, value] = [tokens[cursor.k], tokens[cursor.k + 1], tokens[cursor.k + 2]];
        if (key?.type !== 'key' || op?.type !== 'operator' || value?.type !== 'string' || text.charAt(value.to - 1) !== '"' || value.to - value.from < 2) {
          const bad = [key, op, value].find((t) => t === undefined || t.type === 'invalid') ?? key;
          fail('Expected key, operator and string.', bad, text);
        }
        cursor.k += 3;
        const opValue = OP_BY_TEXT.get(text.slice(op.from, op.to)) ?? 'eq';
        let threshold: number | undefined;
        const number = tokens[cursor.k];
        if (number?.type === 'number') {
          threshold = Number(text.slice(number.from, number.to));
          if (opValue !== 'fuzzy') {
            fail("A threshold is only allowed after '~='.", number, text);
          }
          if (!(threshold > 0 && threshold <= 1)) {
            fail('The threshold must be greater than 0 and at most 1.', number, text);
          }
          cursor.k++;
        }
        let ci = false;
        if (tokens[cursor.k]?.type === 'flag') {
          ci = true;
          cursor.k++;
        }
        segment.filters.push({
          key: keyText(key),
          op: opValue,
          value: unescape(text.slice(value.from + 1, value.to - 1)),
          ci,
          ...(threshold === undefined ? {} : { threshold }),
        });
        const next = tokens[cursor.k];
        if (next?.type === 'comma') {
          cursor.k++;
          continue;
        }
        if (next?.type === 'bracket') {
          segment.to = next.to;
          cursor.k++;
          break;
        }
        fail("Expected ',' or ']'.", next, text);
      }
    }
    // Spatial pseudo-classes (before :nth), then :nth.
    for (;;) {
      const pseudo = tokens[cursor.k];
      if (pseudo?.type !== 'pseudo') {
        break;
      }
      const name = text.slice(pseudo.from, pseudo.to);
      const relation = RELATION_BY_TEXT.get(name);
      if (relation !== undefined) {
        if (inAnchor) {
          fail('Spatial pseudo-classes are not allowed inside an anchor.', pseudo, text);
        }
        if (segment.nth !== undefined) {
          fail('Expected a combinator or the end.', pseudo, text);
        }
        const open = tokens[cursor.k + 1];
        if (open?.type !== 'paren') {
          fail(`Expected '(' after ${name}.`, open, text);
        }
        cursor.k += 2;
        const anchorStart = tokens[cursor.k];
        const anchor = parseSelector(text, tokens, cursor, true);
        const anchorEnd = tokens[cursor.k - 1] as Token;
        let maxDistance: number | undefined;
        if (tokens[cursor.k]?.type === 'comma') {
          const number = tokens[cursor.k + 1];
          if (number?.type !== 'number' || Number(text.slice(number.from, number.to)) < 1) {
            fail('Expected a maximum distance ≥ 1.', number, text);
          }
          maxDistance = Number(text.slice(number.from, number.to));
          cursor.k += 2;
        }
        const close = tokens[cursor.k];
        if (close?.type !== 'paren' || text.charAt(close.from) !== ')') {
          fail("Expected ')'.", close, text);
        }
        cursor.k++;
        const anchorFrom = anchorStart?.from ?? close.from;
        segment.spatial.push({ relation, anchor, anchorText: text.slice(anchorFrom, anchorEnd.to), anchorFrom, anchorTo: anchorEnd.to, maxDistance });
        segment.to = close.to;
        continue;
      }
      const [open, number, close] = [tokens[cursor.k + 1], tokens[cursor.k + 2], tokens[cursor.k + 3]];
      if (open?.type !== 'paren' || number?.type !== 'number' || close?.type !== 'paren') {
        const at = number?.from ?? text.length;
        throw new FakeSyntaxError(error('SyntaxError', 'Expected :nth(<number>).', at, at));
      }
      segment.nth = Number(text.slice(number.from, number.to));
      segment.to = close.to;
      cursor.k += 4;
    }
    segment.text = text.slice(segment.from, segment.to);
    segments.push(segment);
    const next = tokens[cursor.k];
    if (next === undefined || (inAnchor && (next.type === 'comma' || (next.type === 'paren' && text.charAt(next.from) === ')')))) {
      break;
    }
    if (next.type !== 'combinator') {
      fail(inAnchor ? "Expected '>', '>>', ',' or ')'." : "Expected '>' or '>>'.", next, text);
    }
    combinator = text.slice(next.from, next.to) as '>' | '>>';
    cursor.k++;
    if (cursor.k >= tokens.length) {
      throw new FakeSyntaxError(error('SyntaxError', 'Expected a role.', text.length, text.length));
    }
  }
  return { leading, segments };
}

function semanticDiagnostics(text: string, selector: FakeSelector, inherited = HOST): Diagnostic[] {
  const result: Diagnostic[] = [];
  let tech = inherited;
  for (const segment of selector.segments) {
    tech = segment.tech ?? tech;
    for (const filter of segment.filters) {
      if (!isKnownKey(filter.key, tech)) {
        const at = text.indexOf(filter.key, segment.from);
        result.push(error('UnknownKey', `Unknown key '${filter.key}'.`, at, at + filter.key.length));
      }
    }
    for (const spatial of segment.spatial) {
      result.push(...semanticDiagnostics(text, spatial.anchor, tech));
    }
  }
  return result;
}

export function fakeSelectorParse(text: string): SelectorParseResult {
  const parsed = fakeParse(text);
  if (!parsed.ok) {
    return { ok: false, diagnostics: [parsed.diagnostic] };
  }
  const diagnostics = semanticDiagnostics(text, parsed);
  return diagnostics.length > 0 ? { ok: false, diagnostics } : { ok: true, canonical: text.trim(), diagnostics };
}

function attributeValue(element: FakeElement, key: string): string {
  if (key.startsWith('attr.')) {
    return element.attrs?.[key.slice('attr.'.length)] ?? '';
  }
  switch (key) {
    case 'aid':
      return element.aid ?? '';
    case 'name':
      return element.name ?? '';
    case 'labeledby':
      return element.labeledBy ?? '';
    default:
      return '';
  }
}

function filterMatches(element: FakeElement, filter: FakeFilter): boolean {
  let value = attributeValue(element, filter.key);
  let wanted = filter.value;
  if (filter.ci) {
    value = value.toLowerCase();
    wanted = wanted.toLowerCase();
  }
  switch (filter.op) {
    case 'eq':
      return value === wanted;
    case 'ne':
      return value !== wanted;
    case 'contains':
      return value.includes(wanted);
    case 'prefix':
      return value.startsWith(wanted);
    case 'suffix':
      return value.endsWith(wanted);
    case 'regex':
      return new RegExp(filter.value, filter.ci ? 'i' : '').test(attributeValue(element, filter.key));
    case 'fuzzy':
      return similarity(value.trim(), wanted.trim()) >= (filter.threshold ?? 0.8);
    case 'exists':
      // Foreign attributes distinguish "missing" from "empty"; UIA keys only know "not empty" (SPEC-PHASE3 §4.4).
      return filter.key.startsWith('attr.') ? element.attrs?.[filter.key.slice('attr.'.length)] !== undefined : value !== '';
  }
}

/** Plain Levenshtein similarity over code points (the daemon uses OSA with full normalisation; enough for tests). */
function similarity(a: string, b: string): number {
  const x = Array.from(a); // code points
  const y = Array.from(b);
  const longer = Math.max(x.length, y.length);
  if (longer === 0) {
    return 1;
  }
  let previous = Array.from({ length: y.length + 1 }, (_, j) => j);
  for (let i = 1; i <= x.length; i++) {
    const current = [i];
    for (let j = 1; j <= y.length; j++) {
      current[j] = Math.min((previous[j] ?? 0) + 1, (current[j - 1] ?? 0) + 1, (previous[j - 1] ?? 0) + (x[i - 1] === y[j - 1] ? 0 : 1));
    }
    previous = current;
  }
  return 1 - (previous[y.length] ?? 0) / longer;
}

function segmentMatches(element: FakeElement, segment: FakeSegment, tech: string): boolean {
  return (
    (element.tech ?? HOST) === tech &&
    (segment.role === '*' || segment.role.toLowerCase() === element.role) &&
    segment.filters.every((f) => filterMatches(element, f))
  );
}

function controlChildren(element: FakeElement): FakeElement[] {
  const result: FakeElement[] = [];
  for (const child of element.children ?? []) {
    if (child.rawOnly) {
      result.push(...controlChildren(child));
    } else {
      result.push(child);
    }
  }
  return result;
}

function descendants(element: FakeElement): FakeElement[] {
  return controlChildren(element).flatMap((child) => [child, ...descendants(child)]);
}

// ---------- geometry (SPEC-PHASE2 §4.3, simplified: the same rules, no DPI or offscreen handling) ----------

const TOLERANCE = 2;

function contains(a: FakeRect, b: FakeRect): boolean {
  return a.x <= b.x && a.y <= b.y && a.x + a.width >= b.x + b.width && a.y + a.height >= b.y + b.height;
}

function gap(c: FakeRect, a: FakeRect): number {
  const dx = Math.max(0, a.x - (c.x + c.width), c.x - (a.x + a.width));
  const dy = Math.max(0, a.y - (c.y + c.height), c.y - (a.y + a.height));
  return Math.sqrt(dx * dx + dy * dy);
}

/** Distance of candidate `c` to anchor `a` under `relation`, or `undefined` if the relation does not hold. */
function spatialDistance(relation: SpatialRelation, c: FakeRect, a: FakeRect, maxDistance: number | undefined): number | undefined {
  if (contains(c, a) || contains(a, c)) {
    return undefined;
  }
  const vertical = c.y < a.y + a.height && a.y < c.y + c.height;
  const horizontal = c.x < a.x + a.width && a.x < c.x + c.width;
  let distance: number | undefined;
  switch (relation) {
    case 'rightOf':
      distance = c.x >= a.x + a.width - TOLERANCE && vertical ? Math.max(0, c.x - (a.x + a.width)) : undefined;
      break;
    case 'leftOf':
      distance = c.x + c.width <= a.x + TOLERANCE && vertical ? Math.max(0, a.x - (c.x + c.width)) : undefined;
      break;
    case 'below':
      distance = c.y >= a.y + a.height - TOLERANCE && horizontal ? Math.max(0, c.y - (a.y + a.height)) : undefined;
      break;
    case 'above':
      distance = c.y + c.height <= a.y + TOLERANCE && horizontal ? Math.max(0, a.y - (c.y + c.height)) : undefined;
      break;
    case 'near':
      distance = gap(c, a);
      return distance <= (maxDistance ?? DEFAULT_NEAR) ? distance : undefined;
  }
  return distance !== undefined && (maxDistance === undefined || distance <= maxDistance) ? distance : undefined;
}

interface Evaluation {
  segments: SegmentResult[];
  diagnostics: Diagnostic[];
}

/**
 * Evaluates `selector` from `start` (the first segment searches descendants if `firstDescendant`). Spatial segments are
 * evaluated per context: anchors relative to the context, candidates ordered by distance to the first pseudo-class.
 */
function evaluate(selector: FakeSelector, start: FakeElement[], firstDescendant: boolean, report: Evaluation | undefined, inherited = HOST): FakeElement[] {
  let contexts = start;
  let tech = inherited;
  selector.segments.forEach((segment, index) => {
    tech = segment.tech ?? tech;
    const descendant = index === 0 ? firstDescendant : segment.combinator === '>>';
    const next: FakeElement[] = [];
    const seen = new Set<string>();
    const anchorCounts = segment.spatial.map(() => 0);
    const ambiguous = segment.spatial.map(() => 0);
    let missing = 0;
    for (const context of contexts) {
      let found = (descendant ? descendants(context) : controlChildren(context)).filter((e) => segmentMatches(e, segment, tech));
      if (segment.spatial.length > 0) {
        const anchorsPerPseudo = segment.spatial.map((spatial, p) => {
          const anchors = evaluate(spatial.anchor, [context], spatial.anchor.leading !== '>', undefined, tech);
          anchorCounts[p] = (anchorCounts[p] ?? 0) + anchors.length;
          ambiguous[p] = Math.max(ambiguous[p] ?? 0, anchors.length);
          return anchors;
        });
        const withRect = found.filter((e) => e.rect !== undefined);
        missing += found.length - withRect.length;
        const scored: { element: FakeElement; distance: number; order: number }[] = [];
        withRect.forEach((element, order) => {
          let first: number | undefined;
          const all = segment.spatial.every((spatial, p) => {
            let best: number | undefined;
            for (const anchor of anchorsPerPseudo[p] ?? []) {
              if (anchor.id === element.id || anchor.rect === undefined || element.rect === undefined) {
                continue;
              }
              const d = spatialDistance(spatial.relation, element.rect, anchor.rect, spatial.maxDistance);
              if (d !== undefined && (best === undefined || d < best)) {
                best = d;
              }
            }
            if (p === 0) {
              first = best;
            }
            return best !== undefined;
          });
          if (all && first !== undefined) {
            scored.push({ element, distance: first, order });
          }
        });
        scored.sort((x, y) => x.distance - y.distance || x.order - y.order);
        found = scored.map((s) => s.element);
      }
      if (segment.nth !== undefined) {
        const pick = found[segment.nth - 1];
        found = pick ? [pick] : [];
      }
      for (const element of found) {
        if (!seen.has(element.id)) {
          seen.add(element.id);
          next.push(element);
        }
      }
    }
    contexts = next;
    if (report) {
      const anchors: AnchorResult[] = segment.spatial.map((spatial, p) => ({ index: p, text: spatial.anchorText, candidates: anchorCounts[p] ?? 0 }));
      report.segments.push({ index, text: segment.text, candidates: next.length, ...(anchors.length > 0 ? { anchors } : {}) });
      segment.spatial.forEach((spatial, p) => {
        if ((anchorCounts[p] ?? 0) === 0) {
          report.diagnostics.push(
            warning('AnchorNotFound', `The anchor '${spatial.anchorText}' was not found, so this segment has no matches.`, spatial.anchorFrom, spatial.anchorTo),
          );
        } else if ((ambiguous[p] ?? 0) > 1) {
          report.diagnostics.push(
            warning(
              'AmbiguousAnchor',
              `The anchor '${spatial.anchorText}' matches ${String(ambiguous[p])} elements; the nearest qualifying one counts. Make it unique.`,
              spatial.anchorFrom,
              spatial.anchorTo,
            ),
          );
        }
      });
      if (missing > 0) {
        report.diagnostics.push(
          warning('MissingBounds', `${String(missing)} element(s) without a rectangle or offscreen were left out of the spatial comparison.`, segment.from, segment.to),
        );
      }
    }
  });
  return contexts;
}

export function fakeSelectorValidate(
  tree: FakeSelectorTree,
  params: { text: string; maxResults?: number; highlight?: boolean },
): SelectorValidateResult {
  const parsed = fakeParse(params.text);
  if (!parsed.ok) {
    throw new RpcError(-32001, parsed.diagnostic.message, {
      data: { start: parsed.diagnostic.start, end: parsed.diagnostic.end, expected: ['role'] },
    });
  }
  const semantic = semanticDiagnostics(params.text, parsed);
  if (semantic.length > 0) {
    return { count: 0, truncated: false, durationMs: 1, segments: [], matches: [], diagnostics: semantic };
  }
  const report: Evaluation = { segments: [], diagnostics: [] };
  const matches = evaluate(parsed, [tree.root], parsed.leading === '>>', report);
  const max = params.maxResults ?? 100;
  return {
    count: matches.length,
    truncated: matches.length > max,
    durationMs: 7,
    segments: report.segments,
    matches: matches.slice(0, max).map(summary),
    diagnostics: report.diagnostics,
    ...(params.highlight === true && matches.length > 0 ? { highlightId: 'h:7' } : {}),
  };
}

function isVolatile(value: string): boolean {
  return /^\d+$/.test(value) || /^[A-Za-z]+_[0-9a-f]{6,}$/.test(value);
}

function baseModel(chain: FakeElement[]): SelectorModel {
  return {
    segments: chain.map((element): ModelSegment => {
      const attributes: ModelAttribute[] = [];
      for (const key of ['aid', 'name', 'labeledby'] as const) {
        const value = attributeValue(element, key);
        if (value !== '') {
          attributes.push({ key, op: 'eq', value, included: false, caseInsensitive: false, ...(isVolatile(value) ? { volatile: true } : {}) });
        }
      }
      // Namespace attributes alphabetically; an empty one is offered as presence filter (SPEC-PHASE3 §4.3/§5.3).
      for (const name of Object.keys(element.attrs ?? {}).sort()) {
        const value = element.attrs?.[name] ?? '';
        attributes.push({ key: `attr.${name}`, op: value === '' ? 'exists' : 'eq', value, included: false, caseInsensitive: false });
      }
      return { elementId: element.id, included: false, tech: element.tech ?? HOST, role: element.role, attributes };
    }),
  };
}

function chainOf(tree: FakeSelectorTree, elementId: string): FakeElement[] {
  const chain = tree.chain(elementId).slice(1); // without the desktop root
  if (chain.length === 0) {
    throw new RpcError(-32602, 'The root element itself cannot be addressed by a selector.');
  }
  return chain;
}

/** Window (first segment) and target included, each with its first stable attribute. */
function generatedModel(chain: FakeElement[]): SelectorModel {
  const model = baseModel(chain);
  const last = model.segments.length - 1;
  return {
    segments: model.segments.map((segment, index) => {
      if (index !== 0 && index !== last) {
        return segment;
      }
      const stable = segment.attributes.findIndex((a) => a.volatile !== true);
      return { ...segment, included: true, attributes: segment.attributes.map((a, i) => (i === stable ? { ...a, included: true } : a)) };
    }),
  };
}

export function fakeSelectorBuild(model: SelectorModel): SelectorBuildResult {
  let text = '';
  let previous: number | undefined;
  let tech = HOST;
  model.segments.forEach((segment, index) => {
    if (!segment.included) {
      return;
    }
    const filters = segment.attributes
      .filter((a) => a.included)
      .map((a) => {
        if (a.op === 'exists') {
          return a.key;
        }

        const threshold = a.op === 'fuzzy' && a.threshold !== undefined && a.threshold !== 0.8 ? ` ${String(a.threshold)}` : '';
        return `${a.key}${OP_TEXT[a.op]}"${a.value.replace(/(["\\])/g, '\\$1')}"${threshold}${a.caseInsensitive ? ' i' : ''}`;
      });
    const anchors = (segment.anchors ?? [])
      .filter((a) => a.included)
      .map((a) => `:${RELATION_TEXT[a.relation]}(${a.selector}${a.maxDistance === undefined ? '' : `, ${String(a.maxDistance)}`})`)
      .join('');
    // A prefix only where the tech changes (SPEC-PHASE3 §4.2).
    const prefix = segment.tech === tech ? '' : `${segment.tech}::`;
    tech = segment.tech;
    const part = `${prefix}${segment.role}${filters.length > 0 ? `[${filters.join(', ')}]` : ''}${anchors}${segment.nth === undefined ? '' : `:nth(${String(segment.nth)})`}`;
    if (previous === undefined) {
      text = index === 0 ? part : `>> ${part}`;
    } else {
      text += `${index === previous + 1 ? ' > ' : ' >> '}${part}`;
    }
    previous = index;
  });
  if (previous === undefined) {
    return { text: '', diagnostics: [error('EmptyModel', 'No segment is included in the selector.', 0, 0)] };
  }
  return { text, diagnostics: fakeSelectorParse(text).diagnostics };
}

export function fakeSelectorGenerate(tree: FakeSelectorTree, elementId: string): SelectorGenerateResult {
  const model = generatedModel(chainOf(tree, elementId));
  return { text: fakeSelectorBuild(model).text, unique: true, alternatives: [], model };
}

/** Best-effort mapping by role, right to left (the daemon maps strictly first; the fake only needs the outcome kinds). */
export function fakeSelectorModel(tree: FakeSelectorTree, elementId: string, text: string | undefined): SelectorModelResult {
  const chain = chainOf(tree, elementId);
  if (text === undefined) {
    return { model: generatedModel(chain), diagnostics: [] };
  }
  const empty = baseModel(chain);
  const parsed = fakeParse(text);
  if (!parsed.ok) {
    return { model: empty, diagnostics: [parsed.diagnostic] };
  }
  const semantic = semanticDiagnostics(text, parsed);
  if (semantic.length > 0) {
    return { model: empty, diagnostics: semantic };
  }
  const diagnostics: Diagnostic[] = [];
  const segments = [...empty.segments];
  const techs: string[] = [];
  parsed.segments.forEach((segment, k) => techs.push(segment.tech ?? techs[k - 1] ?? HOST));
  let position = chain.length; // exclusive upper bound for the next (more left) segment
  for (let k = parsed.segments.length - 1; k >= 0; k--) {
    const segment = parsed.segments[k] as FakeSegment;
    const isLast = k === parsed.segments.length - 1;
    let index = -1;
    for (let i = position - 1; i >= 0; i--) {
      // Same tech as the chain element (SPEC-PHASE3 §5.3).
      if ((chain[i]?.tech ?? HOST) === techs[k] && (segment.role === '*' || segment.role.toLowerCase() === chain[i]?.role)) {
        index = i;
        break;
      }
      if (isLast) {
        break; // the last segment must be the element itself
      }
    }
    if (isLast && index !== chain.length - 1) {
      diagnostics.push(warning('TargetNotMapped', 'The last segment does not fit this element; the panel would describe a different element.', segment.from, segment.to));
      index = chain.length - 1;
    }
    if (index < 0) {
      diagnostics.push(warning('UnmappedSegment', `Segment '${segment.role}' matches no ancestor of the element; it is left out of the panel.`, segment.from, segment.to));
      continue;
    }
    position = index;
    const target = segments[index] as ModelSegment;
    const attributes = [...target.attributes];
    for (const filter of segment.filters) {
      const mapped: ModelAttribute = {
        key: filter.key,
        op: filter.op,
        value: filter.value,
        included: true,
        caseInsensitive: filter.ci,
        ...(filter.op === 'fuzzy' && filter.threshold !== undefined && filter.threshold !== 0.8 ? { threshold: filter.threshold } : {}),
      };
      const at = attributes.findIndex((a) => a.key === filter.key);
      if (at >= 0) {
        attributes[at] = { ...mapped, ...(attributes[at]?.volatile === true ? { volatile: true } : {}) };
      } else {
        attributes.push(mapped);
      }
    }
    // Anchors are taken over structurally (SPEC-PHASE2 §5.2): included, without an elementId.
    const anchors: ModelAnchor[] = segment.spatial.map((s) => ({
      relation: s.relation,
      selector: s.anchorText,
      included: true,
      ...(s.maxDistance === undefined ? {} : { maxDistance: s.maxDistance }),
    }));
    segments[index] = {
      ...target,
      included: true,
      attributes,
      ...(segment.nth === undefined ? {} : { nth: segment.nth }),
      ...(anchors.length > 0 ? { anchors } : {}),
    };
  }
  return { model: { segments }, diagnostics };
}

function invalid(message: string): RpcError {
  return new RpcError(-32602, message);
}

/** `selector.anchor` (SPEC-PHASE2 §6): relation in generator order, anchor selector unique in the context if possible. */
export function fakeSelectorAnchor(
  tree: FakeSelectorTree,
  target: FakeElement,
  anchor: FakeElement,
  context: FakeElement | undefined,
): SelectorAnchorResult {
  if (target.rect === undefined) {
    throw invalid('The element has no rectangle or is offscreen; it cannot be located relative to an anchor.');
  }
  if (anchor.rect === undefined) {
    throw invalid('The anchor has no rectangle or is offscreen.');
  }
  if (anchor.id === target.id) {
    throw invalid('The anchor is the element itself.');
  }
  if (contains(target.rect, anchor.rect) || contains(anchor.rect, target.rect)) {
    throw invalid('One element contains the other; containers are never spatial anchors.');
  }
  let relation: SpatialRelation = 'near';
  let maxDistance: number | undefined;
  const order: SpatialRelation[] = ['rightOf', 'below', 'leftOf', 'above', 'near'];
  const holds = order.find((r) => spatialDistance(r, target.rect as FakeRect, anchor.rect as FakeRect, undefined) !== undefined);
  if (holds) {
    relation = holds;
  } else {
    // Only a far `near` needs an explicit distance (SPEC-PHASE2 §6); within 100 px `near` already holds above.
    const distance = gap(target.rect, anchor.rect);
    maxDistance = distance > DEFAULT_NEAR ? Math.ceil(distance) : undefined;
  }
  const scope = context ?? tree.chain(target.id)[1] ?? tree.root;
  const candidates = descendants(scope).filter((e) => e.role === anchor.role);
  if (!candidates.some((e) => e.id === anchor.id)) {
    throw invalid('The anchor is not inside the context; pick an anchor in the same window (or a wider context).');
  }
  const keys = (['aid', 'name'] as const).filter((k) => attributeValue(anchor, k) !== '');
  const sets: (readonly string[])[] = [...keys.map((k) => [k]), []];
  let best: { keys: readonly string[]; count: number; position: number } | undefined;
  for (const set of sets) {
    const matches = candidates.filter((c) => set.every((k) => attributeValue(c, k) === attributeValue(anchor, k)));
    const position = matches.findIndex((c) => c.id === anchor.id) + 1;
    if (matches.length === 1) {
      best = { keys: set, count: 1, position };
      break;
    }
    if (!best || matches.length < best.count) {
      best = { keys: set, count: matches.length, position };
    }
  }
  const chosen = best ?? { keys: [], count: 1, position: 1 };
  const unique = chosen.count === 1;
  const filters = chosen.keys.map((k) => `${k}="${attributeValue(anchor, k)}"`);
  const selector = `${anchor.role}${filters.length > 0 ? `[${filters.join(', ')}]` : ''}${unique ? '' : `:nth(${String(chosen.position)})`}`;
  return {
    anchor: { relation, selector, included: true, elementId: anchor.id, ...(maxDistance === undefined ? {} : { maxDistance }) },
    unique,
    diagnostics: unique
      ? []
      : [warning('AmbiguousAnchor', 'No attribute set makes the anchor unique in the context; its position (:nth) was added.', 0, selector.length)],
  };
}
