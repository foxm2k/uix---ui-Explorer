import {
  PROTOCOL_VERSION,
  UIX_NOTIFICATIONS,
  type HelloResult,
  type UixMethodMap,
  type UixNotificationMap,
} from '../generated/protocol.ts';
import { ClientErrorCodes, RpcError } from '../rpc/errors.ts';
import { JsonRpcClient, type RequestOptions } from '../rpc/jsonRpcClient.ts';
import type { Transport } from '../rpc/transport.ts';

export type UixRpcClient = JsonRpcClient<UixMethodMap, UixNotificationMap>;

export type ConnectionState =
  | { status: 'connecting'; attempt: number; autoStart: boolean }
  | {
      status: 'connected';
      hello: HelloResult;
      transport: string;
      daemonStarted: boolean;
      /** Processes of the Inspector itself (shell + WebView2); empty in a normal browser. */
      hostProcessIds: readonly number[];
    }
  | { status: 'disconnected'; reason: string; attempt: number; nextRetryAt: number | undefined }
  | { status: 'incompatible'; hello: HelloResult; reason: string }
  | { status: 'unavailable'; reason: string };

export interface ConnectionManagerOptions {
  clientName?: string;
  /** Delays between automatic reconnect attempts; the last one repeats. */
  retryDelaysMs?: readonly number[];
  helloTimeoutMs?: number;
  now?: () => number;
  /** Receives protocol problems (malformed messages, throwing handlers) for logging. */
  onProblem?: (problem: string) => void;
}

export const DEFAULT_RETRY_DELAYS_MS: readonly number[] = [1000, 2000, 5000, 10000];

type Listener = () => void;
type AnyHandler = (params: unknown) => void;

/**
 * Owns the connection to the daemon: connects through the transport, says `system.hello`, checks the protocol
 * version, and reconnects with backoff after a drop. Automatic retries never auto-start the daemon (a stopped daemon
 * stays stopped until the user clicks "Reconnect"); the first connect and a manual reconnect do.
 * Notification subscriptions survive reconnects.
 */
export class ConnectionManager {
  private readonly transport: Transport | undefined;
  private readonly clientName: string;
  private readonly retryDelays: readonly number[];
  private readonly helloTimeoutMs: number;
  private readonly now: () => number;
  private readonly onProblem: (problem: string) => void;
  private readonly listeners = new Set<Listener>();
  private readonly notificationHandlers = new Map<string, Set<AnyHandler>>();
  private state: ConnectionState;
  private client: UixRpcClient | undefined;
  private generation = 0;
  private failures = 0;
  private retryTimer: ReturnType<typeof setTimeout> | undefined;
  private disposed = false;

  /** @param transport `undefined` when the page runs outside the shell and without dev bridge parameters. */
  constructor(transport: Transport | undefined, options: ConnectionManagerOptions = {}) {
    this.transport = transport;
    this.clientName = options.clientName ?? 'uix-inspector';
    this.retryDelays = options.retryDelaysMs ?? DEFAULT_RETRY_DELAYS_MS;
    // Above the shell's daemon start-up wait (15 s): the dev bridge opens the socket before the daemon runs.
    this.helloTimeoutMs = options.helloTimeoutMs ?? 20_000;
    this.now = options.now ?? Date.now;
    this.onProblem = options.onProblem ?? (() => undefined);
    this.state = transport
      ? { status: 'disconnected', reason: 'Not connected yet', attempt: 0, nextRetryAt: undefined }
      : {
          status: 'unavailable',
          reason:
            'No bridge to the daemon: open this page in Uix.Inspector, or start "Uix.Inspector --dev-ws" and use the URL it prints.',
        };
  }

  getState = (): ConnectionState => this.state;

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  /** First connect (with daemon auto-start). */
  start(): void {
    void this.connect(true);
  }

  /** Manual reconnect: cancels a pending retry and connects now, starting the daemon if needed. */
  reconnect(): void {
    void this.connect(true);
  }

  /** Typed request over the current connection; fails with `ConnectionClosed` while not connected. */
  request<K extends keyof UixMethodMap>(
    method: K,
    params: UixMethodMap[K]['params'],
    options?: RequestOptions,
  ): Promise<UixMethodMap[K]['result']> {
    if (this.state.status !== 'connected' || !this.client) {
      return Promise.reject(new RpcError(ClientErrorCodes.ConnectionClosed, 'Not connected to the daemon', { method }));
    }
    return this.client.request(method, params, options);
  }

  /** Subscribes to a notification across reconnects; returns the unsubscribe function. */
  onNotification<K extends keyof UixNotificationMap>(
    method: K,
    handler: (params: UixNotificationMap[K]) => void,
  ): () => void {
    let set = this.notificationHandlers.get(method);
    if (!set) {
      set = new Set();
      this.notificationHandlers.set(method, set);
    }
    const wrapped = handler as AnyHandler;
    set.add(wrapped);
    return () => {
      set.delete(wrapped);
    };
  }

  /** Brings the hosting Inspector window to the front (no-op in a normal browser). */
  activateHost(): void {
    this.transport?.activateHost?.();
  }

  dispose(): void {
    this.disposed = true;
    this.clearRetry();
    this.generation++;
    this.client?.handleClose('disposed');
    this.client = undefined;
    this.transport?.disconnect();
    this.listeners.clear();
  }

  private async connect(autoStart: boolean): Promise<void> {
    const transport = this.transport;
    if (!transport || this.disposed) {
      return;
    }
    this.clearRetry();
    const generation = ++this.generation;
    this.client?.handleClose('reconnecting');
    this.client = undefined;
    this.setState({ status: 'connecting', attempt: this.failures + 1, autoStart });

    const client: UixRpcClient = new JsonRpcClient(
      (line) => {
        transport.send(line);
      },
      this.onProblem,
    );
    for (const method of UIX_NOTIFICATIONS) {
      client.onNotification(method, (params) => {
        this.dispatchNotification(method, params);
      });
    }

    // One drop per attempt: a close during system.hello also rejects the hello, which must not schedule a second retry.
    let ended = false;
    const drop = (reason: string): boolean => {
      if (ended || generation !== this.generation) {
        return false;
      }
      ended = true;
      this.onDropped(reason);
      return true;
    };

    try {
      await transport.connect(
        {
          message: (line) => {
            if (generation === this.generation) {
              client.handleMessage(line);
            }
          },
          close: (reason) => {
            client.handleClose(reason);
            drop(reason);
          },
        },
        { autoStart },
      );
    } catch (error) {
      drop(error instanceof Error ? error.message : String(error));
      return;
    }
    if (generation !== this.generation) {
      return;
    }
    this.client = client;

    let hello: HelloResult;
    try {
      hello = await client.request(
        'system.hello',
        { client: this.clientName, protocolVersion: PROTOCOL_VERSION },
        { timeoutMs: this.helloTimeoutMs },
      );
    } catch (error) {
      if (drop(`system.hello failed: ${error instanceof Error ? error.message : String(error)}`)) {
        transport.disconnect();
      }
      return;
    }
    if (generation !== this.generation) {
      return;
    }

    if (hello.protocolVersion !== PROTOCOL_VERSION) {
      this.client = undefined;
      transport.disconnect();
      client.handleClose('incompatible protocol');
      this.setState({
        status: 'incompatible',
        hello,
        reason: `The daemon speaks protocol v${hello.protocolVersion}, this Inspector v${PROTOCOL_VERSION}. Update both to the same build.`,
      });
      return;
    }

    this.failures = 0;
    const daemonStarted = transport.daemonStarted === true;
    this.setState({
      status: 'connected',
      hello,
      transport: transport.kind,
      daemonStarted,
      hostProcessIds: transport.hostProcessIds ?? [],
    });
  }

  private dispatchNotification(method: string, params: unknown): void {
    const handlers = this.notificationHandlers.get(method);
    if (!handlers) {
      return;
    }
    for (const handler of [...handlers]) {
      try {
        handler(params);
      } catch (error) {
        this.onProblem(`Handler for ${method} threw: ${error instanceof Error ? error.message : String(error)}`);
      }
    }
  }

  private onDropped(reason: string): void {
    this.client = undefined;
    this.clearRetry();
    if (this.disposed) {
      return;
    }
    const delay = this.retryDelays[Math.min(this.failures, this.retryDelays.length - 1)] ?? 5000;
    this.failures++;
    this.setState({ status: 'disconnected', reason, attempt: this.failures, nextRetryAt: this.now() + delay });
    this.retryTimer = setTimeout(() => {
      this.retryTimer = undefined;
      void this.connect(false);
    }, delay);
  }

  private clearRetry(): void {
    if (this.retryTimer !== undefined) {
      clearTimeout(this.retryTimer);
      this.retryTimer = undefined;
    }
  }

  private setState(state: ConnectionState): void {
    this.state = state;
    for (const listener of [...this.listeners]) {
      listener();
    }
  }
}
