import type { ExtHello } from '../generated/bridge.ts';
import { dispatch, type Handlers, type RpcState } from './rpc.ts';

/** A message channel to the native host: the native port in production, a loopback socket to the test bridge in the test build. */
export interface Transport {
  send(message: object): void;
  close(): void;
}

export interface TransportEvents {
  onMessage(message: unknown): void;
  /** The channel closed (host not installed, host exited, browser shutting down, test bridge gone). */
  onClose(reason: string): void;
}

export type TransportFactory = (events: TransportEvents) => Transport;

export interface Timers {
  setTimeout(callback: () => void, ms: number): unknown;
  clearTimeout(handle: unknown): void;
  now(): number;
}

export const MinBackoffMs = 500;
export const MaxBackoffMs = 30_000;

/**
 * The service worker's single connection to the native host (SPEC-PHASE6 §5.2). `start()` is called on every wake-up (startup,
 * install, tab/navigation events, alarm) and is a no-op while connected or a retry is pending. After a disconnect it reconnects with
 * exponential backoff (0.5 s … 30 s); a connection that stayed up for 30 s resets the backoff.
 */
export class BridgeConnection {
  private transport: Transport | undefined;
  private retry: unknown;
  private backoff = MinBackoffMs;
  private connectedAt = 0;
  private lastError = '';
  private readonly state: RpcState = { daemonHello: undefined, daemonEpoch: 0 };

  private readonly factory: TransportFactory;
  private readonly hello: () => Promise<ExtHello>;
  private readonly handlers: Handlers;
  private readonly timers: Timers;

  constructor(factory: TransportFactory, hello: () => Promise<ExtHello>, handlers: Handlers, timers: Timers) {
    this.factory = factory;
    this.hello = hello;
    this.handlers = handlers;
    this.timers = timers;
  }

  get connected(): boolean {
    return this.transport !== undefined;
  }

  get daemonConnected(): boolean {
    return this.transport !== undefined && this.state.daemonHello !== undefined;
  }

  get error(): string {
    return this.lastError;
  }

  /** Read-only daemon in the last hello (S29a: `act.*` refused unless `actions: true`). */
  get daemonAllowsActions(): boolean {
    return this.state.daemonHello?.actions === true;
  }

  start(): void {
    if (this.transport !== undefined || this.retry !== undefined) {
      return;
    }

    this.open();
  }

  /** Sends a notification if connected (e.g. `tabs.changed`); dropped otherwise. */
  notify(method: string, params: object): void {
    this.transport?.send({ jsonrpc: '2.0', method, params });
  }

  private open(): void {
    this.retry = undefined;
    this.state.daemonHello = undefined;
    let transport: Transport | undefined;
    const status = { closed: false };
    try {
      transport = this.factory({
        onMessage: (message) => {
          if (transport !== undefined && this.transport === transport) {
            void dispatch(message, this.handlers, transport, this.state);
          }
        },
        onClose: (reason) => {
          status.closed = true;
          if (transport === undefined || this.transport === transport) {
            this.closed(reason);
          }
        },
      });
    } catch (error) {
      this.closed(error instanceof Error ? error.message : 'could not connect');
      return;
    }

    if (status.closed) {
      return; // closed synchronously (e.g. host not installed)
    }

    this.transport = transport;
    this.connectedAt = this.timers.now();
    void this.hello().then(
      (hello) => {
        if (this.transport === transport) {
          transport.send({ jsonrpc: '2.0', method: 'ext.hello', params: hello });
        }
      },
      () => undefined,
    );
  }

  private closed(reason: string): void {
    const wasUpFor = this.transport !== undefined ? this.timers.now() - this.connectedAt : 0;
    this.transport = undefined;
    this.state.daemonHello = undefined;
    this.lastError = reason;
    if (wasUpFor >= 30_000) {
      this.backoff = MinBackoffMs;
    }

    const delay = this.backoff;
    this.backoff = Math.min(MaxBackoffMs, this.backoff * 2);
    if (this.retry === undefined) {
      this.retry = this.timers.setTimeout(() => {
        this.open();
      }, delay);
    }
  }
}
