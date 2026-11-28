// Interop check of the web client stack (ConnectionManager → JsonRpcClient → WebSocketTransport) against the real shell
// dev bridge (DevWebSocketServer → LineBridge → named pipe) and the real daemon RPC host (StreamJsonRpc).
// Driven by tests/Uix.Inspector.Tests/TsClientInteropTests.cs, which hosts both with a fake platform.
// Runs with Node's built-in TypeScript support: node scripts/interop-check.ts <ws-url> <token> <origin>
//
// Stdout protocol (one line each): "STEP <name>" after each passed step, "CANCEL_SENT" after the abort,
// "PICKER_STARTED" when the test should drive the fake picker input, "PICKED <selector>" at the end,
// "FAIL <message>" on the first failure (exit code 1).
import { ConnectionManager } from '../src/connection/connectionManager.ts';
import { isRpcError, selectorSyntaxData, type ErrorName } from '../src/rpc/errors.ts';
import { WebSocketTransport, type WebSocketLike } from '../src/rpc/webSocketTransport.ts';

const [url, token, origin] = process.argv.slice(2);
if (!url || !token || !origin) {
  console.log('FAIL usage: node scripts/interop-check.ts <ws-url> <token> <origin>');
  process.exit(1);
}

function fail(message: string): never {
  console.log(`FAIL ${message}`);
  process.exit(1);
}

function check(condition: boolean, message: string): void {
  if (!condition) {
    fail(message);
  }
}

function step(name: string): void {
  console.log(`STEP ${name}`);
}

function describe(error: unknown): string {
  return error instanceof Error ? `${error.name}: ${error.message}` : String(error);
}

async function expectError(promise: Promise<unknown>, name: ErrorName): Promise<unknown> {
  try {
    await promise;
  } catch (error) {
    check(isRpcError(error, name), `expected ${name}, got ${describe(error)}`);
    return error;
  }
  return fail(`expected ${name}, but the request succeeded`);
}

function withTimeout<T>(promise: Promise<T>, ms: number, what: string): Promise<T> {
  return Promise.race([
    promise,
    new Promise<T>((_, reject) => {
      setTimeout(() => {
        reject(new Error(`timed out waiting for ${what}`));
      }, ms).unref();
    }),
  ]);
}

// Node's WebSocket (undici) accepts extra headers; a browser sends Origin by itself.
const NodeWebSocket = WebSocket as unknown as new (url: string, init: { headers: Record<string, string> }) => WebSocketLike;
const transport = new WebSocketTransport({ url, token }, (target) => new NodeWebSocket(target, { headers: { Origin: origin } }));
const manager = new ConnectionManager(transport, {
  clientName: 'ts-interop',
  onProblem: (problem) => {
    fail(`protocol problem: ${problem}`);
  },
});

// 1. Connect + system.hello through the bridge.
const connected = new Promise<void>((resolve) => {
  manager.subscribe(() => {
    const state = manager.getState();
    if (state.status === 'connected') {
      resolve();
    } else if (state.status === 'incompatible') {
      fail(state.reason);
    }
  });
});
manager.start();
await withTimeout(connected, 10000, 'connected');
const state = manager.getState();
check(state.status === 'connected' && state.hello.serverVersion === '9.9.9-test', `state ${JSON.stringify(state)}`);
check(state.status === 'connected' && state.hello.drivers.includes('uia'), 'drivers');
step('hello');

// 2. Typed requests.
const roots = await manager.request('tree.roots', {});
check(roots.nodes.length === 1 && roots.nodes[0]?.role === 'pane', 'tree.roots');
const children = await manager.request('tree.children', { elementId: roots.nodes[0]?.elementId ?? '', view: 'control' });
check(children.total === 1 && children.nodes[0]?.aid === 'FakeWindow', 'tree.children');
step('requests');

// 3. Error codes and error data as the server sends them.
await expectError(manager.request('element.properties', { elementId: 'bogus' }), 'InvalidParams');
await expectError(manager.request('element.properties', { elementId: 'e:999999' }), 'ElementStale');
const syntax = await expectError(manager.request('selector.validate', { text: 'window[' }), 'SelectorSyntax');
const data = selectorSyntaxData(syntax);
check(data !== undefined && data.start === 7 && data.expected.length > 0, `SelectorSyntax data ${JSON.stringify(data)}`);
await expectError(manager.request('element.fromPoint', { x: 0, y: -50 }), 'NotFound');
step('errors');

// 4. Cancellation: the test makes every driver lookup hang until cancelled; aborting must reach the server.
const abort = new AbortController();
const hanging = manager.request('selector.validate', { text: '>> button', timeoutMs: 60000 }, { signal: abort.signal });
setTimeout(() => {
  abort.abort();
}, 300);
await expectError(hanging, 'RequestCancelled');
console.log('CANCEL_SENT');
step('cancel');
const again = await manager.request('tree.roots', {});
check(again.nodes.length === 1, 'request after cancel');

// 5. Notifications: the test drives the fake picker once it sees PICKER_STARTED.
const hovered = new Promise<string>((resolve) => {
  manager.onNotification('picker.hover', (n) => {
    resolve(n.node.aid ?? '');
  });
});
const picked = new Promise<string>((resolve) => {
  manager.onNotification('picker.picked', (n) => {
    resolve(n.selector ?? '');
  });
});
await manager.request('picker.start', {});
console.log('PICKER_STARTED');
const hoverAid = await withTimeout(hovered, 10000, 'picker.hover');
check(hoverAid === 'el1', `hover aid ${hoverAid}`);
const selector = await withTimeout(picked, 10000, 'picker.picked');
step('notifications');
console.log(`PICKED ${selector}`);

manager.dispose();
process.exit(0);
