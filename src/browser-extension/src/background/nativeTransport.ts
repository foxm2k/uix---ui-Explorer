import { HostName } from './names.ts';
import type { Transport, TransportEvents } from './connection.ts';

/** Production transport: `chrome.runtime.connectNative("uix.bridge")` (the browser frames the messages, SPEC-PHASE6 §4.1). */
export function nativeTransport(events: TransportEvents): Transport {
  const port = chrome.runtime.connectNative(HostName);
  port.onMessage.addListener((message: unknown) => {
    events.onMessage(message);
  });
  port.onDisconnect.addListener(() => {
    events.onClose(chrome.runtime.lastError?.message ?? 'the native host closed the connection');
  });
  return {
    send(message) {
      try {
        port.postMessage(message);
      } catch {
        // the port is already disconnected; onDisconnect reports it
      }
    },
    close() {
      port.disconnect();
    },
  };
}
