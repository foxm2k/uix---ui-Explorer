import type { Transport } from '../rpc/transport.ts';
import { findWebViewHost, WebViewTransport } from '../rpc/webViewTransport.ts';
import { readDevBridgeAddress, WebSocketTransport } from '../rpc/webSocketTransport.ts';

/**
 * Picks the bridge to the daemon: the dev WebSocket if the page URL carries `?bridge=…&token=…` (Vite dev server,
 * opened by `Uix.Inspector --dev-ws`), otherwise WebView2 `postMessage` inside the Inspector shell.
 */
export function createTransport(search: string = location.search, scope: unknown = globalThis): Transport | undefined {
  const dev = readDevBridgeAddress(search);
  if (dev) {
    return new WebSocketTransport(dev);
  }
  const host = findWebViewHost(scope);
  return host ? new WebViewTransport(host) : undefined;
}
