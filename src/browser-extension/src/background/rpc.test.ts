import { describe, expect, it } from 'vitest';
import { BridgeErrorCodes } from '../generated/bridge.ts';
import { BridgeError } from './commands.ts';
import { ChunkChars, checkParams, dispatch, MaxTypeChars, MaxUrlChars, sendMaybeChunked, type Handlers, type RpcState } from './rpc.ts';

function setup(overrides: Partial<Handlers> = {}) {
  const sent: Record<string, unknown>[] = [];
  const calls: string[] = [];
  const handlers: Handlers = {
    'tabs.list': () => {
      calls.push('tabs.list');
      return Promise.resolve({ tabs: [], windows: [] });
    },
    'dom.snapshot': () => Promise.resolve({ tabId: 1, frames: [], truncated: false }),
    'dom.hitTest': () => Promise.resolve({ frameId: -1, index: -1 }),
    'dom.state': () => Promise.resolve({ found: false }),
    'act.click': () => {
      calls.push('act.click');
      return Promise.resolve({ outcome: 'done' });
    },
    'act.type': () => {
      calls.push('act.type');
      return Promise.resolve({ outcome: 'done' });
    },
    'act.select': () => Promise.resolve({ outcome: 'done' }),
    'act.focus': () => Promise.resolve({ outcome: 'done' }),
    'act.scroll': () => Promise.resolve({ outcome: 'done' }),
    ...overrides,
  };
  const state: RpcState = { daemonHello: undefined, daemonEpoch: 0 };
  return { sent, calls, handlers, state, out: { send: (m: object) => sent.push(m as Record<string, unknown>) } };
}

describe('dispatch', () => {
  it('answers a known request with its result', async () => {
    const s = setup();
    await dispatch({ jsonrpc: '2.0', id: 3, method: 'tabs.list', params: {} }, s.handlers, s.out, s.state);
    expect(s.sent).toEqual([{ jsonrpc: '2.0', id: 3, result: { tabs: [], windows: [] } }]);
  });

  it('refuses every method outside the fixed list without calling anything', async () => {
    const s = setup();
    for (const method of ['act.eval', 'eval', 'tabs.create', '__proto__', 'constructor', 'toString']) {
      await dispatch({ jsonrpc: '2.0', id: 1, method, params: {} }, s.handlers, s.out, s.state);
    }

    expect(s.calls).toEqual([]);
    expect(s.sent.map((m) => (m.error as { code: number }).code)).toEqual(Array(6).fill(BridgeErrorCodes.UnknownMethod));
  });

  it('checks parameters before a handler runs', async () => {
    let called = false;
    const s = setup({
      'dom.snapshot': () => {
        called = true;
        return Promise.resolve({});
      },
    });
    await dispatch({ jsonrpc: '2.0', id: 1, method: 'dom.snapshot', params: { tabId: 'x' } }, s.handlers, s.out, s.state);
    await dispatch({ jsonrpc: '2.0', id: 2, method: 'dom.snapshot', params: [1] }, s.handlers, s.out, s.state);
    expect(called).toBe(false);
    expect(s.sent.map((m) => (m.error as { code: number }).code)).toEqual([BridgeErrorCodes.InvalidParams, BridgeErrorCodes.InvalidParams]);
    expect(checkParams('dom.hitTest', { tabId: 1, x: 1.5, y: Number.NaN })).toBeDefined();
    expect(checkParams('dom.hitTest', { tabId: 1, x: 1.5, y: 2 })).toBeUndefined();
    expect(checkParams('dom.snapshot', { tabId: 4, maxNodes: 0 })).toBeDefined();
  });

  it('maps handler failures to bridge errors without their details', async () => {
    const s = setup({
      'dom.snapshot': () => Promise.reject(new BridgeError(BridgeErrorCodes.TabGone, 'Tab 9 is closed.')),
      'dom.hitTest': () => Promise.reject(new Error('secret page text')),
    });
    await dispatch({ jsonrpc: '2.0', id: 1, method: 'dom.snapshot', params: { tabId: 9 } }, s.handlers, s.out, s.state);
    await dispatch({ jsonrpc: '2.0', id: 2, method: 'dom.hitTest', params: { tabId: 9, x: 0, y: 0 } }, s.handlers, s.out, s.state);
    expect(s.sent[0]?.error).toEqual({ code: BridgeErrorCodes.TabGone, message: 'Tab 9 is closed.' });
    expect(JSON.stringify(s.sent[1])).not.toContain('secret');
    expect((s.sent[1]?.error as { code: number }).code).toBe(BridgeErrorCodes.Refused);
  });

  it('ignores responses and unknown notifications, remembers the daemon hello', async () => {
    const s = setup();
    await dispatch({ jsonrpc: '2.0', id: 1, result: {} }, s.handlers, s.out, s.state);
    await dispatch({ jsonrpc: '2.0', method: 'tabs.changed', params: {} }, s.handlers, s.out, s.state);
    await dispatch('not an object', s.handlers, s.out, s.state);
    await dispatch({ jsonrpc: '2.0', method: 'daemon.hello', params: { bridgeVersion: 1, actions: false } }, s.handlers, s.out, s.state);
    expect(s.sent).toEqual([]);
    expect(s.state.daemonHello).toEqual({ bridgeVersion: 1, actions: false });
  });
});

describe('actions (S29a)', () => {
  const target = { tabId: 1, frameId: 0, documentId: 'D0', index: 5, topDocumentId: 'D0', frameUrl: 'http://localhost/', topUrl: 'http://localhost/' };

  it('refuses act.* before and without a daemon hello that allows actions, and never calls the handler', async () => {
    const s = setup();
    await dispatch({ jsonrpc: '2.0', id: 1, method: 'act.click', params: { target } }, s.handlers, s.out, s.state);
    await dispatch({ jsonrpc: '2.0', method: 'daemon.hello', params: { bridgeVersion: 1, actions: false } }, s.handlers, s.out, s.state);
    await dispatch({ jsonrpc: '2.0', id: 2, method: 'act.type', params: { target, text: 'geheim' } }, s.handlers, s.out, s.state);
    expect(s.calls).toEqual([]);
    expect(s.sent.map((m) => (m.error as { code: number }).code)).toEqual([BridgeErrorCodes.Refused, BridgeErrorCodes.Refused]);
    expect(JSON.stringify(s.sent)).not.toContain('geheim');

    await dispatch({ jsonrpc: '2.0', method: 'daemon.hello', params: { bridgeVersion: 1, actions: true } }, s.handlers, s.out, s.state);
    await dispatch({ jsonrpc: '2.0', id: 3, method: 'act.click', params: { target } }, s.handlers, s.out, s.state);
    expect(s.calls).toEqual(['act.click']);
  });

  it('forgets the daemon hello when the host reports the daemon closed, and refuses act.* until the next hello (S29b)', async () => {
    const s = setup();
    await dispatch({ jsonrpc: '2.0', method: 'daemon.hello', params: { bridgeVersion: 1, actions: true } }, s.handlers, s.out, s.state);
    await dispatch({ jsonrpc: '2.0', method: 'host.daemonClosed', params: {} }, s.handlers, s.out, s.state);
    expect(s.state.daemonHello).toBeUndefined();
    await dispatch({ jsonrpc: '2.0', id: 1, method: 'act.click', params: { target } }, s.handlers, s.out, s.state);
    expect(s.calls).toEqual([]);
    expect((s.sent[0]?.error as { code: number }).code).toBe(BridgeErrorCodes.Refused);

    await dispatch({ jsonrpc: '2.0', method: 'daemon.hello', params: { bridgeVersion: 1, actions: false } }, s.handlers, s.out, s.state);
    expect(s.state.daemonHello).toEqual({ bridgeVersion: 1, actions: false });
  });

  it('drops the answer to a request of a daemon that closed while it ran (S29b review)', async () => {
    let release: (() => void) | undefined;
    const s = setup({
      'dom.snapshot': () =>
        new Promise((resolve) => {
          release = () => {
            resolve({ tabId: 1, frames: [], truncated: false });
          };
        }),
    });
    const pending = dispatch({ jsonrpc: '2.0', id: 1, method: 'dom.snapshot', params: { tabId: 1 } }, s.handlers, s.out, s.state);
    await dispatch({ jsonrpc: '2.0', method: 'host.daemonClosed', params: {} }, s.handlers, s.out, s.state);
    release?.();
    await pending;
    expect(s.sent).toEqual([]);

    await dispatch({ jsonrpc: '2.0', id: 1, method: 'dom.state', params: { target: { tabId: 1, frameId: 0, documentId: 'D0', index: 5 } } }, s.handlers, s.out, s.state);
    expect(s.sent).toEqual([{ jsonrpc: '2.0', id: 1, result: { found: false } }]);
  });

  it('serves dom.state to a read-only daemon (pure read)', async () => {
    const s = setup();
    await dispatch({ jsonrpc: '2.0', id: 1, method: 'dom.state', params: { target: { tabId: 1, frameId: 0, documentId: 'D0', index: 5 } } }, s.handlers, s.out, s.state);
    expect(s.sent).toEqual([{ jsonrpc: '2.0', id: 1, result: { found: false } }]);
  });

  it('checks action parameters, including the approved documents and URLs', () => {
    expect(checkParams('act.click', { target })).toBeUndefined();
    expect(checkParams('act.click', { target: { ...target, topUrl: undefined } })).toBeDefined();
    expect(checkParams('act.click', { target: { ...target, documentId: '' } })).toBeDefined();
    // S29a review: long page URLs (data in the query) must not make every action invalid.
    const longUrl = 'http://localhost/?q=' + 'a'.repeat(20_000);
    expect(checkParams('act.click', { target: { ...target, topUrl: longUrl, frameUrl: longUrl } })).toBeUndefined();
    expect(checkParams('act.click', { target: { ...target, topUrl: 'x'.repeat(MaxUrlChars + 1) } })).toBeDefined();
    expect(checkParams('act.click', { target, button: 'back' })).toBeDefined();
    expect(checkParams('act.click', { target, clickCount: 3 })).toBeDefined();
    expect(checkParams('act.click', { target, offsetX: -1 })).toBeDefined();
    expect(checkParams('act.type', { target, text: 5 })).toBeDefined();
    expect(checkParams('act.type', { target, text: 'x'.repeat(MaxTypeChars + 1) })).toBeDefined();
    expect(checkParams('act.type', { target, text: '' })).toBeUndefined();
    expect(checkParams('act.select', { target, additive: 'yes' })).toBeDefined();
    expect(checkParams('dom.state', { target: { tabId: 1, frameId: 0, documentId: 'D0', index: 0 } })).toBeDefined();
    // Error texts never contain the typed text.
    expect(checkParams('act.type', { target: {}, text: 'geheim' })).not.toContain('geheim');
  });
});

describe('chunking', () => {
  it('sends small results whole and large ones in ordered pieces that rebuild the same JSON', () => {
    const sent: Record<string, unknown>[] = [];
    const out = { send: (m: object) => sent.push(m as Record<string, unknown>) };
    sendMaybeChunked({ jsonrpc: '2.0', id: 1, result: 'x' }, 1, out);
    expect(sent).toHaveLength(1);

    sent.length = 0;
    // a surrogate pair right at a chunk boundary must not be split
    const big = 'a'.repeat(ChunkChars - 30) + '😀' + 'b'.repeat(ChunkChars + 10);
    const reply = { jsonrpc: '2.0', id: 7, result: big };
    sendMaybeChunked(reply, 7, out);
    const pieces = sent.map((m) => m.params as { id: number; seq: number; last: boolean; data: string });
    expect(pieces.length).toBeGreaterThan(1);
    expect(pieces.map((p) => p.seq)).toEqual(pieces.map((_, i) => i));
    expect(pieces.every((p, i) => p.last === (i === pieces.length - 1) && p.id === 7)).toBe(true);
    expect(pieces.every((p) => p.data.length <= ChunkChars)).toBe(true);
    expect(pieces.every((p) => !/[\ud800-\udbff]$/.test(p.data))).toBe(true);
    expect(JSON.parse(pieces.map((p) => p.data).join(''))).toEqual(reply);
  });
});
