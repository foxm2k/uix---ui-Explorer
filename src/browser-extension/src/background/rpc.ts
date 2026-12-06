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

export interface RpcState {
  daemonHello: DaemonHello | undefined;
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

  const params = m.params ?? {};
  const invalid = checkParams(method as BridgeRequest, params);
  if (invalid !== undefined) {
    out.send({ jsonrpc: '2.0', id, error: { code: BridgeErrorCodes.InvalidParams, message: invalid } });
    return;
  }

  let reply: object;
  try {
    const result = await handlers[method as BridgeRequest](params as Record<string, unknown>);
    reply = { jsonrpc: '2.0', id, result };
  } catch (error) {
    const code = error instanceof BridgeError ? error.code : BridgeErrorCodes.Refused;
    const text = error instanceof BridgeError ? error.message : 'The extension could not answer.';
    reply = { jsonrpc: '2.0', id, error: { code, message: text } };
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
  }
}
