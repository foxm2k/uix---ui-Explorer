import { BRIDGE_REQUESTS, BridgeErrorCodes, type BridgeRequest, type DaemonHello } from '../generated/bridge.ts';
import { BridgeError } from './commands.ts';

/**
 * JSON-RPC 2.0 on the native port (SPEC-PHASE6 §5.4). The daemon calls, the extension answers. Only the fixed request list
 * `BRIDGE_REQUESTS` is served; everything else is `UnknownMethod` (invariant 24). Parameters are checked here, before any handler
 * runs. Results larger than one Native Messaging message are sent in `chunk` pieces that the native host reassembles.
 */

export type Handlers = { [M in BridgeRequest]: (params: Record<string, unknown>) => Promise<unknown> };

export interface Outgoing {
  send(message: object): void;
}

/** Characters per chunk: at most 3 UTF-8 bytes per UTF-16 unit keeps a piece below 8 MiB (host limit). */
export const ChunkChars = 2_000_000;

/** Prefix of the commands that change a page (`act.*`). */
export const ActionPrefix = 'act.';

export interface RpcState {
  daemonHello: DaemonHello | undefined;
  /** Counts `host.daemonClosed`: an answer to a request of a daemon that has gone is never sent to the next one (S29b review). */
  daemonEpoch: number;
}

export async function dispatch(message: unknown, handlers: Handlers, out: Outgoing, state: RpcState): Promise<void> {
  if (typeof message !== 'object' || message === null || Array.isArray(message)) {
    return;
  }

  const m = message as Record<string, unknown>;
  const id = m.id;
  const method = m.method;
  if (typeof method !== 'string') {
    return; // a response: the extension never sends requests
  }

  if (id === undefined || id === null) {
    if (method === 'daemon.hello' && isDaemonHello(m.params)) {
      state.daemonHello = m.params;
    } else if (method === 'host.daemonClosed') {
      // S29b: the native host lost its daemon. Until the next daemon says hello the popup shows "no daemon" and act.* is refused.
      state.daemonHello = undefined;
      state.daemonEpoch++;
    }

    return; // other notifications are ignored
  }

  if (typeof id !== 'number' && typeof id !== 'string') {
    return;
  }

  if (!(BRIDGE_REQUESTS as readonly string[]).includes(method)) {
    out.send({ jsonrpc: '2.0', id, error: { code: BridgeErrorCodes.UnknownMethod, message: 'Unknown bridge method.' } });
    return;
  }

  // Invariant 24, defence in depth: commands that change a page only for a daemon that said `actions: true` in this session.
  if (method.startsWith(ActionPrefix) && state.daemonHello?.actions !== true) {
    out.send({ jsonrpc: '2.0', id, error: { code: BridgeErrorCodes.Refused, message: 'The daemon is read-only; actions are refused.' } });
    return;
  }

  const params = m.params ?? {};
  const invalid = checkParams(method as BridgeRequest, params);
  if (invalid !== undefined) {
    out.send({ jsonrpc: '2.0', id, error: { code: BridgeErrorCodes.InvalidParams, message: invalid } });
    return;
  }

  const epoch = state.daemonEpoch;
  let reply: object;
  try {
    const result = await handlers[method as BridgeRequest](params as Record<string, unknown>);
    reply = { jsonrpc: '2.0', id, result };
  } catch (error) {
    const code = error instanceof BridgeError ? error.code : BridgeErrorCodes.Refused;
    const text = error instanceof BridgeError ? error.message : 'The extension could not answer.';
    reply = { jsonrpc: '2.0', id, error: { code, message: text } };
  }

  if (state.daemonEpoch !== epoch) {
    return; // the requesting daemon is gone; the next one reuses request ids and must not get this answer
  }

  sendMaybeChunked(reply, id, out);
}

export function sendMaybeChunked(reply: object, id: number | string, out: Outgoing): void {
  const text = JSON.stringify(reply);
  if (text.length <= ChunkChars || typeof id !== 'number') {
    out.send(reply);
    return;
  }

  let seq = 0;
  for (let start = 0; start < text.length; ) {
    let end = Math.min(text.length, start + ChunkChars);
    // never split a surrogate pair
    if (end < text.length && isHighSurrogate(text.charCodeAt(end - 1))) {
      end--;
    }

    out.send({ jsonrpc: '2.0', method: 'chunk', params: { id, seq, last: end >= text.length, data: text.slice(start, end) } });
    seq++;
    start = end;
  }
}

function isHighSurrogate(code: number): boolean {
  return code >= 0xd800 && code <= 0xdbff;
}

function isDaemonHello(value: unknown): value is DaemonHello {
  return typeof value === 'object' && value !== null && 'bridgeVersion' in value && 'actions' in value && typeof value.actions === 'boolean';
}

function isInt(value: unknown): value is number {
  return typeof value === 'number' && Number.isInteger(value);
}

function isFiniteNumber(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value);
}

/** `undefined` if the parameters fit the method, else why not. */
export function checkParams(method: BridgeRequest, params: unknown): string | undefined {
  if (typeof params !== 'object' || params === null || Array.isArray(params)) {
    return 'params must be an object';
  }

  const p = params as Record<string, unknown>;
  switch (method) {
    case 'tabs.list':
      return undefined;
    case 'dom.snapshot':
      if (!isInt(p.tabId) || p.tabId < 0) {
        return 'tabId must be a non-negative integer';
      }

      return p.maxNodes === undefined || p.maxNodes === null || (isInt(p.maxNodes) && p.maxNodes > 0) ? undefined : 'maxNodes must be a positive integer';
    case 'dom.hitTest':
      if (!isInt(p.tabId) || p.tabId < 0) {
        return 'tabId must be a non-negative integer';
      }

      return isFiniteNumber(p.x) && isFiniteNumber(p.y) ? undefined : 'x and y must be numbers';
    case 'dom.state':
      return checkTarget(p.target, false);
    case 'act.click':
      return (
        checkTarget(p.target, true) ??
        optional(p.button, (v) => v === 'left' || v === 'right' || v === 'middle', 'button must be left, right or middle') ??
        optional(p.clickCount, (v) => v === 1 || v === 2, 'clickCount must be 1 or 2') ??
        optional(p.ctrl, isBool, 'ctrl must be a boolean') ??
        optional(p.shift, isBool, 'shift must be a boolean') ??
        optional(p.alt, isBool, 'alt must be a boolean') ??
        optional(p.offsetX, (v) => isFiniteNumber(v) && v >= 0, 'offsetX must be a non-negative number') ??
        optional(p.offsetY, (v) => isFiniteNumber(v) && v >= 0, 'offsetY must be a non-negative number')
      );
    case 'act.type':
      return (
        checkTarget(p.target, true) ??
        (typeof p.text === 'string' && p.text.length <= MaxTypeChars ? undefined : 'text must be a string of at most 1,000,000 characters') ??
        optional(p.replace, isBool, 'replace must be a boolean') ??
        optional(p.sensitive, isBool, 'sensitive must be a boolean')
      );
    case 'act.select':
      return checkTarget(p.target, true) ?? optional(p.additive, isBool, 'additive must be a boolean');
    case 'act.focus':
    case 'act.scroll':
      return checkTarget(p.target, true);
  }
}

/** Longest text `act.type` takes. */
export const MaxTypeChars = 1_000_000;

function isBool(value: unknown): value is boolean {
  return typeof value === 'boolean';
}

function optional(value: unknown, ok: (value: unknown) => boolean, message: string): string | undefined {
  return value === undefined || value === null || ok(value) ? undefined : message;
}

function isText(value: unknown): value is string {
  return typeof value === 'string' && value.length > 0 && value.length <= 8192;
}

/** Page URLs can be far longer than ids (data in the query string); the daemon→extension message limit stays the bound. */
export const MaxUrlChars = 256 * 1024;

function isUrl(value: unknown): value is string {
  return typeof value === 'string' && value.length > 0 && value.length <= MaxUrlChars;
}

/** A target: tab, frame, document, node; for `act.*` also the approved documents and URLs. */
function checkTarget(target: unknown, approved: boolean): string | undefined {
  if (typeof target !== 'object' || target === null || Array.isArray(target)) {
    return 'target must be an object';
  }

  const t = target as Record<string, unknown>;
  if (!isInt(t.tabId) || t.tabId < 0 || !isInt(t.frameId) || t.frameId < 0 || !isInt(t.index) || t.index < 1 || !isText(t.documentId)) {
    return 'target needs tabId, frameId, documentId and index';
  }

  if (approved && (!isText(t.topDocumentId) || !isUrl(t.frameUrl) || !isUrl(t.topUrl))) {
    return 'an action target needs topDocumentId, frameUrl and topUrl';
  }

  return undefined;
}
