import type { ActReply, ContentRequest, HitReply, LinkReply, SnapshotReply, StateReply } from '../shared/messages.ts';
import { isContentRequest } from '../shared/messages.ts';
import { act, readState } from './actions.ts';
import { NodeTable, frameElements, hitTest, metrics, snapshot } from './dom.ts';
import { FrameLinks, tokenFromParent } from './frames.ts';

/**
 * Content script (isolated world), injected on demand into every frame (SPEC-PHASE6 §5.3). Idempotent: a second injection finds the
 * marker and leaves the first instance alone (its node table must survive). Accepts only the fixed requests of
 * `shared/messages.ts` from this extension's service worker; never runs code from a message (invariant 24).
 */

const marker = Symbol.for('uix.content.v1');
const scope = globalThis as unknown as Record<symbol, boolean | undefined>;

if (!scope[marker]) {
  scope[marker] = true;
  const table = new NodeTable();
  const links = new FrameLinks();

  // Handshake step 2 (frames.ts): a token from the parent window goes to the service worker, which learns this frame's identity
  // from the browser (`sender`), never from the page.
  window.addEventListener('message', (event) => {
    const token = tokenFromParent(event, window.parent, window);
    if (token !== undefined) {
      chrome.runtime.sendMessage({ uix: 'frameToken', token }).catch(() => undefined);
    }
  });

  chrome.runtime.onMessage.addListener((message: unknown, sender, sendResponse: (reply: unknown) => void) => {
    // Only the service worker of this extension (no tab = not another content script or a page).
    if (sender.id !== chrome.runtime.id || sender.tab !== undefined || !isContentRequest(message)) {
      return false;
    }

    void handle(message).then(sendResponse, () => {
      sendResponse(null);
    });
    return true; // async answer
  });

  async function handle(request: ContentRequest): Promise<LinkReply | SnapshotReply | HitReply | StateReply | ActReply | boolean> {
    switch (request.uix) {
      case 'link':
        return {
          tokens: links.begin(request.handshake, frameElements(document), (element, token) => {
            const child = (element as HTMLIFrameElement).contentWindow;
            if (child === null) {
              return false;
            }

            child.postMessage({ uixLinkToken: token }, '*');
            return true;
          }),
        };
      case 'bind':
        links.bind(request.handshake, request.links);
        return true;
      case 'snapshot': {
        const result = snapshot(document, table, links, Math.max(1, request.maxNodes));
        return { url: location.href, metrics: metrics(window), nodes: result.nodes, truncated: result.truncated };
      }
      case 'hitTest':
        return hitTest(document, table, links, request.x, request.y);
      case 'state':
        return readState(table, request.index);
      case 'act':
        return act(table, request);
    }
  }
}
