import type {
  BridgeFrame,
  DomHitTestParams,
  DomHitTestResult,
  DomSnapshotParams,
  DomSnapshotResult,
  TabsListResult,
} from '../generated/bridge.ts';
import { BridgeErrorCodes } from '../generated/bridge.ts';
import type { HitReply, LinkReply, SnapshotReply } from '../shared/messages.ts';
import type { BrowserApi, FrameInfo } from './api.ts';
import type { FrameTokenInbox } from './frameTokens.ts';

/** A bridge error with its code (answered as JSON-RPC error; the message never contains page content). */
export class BridgeError extends Error {
  readonly code: number;

  constructor(code: number, message: string) {
    super(message);
    this.code = code;
  }
}

export const DefaultMaxNodes = 20000;
const MaxFrameDepth = 16;

/** `tabs.list`: tabs and windows in Chromium's DIP coordinates (the daemon maps them to render widgets, SPEC-PHASE6 §7). */
export async function tabsList(api: BrowserApi): Promise<TabsListResult> {
  const [tabs, windows] = await Promise.all([api.queryTabs(), api.getWindows()]);
  return {
    tabs: tabs.map((t) => ({
      tabId: t.id,
      windowId: t.windowId,
      active: t.active,
      url: t.url,
      title: t.title,
      ...(t.width !== undefined ? { width: t.width } : {}),
      ...(t.height !== undefined ? { height: t.height } : {}),
      discarded: t.discarded,
    })),
    windows: windows.map((w) => ({
      windowId: w.id,
      ...(w.left !== undefined ? { left: w.left } : {}),
      ...(w.top !== undefined ? { top: w.top } : {}),
      ...(w.width !== undefined ? { width: w.width } : {}),
      ...(w.height !== undefined ? { height: w.height } : {}),
      ...(w.state !== undefined ? { state: w.state } : {}),
      focused: w.focused,
    })),
  };
}

/** How long one frame may take to take the content script or answer a short message (SPEC-PHASE6 §6.3). */
export const FrameTimeoutMs = 500;
/** How long one frame may take for its snapshot. */
export const SnapshotTimeoutMs = 1200;
export const TimedOut = Symbol('timed out');

/**
 * Frames that did not answer in time, per API instance, until the late call settles: a hung renderer gets no new messages piled up
 * (each would run when it recovers) and is reported as not responding at once.
 */
const stalled = new WeakMap<BrowserApi, Set<string>>();

/** Whether a frame still owes the answer to an earlier message (it gets no new one until then). */
export function isStalled(api: BrowserApi, tabId: number, frame: FrameInfo): boolean {
  return stalled.get(api)?.has(`${tabId}:${frame.frameId}:${frame.documentId ?? ''}`) ?? false;
}

/** Runs `op` for a frame with a deadline; `TimedOut` if it does not settle in time or the frame is still stalled from before. */
export async function bounded<T>(api: BrowserApi, tabId: number, frame: FrameInfo, ms: number, op: () => Promise<T>): Promise<T | typeof TimedOut> {
  let set = stalled.get(api);
  if (set === undefined) {
    set = new Set();
    stalled.set(api, set);
  }

  const key = `${tabId}:${frame.frameId}:${frame.documentId ?? ''}`;
  if (set.has(key)) {
    return TimedOut;
  }

  const call = op();
  let timer: ReturnType<typeof setTimeout> | undefined;
  const deadline = new Promise<typeof TimedOut>((resolve) => {
    timer = setTimeout(() => {
      resolve(TimedOut);
    }, ms);
  });
  try {
    const winner = await Promise.race([call.then((value) => ({ value })), deadline]);
    if (winner === TimedOut) {
      const late = set;
      late.add(key);
      call.then(
        () => late.delete(key),
        () => late.delete(key),
      );
      return TimedOut;
    }

    return winner.value;
  } finally {
    clearTimeout(timer);
  }
}

export function notResponding(tabId: number): BridgeError {
  return new BridgeError(BridgeErrorCodes.Timeout, `The page in tab ${tabId} is not responding.`);
}

/**
 * Frames that may be read: the tab's frames from `webNavigation` (browser-side URLs and document ids) into which the content script
 * could be injected, each with its own deadline (a hung cross-site frame costs only itself). Throws `TabGone` for a closed tab and
 * `Timeout` if the main frame does not answer. Returns the reason instead of frames if the main frame cannot be read.
 */
async function readableFrames(api: BrowserApi, tabId: number): Promise<{ frames: FrameInfo[]; injected: Set<number>; skipped: string[]; reason?: string }> {
  const none = { frames: [], injected: new Set<number>(), skipped: [] };
  const tab = await api.getTab(tabId);
  if (tab === undefined) {
    throw new BridgeError(BridgeErrorCodes.TabGone, `Tab ${tabId} is closed.`);
  }

  if (tab.discarded) {
    return { ...none, reason: 'the tab is discarded (not loaded)' };
  }

  const frames = (await api.getAllFrames(tabId)) ?? [];
  const main = frames.find((f) => f.frameId === 0);
  if (main === undefined) {
    return { ...none, reason: 'the tab has no document' };
  }

  if (!(await api.hasSiteAccess(main.url))) {
    return { ...none, reason: 'no site access granted to the Uix extension (grant it in the extension popup)' };
  }

  const injected = new Set<number>();
  const skipped: string[] = [];
  const outcomes = await Promise.all(
    frames.map(async (f) => {
      try {
        const done = await bounded(api, tabId, f, FrameTimeoutMs, () => api.injectContentScript(tabId, f));
        if (done === TimedOut) {
          return 'timeout' as const;
        }

        injected.add(f.frameId);
        return 'ok' as const;
      } catch {
        return 'refused' as const; // no site access for this frame's origin, not scriptable, or it navigated meanwhile
      }
    }),
  );
  const mainOutcome = outcomes[frames.indexOf(main)];
  if (mainOutcome === 'timeout') {
    throw notResponding(tabId);
  }

  if (mainOutcome === 'refused') {
    return { ...none, reason: 'the page cannot be scripted by extensions (browser or store page, PDF viewer, …)' };
  }

  frames.forEach((f, i) => {
    if (outcomes[i] === 'timeout') {
      skipped.push(`web frame ${f.url} (not responding)`);
    }
  });
  return { frames, injected, skipped };
}

/** How long the snapshot waits for child frames to report their handshake tokens. */
export const LinkWaitMs = 300;

/**
 * `dom.snapshot`: every readable frame of the tab. Frame elements are linked to their child frames by the handshake (SPEC-PHASE6
 * §5.3, `content/frames.ts`, `frameTokens.ts`): every frame posts a one-time token into each of its frame elements, the children
 * report them with the identity the browser gives them, and only unambiguous links are bound; then each frame takes its snapshot.
 * Messages go to the frame's document only, so a frame that navigated meanwhile is skipped instead of reporting the new document's
 * nodes under the old document id.
 */
export async function domSnapshot(api: BrowserApi, params: DomSnapshotParams, inbox: FrameTokenInbox): Promise<DomSnapshotResult> {
  const tabId = params.tabId;
  const { frames, injected, skipped, reason } = await readableFrames(api, tabId);
  if (reason !== undefined) {
    return { tabId, frames: [], skipped: [reason], truncated: false };
  }

  const handshake = api.randomId();
  const reachable = new Set<number>();
  const silent = new Set<number>();
  const issued = new Map<number, string[]>();
  await Promise.all(
    frames
      .filter((f) => injected.has(f.frameId))
      .map(async (f) => {
        try {
          const answer = await bounded(api, tabId, f, FrameTimeoutMs, () => api.sendToFrame(tabId, f, { uix: 'link', handshake }));
          if (answer === TimedOut) {
            silent.add(f.frameId);
          } else if (isLinkReply(answer)) {
            reachable.add(f.frameId);
            if (answer.tokens.length > 0) {
              issued.set(f.frameId, answer.tokens);
            }
          }
        } catch {
          // the frame navigated or its content script is gone
        }
      }),
  );
  if (silent.has(0)) {
    throw notResponding(tabId);
  }

  const children = frames.filter((c) => c.frameId !== 0 && reachable.has(c.frameId) && issued.has(c.parentFrameId)).map((c) => c.frameId);
  await inbox.waitFor(tabId, [...issued.values()].flat(), children, LinkWaitMs);
  const confirmed = inbox.resolve(tabId, issued, frames);
  await Promise.all(
    frames
      .filter((f) => confirmed.has(f.frameId))
      .map((parent) =>
        bounded(api, tabId, parent, FrameTimeoutMs, () =>
          api.sendToFrame(tabId, parent, { uix: 'bind', handshake, links: confirmed.get(parent.frameId) ?? [] }),
        ).catch(() => undefined),
      ),
  );

  let budget = Math.max(1, params.maxNodes ?? DefaultMaxNodes);
  let truncated = false;
  const result: BridgeFrame[] = [];
  for (const frame of orderByDepth(frames)) {
    if (!reachable.has(frame.frameId)) {
      if (silent.has(frame.frameId)) {
        skipped.push(`web frame ${frame.url} (not responding)`);
      } else if (injected.has(frame.frameId) || !skipped.some((s) => s.startsWith(`web frame ${frame.url} `))) {
        skipped.push(`web frame ${frame.url} (no site access or not scriptable)`);
      }

      continue;
    }

    if (budget <= 0) {
      truncated = true;
      break;
    }

    let reply: SnapshotReply | null | typeof TimedOut;
    try {
      reply = (await bounded(api, tabId, frame, SnapshotTimeoutMs, () =>
        api.sendToFrame(tabId, frame, { uix: 'snapshot', maxNodes: budget }),
      )) as SnapshotReply | null | typeof TimedOut;
    } catch {
      reply = null;
    }

    if (reply === TimedOut && frame.frameId === 0) {
      throw notResponding(tabId);
    }

    if (reply === null || reply === TimedOut || !Array.isArray(reply.nodes)) {
      skipped.push(`web frame ${frame.url} (not responding)`);
      continue;
    }

    budget -= reply.nodes.length;
    truncated ||= reply.truncated;
    result.push({
      frameId: frame.frameId,
      parentFrameId: frame.parentFrameId,
      documentId: frame.documentId ?? '',
      url: frame.url,
      metrics: reply.metrics,
      nodes: reply.nodes,
    });
  }

  return { tabId, frames: result, ...(skipped.length > 0 ? { skipped } : {}), truncated };
}

/** Frames ordered parent before child (main frame first); frames nested deeper than 16 levels are left out. */
function orderByDepth(frames: FrameInfo[]): FrameInfo[] {
  const byId = new Map(frames.map((f) => [f.frameId, f]));
  const depth = (f: FrameInfo): number => {
    let d = 0;
    for (let p = byId.get(f.parentFrameId); p !== undefined && d <= MaxFrameDepth; p = byId.get(p.parentFrameId)) {
      d++;
    }

    return d;
  };
  return frames
    .map((f) => ({ f, d: depth(f) }))
    .filter((x) => x.d <= MaxFrameDepth)
    .sort((a, b) => a.d - b.d || a.f.frameId - b.f.frameId)
    .map((x) => x.f);
}

/** `dom.hitTest`: from the main frame down through linked child frames (CSS pixels of the main viewport). */
export async function domHitTest(api: BrowserApi, params: DomHitTestParams): Promise<DomHitTestResult> {
  const tabId = params.tabId;
  const { frames, injected, reason } = await readableFrames(api, tabId);
  if (reason !== undefined) {
    return { frameId: -1, index: -1 };
  }

  let frame = frames.find((f) => f.frameId === 0);
  let x = params.x;
  let y = params.y;
  for (let depth = 0; depth <= MaxFrameDepth && frame !== undefined && injected.has(frame.frameId); depth++) {
    const current: FrameInfo = frame;
    let reply: HitReply | null | typeof TimedOut;
    try {
      reply = (await bounded(api, tabId, current, FrameTimeoutMs, () => api.sendToFrame(tabId, current, { uix: 'hitTest', x, y }))) as HitReply | null | typeof TimedOut;
    } catch {
      reply = null;
    }

    if (reply === TimedOut && current.frameId === 0) {
      throw notResponding(tabId);
    }

    if (reply === null || reply === TimedOut || reply.kind === 'none') {
      return { frameId: -1, index: -1 };
    }

    if (reply.kind === 'element') {
      return { frameId: current.frameId, index: reply.index, ...(current.documentId !== undefined ? { documentId: current.documentId } : {}) };
    }

    const child = reply.frameId;
    frame = frames.find((f) => f.frameId === child);
    x = reply.x;
    y = reply.y;
  }

  return { frameId: -1, index: -1 };
}

function isLinkReply(value: unknown): value is LinkReply {
  return typeof value === 'object' && value !== null && 'tokens' in value && Array.isArray(value.tokens) && value.tokens.every((t) => typeof t === 'string');
}
