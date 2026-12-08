import type { ActButton, ActResult, DomStateResult } from '../generated/bridge.ts';
import type { ActRequest } from '../shared/messages.ts';
import type { NodeTable } from './dom.ts';
import { shadowRootOf } from './dom.ts';
import { caretToEnd, expectation, writeThroughSetter } from './fieldValue.ts';
import { isSensitive } from './sensitive.ts';

/**
 * State reads and semantic actions in one frame (SPEC-PHASE6 §9, S29a). Runs only for requests the service worker forwarded after
 * its own checks (daemon allows actions, document and URLs unchanged). Synthetic events (`isTrusted: false`, warning
 * `SyntheticEvents` in the daemon) except for `insertText` (P-W5). Values stay in the page (`fieldValue.ts`); nothing here returns
 * page content.
 */

const TextInputTypes = new Set(['text', 'search', 'url', 'tel', 'email', 'password', 'number']);

function elementAt(table: NodeTable, index: number): Element | undefined {
  const node = table.nodeAt(index);
  return node instanceof Element && node.isConnected ? node : undefined;
}

function isEnabled(element: Element): boolean {
  return !element.matches(':disabled');
}

function isEditable(element: Element): boolean {
  if (element instanceof HTMLInputElement) {
    return TextInputTypes.has(element.type) && element.matches(':read-write');
  }

  if (element instanceof HTMLTextAreaElement) {
    return element.matches(':read-write');
  }

  return element instanceof HTMLElement && element.isContentEditable;
}

function isFocusable(element: Element): boolean {
  return (element instanceof HTMLElement || element instanceof SVGElement) && (element.tabIndex >= 0 || element.hasAttribute('tabindex')) && isEnabled(element);
}

/** The focused element, down through open and closed shadow roots. */
export function deepActiveElement(doc: Document): Element | null {
  let active = doc.activeElement;
  for (let depth = 0; active !== null && depth < 64; depth++) {
    const inner = shadowRootOf(active)?.activeElement ?? null;
    if (inner === null || inner === active) {
      break;
    }

    active = inner;
  }

  return active;
}

/** `node` is `ancestor` or lies inside it, also across shadow boundaries (composed tree). */
export function composedContains(ancestor: Node, node: Node | null): boolean {
  for (let current = node; current !== null; current = current instanceof ShadowRoot ? current.host : current.parentNode) {
    if (current === ancestor) {
      return true;
    }
  }

  return false;
}

/** The deepest element at a point of this frame's viewport, down through shadow roots. */
function deepElementFromPoint(doc: Document, x: number, y: number): Element | null {
  let element = doc.elementFromPoint(x, y);
  for (let depth = 0; element !== null && depth < 64; depth++) {
    const inner = shadowRootOf(element)?.elementFromPoint(x, y) ?? null;
    if (inner === null || inner === element || !composedContains(element, inner)) {
      break;
    }

    element = inner;
  }

  return element;
}

function inViewport(rect: DOMRect): boolean {
  return rect.width > 0 && rect.height > 0 && rect.right > 0 && rect.bottom > 0 && rect.left < window.innerWidth && rect.top < window.innerHeight;
}

/** Scrolls the element into view if no part of it is in the viewport; whether it scrolled. */
function scrollIfNeeded(element: Element): boolean {
  if (inViewport(element.getBoundingClientRect())) {
    return false;
  }

  element.scrollIntoView({ block: 'center', inline: 'center', behavior: 'instant' });
  return true;
}

export function readState(table: NodeTable, index: number): DomStateResult {
  const element = elementAt(table, index);
  if (element === undefined) {
    return { found: false };
  }

  return {
    found: true,
    enabled: isEnabled(element),
    editable: isEditable(element),
    focusable: isFocusable(element),
    focused: deepActiveElement(element.ownerDocument) === element,
    sensitive: isSensitive(element),
  };
}

export async function act(table: NodeTable, request: ActRequest): Promise<ActResult> {
  const element = elementAt(table, request.index);
  if (element === undefined) {
    return { outcome: 'gone' };
  }

  switch (request.action) {
    case 'click':
      return click(element, request);
    case 'type':
      return type(element, request.text, request.replace, request.sensitive);
    case 'select':
      return select(element, request.additive);
    case 'focus':
      return focus(element);
    case 'scroll':
      return Promise.resolve({ outcome: 'done', scrolled: scrollIfNeeded(element) });
  }
}

const buttonNumbers: Record<ActButton, { button: number; buttons: number }> = {
  left: { button: 0, buttons: 1 },
  middle: { button: 1, buttons: 4 },
  right: { button: 2, buttons: 2 },
};

/**
 * The event names of a click as Chromium fires them for a real mouse (pointer events, compatibility mouse events, then click,
 * auxclick or contextmenu; a double click ends with dblclick). `focus` marks where the default action of `mousedown` moves the focus.
 */
export function clickSequence(button: ActButton, clickCount: number): string[] {
  const events = ['pointerover', 'mouseover', 'pointermove', 'mousemove'];
  for (let i = 1; i <= clickCount; i++) {
    events.push('pointerdown', 'mousedown', ...(button === 'left' ? ['focus'] : []), 'pointerup', 'mouseup');
    events.push(button === 'left' ? 'click' : button === 'middle' ? 'auxclick' : 'contextmenu');
  }

  if (clickCount === 2 && button === 'left') {
    events.push('dblclick');
  }

  return events;
}

type ClickRequest = Extract<ActRequest, { action: 'click' }>;

function click(element: Element, request: ClickRequest): Promise<ActResult> {
  if (!isEnabled(element)) {
    return Promise.resolve({ outcome: 'notEnabled' });
  }

  const scrolled = scrollIfNeeded(element);
  const rect = element.getBoundingClientRect();
  if (rect.width <= 0 || rect.height <= 0) {
    return Promise.resolve({ outcome: 'notVisible', scrolled });
  }

  const x = rect.left + (request.offsetX ?? rect.width / 2);
  const y = rect.top + (request.offsetY ?? rect.height / 2);
  if (x < 0 || y < 0 || x >= window.innerWidth || y >= window.innerHeight) {
    return Promise.resolve({ outcome: 'notVisible', scrolled });
  }

  // receivesEvents in this frame (the daemon checked the whole tab before): the point must reach the element itself.
  const hit = deepElementFromPoint(element.ownerDocument, x, y);
  if (hit === null || !composedContains(element, hit)) {
    return Promise.resolve({ outcome: 'occluded', scrolled });
  }

  const { button, buttons } = buttonNumbers[request.button];
  const modifiers = { ctrlKey: request.ctrl, shiftKey: request.shift, altKey: request.alt, metaKey: false };
  const base = { bubbles: true, cancelable: true, composed: true, clientX: x, clientY: y, view: window, ...modifiers };
  const pointer = { ...base, pointerId: 1, pointerType: 'mouse', isPrimary: true, width: 1, height: 1 };
  let mouseSuppressed = false;
  let clickIndex = 0;
  for (const name of clickSequence(request.button, request.clickCount)) {
    // A real double click counts up: the first click carries detail 1, the second 2 (as does dblclick).
    if (name === 'pointerdown') {
      clickIndex++;
    }

    const detail = name === 'dblclick' ? 2 : clickIndex;
    switch (name) {
      case 'pointerover':
      case 'pointermove':
        hit.dispatchEvent(new PointerEvent(name, { ...pointer, button: -1, buttons: 0 }));
        break;
      case 'mouseover':
      case 'mousemove':
        hit.dispatchEvent(new MouseEvent(name, { ...base, button: 0, buttons: 0 }));
        break;
      case 'pointerdown':
        // A cancelled pointerdown suppresses the compatibility mouse events (Pointer Events §11.1), not the click.
        mouseSuppressed = !hit.dispatchEvent(new PointerEvent(name, { ...pointer, button, buttons, pressure: 0.5 }));
        break;
      case 'pointerup':
        hit.dispatchEvent(new PointerEvent(name, { ...pointer, button, buttons: 0 }));
        break;
      case 'mousedown': {
        if (!mouseSuppressed) {
          const allowed = hit.dispatchEvent(new MouseEvent(name, { ...base, button, buttons, detail }));
          mouseSuppressed = !allowed;
        }

        break;
      }
      case 'focus': {
        // The default action of mousedown: focus the nearest focusable ancestor (unless mousedown was cancelled).
        if (!mouseSuppressed) {
          focusableAncestor(hit)?.focus({ preventScroll: true });
        }

        mouseSuppressed = false;
        break;
      }
      case 'mouseup':
        hit.dispatchEvent(new MouseEvent(name, { ...base, button, buttons: 0, detail }));
        break;
      default:
        hit.dispatchEvent(new MouseEvent(name, { ...base, button, buttons: 0, detail }));
        break;
    }
  }

  return Promise.resolve({ outcome: 'done', scrolled });
}

function focusableAncestor(node: Element): HTMLElement | SVGElement | undefined {
  for (let current: Node | null = node; current !== null; current = current instanceof ShadowRoot ? current.host : current.parentNode) {
    if (current instanceof Element && isFocusable(current)) {
      return current as HTMLElement | SVGElement;
    }
  }

  return undefined;
}

function selectContents(element: Element): void {
  if (element instanceof HTMLInputElement || element instanceof HTMLTextAreaElement) {
    element.select();
    return;
  }

  const selection = element.ownerDocument.getSelection();
  selection?.selectAllChildren(element);
}

function caretAfterContents(element: Element): boolean {
  if (element instanceof HTMLInputElement || element instanceof HTMLTextAreaElement) {
    return caretToEnd(element);
  }

  const selection = element.ownerDocument.getSelection();
  if (selection === null) {
    return false;
  }

  selection.selectAllChildren(element);
  selection.collapseToEnd();
  return true;
}

function selectionInside(element: Element): boolean {
  if (element instanceof HTMLInputElement || element instanceof HTMLTextAreaElement) {
    return true; // the control's own selection
  }

  const anchor = element.ownerDocument.getSelection()?.anchorNode ?? null;
  return anchor !== null && composedContains(element, anchor);
}

function type(element: Element, text: string, replace: boolean, sensitiveAllowed: boolean): Promise<ActResult> {
  if (!isEnabled(element)) {
    return Promise.resolve({ outcome: 'notEnabled' });
  }

  if (!isEditable(element)) {
    return Promise.resolve({ outcome: 'notEditable' });
  }

  // TOCTOU (invariant 19): the field turned sensitive after the guard looked at it – type nothing.
  if (isSensitive(element) && !sensitiveAllowed) {
    return Promise.resolve({ outcome: 'sensitive' });
  }

  const check = sensitiveAllowed ? undefined : expectation(element, text, replace);
  (element as HTMLElement).focus();
  let inserted = false;
  let fallback = false;
  if (deepActiveElement(element.ownerDocument) === element) {
    const placed = replace ? (selectContents(element), true) : caretAfterContents(element);
    if (placed && selectionInside(element)) {
      // P-W5: the editing command fires trusted beforeinput/input events, also without window focus. It is deprecated but the
      // only way to insert text as the browser's own input; the native setter below is the fallback.
      inserted = text.length === 0 ? !replace || editingCommand(element.ownerDocument, 'delete') : editingCommand(element.ownerDocument, 'insertText', text);
    }
  }

  if (!inserted) {
    fallback = writeThroughSetter(element, text, replace);
    if (!fallback) {
      return Promise.resolve({ outcome: 'unsupported' });
    }
  }

  const verified = check?.();
  return Promise.resolve({ outcome: 'done', fallback, ...(verified !== undefined ? { verified } : {}) });
}

function editingCommand(doc: Document, command: 'insertText' | 'delete', text?: string): boolean {
  // eslint-disable-next-line @typescript-eslint/no-deprecated -- see the caller (P-W5)
  return doc.execCommand(command, false, text);
}

function select(element: Element, additive: boolean): Promise<ActResult> {
  if (!(element instanceof HTMLOptionElement)) {
    return Promise.resolve({ outcome: 'unsupported' });
  }

  const list = element.closest('select');
  if (list === null) {
    return Promise.resolve({ outcome: 'unsupported' });
  }

  if (list.matches(':disabled') || element.matches(':disabled')) {
    return Promise.resolve({ outcome: 'notEnabled' });
  }

  // Like CdpActionFunctions.SelectOption.
  if (!additive || !list.multiple) {
    for (const option of Array.from(list.options)) {
      if (option !== element) {
        option.selected = false;
      }
    }
  }

  element.selected = true;
  list.dispatchEvent(new Event('input', { bubbles: true }));
  list.dispatchEvent(new Event('change', { bubbles: true }));
  return Promise.resolve({ outcome: 'done', verified: element.selected });
}

function focus(element: Element): Promise<ActResult> {
  if (!isFocusable(element)) {
    return Promise.resolve({ outcome: isEnabled(element) ? 'unsupported' : 'notEnabled' });
  }

  (element as HTMLElement).focus({ preventScroll: true });
  return Promise.resolve({ outcome: 'done', verified: deepActiveElement(element.ownerDocument) === element });
}
