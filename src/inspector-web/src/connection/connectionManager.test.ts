import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { PROTOCOL_VERSION, type HelloResult } from '../generated/protocol.ts';
import { isRpcError } from '../rpc/errors.ts';
import type { ConnectOptions, Transport, TransportEvents } from '../rpc/transport.ts';
import { ConnectionManager, type ConnectionState } from './connectionManager.ts';

interface Request {
  id: number;
  method: string;
  params: unknown;
}

/** In-memory transport with a scripted daemon. */
class FakeTransport implements Transport {
  readonly kind = 'fake';
  daemonStarted = false;
  connectCalls: ConnectOptions[] = [];
  requests: Request[] = [];
  disconnects = 0;
  failNextConnect: string | undefined;
  autoAnswerHello: HelloResult | undefined;
  private events: TransportEvents | undefined;

  connect(events: TransportEvents, options: ConnectOptions): Promise<void> {
    this.connectCalls.push(options);
    if (this.failNextConnect !== undefined) {
      const message = this.failNextConnect;
      this.failNextConnect = undefined;
      return Promise.reject(new Error(message));
    }
    this.events = events;
    return Promise.resolve();
  }

  send(line: string): void {
    if (!this.events) {
      throw new Error('Not connected');
    }
    const request = JSON.parse(line) as Request;
    this.requests.push(request);
    if (request.method === 'system.hello' && this.autoAnswerHello) {
      const hello = this.autoAnswerHello;
      queueMicrotask(() => {
        this.reply(request.id, hello);
      });
    }
  }

  disconnect(): void {
    this.disconnects++;
    this.events = undefined;
  }

  reply(id: number, result: unknown): void {
    this.events?.message(JSON.stringify({ jsonrpc: '2.0', id, result }));
  }

  notify(method: string, params: unknown): void {
    this.events?.message(JSON.stringify({ jsonrpc: '2.0', method, params }));
  }

  drop(reason: string): void {
    const events = this.events;
    this.events = undefined;
    events?.close(reason);
  }
}

const hello: HelloResult = {
  serverVersion: '0.1.0',
  protocolVersion: PROTOCOL_VERSION,
  drivers: ['uia'],
  capabilities: ['picker', 'tree'],
};

async function flush(): Promise<void> {
  for (let i = 0; i < 10; i++) {
    await Promise.resolve();
  }
}

function expectStatus<S extends ConnectionState['status']>(manager: ConnectionManager, status: S) {
  const state = manager.getState();
  expect(state.status).toBe(status);
  return state as Extract<ConnectionState, { status: S }>;
}

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

describe('ConnectionManager', () => {
  it('connects with auto-start, says hello and reports the server details', async () => {
    const transport = new FakeTransport();
    transport.autoAnswerHello = hello;
    transport.daemonStarted = true;
    const manager = new ConnectionManager(transport, { clientName: 'test-inspector' });
    const states: string[] = [];
    manager.subscribe(() => states.push(manager.getState().status));

    manager.start();
    expectStatus(manager, 'connecting');
    await flush();

    const connected = expectStatus(manager, 'connected');
    expect(connected.hello).toEqual(hello);
    expect(connected.transport).toBe('fake');
    expect(connected.daemonStarted).toBe(true);
    expect(transport.connectCalls).toEqual([{ autoStart: true }]);
    expect(transport.requests[0]).toMatchObject({
      method: 'system.hello',
      params: { client: 'test-inspector', protocolVersion: PROTOCOL_VERSION },
    });
    expect(states).toEqual(['connecting', 'connected']);
  });

  it('reconnects after a drop with backoff and without auto-start', async () => {
    const transport = new FakeTransport();
    transport.autoAnswerHello = hello;
    const manager = new ConnectionManager(transport, { retryDelaysMs: [1000, 3000], now: () => Date.now() });
    manager.start();
    await flush();

    transport.drop('daemon exited');
    const dropped = expectStatus(manager, 'disconnected');
    expect(dropped.reason).toBe('daemon exited');
    expect(dropped.nextRetryAt).toBe(Date.now() + 1000);

    transport.failNextConnect = 'No Uix daemon is listening';
    vi.advanceTimersByTime(1000);
    await flush();
    const failed = expectStatus(manager, 'disconnected');
    expect(failed.reason).toBe('No Uix daemon is listening');
    expect(failed.nextRetryAt).toBe(Date.now() + 3000);

    vi.advanceTimersByTime(2999);
    expect(transport.connectCalls).toHaveLength(2);
    vi.advanceTimersByTime(1);
    await flush();
    expectStatus(manager, 'connected');
    expect(transport.connectCalls).toEqual([{ autoStart: true }, { autoStart: false }, { autoStart: false }]);

    // A successful connect resets the backoff.
    transport.drop('again');
    expect(expectStatus(manager, 'disconnected').nextRetryAt).toBe(Date.now() + 1000);
  });

  it('manual reconnect cancels the pending retry and auto-starts', async () => {
    const transport = new FakeTransport();
    transport.failNextConnect = 'down';
    const manager = new ConnectionManager(transport, { retryDelaysMs: [5000] });
    manager.start();
    await flush();
    expectStatus(manager, 'disconnected');

    transport.autoAnswerHello = hello;
    manager.reconnect();
    await flush();
    expectStatus(manager, 'connected');
    vi.advanceTimersByTime(10_000);
    expect(transport.connectCalls).toEqual([{ autoStart: true }, { autoStart: true }]);
  });

  it('stops at an incompatible protocol version and does not retry', async () => {
    const transport = new FakeTransport();
    transport.autoAnswerHello = { ...hello, protocolVersion: PROTOCOL_VERSION + 1 };
    const manager = new ConnectionManager(transport);
    manager.start();
    await flush();

    const state = expectStatus(manager, 'incompatible');
    expect(state.reason).toContain(`v${PROTOCOL_VERSION + 1}`);
    expect(transport.disconnects).toBe(1);
    vi.advanceTimersByTime(60_000);
    expect(transport.connectCalls).toHaveLength(1);
  });

  it('treats a hello timeout as a drop', async () => {
    const transport = new FakeTransport(); // never answers
    const manager = new ConnectionManager(transport, { helloTimeoutMs: 2000, retryDelaysMs: [1000] });
    manager.start();
    await flush();
    vi.advanceTimersByTime(2000);
    await flush();
    const state = expectStatus(manager, 'disconnected');
    expect(state.reason).toContain('system.hello failed');
    expect(transport.disconnects).toBe(1);
  });

  // Regression: a close during system.hello also rejects the hello; that used to schedule two retry timers per attempt.
  it('schedules exactly one retry when the connection drops while hello is pending', async () => {
    const transport = new FakeTransport(); // connects, but never answers hello
    const manager = new ConnectionManager(transport, { retryDelaysMs: [1000, 3000], now: () => Date.now() });
    manager.start();
    await flush();
    expect(transport.requests[0]?.method).toBe('system.hello');

    transport.drop('daemon not running');
    await flush();
    const state = expectStatus(manager, 'disconnected');
    expect(state.reason).toBe('daemon not running');
    expect(state.attempt).toBe(1);
    expect(state.nextRetryAt).toBe(Date.now() + 1000);

    vi.advanceTimersByTime(1000);
    await flush();
    expect(transport.connectCalls).toHaveLength(2);
    transport.drop('still down');
    await flush();
    expect(expectStatus(manager, 'disconnected').nextRetryAt).toBe(Date.now() + 3000);
    vi.advanceTimersByTime(2999);
    await flush();
    expect(transport.connectCalls).toHaveLength(2); // no leaked timer from the first attempt
    vi.advanceTimersByTime(1);
    await flush();
    expect(transport.connectCalls).toHaveLength(3);
    expect(expectStatus(manager, 'connecting').attempt).toBe(3);
  });

  it('routes requests through the current connection and fails them while disconnected', async () => {
    const transport = new FakeTransport();
    transport.autoAnswerHello = hello;
    const manager = new ConnectionManager(transport);
    const early: unknown = await manager.request('tree.roots', {}).catch((e: unknown) => e);
    expect(isRpcError(early, 'ConnectionClosed')).toBe(true);

    manager.start();
    await flush();
    const roots = manager.request('tree.roots', { view: 'control' });
    const request = transport.requests.at(-1);
    expect(request?.method).toBe('tree.roots');
    transport.reply(request?.id ?? -1, { nodes: [] });
    await expect(roots).resolves.toEqual({ nodes: [] });

    const inFlight = manager.request('tree.roots', {}).catch((e: unknown) => e);
    transport.drop('pipe broken');
    expect(isRpcError(await inFlight, 'ConnectionClosed')).toBe(true);
  });

  it('keeps notification subscriptions across reconnects', async () => {
    const transport = new FakeTransport();
    transport.autoAnswerHello = hello;
    const manager = new ConnectionManager(transport, { retryDelaysMs: [100] });
    const reasons: string[] = [];
    manager.onNotification('picker.cancelled', (n) => reasons.push(n.reason));
    manager.start();
    await flush();
    transport.notify('picker.cancelled', { reason: 'user' });

    transport.drop('restart');
    vi.advanceTimersByTime(100);
    await flush();
    expectStatus(manager, 'connected');
    transport.notify('picker.cancelled', { reason: 'shutdown' });
    expect(reasons).toEqual(['user', 'shutdown']);
  });

  it('reports "unavailable" without a transport and never connects', () => {
    const manager = new ConnectionManager(undefined);
    manager.start();
    expect(expectStatus(manager, 'unavailable').reason).toContain('--dev-ws');
  });

  it('stops everything on dispose', async () => {
    const transport = new FakeTransport();
    transport.failNextConnect = 'down';
    const manager = new ConnectionManager(transport, { retryDelaysMs: [100] });
    manager.start();
    await flush();
    manager.dispose();
    vi.advanceTimersByTime(1000);
    expect(transport.connectCalls).toHaveLength(1);
  });
});
