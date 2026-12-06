import { isContentRequest, type ContentRequest, type HitReply, type SnapshotReply } from '../shared/messages.ts';
import { FrameLinks, NodeTable, hitTest, metrics, snapshot } from './dom.ts';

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

  window.addEventListener('message', (event) => {
    links.onMessage(event, document);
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

  async function handle(request: ContentRequest): Promise<SnapshotReply | HitReply | boolean> {
    switch (request.uix) {
      case 'prepare':
        links.prepare(request.nonce);
        return true;
      case 'announce':
        // Introduce this frame to the parent's content script; only the nonce and the frame id travel.
        if (window.parent !== window) {
          window.parent.postMessage({ uixNonce: request.nonce, uixFrameId: request.frameId }, '*');
        }

        return true;
      case 'snapshot': {
        await links.waitFor(request.expectChildren, 300);
        const result = snapshot(document, table, links, Math.max(1, request.maxNodes));
        return { url: location.href, metrics: metrics(window), nodes: result.nodes, truncated: result.truncated };
      }
      case 'hitTest':
        return hitTest(document, table, links, request.x, request.y);
    }
  }
}
