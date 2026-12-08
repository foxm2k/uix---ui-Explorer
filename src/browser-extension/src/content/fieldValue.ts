import { isSensitive } from './sensitive.ts';

/**
 * The only module of the content script that touches the value of a field (invariant 19, contract test). Values are used in the
 * page only – to put the caret at the end, to write through the native setter as a fallback and to compare the result – and never
 * leave this frame: no function here returns a value to a caller outside this module. Sensitive fields are never read.
 */

type TextControl = HTMLInputElement | HTMLTextAreaElement;

function textControl(element: Element): TextControl | undefined {
  return element instanceof HTMLInputElement || element instanceof HTMLTextAreaElement ? element : undefined;
}

/** Line breaks as the field stores them: an `input` drops them (value sanitisation), a `textarea` keeps `\n`. */
function normalize(element: Element, text: string): string {
  if (element instanceof HTMLInputElement) {
    return text.replace(/[\r\n]/g, '');
  }

  return element instanceof HTMLTextAreaElement ? text.replace(/\r\n?/g, '\n') : text.replace(/[\r\n]/g, '');
}

/** The text a field shows now: `undefined` for sensitive fields and for elements without text. */
function readText(element: Element): string | undefined {
  if (isSensitive(element)) {
    return undefined;
  }

  const control = textControl(element);
  if (control !== undefined) {
    return control.value;
  }

  return element instanceof HTMLElement && element.isContentEditable ? element.textContent.replace(/[\r\n]/g, '') : undefined;
}

/**
 * The text a field should show after typing, remembered in the page: a function that compares it later (`true`/`false`), or
 * `undefined` if it cannot be checked (sensitive field, append without a readable value).
 */
export function expectation(element: Element, text: string, replace: boolean): (() => boolean | undefined) | undefined {
  const before = replace ? '' : readText(element);
  if (before === undefined || isSensitive(element)) {
    return undefined;
  }

  const expected = normalize(element, before + text);
  return () => {
    const now = readText(element);
    return now === undefined ? undefined : now === expected;
  };
}

/**
 * Puts the caret at the end of a text field (append) without reading its value: the browser clamps the range to the length.
 * `false` where the input type has no selection API (email, number).
 */
export function caretToEnd(element: Element): boolean {
  const control = textControl(element);
  if (control === undefined) {
    return false;
  }

  try {
    control.setSelectionRange(Number.MAX_SAFE_INTEGER, Number.MAX_SAFE_INTEGER);
    return true;
  } catch {
    return false;
  }
}

/**
 * Fallback when the `insertText` editing command did not apply (P-W5): the native value setter of the element's prototype (not an
 * own property a page framework may have installed), then `input` and `change`. Contenteditable: the text replaces or follows the
 * content.
 */
export function writeThroughSetter(element: Element, text: string, replace: boolean): boolean {
  const control = textControl(element);
  if (control !== undefined) {
    // Appending needs the current value: only through readText, so a sensitive field is never read – appending to it without the
    // editing command is unsupported (S29a review).
    const before = replace ? '' : readText(control);
    if (before === undefined) {
      return false;
    }

    // The prototype's own accessor with the element as receiver: an instance property a page framework installed is bypassed.
    const proto = control instanceof HTMLInputElement ? HTMLInputElement.prototype : HTMLTextAreaElement.prototype;
    if (!Reflect.set(proto, 'value', before + text, control)) {
      return false;
    }
  } else if (element instanceof HTMLElement && element.isContentEditable) {
    if (replace) {
      element.textContent = text;
    } else {
      element.append(text);
    }
  } else {
    return false;
  }

  element.dispatchEvent(new InputEvent('input', { bubbles: true, composed: true, inputType: 'insertText' }));
  element.dispatchEvent(new Event('change', { bubbles: true }));
  return true;
}
