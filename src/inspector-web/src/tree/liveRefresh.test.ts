import { describe, expect, it } from 'vitest';
import type { TreeChange } from '../generated/protocol.ts';
import { FakeDaemon, sampleTree, settle, summary } from '../testing/fakeDaemon.ts';
import { Workspace } from '../inspector/workspace.ts';
import type { TreeRow } from './treeStore.ts';

function names(rows: readonly TreeRow[]): string[] {
  return rows.map((r) => (r.kind === 'node' ? `${'  '.repeat(r.depth)}${r.node.summary.name ?? r.node.summary.role}` : `${'  '.repeat(r.depth)}[${r.kind}]`));
}

async function setup(capabilities: string[] = ['tree', 'treeWatch']) {
  const daemon = new FakeDaemon(sampleTree());
  let caps = capabilities;
  const workspace = new Workspace({
    request: daemon.request,
    onNotification: daemon.onNotification,
    hostProcessIds: () => [900],
    activateHost: () => undefined,
    capabilities: () => caps,
  });
  await workspace.onConnected();
  await workspace.tree.expand('e:1');
  await workspace.tree.expand('e:2');
  await workspace.tree.expand('e:20');
  await settle();
  await workspace.live.idle;
  await settle();
  const changed = async (...changes: TreeChange[]): Promise<void> => {
    daemon.notify('tree.changed', { changes });
    await settle();
    await workspace.live.idle;
    await settle();
  };
  return {
    daemon,
    workspace,
    changed,
    setCapabilities: (next: string[]) => {
      caps = next;
    },
  };
}

describe('LiveRefresh (S24, SPEC-PHASE5 §3.6)', () => {
  it('watches the expanded nodes and follows expand and collapse', async () => {
    const { daemon, workspace } = await setup();
    expect([...daemon.watched].sort()).toEqual(['e:1', 'e:2', 'e:20']);
    expect(daemon.watchedView).toBe('control');
    expect(workspace.live.watchedIds.size).toBe(3);

    workspace.tree.collapse('e:20');
    await settle();
    expect([...daemon.watched].sort()).toEqual(['e:1', 'e:2']);

    // A collapsed parent hides its expanded children: they are not watched either.
    await workspace.tree.expand('e:20');
    workspace.tree.collapse('e:2');
    await settle();
    expect([...daemon.watched]).toEqual(['e:1']);
  });

  it('reads newly watched children once more (a change before the watch is not lost)', async () => {
    const { daemon, workspace } = await setup();
    workspace.tree.collapse('e:20');
    await settle();
    daemon.addChild('e:20', { id: 'e:1003', role: 'listitem', name: 'Rechnung neu', pid: 200 }); // between load and watch
    await workspace.tree.expand('e:20');
    await settle();
    await workspace.live.idle;
    await settle();
    expect(daemon.watched.has('e:20')).toBe(true);
    expect(workspace.tree.node('e:20')?.childIds).toContain('e:1003');
  });

  it('reloads children in place and keeps selection and expansion', async () => {
    const { daemon, workspace, changed } = await setup();
    workspace.select('e:1001');
    daemon.addChild('e:20', { id: 'e:1003', role: 'listitem', name: 'Rechnung neu', pid: 200 });
    daemon.addChild('e:2', { id: 'e:30', role: 'button', name: 'Neu', pid: 200 });
    const before = workspace.tree.node('e:20');

    await changed({ elementId: 'e:20', kind: 'children' }, { elementId: 'e:2', kind: 'children' });

    expect(names(workspace.tree.rows())).toEqual([
      'Desktop 1',
      '  Test App',
      '    OK',
      '    Cancel',
      '    Status: ready',
      '    list',
      '      Rechnung 0',
      '      Rechnung 1',
      '      Rechnung 2',
      '      Rechnung neu',
      '    Neu',
      '  Other App',
    ]);
    expect(workspace.tree.selectedId).toBe('e:1001');
    expect(workspace.tree.node('e:20')?.expanded).toBe(true);
    expect(workspace.tree.node('e:20')).not.toBe(before); // re-added at the same place, expansion carried over
    expect(workspace.tree.rows().some((r) => r.kind === 'loading')).toBe(false); // no loading flicker
  });

  it('applies updates to a node and drops removed children', async () => {
    const { daemon, workspace, changed } = await setup();
    daemon.rename('e:20', 'Rechnungen');
    await changed({ elementId: 'e:20', kind: 'updated', node: summary(daemon.element('e:20')) });
    expect(workspace.tree.node('e:20')?.summary.name).toBe('Rechnungen');

    daemon.removeElement('e:1000');
    await changed({ elementId: 'e:20', kind: 'children' });
    expect(workspace.tree.node('e:20')?.childIds).toEqual(['e:1001', 'e:1002']);
    expect(workspace.tree.node('e:1000')).toBeUndefined();
  });

  it('moves the selection of a removed element to its nearest ancestor and shows "removed"', async () => {
    const { daemon, workspace, changed } = await setup();
    workspace.select('e:1002');
    await settle();
    expect(workspace.properties.getState().status).toBe('loaded');

    daemon.removeElement('e:1002');
    await changed({ elementId: 'e:20', kind: 'children' });
    expect(workspace.tree.selectedId).toBe('e:20');
    expect(workspace.properties.getState()).toEqual({ status: 'removed', elementId: 'e:20', label: 'listitem · Rechnung 2' });

    // A removed watched node: its subtree goes, a selection inside moves above it.
    workspace.select('e:1001');
    daemon.removeElement('e:20');
    await changed({ elementId: 'e:20', kind: 'removed' });
    expect(workspace.tree.node('e:1001')).toBeUndefined();
    expect(workspace.tree.selectedId).toBe('e:2');
    expect(workspace.properties.getState().status).toBe('removed');
    await settle();
    expect(daemon.watched.has('e:20')).toBe(false);

    // Selecting again loads properties as usual.
    workspace.select('e:2');
    await settle();
    expect(workspace.properties.getState().status).toBe('loaded');
  });

  it('buffers updates during a pick and applies them afterwards', async () => {
    const { daemon, workspace, changed } = await setup();
    workspace.select('e:1001');
    await workspace.startPick();
    expect(workspace.pick.isActive).toBe(true);

    daemon.addChild('e:20', { id: 'e:1003', role: 'listitem', name: 'Rechnung neu', pid: 200 });
    await changed({ elementId: 'e:20', kind: 'children' });
    expect(workspace.tree.node('e:20')?.childIds).toHaveLength(3);
    expect(workspace.live.pendingCount).toBe(1);

    daemon.notify('picker.cancelled', { reason: 'user' });
    await settle();
    await workspace.live.idle;
    await settle();
    expect(workspace.live.pendingCount).toBe(0);
    expect(workspace.tree.node('e:20')?.childIds).toEqual(['e:1000', 'e:1001', 'e:1002', 'e:1003']);
    expect(workspace.tree.selectedId).toBe('e:1001');
  });

  it('reloads every watched node on resync', async () => {
    const { daemon, workspace } = await setup();
    daemon.addChild('e:20', { id: 'e:1003', role: 'listitem', name: 'Rechnung neu', pid: 200 });
    daemon.addChild('e:1', { id: 'e:6', role: 'window', name: 'Third App', pid: 400 });
    const before = daemon.callsOf('tree.children').length;
    daemon.notify('tree.changed', { changes: [], resync: true });
    await settle();
    await workspace.live.idle;
    await settle();
    expect(daemon.callsOf('tree.children').length - before).toBe(3);
    expect(workspace.tree.node('e:20')?.childIds).toContain('e:1003');
    expect(workspace.tree.node('e:1')?.childIds).toContain('e:6');
  });

  it('switching off unwatches and ignores notifications; without the capability nothing is watched', async () => {
    const { daemon, workspace, changed } = await setup();
    workspace.live.setEnabled(false);
    await settle();
    expect(daemon.callsOf('tree.unwatch')).toHaveLength(1);
    expect(daemon.watched.size).toBe(0);
    daemon.addChild('e:20', { id: 'e:1003', role: 'listitem', name: 'Rechnung neu', pid: 200 });
    await changed({ elementId: 'e:20', kind: 'children' });
    expect(workspace.tree.node('e:20')?.childIds).toHaveLength(3);

    workspace.live.setEnabled(true);
    await settle();
    expect(daemon.watched.size).toBe(3);

    const older = await setup(['tree']);
    expect(older.workspace.live.supported).toBe(false);
    expect(older.daemon.callsOf('tree.watch')).toHaveLength(0);
  });

  it('switching off while the first watch is pending still unwatches', async () => {
    const daemon = new FakeDaemon(sampleTree());
    const workspace = new Workspace({
      request: daemon.request,
      onNotification: daemon.onNotification,
      hostProcessIds: () => [],
      activateHost: () => undefined,
      capabilities: () => ['tree', 'treeWatch'],
    });
    await workspace.onConnected();
    daemon.hold();
    const expanding = workspace.tree.expand('e:1');
    await settle();
    workspace.live.setEnabled(false);
    daemon.release();
    await expanding;
    await settle();
    expect(daemon.callsOf('tree.unwatch')).toHaveLength(1);
    expect(workspace.live.watchedIds.size).toBe(0);
  });

  it('does not ask again for rejected elements while they stay expanded', async () => {
    const { daemon, workspace } = await setup();
    daemon.rejectWatch.add('e:1001');
    workspace.tree.collapse('e:20');
    await settle();
    await workspace.tree.expand('e:20');
    await workspace.tree.expand('e:1001'); // a leaf: expanded, rejected
    await settle();
    const calls = daemon.callsOf('tree.watch').length;
    expect(workspace.live.watchedIds.has('e:1001')).toBe(false);
    workspace.select('e:1000'); // any tree change
    await settle();
    expect(daemon.callsOf('tree.watch')).toHaveLength(calls);
  });

  it('a view switch sends the new view; a reconnect watches again from scratch', async () => {
    const { daemon, workspace } = await setup();
    await workspace.setView('raw');
    await settle();
    expect(daemon.watchedView).toBe('raw');

    workspace.onDisconnected();
    expect(workspace.live.watchedIds.size).toBe(0);
    daemon.watched.clear(); // the daemon empties the set when the connection ends
    await workspace.onConnected();
    await workspace.tree.expand('e:1');
    await settle();
    expect([...daemon.watched]).toEqual(['e:1']);
  });
});
