import type { ConnectOptions, Transport, TransportEvents } from './transport.ts';

/** The part of the browser `WebSocket` the transport uses (injectable for tests). */
export interface WebSocketLike {
  readonly readyState: number;
  onopen: ((event: Event) => void) | null;
  onmessage: ((event: MessageEvent) => void) | null;
  onclose: ((event: CloseEvent) => void) | null;
  onerror: ((event: Event) => void) | null;
  send(data: string): void;
  close(code?: number, reason?: string): void;
}

export type WebSocketFactory = (url: string) => WebSocketLike;

const OPEN = 1;

/** Dev bridge settings from the page URL (`?bridge=ws://127.0.0.1:<port>/&token=<token>`), set by `Uix.Inspector --dev-ws`. */
export interface DevBridgeAddress {
  url: string;
  token: string;
}

export function readDevBridgeAddress(search: string): DevBridgeAddress | undefined {
  const params = new URLSearchParams(search);
  const url = params.get('bridge');
  const token = params.get('token');
  if (!url || !token) {
    return undefined;
  }
  let parsed: URL;
  try {
    parsed = new URL(url);
  } catch {
    return undefined;
  }
  // The shell binds the dev bridge to 127.0.0.1 only; anything else is not ours.
  if (parsed.protocol !== 'ws:' || parsed.hostname !== '127.0.0.1') {
    return undefined;
  }
  return { url: parsed.origin + '/', token };
}

/**
 * Transport over the dev WebSocket bridge of `Uix.Inspector --dev-ws` (for Vite HMR in a normal browser).
 * One socket = one daemon pipe connection; every text frame is one JSON-RPC message.
 */
export class WebSocketTransport implements Transport {
  readonly kind = 'Dev WebSocket bridge';
  private readonly address: DevBridgeAddress;
  private readonly factory: WebSocketFactory;
  private socket: WebSocketLike | undefined;
  private abortPending: ((error: Error) => void) | undefined;

  constructor(address: DevBridgeAddress, factory: WebSocketFactory = (url) => new WebSocket(url)) {
    this.address = address;
    this.factory = factory;
  }

  connect(events: TransportEvents, options: ConnectOptions): Promise<void> {
    this.disconnect();
    const url = `${this.address.url}?token=${encodeURIComponent(this.address.token)}&autostart=${options.autoStart ? '1' : '0'}`;
    const socket = this.factory(url);
    this.socket = socket;
    return new Promise<void>((resolve, reject) => {
      let opened = false;
      this.abortPending = reject;
      socket.onopen = () => {
        opened = true;
        this.abortPending = undefined;
        resolve();
      };
      socket.onmessage = (event) => {
        if (this.socket === socket && typeof event.data === 'string') {
          events.message(event.data);
        }
      };
      socket.onerror = () => {
        // Followed by onclose, which carries the details.
      };
      socket.onclose = (event) => {
        const reason = describeClose(event.code, event.reason);
        if (this.socket !== socket) {
          return;
        }
        this.socket = undefined;
        this.abortPending = undefined;
        if (opened) {
          events.close(reason);
        } else {
          reject(new Error(reason));
        }
      };
    });
  }

  send(line: string): void {
    const socket = this.socket;
    if (socket?.readyState !== OPEN) {
      throw new Error('Not connected');
    }
    socket.send(line);
  }

  disconnect(): void {
    const socket = this.socket;
    if (!socket) {
      return;
    }
    this.socket = undefined;
    // A connect still waiting for "open" is settled, so its caller does not wait forever.
    const abort = this.abortPending;
    this.abortPending = undefined;
    abort?.(new Error('Connection attempt aborted.'));
    socket.close(1000, 'client disconnect');
  }
}

function describeClose(code: number, reason: string): string {
  if (reason) {
    return reason;
  }
  if (code === 1006) {
    return 'Dev bridge not reachable (is Uix.Inspector --dev-ws running, and is the token current?)';
  }
  return `Dev bridge closed the connection (code ${code})`;
}
