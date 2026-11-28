import { afterEach, describe, expect, it, vi } from 'vitest';
import type { UixMethodMap, UixNotificationMap } from '../generated/protocol.ts';
import { ClientErrorCodes, RpcError, isRpcError, selectorSyntaxData } from './errors.ts';
import { CANCEL_METHOD, JsonRpcClient } from './jsonRpcClient.ts';

interface Sent {
  jsonrpc: string;
  id?: number;
  method?: string;
  params?: unknown;
  result?: unknown;
  error?: { code: number; message: string };
}

function setup() {
  const sent: Sent[] = [];
  const problems: string[] = [];
  const client = new JsonRpcClient<UixMethodMap, UixNotificationMap>(
    (line) => {
      expect(line).not.toMatch(/[\r\n]/);
      sent.push(JSON.parse(line) as Sent);
    },
    (problem) => problems.push(problem),
  );
  const respond = (message: object) => {
    client.handleMessage(JSON.stringify({ jsonrpc: '2.0', ...message }));
  };
  const last = (): Sent => {
    const message = sent.at(-1);
    if (!message) {
      throw new Error('nothing sent');
    }
    return message;
  };
  return { client, sent, problems, respond, last };
}

const hello = { serverVersion: '1.2.3', protocolVersion: 1, drivers: ['uia'], capabilities: ['tree'] };

afterEach(() => {
  vi.useRealTimers();
});

describe('requests', () => {
  it('sends a JSON-RPC 2.0 request with increasing ids and resolves with the result', async () => {
    const { client, sent, respond } = setup();
    const first = client.request('system.hello', { client: 'test', protocolVersion: 1 });
    const second = client.request('tree.roots', { view: 'raw' });

    expect(sent).toEqual([
      { jsonrpc: '2.0', id: 1, method: 'system.hello', params: { client: 'test', protocolVersion: 1 } },
      { jsonrpc: '2.0', id: 2, method: 'tree.roots', params: { view: 'raw' } },
    ]);

    // Answers may come in any order; correlation is by id.
    respond({ id: 2, result: { nodes: [] } });
    respond({ id: 1, result: hello });
    await expect(first).resolves.toEqual(hello);
    await expect(second).resolves.toEqual({ nodes: [] });
    expect(client.pendingCount).toBe(0);
  });

  it('escapes newlines inside strings so every message stays one line', () => {
    const { client, sent } = setup();
    void client.request('selector.parse', { text: 'window\n>> button' });
    expect(sent[0]?.params).toEqual({ text: 'window\n>> button' });
  });

  it('ignores responses for unknown ids and malformed lines, reporting problems', async () => {
    const { client, respond, problems } = setup();
    const pending = client.request('tree.roots', {});
    respond({ id: 99, result: {} });
    client.handleMessage('not json');
    client.handleMessage('[1,2]');
    client.handleMessage(JSON.stringify({ jsonrpc: '1.0', id: 1, result: {} }));
    expect(client.pendingCount).toBe(1);
    expect(problems).toHaveLength(3);

    respond({ id: 1, result: { nodes: [] } });
    await expect(pending).resolves.toEqual({ nodes: [] });
  });

  it('answers server-to-client requests with MethodNotFound', () => {
    const { client, last } = setup();
    client.handleMessage(JSON.stringify({ jsonrpc: '2.0', id: 'x1', method: 'client.doSomething', params: {} }));
    expect(last()).toMatchObject({ jsonrpc: '2.0', id: 'x1', error: { code: -32601 } });
  });

  it('fails a request whose send throws with ConnectionClosed', async () => {
    const client = new JsonRpcClient<UixMethodMap, UixNotificationMap>(() => {
      throw new Error('pipe gone');
    });
    const error: unknown = await client.request('tree.roots', {}).catch((e: unknown) => e);
    expect(isRpcError(error, 'ConnectionClosed')).toBe(true);
    expect(client.pendingCount).toBe(0);
  });
});

describe('error codes', () => {
  it.each([
    ['InvalidParams', -32602],
    ['SelectorSyntax', -32001],
    ['ElementStale', -32002],
    ['Timeout', -32003],
    ['AccessDenied', -32004],
    ['PickerBusy', -32005],
    ['NotFound', -32006],
    ['UnsupportedTech', -32007],
    ['MethodNotFound', -32601],
  ] as const)('maps %s (%d) to an RpcError with that name', async (name, code) => {
    const { client, respond } = setup();
    const pending = client.request('element.properties', { elementId: 'e:1' });
    respond({ id: 1, error: { code, message: `failed with ${name}` } });
    const error: unknown = await pending.catch((e: unknown) => e);
    expect(error).toBeInstanceOf(RpcError);
    expect(isRpcError(error, name)).toBe(true);
    expect((error as RpcError).code).toBe(code);
    expect((error as RpcError).message).toBe(`failed with ${name}`);
    expect((error as RpcError).method).toBe('element.properties');
  });

  it('keeps error.data and exposes SelectorSyntax positions', async () => {
    const { client, respond } = setup();
    const pending = client.request('selector.validate', { text: 'window[' });
    respond({
      id: 1,
      error: { code: -32001, message: 'Syntax error', data: { start: 7, end: 7, expected: ['identifier', "']'"] } },
    });
    const error: unknown = await pending.catch((e: unknown) => e);
    expect(selectorSyntaxData(error)).toEqual({ start: 7, end: 7, expected: ['identifier', "']'"] });
    expect(selectorSyntaxData(new RpcError(-32002, 'stale'))).toBeUndefined();
    expect(selectorSyntaxData(new RpcError(-32001, 'no data'))).toBeUndefined();
  });

  it('treats an unknown code as an RpcError without a name', async () => {
    const { client, respond } = setup();
    const pending = client.request('tree.roots', {});
    respond({ id: 1, error: { code: -1, message: 'odd' } });
    const error: unknown = await pending.catch((e: unknown) => e);
    expect(isRpcError(error)).toBe(true);
    expect((error as RpcError).codeName).toBeUndefined();
  });

  it('rejects a response with neither result nor error', async () => {
    const { client, respond } = setup();
    const pending = client.request('tree.roots', {});
    respond({ id: 1 });
    await expect(pending).rejects.toBeInstanceOf(RpcError);
  });
});

describe('cancellation', () => {
  it('sends $/cancelRequest on abort, rejects with RequestCancelled and drops the late response', async () => {
    const { client, sent, respond, last } = setup();
    const abort = new AbortController();
    const pending = client.request('selector.validate', { text: 'window' }, { signal: abort.signal });
    abort.abort();

    const error: unknown = await pending.catch((e: unknown) => e);
    expect(isRpcError(error, 'RequestCancelled')).toBe(true);
    expect(last()).toEqual({ jsonrpc: '2.0', method: CANCEL_METHOD, params: { id: 1 } });
    expect(last().id).toBeUndefined(); // a notification, not a request
    expect(client.pendingCount).toBe(0);

    // The server's own "cancelled" error (or a result) for that id arrives later and is ignored.
    respond({ id: 1, error: { code: -32800, message: 'Request canceled' } });
    expect(sent).toHaveLength(2);
  });

  it('rejects immediately for an already aborted signal without sending anything', async () => {
    const { client, sent } = setup();
    const error: unknown = await client
      .request('tree.roots', {}, { signal: AbortSignal.abort() })
      .catch((e: unknown) => e);
    expect(isRpcError(error, 'RequestCancelled')).toBe(true);
    expect(sent).toHaveLength(0);
  });

  it('does not send a cancel after the response already arrived', async () => {
    const { client, sent, respond } = setup();
    const abort = new AbortController();
    const pending = client.request('tree.roots', {}, { signal: abort.signal });
    respond({ id: 1, result: { nodes: [] } });
    await pending;
    abort.abort();
    expect(sent).toHaveLength(1);
  });

  it('cancels on the client-side timeout with ClientTimeout', async () => {
    vi.useFakeTimers();
    const { client, last } = setup();
    const pending = client.request('tree.roots', {}, { timeoutMs: 500 });
    const settled = pending.catch((e: unknown) => e);
    vi.advanceTimersByTime(499);
    expect(client.pendingCount).toBe(1);
    vi.advanceTimersByTime(1);
    const error = await settled;
    expect(isRpcError(error, 'ClientTimeout')).toBe(true);
    expect((error as RpcError).code).toBe(ClientErrorCodes.ClientTimeout);
    expect(last()).toEqual({ jsonrpc: '2.0', method: CANCEL_METHOD, params: { id: 1 } });
  });

  it('clears the timeout when the response arrives in time', async () => {
    vi.useFakeTimers();
    const { client, respond, sent } = setup();
    const pending = client.request('tree.roots', {}, { timeoutMs: 500 });
    respond({ id: 1, result: { nodes: [] } });
    await pending;
    vi.advanceTimersByTime(1000);
    expect(sent).toHaveLength(1);
  });
});

describe('connection close', () => {
  it('rejects all pending and later requests with ConnectionClosed and sends nothing more', async () => {
    const { client, sent } = setup();
    const a = client.request('tree.roots', {}).catch((e: unknown) => e);
    const b = client.request('selector.parse', { text: 'x' }).catch((e: unknown) => e);
    client.handleClose('pipe closed');

    for (const error of await Promise.all([a, b])) {
      expect(isRpcError(error, 'ConnectionClosed')).toBe(true);
      expect((error as RpcError).message).toContain('pipe closed');
    }
    expect(client.isClosed).toBe(true);
    const later: unknown = await client.request('tree.roots', {}).catch((e: unknown) => e);
    expect(isRpcError(later, 'ConnectionClosed')).toBe(true);
    expect(sent).toHaveLength(2);
  });

  it('does not send $/cancelRequest when aborting after the close', async () => {
    const { client, sent } = setup();
    const abort = new AbortController();
    const pending = client.request('tree.roots', {}, { signal: abort.signal }).catch((e: unknown) => e);
    client.handleClose('gone');
    abort.abort();
    expect(isRpcError(await pending, 'ConnectionClosed')).toBe(true);
    expect(sent).toHaveLength(1);
  });
});

describe('notifications', () => {
  const node = { elementId: 'e:5', tech: 'uia', role: 'button', pid: 1, isOffscreen: false };

  it('dispatches typed notifications to every subscriber until it unsubscribes', () => {
    const { client } = setup();
    const first = vi.fn();
    const second = vi.fn();
    const unsubscribe = client.onNotification('picker.hover', first);
    client.onNotification('picker.hover', second);

    client.handleMessage(JSON.stringify({ jsonrpc: '2.0', method: 'picker.hover', params: { node } }));
    expect(first).toHaveBeenCalledWith({ node });
    expect(second).toHaveBeenCalledTimes(1);

    unsubscribe();
    client.handleMessage(JSON.stringify({ jsonrpc: '2.0', method: 'picker.hover', params: { node } }));
    expect(first).toHaveBeenCalledTimes(1);
    expect(second).toHaveBeenCalledTimes(2);
  });

  it('ignores notifications without subscribers and isolates throwing handlers', () => {
    const { client, problems } = setup();
    client.handleMessage(JSON.stringify({ jsonrpc: '2.0', method: 'picker.cancelled', params: { reason: 'user' } }));
    expect(problems).toHaveLength(0);

    const after = vi.fn();
    client.onNotification('picker.cancelled', () => {
      throw new Error('boom');
    });
    client.onNotification('picker.cancelled', after);
    client.handleMessage(JSON.stringify({ jsonrpc: '2.0', method: 'picker.cancelled', params: { reason: 'user' } }));
    expect(after).toHaveBeenCalledWith({ reason: 'user' });
    expect(problems[0]).toContain('boom');
  });

  it('treats a message with method and null id as a notification', () => {
    const { client, sent } = setup();
    const handler = vi.fn();
    client.onNotification('picker.cancelled', handler);
    client.handleMessage(JSON.stringify({ jsonrpc: '2.0', id: null, method: 'picker.cancelled', params: { reason: 'shutdown' } }));
    expect(handler).toHaveBeenCalledWith({ reason: 'shutdown' });
    expect(sent).toHaveLength(0);
  });
});
