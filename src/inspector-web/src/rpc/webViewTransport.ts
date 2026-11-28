import type { ConnectOptions, Transport, TransportEvents } from './transport.ts';

/** The part of `window.chrome.webview` (WebView2) the bridge uses. */
export interface WebViewHost {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (event: { data: unknown }) => void): void;
  removeEventListener(type: 'message', listener: (event: { data: unknown }) => void): void;
}

/**
 * Control messages between page and shell (objects; JSON-RPC lines travel as plain strings).
 * Page → shell: `connect`, `disconnect`. Shell → page: `connected`, `connectFailed`, `disconnected`.
 * Every message carries the page's `session` number so late messages of an old connection are ignored.
 */
export type BridgeControlToShell =
  | { type: 'connect'; session: number; autoStart: boolean }
  | { type: 'disconnect'; session: number }
  | { type: 'activate'; session: number };

export type BridgeControlFromShell =
  | { type: 'connected'; session: number; daemonStarted: boolean; hostProcessIds: number[] }
  | { type: 'connectFailed'; session: number; message: string }
  | { type: 'disconnected'; session: number; reason: string };

/** Upper bound for a connect including a daemon auto-start (the shell itself gives up after ~15 s). */
export const WEBVIEW_CONNECT_TIMEOUT_MS = 30_000;

/** Returns the WebView2 host object if the page runs inside the Inspector shell. */
export function findWebViewHost(scope: unknown = globalThis): WebViewHost | undefined {
  const chrome = (scope as { chrome?: { webview?: unknown } }).chrome;
  const webview = chrome?.webview;
  if (typeof webview !== 'object' || webview === null) {
    return undefined;
  }
  const candidate = webview as Partial<WebViewHost>;
  return typeof candidate.postMessage === 'function' && typeof candidate.addEventListener === 'function'
    ? (webview as WebViewHost)
    : undefined;
}

/** Transport over the WebView2 `postMessage` bridge of `Uix.Inspector`. */
export class WebViewTransport implements Transport {
  readonly kind = 'WebView2 bridge';
  private readonly host: WebViewHost;
  private session: number;
  private state: 'idle' | 'connecting' | 'connected' = 'idle';
  private events: TransportEvents | undefined;
  private pendingConnect: { resolve(): void; reject(error: Error): void; timer: ReturnType<typeof setTimeout> } | undefined;
  private readonly listener = (event: { data: unknown }): void => {
    this.onHostMessage(event.data);
  };

  /**
   * @param firstSession Session numbers continue from here. Random by default, so a reloaded page never reuses the
   *   number of the page before it (a late message of the old page cannot be mistaken for one of the new page).
   */
  constructor(host: WebViewHost, firstSession: number = Math.floor(Math.random() * 0x40000000)) {
    this.host = host;
    this.session = firstSession;
    host.addEventListener('message', this.listener);
  }

  /** True after the shell confirmed the daemon was started for this connection. */
  daemonStarted = false;

  /** Processes of the shell and its WebView2, from the `connected` message. */
  hostProcessIds: readonly number[] = [];

  /** Brings the Inspector window to the front (e.g. after a pick in another application). */
  activateHost(): void {
    if (this.state === 'connected') {
      this.post({ type: 'activate', session: this.session });
    }
  }

  connect(events: TransportEvents, options: ConnectOptions): Promise<void> {
    this.disconnect();
    const session = ++this.session;
    this.events = events;
    this.state = 'connecting';
    this.daemonStarted = false;
    return new Promise<void>((resolve, reject) => {
      const timer = setTimeout(() => {
        this.failConnect(new Error('The Inspector shell did not answer the connect request.'));
      }, WEBVIEW_CONNECT_TIMEOUT_MS);
      this.pendingConnect = { resolve, reject, timer };
      this.post({ type: 'connect', session, autoStart: options.autoStart });
    });
  }

  send(line: string): void {
    if (this.state !== 'connected') {
      throw new Error('Not connected');
    }
    this.host.postMessage(line);
  }

  disconnect(): void {
    if (this.state === 'idle') {
      return;
    }
    const session = this.session;
    this.failConnect(new Error('Connection attempt aborted.'), false);
    this.state = 'idle';
    this.events = undefined;
    this.post({ type: 'disconnect', session });
  }

  /** Detaches from the host (tests, page unload). */
  dispose(): void {
    this.disconnect();
    this.host.removeEventListener('message', this.listener);
  }

  private post(message: BridgeControlToShell): void {
    this.host.postMessage(message);
  }

  private onHostMessage(data: unknown): void {
    if (typeof data === 'string') {
      // Lines of an old or not yet confirmed connection are dropped; the shell sends them only while connected.
      if (this.state === 'connected') {
        this.events?.message(data);
      }
      return;
    }
    const control = parseControl(data);
    if (!control || control.session !== this.session) {
      return;
    }
    switch (control.type) {
      case 'connected':
        if (this.state === 'connecting') {
          this.state = 'connected';
          this.daemonStarted = control.daemonStarted;
          this.hostProcessIds = control.hostProcessIds;
          const pending = this.pendingConnect;
          this.pendingConnect = undefined;
          if (pending) {
            clearTimeout(pending.timer);
            pending.resolve();
          }
        }
        break;
      case 'connectFailed':
        this.failConnect(new Error(control.message));
        break;
      case 'disconnected': {
        if (this.state === 'connecting') {
          this.failConnect(new Error(control.reason));
          break;
        }
        const events = this.events;
        this.state = 'idle';
        this.events = undefined;
        events?.close(control.reason);
        break;
      }
    }
  }

  private failConnect(error: Error, notifyShell = true): void {
    const pending = this.pendingConnect;
    if (!pending) {
      return;
    }
    this.pendingConnect = undefined;
    clearTimeout(pending.timer);
    if (notifyShell && this.state === 'connecting') {
      this.state = 'idle';
      this.events = undefined;
      this.post({ type: 'disconnect', session: this.session });
    }
    pending.reject(error);
  }
}

function parseControl(data: unknown): BridgeControlFromShell | undefined {
  if (typeof data !== 'object' || data === null) {
    return undefined;
  }
  const m = data as Record<string, unknown>;
  if (typeof m.session !== 'number') {
    return undefined;
  }
  switch (m.type) {
    case 'connected':
      return {
        type: 'connected',
        session: m.session,
        daemonStarted: m.daemonStarted === true,
        hostProcessIds: Array.isArray(m.hostProcessIds)
          ? m.hostProcessIds.filter((p): p is number => typeof p === 'number')
          : [],
      };
    case 'connectFailed':
      return { type: 'connectFailed', session: m.session, message: typeof m.message === 'string' ? m.message : 'Connect failed' };
    case 'disconnected':
      return { type: 'disconnected', session: m.session, reason: typeof m.reason === 'string' ? m.reason : 'Disconnected' };
    default:
      return undefined;
  }
}
