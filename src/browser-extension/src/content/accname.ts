import { isSensitive } from './sensitive.ts';

/**
 * Documented approximation of accname-1.2 and html-aam (SPEC-PHASE6 §6.1): the extension has no accessibility API, so `name` and
 * `axrole` are computed from the DOM. Order for `name`: `aria-labelledby`, `aria-label`, `label[for]`/enclosing `label`
 * (embedded controls left out), `alt`, button-like `input` values, element-specific captions (`legend`, `figcaption`,
 * `caption`), text content for roles that take their name from content, `placeholder`, `title`. Values of sensitive fields are never
 * part of a name. Deviations from Chromium's own names are measured by AK-W3.
 */

const MaxName = 400;

/** Roles whose name comes from their content (accname 1.2 §4.3.2 "name from content"), as implicit or explicit role. */
const nameFromContent = new Set([
  'button', 'cell', 'checkbox', 'columnheader', 'gridcell', 'heading', 'link', 'menuitem', 'menuitemcheckbox', 'menuitemradio',
  'option', 'radio', 'row', 'rowheader', 'switch', 'tab', 'tooltip', 'treeitem',
]);

/** Implicit ARIA roles (html-aam, subset), keyed by tag; inputs and context-dependent tags are handled in code. */
const implicitRoles: Record<string, string> = {
  article: 'article', aside: 'complementary', button: 'button', datalist: 'listbox', dd: 'definition', details: 'group',
  dialog: 'dialog', dl: 'list', dt: 'term', fieldset: 'group', figure: 'figure', form: 'form', h1: 'heading', h2: 'heading',
  h3: 'heading', h4: 'heading', h5: 'heading', h6: 'heading', hr: 'separator', li: 'listitem', main: 'main', math: 'math',
  menu: 'list', meter: 'meter', nav: 'navigation', ol: 'list', optgroup: 'group', option: 'option', output: 'status',
  progress: 'progressbar', search: 'search', summary: 'button', table: 'table', tbody: 'rowgroup', textarea: 'textbox',
  tfoot: 'rowgroup', thead: 'rowgroup', tr: 'row', ul: 'list', p: 'paragraph', blockquote: 'blockquote', code: 'code',
  em: 'emphasis', strong: 'strong', del: 'deletion', ins: 'insertion', sub: 'subscript', sup: 'superscript', time: 'time',
  caption: 'caption', label: 'LabelText', iframe: 'Iframe', div: 'generic', span: 'generic', b: 'generic', i: 'generic',
  u: 'generic', s: 'generic', small: 'generic', q: 'generic', pre: 'generic', address: 'group', legend: 'legend', svg: 'graphics-document',
};

/** The `axrole` of an element: the first token of `role`, else the implicit role, else empty. */
export function axRole(element: Element): string {
  const explicit = (element.getAttribute('role') ?? '').trim().split(/\s+/)[0];
  if (explicit) {
    return explicit.toLowerCase();
  }

  const tag = element.localName;
  switch (tag) {
    case 'a':
    case 'area':
      return element.hasAttribute('href') ? 'link' : 'generic';
    case 'img':
      return element.getAttribute('alt') === '' ? 'none' : 'image';
    case 'input':
      return inputRole(element);
    case 'select':
      return element.hasAttribute('multiple') || Number(element.getAttribute('size') ?? '0') > 1 ? 'listbox' : 'combobox';
    case 'section':
      return element.hasAttribute('aria-label') || element.hasAttribute('aria-labelledby') ? 'region' : 'generic';
    case 'header':
      return isScoped(element) ? 'generic' : 'banner';
    case 'footer':
      return isScoped(element) ? 'generic' : 'contentinfo';
    case 'th':
      return element.getAttribute('scope') === 'row' ? 'rowheader' : 'columnheader';
    case 'td':
      return 'cell';
    default:
      return implicitRoles[tag] ?? '';
  }
}

function inputRole(element: Element): string {
  const type = (element.getAttribute('type') ?? 'text').trim().toLowerCase();
  switch (type) {
    case 'button':
    case 'submit':
    case 'reset':
    case 'image':
      return 'button';
    case 'checkbox':
      return 'checkbox';
    case 'radio':
      return 'radio';
    case 'range':
      return 'slider';
    case 'number':
      return 'spinbutton';
    case 'search':
      return element.hasAttribute('list') ? 'combobox' : 'searchbox';
    case 'hidden':
      return '';
    case 'email':
    case 'tel':
    case 'text':
    case 'url':
    case 'password':
    case '':
      return element.hasAttribute('list') ? 'combobox' : 'textbox';
    default:
      return 'textbox';
  }
}

/** `header`/`footer` inside sectioning content are not landmarks. */
function isScoped(element: Element): boolean {
  for (let p = element.parentElement; p; p = p.parentElement) {
    if (['article', 'aside', 'main', 'nav', 'section'].includes(p.localName)) {
      return true;
    }
  }

  return false;
}

/** The accessible name approximation; `undefined` if empty. */
export function accessibleName(element: Element): string | undefined {
  const name = collapse(computeName(element, true));
  return name.length === 0 ? undefined : name.length > MaxName ? name.slice(0, MaxName) : name;
}

function computeName(element: Element, root: boolean): string {
  if (root) {
    const labelledBy = element.getAttribute('aria-labelledby');
    if (labelledBy) {
      const scope = element.getRootNode() as Document | ShadowRoot;
      const parts = labelledBy
        .split(/\s+/)
        .map((id) => (id ? scope.getElementById(id) : null))
        .filter((e): e is HTMLElement => e !== null)
        .map((e) => collapse(contentText(e, 0)));
      const joined = collapse(parts.join(' '));
      if (joined) {
        return joined;
      }
    }
  }

  const ariaLabel = element.getAttribute('aria-label');
  if (ariaLabel && ariaLabel.trim()) {
    return ariaLabel;
  }

  const tag = element.localName;
  if (isLabelable(element)) {
    const type = (element.getAttribute('type') ?? '').toLowerCase();
    if (tag === 'input' && (type === 'button' || type === 'submit' || type === 'reset')) {
      // the value attribute of a button-like input is its caption (never a secret field)
      return element.getAttribute('value') ?? (type === 'submit' ? 'Submit' : type === 'reset' ? 'Reset' : '');
    }

    if (tag === 'input' && type === 'image') {
      return element.getAttribute('alt') ?? element.getAttribute('value') ?? 'Submit';
    }

    const fromLabels = labelText(element);
    if (fromLabels) {
      return fromLabels;
    }
  }

  if (tag === 'img' || tag === 'area') {
    const alt = element.getAttribute('alt');
    if (alt && alt.trim()) {
      return alt;
    }
  }

  const caption = captionText(element);
  if (caption) {
    return caption;
  }

  const role = axRole(element);
  if (nameFromContent.has(role) || (role === '' && tag === 'a')) {
    const text = collapse(contentText(element, 0));
    if (text) {
      return text;
    }
  }

  const placeholder = element.getAttribute('placeholder') ?? element.getAttribute('aria-placeholder');
  if (placeholder && placeholder.trim() && (tag === 'input' || tag === 'textarea' || element.hasAttribute('aria-placeholder'))) {
    return placeholder;
  }

  return element.getAttribute('title') ?? '';
}

function isLabelable(element: Element): boolean {
  return ['input', 'select', 'textarea', 'meter', 'output', 'progress', 'button'].includes(element.localName);
}

/** Text of the `label`s of a labelable element (`label[for]` in the same tree scope, enclosing `label`), controls left out. */
function labelText(element: Element): string {
  const labels = new Set<Element>();
  const id = element.getAttribute('id');
  if (id) {
    const scope = element.getRootNode() as Document | ShadowRoot;
    for (const label of scope.querySelectorAll('label[for]')) {
      if (label.getAttribute('for') === id) {
        labels.add(label);
      }
    }
  }

  for (let p = element.parentElement; p; p = p.parentElement) {
    if (p.localName === 'label') {
      labels.add(p);
      break;
    }
  }

  return collapse([...labels].map((l) => contentText(l, 0, element)).join(' '));
}

function captionText(element: Element): string {
  const child = { fieldset: 'legend', figure: 'figcaption', table: 'caption' }[element.localName];
  if (!child) {
    return '';
  }

  for (const c of element.children) {
    if (c.localName === child) {
      return collapse(contentText(c, 0));
    }
  }

  return '';
}

/**
 * Text of an element's subtree for names: text nodes, `alt` of images, names of embedded elements with `aria-label`; hidden
 * subtrees (`hidden`, `aria-hidden="true"`, `display: none`) and `skip` (the labelled control itself) are left out. Form controls
 * inside a label contribute nothing: their value would be content of the page, and secret fields must never be read.
 */
function contentText(node: Node, depth: number, skip?: Element): string {
  if (depth > 32) {
    return '';
  }

  if (node.nodeType === Node.TEXT_NODE) {
    return node.textContent ?? '';
  }

  if (node.nodeType !== Node.ELEMENT_NODE) {
    return '';
  }

  const element = node as Element;
  if (element === skip || isHidden(element) || isSensitive(element)) {
    return '';
  }

  const tag = element.localName;
  if (tag === 'script' || tag === 'style' || tag === 'template' || tag === 'input' || tag === 'select' || tag === 'textarea') {
    return '';
  }

  if (depth > 0) {
    const label = element.getAttribute('aria-label');
    if (label && label.trim()) {
      return ` ${label} `;
    }
  }

  if (tag === 'img') {
    return element.getAttribute('alt') ?? '';
  }

  if (tag === 'br') {
    return ' ';
  }

  let text = '';
  for (const child of element.childNodes) {
    text += contentText(child, depth + 1, skip);
  }

  return isBlock(element) ? ` ${text} ` : text;
}

function isHidden(element: Element): boolean {
  if (element.hasAttribute('hidden') || element.getAttribute('aria-hidden') === 'true') {
    return true;
  }

  return element instanceof HTMLElement && element.getClientRects().length === 0 && getComputedStyle(element).display === 'none';
}

function isBlock(element: Element): boolean {
  return ['div', 'p', 'li', 'section', 'article', 'header', 'footer', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'td', 'th', 'tr', 'ul', 'ol'].includes(element.localName);
}

export function collapse(text: string): string {
  return text.replace(/\s+/g, ' ').trim();
}
