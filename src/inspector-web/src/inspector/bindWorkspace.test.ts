import { describe, expect, it } from 'vitest';
import { ConnectionManager } from '../connection/connectionManager.ts';
import { PROTOCOL_VERSION, type UixMethodMap } from '../generated/protocol.ts';
import { RpcError } from '../rpc/errors.ts';
import type { Transport, TransportEvents } from '../rpc/transport.ts';
import { FakeDaemon, sampleTree, settle } from '../testing/fakeDaemon.ts';
import { bindWorkspace } from './bindWorkspace.ts';

/** Speaks JSON-RPC lines and answers from a FakeDaemon (hello included). */
class DaemonTransport implements Transport {
  readonly kind = 'fake';
  readonly hostProcessIds = [900];
  private events: TransportEvents | undefined;
  private readonly daemon: FakeDaemon;

  constructor(daemon: FakeDaemon) {
    this.daemon = daemon;
  }

  connect(events: TransportEvents): Promise<void> {
    this.events = events;
    return Promise.resolve();
  }

  send(line: string): void {
    const message = JSON.parse(line) as { id?: number; method: keyof UixMethodMap; params: never };
    if (message.id === undefined) {
      return;
    }
    const id = message.id;
    const answer =
      message.method === 'system.hello'
        ? Promise.resolve({ serverVersion: '1.0.0', protocolVersion: PROTOCOL_VERSION, drivers: ['uia'], capabilities: [] })
        : this.daemon.request(message.method, message.params);
    answer.then(
      (result) => this.events?.message(JSON.stringify({ jsonrpc: '2.0', id, result })),
      (error: unknown) =>
        this.events?.message(
          JSON.stringify({ jsonrpc: '2.0', id, error: { code: error instanceof RpcError ? error.code : -1, message: String(error) } }),
        ),
    );
  }

  disconnect(): void {
    this.events = undefined;
  }

  drop(): void {
    const events = this.events;
    this.events = undefined;
    events?.close('daemon gone');
  }
}

describe('bindWorkspace', () => {
  it('loads the tree on connect and empties everything when the connection drops', async () => {
    const daemon = new FakeDaemon(sampleTree());
    const transport = new DaemonTransport(daemon);
    const manager = new ConnectionManager(transport, { retryDelaysMs: [60_000] });
    const { workspace, unbind } = bindWorkspace(manager);
    manager.start();
    await settle(60);
    expect(manager.getState().status).toBe('connected');
    expect(workspace.tree.roots).toEqual(['e:1']);

    await workspace.tree.expand('e:1');
    workspace.select('e:2');
    await settle(30);
    expect(workspace.properties.getState().status).toBe('loaded');

    transport.drop();
    expect(manager.getState().status).toBe('disconnected');
    expect(workspace.tree.roots).toEqual([]);
    expect(workspace.properties.getState().status).toBe('idle');

    unbind();
    manager.dispose();
  });
});
