// Selector methods of the fake daemon (selector.parse/validate/generate/model/build). Test code only: a small, readable
// imitation of the daemon's semantics on the FakeElement tree, so the editor logic can be tested without the real engine.
// (Product code never formats selectors itself – only the daemon does, via selector.build.)
import type {
  Diagnostic,
  FilterOp,
  ModelAttribute,
  ModelSegment,
  SegmentResult,
  SelectorBuildResult,
  SelectorGenerateResult,
  SelectorModel,
  SelectorModelResult,
  SelectorParseResult,
  SelectorValidateResult,
} from '../generated/protocol.ts';
import { RpcError } from '../rpc/errors.ts';
import { tokenizeSelector } from '../selector/selectorTokens.ts';
import { summary, type FakeElement } from './fakeDaemon.ts';

const KNOWN_KEYS = ['aid', 'name', 'class', 'fw', 'process'];

const OP_TEXT: Record<FilterOp, string> = { eq: '=', ne: '!=', regex: '=~', contains: '*=', prefix: '^=', suffix: '$=', fuzzy: '~=' };
const OP_BY_TEXT = new Map(Object.entries(OP_TEXT).map(([op, text]) => [text, op as FilterOp]));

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

interface FakeSegment {
  combinator: '>' | '>>' | undefined;
  role: string;
  filters: FakeFilter[];
  nth: number | undefined;
  text: string;
  from: number;
  to: number;
}

type Parsed = { ok: true; leadingDescendant: boolean; segments: FakeSegment[] } | { ok: false; diagnostic: Diagnostic };

function error(code: string, message: string, start: number, end: number): Diagnostic {
  return { severity: 'error', code, message, start, end };
}

function warning(code: string, message: string, start: number, end: number): Diagnostic {
  return { severity: 'warning', code, message, start, end };
}

function unescape(raw: string): string {
  return raw.replace(/\\(["\\])/g, '$1');
}

/** Parses with the editor's tokenizer; anything the tokenizer marks invalid or leaves open is a syntax error. */
export function fakeParse(text: string): Parsed {
  const tokens = tokenizeSelector(text).filter((t) => t.type !== 'escape');
  if (tokens.length === 0) {
    return { ok: false, diagnostic: error('SyntaxError', 'Expected a role.', 0, 0) };
  }
  const segments: FakeSegment[] = [];
  let leadingDescendant = false;
  let combinator: '>' | '>>' | undefined;
  let k = 0;
  if (tokens[0]?.type === 'combinator') {
    if (text.slice(tokens[0].from, tokens[0].to) !== '>>') {
      return { ok: false, diagnostic: error('SyntaxError', "Expected '>>' or a role.", 0, 1) };
    }
    leadingDescendant = true;
    k = 1;
  }
  while (k < tokens.length) {
    const roleToken = tokens[k];
    if (roleToken?.type === 'tech') {
      k += 2; // tech + '::'
    }
    const role = tokens[k];
    if (!role || (role.type !== 'role' && role.type !== 'wildcard')) {
      const at = role?.from ?? text.length;
      return { ok: false, diagnostic: error('SyntaxError', 'Expected a role.', at, role?.to ?? at) };
    }
    const segment: FakeSegment = {
      combinator,
      role: text.slice(role.from, role.to),
      filters: [],
      nth: undefined,
      text: '',
      from: roleToken?.from ?? role.from,
      to: role.to,
    };
    k++;
    if (tokens[k]?.type === 'bracket' && text.charAt(tokens[k]?.from ?? 0) === '[') {
      k++;
      for (;;) {
        const [key, op, value] = [tokens[k], tokens[k + 1], tokens[k + 2]];
        if (key?.type !== 'key' || op?.type !== 'operator' || value?.type !== 'string' || text.charAt(value.to - 1) !== '"' || value.to - value.from < 2) {
          const bad = [key, op, value].find((t) => t === undefined || t.type === 'invalid') ?? key;
          const at = bad?.from ?? text.length;
          return { ok: false, diagnostic: error('SyntaxError', 'Expected key, operator and string.', at, bad?.to ?? at) };
        }
        k += 3;
        const opValue = OP_BY_TEXT.get(text.slice(op.from, op.to)) ?? 'eq';
        let threshold: number | undefined;
        const number = tokens[k];
        if (number?.type === 'number') {
          threshold = Number(text.slice(number.from, number.to));
          if (opValue !== 'fuzzy') {
            return { ok: false, diagnostic: error('SyntaxError', "A threshold is only allowed after '~='.", number.from, number.to) };
          }
          if (!(threshold > 0 && threshold <= 1)) {
            return { ok: false, diagnostic: error('SyntaxError', 'The threshold must be greater than 0 and at most 1.', number.from, number.to) };
          }
          k++;
        }
        let ci = false;
        if (tokens[k]?.type === 'flag') {
          ci = true;
          k++;
        }
        segment.filters.push({
          key: text.slice(key.from, key.to).toLowerCase(),
          op: opValue,
          value: unescape(text.slice(value.from + 1, value.to - 1)),
          ci,
          ...(threshold === undefined ? {} : { threshold }),
        });
        const next = tokens[k];
        if (next?.type === 'comma') {
          k++;
          continue;
        }
        if (next?.type === 'bracket') {
          segment.to = next.to;
          k++;
          break;
        }
        const at = next?.from ?? text.length;
        return { ok: false, diagnostic: error('SyntaxError', "Expected ',' or ']'.", at, next?.to ?? at) };
      }
    }
    if (tokens[k]?.type === 'pseudo') {
      const [open, number, close] = [tokens[k + 1], tokens[k + 2], tokens[k + 3]];
      if (open?.type !== 'paren' || number?.type !== 'number' || close?.type !== 'paren') {
        const at = number?.from ?? text.length;
        return { ok: false, diagnostic: error('SyntaxError', 'Expected :nth(<number>).', at, at) };
      }
      segment.nth = Number(text.slice(number.from, number.to));
      segment.to = close.to;
      k += 4;
    }
    segment.text = text.slice(segment.from, segment.to);
    segments.push(segment);
    const next = tokens[k];
    if (next === undefined) {
      break;
    }
    if (next.type !== 'combinator') {
      return { ok: false, diagnostic: error('SyntaxError', "Expected '>' or '>>'.", next.from, next.to) };
    }
    combinator = text.slice(next.from, next.to) as '>' | '>>';
    k++;
    if (k >= tokens.length) {
      return { ok: false, diagnostic: error('SyntaxError', 'Expected a role.', text.length, text.length) };
    }
  }
  return { ok: true, leadingDescendant, segments };
}

function semanticDiagnostics(text: string, parsed: Parsed & { ok: true }): Diagnostic[] {
  const result: Diagnostic[] = [];
  for (const segment of parsed.segments) {
    for (const filter of segment.filters) {
      if (!KNOWN_KEYS.includes(filter.key)) {
        const at = text.indexOf(filter.key, segment.from);
        result.push(error('UnknownKey', `Unknown key '${filter.key}'.`, at, at + filter.key.length));
      }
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
  switch (key) {
    case 'aid':
      return element.aid ?? '';
    case 'name':
      return element.name ?? '';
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

function segmentMatches(element: FakeElement, segment: FakeSegment): boolean {
  return (segment.role === '*' || segment.role.toLowerCase() === element.role) && segment.filters.every((f) => filterMatches(element, f));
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
  let contexts: FakeElement[] = [tree.root];
  const segments: SegmentResult[] = [];
  parsed.segments.forEach((segment, index) => {
    const descendant = index === 0 ? parsed.leadingDescendant : segment.combinator === '>>';
    const next: FakeElement[] = [];
    const seen = new Set<string>();
    for (const context of contexts) {
      let found = (descendant ? descendants(context) : controlChildren(context)).filter((e) => segmentMatches(e, segment));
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
    segments.push({ index, text: segment.text, candidates: next.length });
  });
  const max = params.maxResults ?? 100;
  return {
    count: contexts.length,
    truncated: contexts.length > max,
    durationMs: 7,
    segments,
    matches: contexts.slice(0, max).map(summary),
    diagnostics: [],
    ...(params.highlight === true && contexts.length > 0 ? { highlightId: 'h:7' } : {}),
  };
}

function isVolatile(value: string): boolean {
  return /^\d+$/.test(value) || /^[A-Za-z]+_[0-9a-f]{6,}$/.test(value);
}

function baseModel(chain: FakeElement[]): SelectorModel {
  return {
    segments: chain.map((element): ModelSegment => {
      const attributes: ModelAttribute[] = [];
      for (const key of ['aid', 'name'] as const) {
        const value = attributeValue(element, key);
        if (value !== '') {
          attributes.push({ key, op: 'eq', value, included: false, caseInsensitive: false, ...(isVolatile(value) ? { volatile: true } : {}) });
        }
      }
      return { elementId: element.id, included: false, tech: 'uia', role: element.role, attributes };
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
  model.segments.forEach((segment, index) => {
    if (!segment.included) {
      return;
    }
    const filters = segment.attributes
      .filter((a) => a.included)
      .map((a) => {
        const threshold = a.op === 'fuzzy' && a.threshold !== undefined && a.threshold !== 0.8 ? ` ${String(a.threshold)}` : '';
        return `${a.key}${OP_TEXT[a.op]}"${a.value.replace(/(["\\])/g, '\\$1')}"${threshold}${a.caseInsensitive ? ' i' : ''}`;
      });
    const part = `${segment.role}${filters.length > 0 ? `[${filters.join(', ')}]` : ''}${segment.nth === undefined ? '' : `:nth(${String(segment.nth)})`}`;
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
  let position = chain.length; // exclusive upper bound for the next (more left) segment
  for (let k = parsed.segments.length - 1; k >= 0; k--) {
    const segment = parsed.segments[k] as FakeSegment;
    const isLast = k === parsed.segments.length - 1;
    let index = -1;
    for (let i = position - 1; i >= 0; i--) {
      if (segment.role === '*' || segment.role.toLowerCase() === chain[i]?.role) {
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
    segments[index] = { ...target, included: true, attributes, ...(segment.nth === undefined ? {} : { nth: segment.nth }) };
  }
  return { model: { segments }, diagnostics };
}
