import { describe, expect, it } from 'vitest';
import { BridgeConnection, MaxBackoffMs, type TransportEvents } from './connection.ts';
import type { Handlers } from './rpc.ts';

class FakeTimers {
  time = 0;
  pending: { at: number; fn: () => void }[] = [];
  setTimeout = (fn: () => void, ms: number): unknown => {
    const entry = { at: this.time + ms, fn };
    this.pending.push(entry);
    return entry;
  };
  clearTimeout = (handle: unknown): void => {
    this.pending = this.pending.filter((p) => p !== handle);
  };
  now = (): number => this.time;
  /** Runs the next timer and returns its delay. */
  next(): number {
    const entry = this.pending.sort((a, b) => a.at - b.at).shift();
    if (!entry) {
      throw new Error('no timer');
    }

    const delay = entry.at - this.time;
    this.time = entry.at;
    entry.fn();
    return delay;
  }
}

const handlers = {} as Handlers;
const hello = () => Promise.resolve({ bridgeVersion: 1, extensionVersion: '0.1.0', profileId: 'p', browserName: 'chromium', browserVersion: '153' });

describe('BridgeConnection', () => {
  it('backs off from 0.5 s to 30 s while the host cannot be reached', () => {
    const timers = new FakeTimers();
    let opened = 0;
    const connection = new BridgeConnection((events: TransportEvents) => {
      opened++;
      events.onClose('Specified native messaging host not found.');
      return { send: () => undefined, close: () => undefined };
    }, hello, handlers, timers);
    connection.start();
    connection.start(); // a pending retry makes start a no-op
    const delays = Array.from({ length: 9 }, () => timers.next());
    expect(delays).toEqual([500, 1000, 2000, 4000, 8000, 16000, 30000, MaxBackoffMs, MaxBackoffMs]);
    expect(opened).toBe(10);
    expect(connection.error).toContain('not found');
  });

  it('sends ext.hello once connected, reports the daemon after its hello and reconnects after a disconnect', async () => {
    const timers = new FakeTimers();
    const sent: object[] = [];
    let events: TransportEvents | undefined;
    const connection = new BridgeConnection((e) => {
      events = e;
      return { send: (m) => sent.push(m), close: () => undefined };
    }, hello, handlers, timers);
    connection.start();
    await Promise.resolve();
    await Promise.resolve();
    expect(sent).toEqual([{ jsonrpc: '2.0', method: 'ext.hello', params: await hello() }]);
    expect(connection.connected).toBe(true);
    expect(connection.daemonConnected).toBe(false);

    events?.onMessage({ jsonrpc: '2.0', method: 'daemon.hello', params: { bridgeVersion: 1, actions: false } });
    await Promise.resolve();
    expect(connection.daemonConnected).toBe(true);
    expect(connection.daemonAllowsActions).toBe(false);

    // S29b: the daemon stops while the host keeps the port open → "waiting for a daemon", and back after the next hello.
    events?.onMessage({ jsonrpc: '2.0', method: 'host.daemonClosed', params: {} });
    await Promise.resolve();
    expect(connection.connected).toBe(true);
    expect(connection.daemonConnected).toBe(false);
    events?.onMessage({ jsonrpc: '2.0', method: 'daemon.hello', params: { bridgeVersion: 1, actions: true } });
    await Promise.resolve();
    expect(connection.daemonConnected).toBe(true);
    expect(connection.daemonAllowsActions).toBe(true);

    connection.start(); // no second connection while connected
    timers.time += 60_000;
    events?.onClose('host exited');
    expect(connection.connected).toBe(false);
    expect(timers.next()).toBe(500); // a long-lived connection resets the backoff
    expect(connection.connected).toBe(true);
  });
});
