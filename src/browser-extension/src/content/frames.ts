import type { FrameLink } from '../shared/messages.ts';
import { TokenPattern } from '../shared/messages.ts';

/**
 * Frame handshake, content-script side (SPEC-PHASE6 §5.3, hardened in S29a). `chrome.runtime.getFrameId` does not exist in
 * Chromium, so which `iframe` element shows which frame is established like this:
 *
 * 1. `link`: the parent's content script creates a fresh one-time token per frame element (random, 128 bit) and posts it into that
 *    element's child window (`contentWindow.postMessage`). It answers the tokens to the service worker.
 * 2. The child's content script accepts a token only from `event.source === window.parent` and reports it to the service worker
 *    with `runtime.sendMessage`; the browser stamps the report with the child's `frameId` and `documentId` (`sender`), which no page
 *    can forge.
 * 3. `bind`: the service worker confirms a token only if exactly one child frame of this parent reported it and that frame reported
 *    no other token of the handshake; the parent then links the element to that frame id. Tokens are used once.
 *
 * A page never chooses a frame id, and a frame of another site never lends its identity to the page: suppressing or duplicating a
 * token leaves the frame unlinked (skipped). The one exception SPEC-PHASE6 §5.3 accepts: a page whose child frames are its own
 * (same origin, scriptable from the parent's realm) can hand a token from one of them to a sibling and so swap the geometry of
 * its own frames – it could move its own content anyway. Actions stay bound to the browser's frame id and URLs (`allowedOrigins`).
 */
export class FrameLinks {
  private links = new WeakMap<Element, number>();
  private readonly pending = new Map<string, Map<string, Element>>();
  private readonly random: () => string;

  constructor(random: () => string = randomToken) {
    this.random = random;
  }

  /** Step 1: a token per element whose child window could be posted to. Keeps at most four handshakes in flight. */
  begin(handshake: string, elements: Iterable<Element>, post: (element: Element, token: string) => boolean): string[] {
    const tokens = new Map<string, Element>();
    for (const element of elements) {
      const token = this.random();
      if (post(element, token)) {
        tokens.set(token, element);
      }
    }

    this.pending.delete(handshake);
    this.pending.set(handshake, tokens);
    for (const old of this.pending.keys()) {
      if (this.pending.size <= 4) {
        break;
      }

      this.pending.delete(old);
    }

    return [...tokens.keys()];
  }

  /** Step 3: replaces all links by the confirmed ones of this handshake (unknown tokens are ignored); the tokens expire. */
  bind(handshake: string, confirmed: readonly FrameLink[]): number {
    const tokens = this.pending.get(handshake);
    this.pending.delete(handshake);
    if (tokens === undefined) {
      return 0;
    }

    const next = new WeakMap<Element, number>();
    let count = 0;
    for (const { token, frameId } of confirmed) {
      const element = tokens.get(token);
      if (element !== undefined && Number.isInteger(frameId) && frameId > 0) {
        next.set(element, frameId);
        count++;
      }
    }

    this.links = next;
    return count;
  }

  frameIdOf(element: Element): number | undefined {
    return this.links.get(element);
  }
}

/** Step 2, child side: the token of a `message` event, if it comes from the parent window itself; else `undefined`. */
export function tokenFromParent(event: { source: unknown; data: unknown }, parent: unknown, self: unknown): string | undefined {
  if (parent === self || event.source === null || event.source !== parent) {
    return undefined;
  }

  const data = event.data;
  if (typeof data !== 'object' || data === null || !('uixLinkToken' in data) || typeof data.uixLinkToken !== 'string') {
    return undefined;
  }

  return TokenPattern.test(data.uixLinkToken) ? data.uixLinkToken : undefined;
}

/** 128 random bits as 32 hex digits (`crypto.getRandomValues` works in insecure contexts too, unlike `randomUUID`). */
export function randomToken(): string {
  const bytes = new Uint8Array(16);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
}
