import { afterEach, describe, expect, it, vi } from 'vitest';
import { createTransport } from '../connection/createTransport.ts';
import type { TransportEvents } from './transport.ts';
import { findWebViewHost, WEBVIEW_CONNECT_TIMEOUT_MS, WebViewTransport, type WebViewHost } from './webViewTransport.ts';
import { readDevBridgeAddress, WebSocketTransport, type WebSocketLike } from './webSocketTransport.ts';

class FakeHost implements WebViewHost {
  readonly posted: unknown[] = [];
  private listener: ((event: { data: unknown }) => void) | undefined;

  postMessage(message: unknown): void {
    this.posted.push(message);
  }

  addEventListener(_type: 'message', listener: (event: { data: unknown }) => void): void {
    this.listener = listener;
  }

  removeEventListener(): void {
    this.listener = undefined;
  }

  fromShell(data: unknown): void {
    this.listener?.({ data });
  }

  get attached(): boolean {
    return this.listener !== undefined;
  }
}

function recorder() {
  const messages: string[] = [];
  const closes: string[] = [];
  const events: TransportEvents = {
    message: (line) => messages.push(line),
    close: (reason) => closes.push(reason),
  };
  return { messages, closes, events };
}

afterEach(() => {
  vi.useRealTimers();
});

describe('WebViewTransport', () => {
  it('asks the shell to connect and resolves on "connected" for its session', async () => {
    const host = new FakeHost();
    const transport = new WebViewTransport(host, 0);
    const { events } = recorder();

    const connecting = transport.connect(events, { autoStart: true });
    expect(host.posted).toEqual([{ type: 'connect', session: 1, autoStart: true }]);

    host.fromShell({ type: 'connected', session: 0, daemonStarted: false }); // stale session: ignored
    host.fromShell({ type: 'connected', session: 1, daemonStarted: true });
    await connecting;
    expect(transport.daemonStarted).toBe(true);
  });

  it('relays JSON-RPC lines as plain strings in both directions while connected', async () => {
    const host = new FakeHost();
    const transport = new WebViewTransport(host, 0);
    const { events, messages } = recorder();

    expect(() => {
      transport.send('{}');
    }).toThrow('Not connected');
    host.fromShell('{"early":true}'); // not connected yet: dropped
    const connecting = transport.connect(events, { autoStart: false });
    host.fromShell({ type: 'connected', session: 1, daemonStarted: false });
    await connecting;

    transport.send('{"jsonrpc":"2.0","id":1,"method":"system.hello","params":{}}');
    host.fromShell('{"jsonrpc":"2.0","id":1,"result":{}}');
    expect(host.posted.at(-1)).toBe('{"jsonrpc":"2.0","id":1,"method":"system.hello","params":{}}');
    expect(messages).toEqual(['{"jsonrpc":"2.0","id":1,"result":{}}']);
  });

  it('rejects with the shell message when the connect fails', async () => {
    const host = new FakeHost();
    const transport = new WebViewTransport(host, 0);
    const connecting = transport.connect(recorder().events, { autoStart: true });
    host.fromShell({ type: 'connectFailed', session: 1, message: 'uix.exe not found' });
    await expect(connecting).rejects.toThrow('uix.exe not found');
  });

  it('reports a drop once and ignores lines after it', async () => {
    const host = new FakeHost();
    const transport = new WebViewTransport(host, 0);
    const { events, messages, closes } = recorder();
    const connecting = transport.connect(events, { autoStart: true });
    host.fromShell({ type: 'connected', session: 1, daemonStarted: false });
    await connecting;

    host.fromShell({ type: 'disconnected', session: 1, reason: 'daemon exited' });
    host.fromShell({ type: 'disconnected', session: 1, reason: 'again' });
    host.fromShell('{"late":true}');
    expect(closes).toEqual(['daemon exited']);
    expect(messages).toEqual([]);
  });

  it('tells the shell to disconnect the old session on reconnect and on dispose', async () => {
    const host = new FakeHost();
    const transport = new WebViewTransport(host, 0);
    const first = transport.connect(recorder().events, { autoStart: true });
    host.fromShell({ type: 'connected', session: 1, daemonStarted: false });
    await first;

    const second = transport.connect(recorder().events, { autoStart: false }).catch((e: unknown) => e);
    expect(host.posted.slice(-2)).toEqual([
      { type: 'disconnect', session: 1 },
      { type: 'connect', session: 2, autoStart: false },
    ]);

    transport.dispose();
    expect(host.posted.at(-1)).toEqual({ type: 'disconnect', session: 2 });
    expect(host.attached).toBe(false);
    expect(await second).toBeInstanceOf(Error); // the aborted attempt rejects
  });

  it('gives up when the shell never answers', async () => {
    vi.useFakeTimers();
    const host = new FakeHost();
    const transport = new WebViewTransport(host, 0);
    const connecting = transport.connect(recorder().events, { autoStart: true }).catch((e: unknown) => e);
    vi.advanceTimersByTime(WEBVIEW_CONNECT_TIMEOUT_MS);
    expect(await connecting).toBeInstanceOf(Error);
    expect(host.posted.at(-1)).toEqual({ type: 'disconnect', session: 1 });
  });

  it('takes the host process ids from "connected" and asks the shell to activate only while connected', async () => {
    const host = new FakeHost();
    const transport = new WebViewTransport(host, 0);
    transport.activateHost(); // not connected: nothing
    expect(host.posted).toEqual([]);
    const connecting = transport.connect(recorder().events, { autoStart: true });
    host.fromShell({ type: 'connected', session: 1, daemonStarted: false, hostProcessIds: [10, 'x', 20] });
    await connecting;
    expect(transport.hostProcessIds).toEqual([10, 20]);
    transport.activateHost();
    expect(host.posted.at(-1)).toEqual({ type: 'activate', session: 1 });
  });

  it('starts at a random session number so a reloaded page does not reuse the old one', () => {
    const first = new FakeHost();
    const second = new FakeHost();
    void new WebViewTransport(first).connect(recorder().events, { autoStart: true }).catch(() => undefined);
    void new WebViewTransport(second).connect(recorder().events, { autoStart: true }).catch(() => undefined);
    const a = (first.posted[0] as { session: number }).session;
    const b = (second.posted[0] as { session: number }).session;
    expect(Number.isInteger(a) && a > 0 && a < 2 ** 31).toBe(true);
    expect(a).not.toBe(b);
  });

  it('finds the WebView2 host only if it looks like one', () => {
    const host = new FakeHost();
    expect(findWebViewHost({ chrome: { webview: host } })).toBe(host);
    expect(findWebViewHost({})).toBeUndefined();
    expect(findWebViewHost({ chrome: { webview: { postMessage: 1 } } })).toBeUndefined();
  });
});

class FakeSocket implements WebSocketLike {
  readyState = 0;
  onopen: ((event: Event) => void) | null = null;
  onmessage: ((event: MessageEvent) => void) | null = null;
  onclose: ((event: CloseEvent) => void) | null = null;
  onerror: ((event: Event) => void) | null = null;
  readonly sent: string[] = [];
  closedWith: [number | undefined, string | undefined] | undefined;

  readonly url: string;

  constructor(url: string) {
    this.url = url;
  }

  send(data: string): void {
    this.sent.push(data);
  }

  close(code?: number, reason?: string): void {
    this.closedWith = [code, reason];
    this.readyState = 3;
  }

  open(): void {
    this.readyState = 1;
    this.onopen?.(new Event('open'));
  }

  receive(data: unknown): void {
    this.onmessage?.({ data } as MessageEvent);
  }

  serverClose(code: number, reason: string): void {
    this.readyState = 3;
    this.onclose?.({ code, reason } as CloseEvent);
  }
}

describe('WebSocketTransport', () => {
  const address = { url: 'ws://127.0.0.1:47800/', token: 'a+b/c' };

  function create() {
    const sockets: FakeSocket[] = [];
    const transport = new WebSocketTransport(address, (url) => {
      const socket = new FakeSocket(url);
      sockets.push(socket);
      return socket;
    });
    return { transport, sockets };
  }

  it('connects with token and autostart flag and relays text frames', async () => {
    const { transport, sockets } = create();
    const { events, messages } = recorder();
    const connecting = transport.connect(events, { autoStart: true });
    const socket = sockets[0];
    expect(socket?.url).toBe('ws://127.0.0.1:47800/?token=a%2Bb%2Fc&autostart=1');
    socket?.open();
    await connecting;

    transport.send('{"jsonrpc":"2.0"}');
    socket?.receive('{"jsonrpc":"2.0","id":1,"result":{}}');
    socket?.receive(new ArrayBuffer(2)); // binary frames are not part of the protocol
    expect(socket?.sent).toEqual(['{"jsonrpc":"2.0"}']);
    expect(messages).toEqual(['{"jsonrpc":"2.0","id":1,"result":{}}']);
  });

  it('rejects if the socket closes before it opens, with the close reason', async () => {
    const { transport, sockets } = create();
    const connecting = transport.connect(recorder().events, { autoStart: false });
    expect(sockets[0]?.url).toContain('autostart=0');
    sockets[0]?.serverClose(1011, 'No Uix daemon is listening');
    await expect(connecting).rejects.toThrow('No Uix daemon is listening');
  });

  it('reports a drop after open and explains an abnormal close', async () => {
    const { transport, sockets } = create();
    const { events, closes } = recorder();
    const connecting = transport.connect(events, { autoStart: true });
    sockets[0]?.open();
    await connecting;
    sockets[0]?.serverClose(1006, '');
    expect(closes[0]).toContain('not reachable');
    expect(() => {
      transport.send('{}');
    }).toThrow('Not connected');
  });

  it('rejects a connect that is superseded before the socket opened', async () => {
    const { transport, sockets } = create();
    const first = transport.connect(recorder().events, { autoStart: true }).catch((e: unknown) => e);
    const second = transport.connect(recorder().events, { autoStart: true });
    expect(await first).toBeInstanceOf(Error);
    sockets[1]?.open();
    await second;
  });

  it('closes the old socket on reconnect and ignores its events', async () => {
    const { transport, sockets } = create();
    const { events, closes } = recorder();
    const first = transport.connect(events, { autoStart: true });
    sockets[0]?.open();
    await first;

    void transport.connect(events, { autoStart: true });
    expect(sockets[0]?.closedWith).toEqual([1000, 'client disconnect']);
    sockets[0]?.serverClose(1000, 'late');
    expect(closes).toEqual([]);
  });

  it('accepts only ws://127.0.0.1 bridge addresses from the page URL', () => {
    expect(readDevBridgeAddress('?bridge=ws://127.0.0.1:47800/&token=t')).toEqual({ url: 'ws://127.0.0.1:47800/', token: 't' });
    expect(readDevBridgeAddress('?bridge=ws://evil.example:47800/&token=t')).toBeUndefined();
    expect(readDevBridgeAddress('?bridge=wss://127.0.0.1:1/&token=t')).toBeUndefined();
    expect(readDevBridgeAddress('?bridge=ws://127.0.0.1:47800/')).toBeUndefined();
    expect(readDevBridgeAddress('')).toBeUndefined();
  });
});

describe('createTransport', () => {
  it('prefers the dev bridge from the URL, then WebView2, else none', () => {
    const host = new FakeHost();
    expect(createTransport('?bridge=ws://127.0.0.1:1/&token=t', { chrome: { webview: host } })?.kind).toBe('Dev WebSocket bridge');
    expect(createTransport('', { chrome: { webview: host } })?.kind).toBe('WebView2 bridge');
    expect(createTransport('', {})).toBeUndefined();
  });
});
