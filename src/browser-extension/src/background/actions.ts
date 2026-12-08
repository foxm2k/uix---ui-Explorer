import type {
  ActClickParams,
  ActFocusParams,
  ActResult,
  ActScrollParams,
  ActSelectParams,
  ActTypeParams,
  BridgeTarget,
  DomStateParams,
  DomStateResult,
} from '../generated/bridge.ts';
import { BridgeErrorCodes } from '../generated/bridge.ts';
import type { ActRequest } from '../shared/messages.ts';
import type { BrowserApi, FrameInfo } from './api.ts';
import { BridgeError, FrameTimeoutMs, TimedOut, bounded, isStalled, notResponding } from './commands.ts';

/**
 * `dom.state` and `act.*` (SPEC-PHASE6 §9, S29a). `act.*` reach this module only if the daemon said `actions: true` in its hello
 * (`rpc.ts`). Before every action the service worker checks, from the browser's own view (`webNavigation`, not the page), that the
 * tab and the frame still show the documents and URLs the daemon's guard approved; then it sends the request to exactly that
 * document. Nothing here retries an action.
 */

/** How long an action may take in the page before the extension stops waiting (the daemon decides earlier, SPEC-PHASE4 §4.5). */
export const ActTimeoutMs = 10_000;

type Frames = { frame: FrameInfo; top: FrameInfo };

async function framesOf(api: BrowserApi, target: BridgeTarget): Promise<Frames> {
  const tab = await api.getTab(target.tabId);
  if (tab === undefined) {
    throw new BridgeError(BridgeErrorCodes.TabGone, `Tab ${target.tabId} is closed.`);
  }

  const frames = (await api.getAllFrames(target.tabId)) ?? [];
  const frame = frames.find((f) => f.frameId === target.frameId);
  const top = frames.find((f) => f.frameId === 0);
  if (frame === undefined || top === undefined || frame.documentId !== target.documentId) {
    throw new BridgeError(BridgeErrorCodes.DocumentChanged, 'The frame no longer shows the document of the element.');
  }

  return { frame, top };
}

/** `act.*`: the documents and URLs (browser side) must be exactly the approved ones, and the user's site grant must still stand. */
async function approvedFrames(api: BrowserApi, target: BridgeTarget): Promise<Frames> {
  const frames = await framesOf(api, target);
  if (
    target.topDocumentId === undefined ||
    target.frameUrl === undefined ||
    target.topUrl === undefined ||
    frames.top.documentId !== target.topDocumentId ||
    frames.frame.url !== target.frameUrl ||
    frames.top.url !== target.topUrl
  ) {
    throw new BridgeError(BridgeErrorCodes.DocumentChanged, 'The tab or the frame navigated since the action was approved.');
  }

  if (!(await api.hasSiteAccess(frames.frame.url)) || !(await api.hasSiteAccess(frames.top.url))) {
    throw new BridgeError(BridgeErrorCodes.NoSiteAccess, 'No site access granted to the Uix extension for this page.');
  }

  return frames;
}

/** `dom.state`: a pure read in the element's frame. */
export async function domState(api: BrowserApi, params: DomStateParams): Promise<DomStateResult> {
  const { target } = params;
  const { frame } = await framesOf(api, target);
  let reply: unknown;
  try {
    reply = await bounded(api, target.tabId, frame, FrameTimeoutMs, () => api.sendToFrame(target.tabId, frame, { uix: 'state', index: target.index }));
  } catch {
    return { found: false }; // no content script in this document (the daemon's snapshot is older than the document)
  }

  if (reply === TimedOut) {
    throw notResponding(target.tabId);
  }

  if (!isStateReply(reply) || !reply.found) {
    return { found: false };
  }

  return {
    found: true,
    enabled: reply.enabled === true,
    editable: reply.editable === true,
    focusable: reply.focusable === true,
    focused: reply.focused === true,
    sensitive: reply.sensitive === true,
  };
}

/**
 * Whether `tabs.sendMessage` failed because the message never reached a listener (Chromium: "Could not establish connection.
 * Receiving end does not exist.", or the frame/tab is gone) – as opposed to a channel that closed after the listener got it.
 */
function noReceiver(error: unknown): boolean {
  const message = error instanceof Error ? error.message : '';
  return /Could not establish connection|Receiving end does not exist|No frame with id|No tab with id/i.test(message);
}

async function act(api: BrowserApi, target: BridgeTarget, request: ActRequest): Promise<ActResult> {
  const { frame } = await approvedFrames(api, target);
  if (isStalled(api, target.tabId, frame)) {
    throw new BridgeError(BridgeErrorCodes.NotDelivered, 'The frame did not answer an earlier message; the action was not sent.');
  }

  let reply: unknown;
  try {
    reply = await bounded(api, target.tabId, frame, ActTimeoutMs, () => api.sendToFrame(target.tabId, frame, request));
  } catch (error) {
    if (noReceiver(error)) {
      // No receiver in this document (never injected, or it navigated between the check and the send): nothing ran.
      throw new BridgeError(BridgeErrorCodes.NotDelivered, 'The page did not take the action; nothing was done.');
    }

    // The message arrived, but the channel closed before the answer (e.g. the click itself navigated the frame): it may have run.
    throw new BridgeError(BridgeErrorCodes.Timeout, 'The page did not confirm the action; it may have been carried out.');
  }

  if (reply === TimedOut) {
    throw new BridgeError(BridgeErrorCodes.Timeout, 'The page did not confirm the action in time; it may have been carried out.');
  }

  if (!isActReply(reply)) {
    throw new BridgeError(BridgeErrorCodes.Refused, 'The page could not complete the action; it may have been carried out in part.');
  }

  // Only the known fields go to the daemon.
  return {
    outcome: reply.outcome,
    ...(typeof reply.verified === 'boolean' ? { verified: reply.verified } : {}),
    ...(reply.fallback === true ? { fallback: true } : {}),
    ...(reply.scrolled === true ? { scrolled: true } : {}),
  };
}

export function actClick(api: BrowserApi, p: ActClickParams): Promise<ActResult> {
  return act(api, p.target, {
    uix: 'act',
    action: 'click',
    index: p.target.index,
    button: p.button ?? 'left',
    clickCount: p.clickCount ?? 1,
    ctrl: p.ctrl ?? false,
    shift: p.shift ?? false,
    alt: p.alt ?? false,
    ...(p.offsetX !== undefined ? { offsetX: p.offsetX } : {}),
    ...(p.offsetY !== undefined ? { offsetY: p.offsetY } : {}),
  });
}

export function actType(api: BrowserApi, p: ActTypeParams): Promise<ActResult> {
  return act(api, p.target, { uix: 'act', action: 'type', index: p.target.index, text: p.text, replace: p.replace ?? true, sensitive: p.sensitive ?? false });
}

export function actSelect(api: BrowserApi, p: ActSelectParams): Promise<ActResult> {
  return act(api, p.target, { uix: 'act', action: 'select', index: p.target.index, additive: p.additive ?? false });
}

export function actFocus(api: BrowserApi, p: ActFocusParams): Promise<ActResult> {
  return act(api, p.target, { uix: 'act', action: 'focus', index: p.target.index });
}

export function actScroll(api: BrowserApi, p: ActScrollParams): Promise<ActResult> {
  return act(api, p.target, { uix: 'act', action: 'scroll', index: p.target.index });
}

const outcomes = new Set(['done', 'gone', 'notVisible', 'occluded', 'notEnabled', 'notEditable', 'notFound', 'unsupported', 'sensitive']);

function isActReply(value: unknown): value is ActResult {
  return typeof value === 'object' && value !== null && 'outcome' in value && typeof value.outcome === 'string' && outcomes.has(value.outcome);
}

function isStateReply(value: unknown): value is DomStateResult {
  return typeof value === 'object' && value !== null && 'found' in value && typeof value.found === 'boolean';
}
