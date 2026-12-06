import type { BridgeAttribute, BridgeMetrics, BridgeNode, BridgeNodeKind, BridgeRect } from '../generated/bridge.ts';
import { accessibleName, axRole, collapse } from './accname.ts';
import { isSensitive } from './sensitive.ts';

/**
 * Read-only view of the frame's document (SPEC-PHASE6 §5.3): node table, snapshot, frame links and hit test. Nothing here writes to
 * the page, reads form values or runs code from a message.
 */

const MaxText = 200;
const excludedTags = new Set(['head', 'script', 'style', 'template']);

/**
 * Stable node indices for this document (identity `(tab, frame, documentId, index)`): a node keeps its index for its lifetime;
 * the table holds nodes weakly, so removed nodes are collected.
 */
export class NodeTable {
  private readonly ids = new WeakMap<Node, number>();
  private readonly nodes = new Map<number, WeakRef<Node>>();
  private next = 1;

  indexOf(node: Node): number {
    let id = this.ids.get(node);
    if (id === undefined) {
      id = this.next++;
      this.ids.set(node, id);
      this.nodes.set(id, new WeakRef(node));
    }

    return id;
  }

  nodeAt(index: number): Node | undefined {
    const node = this.nodes.get(index)?.deref();
    if (node === undefined) {
      this.nodes.delete(index);
    }

    return node;
  }
}

/** `iframe`/`frame` elements of this document whose child frame introduced itself (handshake, SPEC-PHASE6 §5.3). */
export class FrameLinks {
  private readonly links = new WeakMap<Element, number>();
  private readonly linked = new Set<number>();
  private nonce: string | undefined;
  private waiters: (() => void)[] = [];

  /** Accepts introductions with this nonce from now on (one per snapshot). */
  prepare(nonce: string): void {
    this.nonce = nonce;
  }

  frameIdOf(element: Element): number | undefined {
    return this.links.get(element);
  }

  /**
   * A `message` event from a child frame: `{ uixNonce, uixFrameId }` with the current nonce. The frame element is the one whose
   * `contentWindow` is the event's source (a page cannot forge `event.source`), searched through shadow roots.
   */
  onMessage(event: MessageEvent, root: Document): void {
    const data: unknown = event.data;
    if (this.nonce === undefined || typeof data !== 'object' || data === null || !('uixNonce' in data) || !('uixFrameId' in data)) {
      return;
    }

    if (data.uixNonce !== this.nonce || typeof data.uixFrameId !== 'number' || !Number.isInteger(data.uixFrameId) || event.source === null) {
      return;
    }

    const frame = findFrameElement(root, event.source);
    if (frame) {
      this.links.set(frame, data.uixFrameId);
      this.linked.add(data.uixFrameId);
      for (const wake of this.waiters.splice(0)) {
        wake();
      }
    }
  }

  /** Waits until all expected child frames introduced themselves, at most `timeoutMs`. */
  async waitFor(frameIds: readonly number[], timeoutMs: number): Promise<void> {
    const deadline = Date.now() + timeoutMs;
    while (frameIds.some((id) => !this.linked.has(id))) {
      const left = deadline - Date.now();
      if (left <= 0) {
        return;
      }

      await new Promise<void>((resolve) => {
        const timer = setTimeout(resolve, left);
        this.waiters.push(() => {
          clearTimeout(timer);
          resolve();
        });
      });
    }
  }
}

function findFrameElement(root: Document, source: MessageEventSource): Element | undefined {
  for (const element of allElements(root)) {
    if ((element.localName === 'iframe' || element.localName === 'frame') && (element as HTMLIFrameElement).contentWindow === source) {
      return element;
    }
  }

  return undefined;
}

/** All elements of the document, also inside open and closed shadow roots. */
function* allElements(root: Document): Generator<Element> {
  const stack: Node[] = [root];
  for (let node = stack.pop(); node !== undefined; node = stack.pop()) {
    if (node.nodeType === Node.ELEMENT_NODE) {
      const element = node as Element;
      yield element;
      const shadow = shadowRootOf(element);
      if (shadow) {
        stack.push(shadow);
      }
    }

    stack.push(...Array.from(node.childNodes).reverse());
  }
}

/** Open or closed shadow root of an author element; user-agent shadow roots (inside `<input>`, `<video>`) are not exposed. */
export function shadowRootOf(element: Element): ShadowRoot | null {
  return chrome.dom.openOrClosedShadowRoot(element as HTMLElement);
}

/** Viewport metrics of this frame (fresh per snapshot). */
export function metrics(win: Window): BridgeMetrics {
  const vv = win.visualViewport;
  return {
    devicePixelRatio: win.devicePixelRatio,
    offsetX: vv?.offsetLeft ?? 0,
    offsetY: vv?.offsetTop ?? 0,
    scale: vv?.scale ?? 1,
    visible: win.document.visibilityState === 'visible',
    innerWidth: win.innerWidth,
    innerHeight: win.innerHeight,
    scrollX: win.scrollX,
    scrollY: win.scrollY,
  };
}

/**
 * Snapshot of the document in pre-order (shadow root first, then children, as CDP): at most `maxNodes` nodes. Rectangles are CSS
 * pixels relative to this frame's viewport; `iframe`s carry their content box and the linked child frame id.
 */
export function snapshot(doc: Document, table: NodeTable, links: FrameLinks, maxNodes: number): { nodes: BridgeNode[]; truncated: boolean } {
  const nodes: BridgeNode[] = [];
  const stack: { node: Node; parent: number; excluded: boolean }[] = [{ node: doc, parent: -1, excluded: false }];
  for (let item = stack.pop(); item !== undefined; item = stack.pop()) {
    if (nodes.length >= maxNodes) {
      return { nodes, truncated: true };
    }

    const { node, parent, excluded } = item;
    const entry = describe(node, table, links, parent, excluded, doc);
    nodes.push(entry);
    const excludedHere = excluded || (entry.kind === 'element' && excludedTags.has(entry.role));
    const children: Node[] = [];
    if (node.nodeType === Node.ELEMENT_NODE) {
      const shadow = shadowRootOf(node as Element);
      if (shadow) {
        children.push(shadow);
      }
    }

    for (const child of node.childNodes) {
      children.push(child);
    }

    for (const child of children.reverse()) {
      stack.push({ node: child, parent: entry.index, excluded: excludedHere });
    }
  }

  return { nodes, truncated: false };
}

function describe(node: Node, table: NodeTable, links: FrameLinks, parent: number, excluded: boolean, doc: Document): BridgeNode {
  const index = table.indexOf(node);
  switch (node.nodeType) {
    case Node.DOCUMENT_NODE:
      return {
        index, parent, kind: 'document', role: 'document', control: true,
        rect: { x: 0, y: 0, width: doc.defaultView?.innerWidth ?? 0, height: doc.defaultView?.innerHeight ?? 0 },
      };
    case Node.DOCUMENT_FRAGMENT_NODE: {
      const shadow = node as ShadowRoot;
      return 'mode' in shadow && 'host' in shadow
        ? { index, parent, kind: 'shadowRoot', role: 'shadow-root', control: !excluded, shadowRootType: shadow.mode }
        : { index, parent, kind: 'other', role: '#document-fragment' };
    }
    case Node.ELEMENT_NODE:
      return describeElement(node as Element, index, parent, excluded, links);
    case Node.TEXT_NODE:
      return { index, parent, kind: 'text', role: '#text', nodeValue: truncate(node.nodeValue ?? '', 1000) };
    case Node.COMMENT_NODE:
      return { index, parent, kind: 'comment', role: '#comment', nodeValue: truncate(node.nodeValue ?? '', 1000) };
    case Node.DOCUMENT_TYPE_NODE:
      return { index, parent, kind: 'other', role: '#doctype' };
    default:
      return { index, parent, kind: 'other' satisfies BridgeNodeKind, role: '#' + node.nodeName.replace(/^#/, '').toLowerCase() };
  }
}

function describeElement(element: Element, index: number, parent: number, excluded: boolean, links: FrameLinks): BridgeNode {
  const role = element.localName.toLowerCase();
  const control = !excluded && !excludedTags.has(role);
  const sensitive = isSensitive(element);
  const entry: BridgeNode = { index, parent, kind: 'element', role, control };
  const attributes = attributesOf(element, sensitive);
  if (attributes.length > 0) {
    entry.attributes = attributes;
  }

  const text = ownText(element);
  if (text) {
    entry.text = text;
  }

  if (sensitive) {
    entry.sensitive = true;
  }

  if (!control) {
    return entry;
  }

  const name = accessibleName(element);
  if (name !== undefined) {
    entry.name = name;
  }

  const ax = axRole(element);
  if (ax) {
    entry.axRole = ax;
  }

  if (element.getClientRects().length > 0) {
    entry.rect = toRect(element.getBoundingClientRect());
    const style = getComputedStyle(element);
    if (style.overflowX !== 'visible' || style.overflowY !== 'visible') {
      entry.clips = true;
    }

    if (role === 'iframe' || role === 'frame') {
      entry.contentBox = contentBox(element, style);
    }
  }

  if (role === 'iframe' || role === 'frame') {
    const frameId = links.frameIdOf(element);
    if (frameId !== undefined) {
      entry.childFrameId = frameId;
    }
  }

  return entry;
}

/** Attributes in document order, names in lower case; the `value` attribute of a secret field is left out. */
function attributesOf(element: Element, sensitive: boolean): BridgeAttribute[] {
  const result: BridgeAttribute[] = [];
  for (const name of element.getAttributeNames()) {
    const lower = name.toLowerCase();
    if (sensitive && lower === 'value') {
      continue;
    }

    result.push({ name: lower, value: truncate(element.getAttribute(name) ?? '', 2000) });
  }

  return result;
}

/** The direct text children, whitespace collapsed, at most 200 characters (as the CDP driver). */
function ownText(element: Element): string {
  let text = '';
  for (const child of element.childNodes) {
    if (child.nodeType === Node.TEXT_NODE) {
      text += (child.nodeValue ?? '') + ' ';
    }
  }

  const normalized = collapse(text);
  return normalized.length > MaxText ? normalized.slice(0, MaxText) : normalized;
}

/** Content box of a frame element: border box minus borders and padding (CSS pixels, frame viewport). */
function contentBox(element: Element, style: CSSStyleDeclaration): BridgeRect {
  const box = element.getBoundingClientRect();
  const px = (value: string): number => Number.parseFloat(value) || 0;
  const left = px(style.borderLeftWidth) + px(style.paddingLeft);
  const top = px(style.borderTopWidth) + px(style.paddingTop);
  const right = px(style.borderRightWidth) + px(style.paddingRight);
  const bottom = px(style.borderBottomWidth) + px(style.paddingBottom);
  return { x: box.x + left, y: box.y + top, width: Math.max(0, box.width - left - right), height: Math.max(0, box.height - top - bottom) };
}

function toRect(r: DOMRect): BridgeRect {
  return { x: r.x, y: r.y, width: r.width, height: r.height };
}

function truncate(text: string, max: number): string {
  return text.length > max ? text.slice(0, max) : text;
}

/**
 * The element at a point (CSS pixels, this frame's viewport): `elementFromPoint`, then down through shadow roots; a linked frame
 * element hands the point on to its child frame (in that frame's viewport).
 */
export function hitTest(doc: Document, table: NodeTable, links: FrameLinks, x: number, y: number): { kind: 'element'; index: number } | { kind: 'frame'; frameId: number; x: number; y: number } | { kind: 'none' } {
  let element = doc.elementFromPoint(x, y);
  if (element === null) {
    return { kind: 'none' };
  }

  for (let depth = 0; depth < 64; depth++) {
    const shadow = shadowRootOf(element);
    const inner = shadow?.elementFromPoint(x, y) ?? null;
    if (shadow === null || inner === null || inner === element || !isInside(inner, shadow)) {
      break;
    }

    element = inner;
  }

  if (element.localName === 'iframe' || element.localName === 'frame') {
    const frameId = links.frameIdOf(element);
    if (frameId !== undefined) {
      const box = contentBox(element, getComputedStyle(element));
      if (x >= box.x && y >= box.y && x < box.x + (box.width ?? 0) && y < box.y + (box.height ?? 0)) {
        return { kind: 'frame', frameId, x: x - box.x, y: y - box.y };
      }
    }
  }

  return { kind: 'element', index: table.indexOf(element) };
}

function isInside(node: Node, root: ShadowRoot): boolean {
  for (let current: Node | null = node; current; current = current.parentNode) {
    if (current === root) {
      return true;
    }
  }

  return false;
}
