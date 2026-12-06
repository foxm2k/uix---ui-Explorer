import type { Transport, TransportEvents } from './connection.ts';

/**
 * Test build only (SPEC-PHASE6 §13, never in the production bundle): instead of the native port, a WebSocket to the loopback test
 * bridge of the desktop tests, which starts the real native host and relays the messages. The test writes the bridge port into
 * `test-bridge.json` next to the manifest of its private copy of the test build.
 */
export function testTransport(events: TransportEvents): Transport {
  let socket: WebSocket | undefined;
  const state = { closed: false };
  const queue: string[] = [];
  const close = (reason: string): void => {
    if (!state.closed) {
      state.closed = true;
      events.onClose(reason);
    }
  };

  void (async () => {
    try {
      const response = await fetch(chrome.runtime.getURL('test-bridge.json'));
      const config = (await response.json()) as { port?: unknown };
      if (typeof config.port !== 'number' || state.closed) {
        close('test-bridge.json has no port');
        return;
      }

      socket = new WebSocket(`ws://127.0.0.1:${config.port}/bridge`);
      socket.onopen = () => {
        for (const text of queue.splice(0)) {
          socket?.send(text);
        }
      };
      socket.onmessage = (event: MessageEvent) => {
        if (typeof event.data === 'string') {
          events.onMessage(JSON.parse(event.data) as unknown);
        }
      };
      socket.onclose = () => {
        close('the test bridge closed the connection');
      };
    } catch {
      close('no test bridge');
    }
  })();

  return {
    send(message) {
      const text = JSON.stringify(message);
      if (socket?.readyState === WebSocket.OPEN) {
        socket.send(text);
      } else if (!state.closed) {
        queue.push(text);
      }
    },
    close() {
      socket?.close();
      close('closed');
    },
  };
}
