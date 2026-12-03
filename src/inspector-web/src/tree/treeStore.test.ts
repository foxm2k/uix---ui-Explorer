import { describe, expect, it } from 'vitest';
import { RpcError } from '../rpc/errors.ts';
import { FakeDaemon, sampleTree, settle } from '../testing/fakeDaemon.ts';
import { navigateTree } from './treeNavigation.ts';
import { CHILD_PAGE_SIZE, MAX_REVEAL_CHILDREN, TreeStore, type TreeRow } from './treeStore.ts';

function labels(rows: readonly TreeRow[]): string[] {
  return rows.map((r) => {
    const indent = '  '.repeat(r.depth);
    switch (r.kind) {
      case 'node':
        return `${indent}${r.node.summary.name ?? r.node.summary.role}${r.match ? ' *' : ''}`;
      case 'more':
        return `${indent}[more ${r.remaining}]`;
      case 'loading':
        return `${indent}[loading]`;
      case 'error':
        return `${indent}[error ${r.error.kind}]`;
    }
  });
}

async function setup(listItems = 3) {
  const daemon = new FakeDaemon(sampleTree(listItems));
  const tree = new TreeStore(daemon.request);
  await tree.refresh();
  return { daemon, tree };
}

describe('TreeStore loading', () => {
  it('loads only the roots first and children only when a node is expanded', async () => {
    const { daemon, tree } = await setup();
    expect(labels(tree.rows())).toEqual(['Desktop 1']);
    expect(daemon.callsOf('tree.children')).toHaveLength(0);

    await tree.expand('e:1');
    expect(labels(tree.rows())).toEqual(['Desktop 1', '  Test App', '  Other App']);
    expect(daemon.callsOf('tree.children')[0]?.params).toEqual({ elementId: 'e:1', view: 'control', offset: 0, limit: CHILD_PAGE_SIZE });

    // Collapsing and expanding again uses the loaded children.
    tree.collapse('e:1');
    await tree.expand('e:1');
    expect(daemon.callsOf('tree.children')).toHaveLength(1);
  });

  it('shows a loading row while children load and coalesces concurrent expands', async () => {
    const { daemon, tree } = await setup();
    daemon.hold();
    const first = tree.expand('e:1');
    void tree.toggle('e:1'); // collapses
    const again = tree.expand('e:1');
    expect(labels(tree.rows())).toEqual(['Desktop 1', '  [loading]']);
    daemon.release();
    await Promise.all([first, again]);
    expect(daemon.callsOf('tree.children')).toHaveLength(1);
    expect(labels(tree.rows())).toEqual(['Desktop 1', '  Test App', '  Other App']);
  });

  it('pages large child lists with a "load more" row', async () => {
    const { daemon, tree } = await setup(CHILD_PAGE_SIZE + 20);
    await tree.expand('e:1');
    await tree.expand('e:2');
    await tree.expand('e:20');
    let rows = tree.rows();
    expect(rows.filter((r) => r.kind === 'node')).toHaveLength(3 + 3 + 1 + CHILD_PAGE_SIZE);
    expect(labels(rows).slice(-2)).toEqual(['      [more 20]', '  Other App']);

    await tree.loadMore('e:20');
    rows = tree.rows();
    expect(rows.filter((r) => r.kind === 'more')).toHaveLength(0);
    expect(tree.node('e:20')?.childIds).toHaveLength(CHILD_PAGE_SIZE + 20);
    expect(daemon.callsOf('tree.children').at(-1)?.params).toMatchObject({ elementId: 'e:20', offset: CHILD_PAGE_SIZE });
  });

  it('shows errors as a row under the node and retries on the next expand', async () => {
    const { daemon, tree } = await setup();
    await tree.expand('e:1');
    daemon.failures.set('tree.children:e:2', new RpcError(-32004, 'Access denied to an elevated process.'));
    await tree.expand('e:2');
    expect(labels(tree.rows())).toContain('    [error accessDenied]');
    expect(tree.node('e:2')?.error?.hint).toContain('administrator');

    daemon.failures.delete('tree.children:e:2');
    await tree.reloadChildren('e:2');
    expect(labels(tree.rows())).toContain('    OK');
  });

  it('classifies a vanished element as stale with a refresh hint', async () => {
    const { daemon, tree } = await setup();
    await tree.expand('e:1');
    daemon.failures.set('e:5', new RpcError(-32002, 'Unknown or expired elementId'));
    await tree.expand('e:5');
    expect(tree.node('e:5')?.error).toMatchObject({ kind: 'stale' });
    expect(tree.node('e:5')?.error?.hint).toContain('Refresh');
  });

  it('switches the view, keeps the expansion and drops answers for the old view', async () => {
    const { daemon, tree } = await setup();
    await tree.expand('e:1');
    await tree.expand('e:2');
    expect(labels(tree.rows())).toEqual(['Desktop 1', '  Test App', '    OK', '    Cancel', '    Status: ready', '    list', '  Other App']);

    await tree.setView('raw');
    expect(tree.view).toBe('raw');
    expect(labels(tree.rows())).toEqual(['Desktop 1', '  Test App', '    pane', '    list', '  Other App']);
    expect(daemon.callsOf('tree.children').at(-1)?.params).toMatchObject({ view: 'raw' });

    // A slow answer of the previous view must not overwrite the new one.
    daemon.hold();
    const raw = tree.refresh();
    const control = tree.setView('control');
    daemon.release();
    await Promise.all([raw, control]);
    expect(labels(tree.rows())).toEqual(['Desktop 1', '  Test App', '    OK', '    Cancel', '    Status: ready', '    list', '  Other App']);
  });

  it('refresh keeps expansion and selection of nodes that still exist', async () => {
    const { tree } = await setup();
    await tree.expand('e:1');
    await tree.expand('e:2');
    tree.select('e:11');
    await tree.refresh();
    expect(tree.node('e:2')?.expanded).toBe(true);
    expect(tree.selectedId).toBe('e:11');
  });

  it('reports a failing tree.roots', async () => {
    const daemon = new FakeDaemon(sampleTree());
    const tree = new TreeStore(async (method, params, options) => {
      if (method === 'tree.roots') {
        throw new RpcError(-31902, 'Not connected to the daemon');
      }
      return daemon.request(method, params, options);
    });
    await tree.refresh();
    expect(tree.rootError?.kind).toBe('connection');
    expect(tree.rows()).toEqual([]);
  });
});

describe('TreeStore filter', () => {
  it('filters only loaded nodes, keeps the path to matches and never fetches', async () => {
    const { daemon, tree } = await setup();
    await tree.expand('e:1');
    await tree.expand('e:2');
    tree.collapse('e:2'); // loaded but collapsed: still searched
    const before = daemon.calls.length;

    expect(labels(tree.rows('cancel'))).toEqual(['Desktop 1', '  Test App', '    Cancel *']);
    expect(labels(tree.rows('okbutton'))).toEqual(['Desktop 1', '  Test App', '    OK *']); // aid, case-insensitive
    expect(labels(tree.rows('window'))).toEqual(['Desktop 1', '  Test App *', '  Other App *']); // role
    expect(tree.rows('Rechnung')).toEqual([]); // the list is not loaded: no query is sent for it
    expect(tree.countMatches('button')).toBe(2);
    expect(tree.countMatches('button')).toBe(tree.rows('button').filter((r) => r.kind === 'node' && r.match).length);
    expect(daemon.calls.length).toBe(before);
  });

  it('whitespace-only filters show the normal tree', async () => {
    const { tree } = await setup();
    expect(labels(tree.rows('   '))).toEqual(['Desktop 1']);
  });
});

describe('TreeStore reveal (picked path)', () => {
  it('expands the path, selects the target and requests a scroll', async () => {
    const { daemon, tree } = await setup();
    const seq = tree.scrollTarget.seq;
    const result = await tree.reveal(daemon.path('e:11'));
    expect(result).toEqual({ complete: true, selectedId: 'e:11' });
    expect(tree.selectedId).toBe('e:11');
    expect(tree.scrollTarget).toEqual({ id: 'e:11', seq: seq + 1 });
    expect(labels(tree.rows())).toEqual(['Desktop 1', '  Test App', '    OK', '    Cancel', '    Status: ready', '    list', '  Other App']);
  });

  it('pages through large child lists to find the target', async () => {
    const { daemon, tree } = await setup(CHILD_PAGE_SIZE * 2 + 5);
    const target = `e:${1000 + CHILD_PAGE_SIZE * 2 + 2}`;
    const result = await tree.reveal(daemon.path(target));
    expect(result.complete).toBe(true);
    expect(daemon.callsOf('tree.children').filter((c) => (c.params as { elementId: string }).elementId === 'e:20')).toHaveLength(3);
  });

  it('selects the deepest ancestor when the path leaves the tree', async () => {
    const { daemon, tree } = await setup();
    const path = daemon.path('e:11');
    path.push({ elementId: 'e:999', tech: 'uia', role: 'text', pid: 1, isOffscreen: false });
    const result = await tree.reveal(path);
    expect(result).toEqual({ complete: false, selectedId: 'e:11' });
    expect(tree.selectedId).toBe('e:11');
  });

  // S18: a step into another driver that tree.children does not list (msaa) is shown under its parent; same-tech gaps are not.
  it('attaches an unstitched foreign element under its parent, but never bridges a same-tech gap', async () => {
    const { daemon, tree } = await setup();
    const path = daemon.path('e:11');
    path.push({ elementId: 'e:900', tech: 'msaa', role: 'client', pid: 200, isOffscreen: false });
    path.push({ elementId: 'e:901', tech: 'msaa', role: 'push-button', pid: 200, isOffscreen: false });
    daemon.addChild('e:11', { id: 'e:900', role: 'client', tech: 'msaa', unstitched: true, pid: 200, children: [{ id: 'e:901', role: 'push-button', tech: 'msaa', pid: 200 }] });
    const result = await tree.reveal(path);
    expect(result).toEqual({ complete: true, selectedId: 'e:901' });
    expect(tree.node('e:11')?.childIds).toEqual([]);
    expect(tree.node('e:11')?.attachedIds).toEqual(['e:900']);
    const keys = tree.rows().filter((r) => r.kind === 'node').map((r) => r.key);
    expect(keys.slice(keys.indexOf('e:11'), keys.indexOf('e:11') + 3)).toEqual(['e:11', 'e:900', 'e:901']);

    // A same-tech element missing from its parent's children stays unrevealed (as before S18).
    const gap = daemon.path('e:10');
    gap.push({ elementId: 'e:998', tech: 'uia', role: 'text', pid: 1, isOffscreen: false });
    expect(await tree.reveal(gap)).toEqual({ complete: false, selectedId: 'e:10' });
  });

  // Regression (review): a window that opened after the Desktop was expanded must still be found by a later pick.
  it('reloads a complete cached child list once when the target is missing', async () => {
    const { daemon, tree } = await setup();
    await tree.reveal(daemon.path('e:10'));
    expect(tree.node('e:2')?.expanded).toBe(true);
    daemon.addChild('e:1', { id: 'e:7', role: 'window', name: 'Popup', pid: 200, children: [{ id: 'e:70', role: 'button', name: 'Yes', pid: 200 }] });
    const result = await tree.reveal(daemon.path('e:70'));
    expect(result).toEqual({ complete: true, selectedId: 'e:70' });
    expect(tree.node('e:2')?.expanded).toBe(true); // the sibling keeps its expansion
    expect(tree.node('e:2')?.childIds).toBeDefined();
  });

  it('never pages beyond the reveal cap (daemon registry size)', async () => {
    const { daemon, tree } = await setup(MAX_REVEAL_CHILDREN + CHILD_PAGE_SIZE + 10);
    const result = await tree.reveal(daemon.path(`e:${1000 + MAX_REVEAL_CHILDREN + CHILD_PAGE_SIZE}`));
    expect(result.complete).toBe(false);
    expect(tree.node('e:20')?.childIds?.length).toBeLessThanOrEqual(MAX_REVEAL_CHILDREN);
  });

  it('works from an empty tree (loads the roots itself)', async () => {
    const daemon = new FakeDaemon(sampleTree());
    const tree = new TreeStore(daemon.request);
    const result = await tree.reveal(daemon.path('e:10'));
    expect(result.complete).toBe(true);
  });
});

describe('keyboard navigation', () => {
  async function expanded() {
    const { tree } = await setup();
    await tree.expand('e:1');
    await tree.expand('e:2');
    const mayHave = (id: string) => {
      const node = tree.node(id);
      return node ? tree.mayHaveChildren(node) : false;
    };
    return { tree, mayHave };
  }

  it('moves up and down over node rows and jumps with Home/End', async () => {
    const { tree, mayHave } = await expanded();
    const rows = tree.rows();
    expect(navigateTree(rows, undefined, 'ArrowDown', mayHave)).toEqual({ type: 'select', id: 'e:1' });
    expect(navigateTree(rows, 'e:1', 'ArrowDown', mayHave)).toEqual({ type: 'select', id: 'e:2' });
    expect(navigateTree(rows, 'e:2', 'ArrowUp', mayHave)).toEqual({ type: 'select', id: 'e:1' });
    expect(navigateTree(rows, 'e:1', 'ArrowUp', mayHave)).toEqual({ type: 'none' });
    expect(navigateTree(rows, 'e:10', 'End', mayHave)).toEqual({ type: 'select', id: 'e:5' });
    expect(navigateTree(rows, 'e:10', 'Home', mayHave)).toEqual({ type: 'select', id: 'e:1' });
  });

  it('Right expands or enters, Left collapses or goes to the parent', async () => {
    const { tree, mayHave } = await expanded();
    const rows = tree.rows();
    expect(navigateTree(rows, 'e:2', 'ArrowRight', mayHave)).toEqual({ type: 'select', id: 'e:10' });
    expect(navigateTree(rows, 'e:20', 'ArrowRight', mayHave)).toEqual({ type: 'expand', id: 'e:20' });
    expect(navigateTree(rows, 'e:10', 'ArrowRight', mayHave)).toEqual({ type: 'none' }); // leaf
    expect(navigateTree(rows, 'e:10', 'ArrowLeft', mayHave)).toEqual({ type: 'select', id: 'e:2' });
    expect(navigateTree(rows, 'e:2', 'ArrowLeft', mayHave)).toEqual({ type: 'collapse', id: 'e:2' });
    expect(navigateTree(rows, 'e:1', 'Enter', mayHave)).toEqual({ type: 'none' });
  });

  it('skips "load more" rows', async () => {
    const { tree } = await setup(CHILD_PAGE_SIZE + 1);
    await tree.expand('e:1');
    await tree.expand('e:2');
    await tree.expand('e:20');
    const rows = tree.rows();
    const lastItem = `e:${1000 + CHILD_PAGE_SIZE - 1}`;
    expect(navigateTree(rows, lastItem, 'ArrowDown', () => false)).toEqual({ type: 'select', id: 'e:5' });
  });

  it('settles pending work', async () => {
    await settle();
  });
});
