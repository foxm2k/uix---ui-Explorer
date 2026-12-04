import type { TreeChange, TreeChangedNotification } from '../generated/protocol.ts';
import type { UixRequest } from '../inspector/requests.ts';
import type { Subscribe } from '../picker/pickController.ts';
import type { RemovedSelection, TreeStore } from './treeStore.ts';

/** Watched elements per connection (`ProtocolLimits.MaxWatchPerConnection`). */
export const MAX_WATCHED = 200;

export interface LiveRefreshOptions {
  request: UixRequest;
  onNotification: Subscribe;
  tree: TreeStore;
  /** The daemon offers `tree.watch` (capability `treeWatch`). */
  supported: () => boolean;
  /** A pick runs: updates wait until it ends (SPEC-PHASE5 §3.6). */
  picking: { readonly isActive: boolean; subscribe: (listener: () => void) => () => void };
  /** The selected element disappeared; the selection is on its nearest ancestor now. */
  onSelectionRemoved: (removed: RemovedSelection) => void;
}

type Listener = () => void;

/**
 * "Live refresh" of the tree (S24, SPEC-PHASE5 §3.6): watches the expanded nodes of the current view (`tree.watch` add/remove
 * as nodes are expanded and collapsed) and applies `tree.changed` in place: `children` reloads a node's children keeping
 * selection, expansion and scroll position, `updated` replaces a node's properties, `removed` drops it (a selection inside
 * moves to the nearest ancestor), `resync` reloads every watched node. During a pick the updates are buffered and applied
 * when it ends. Switched off or without the capability, the tree behaves as before (manual Refresh).
 */
export class LiveRefresh {
  private readonly options: LiveRefreshOptions;
  private readonly listeners = new Set<Listener>();
  private readonly unsubscribe: (() => void)[];
  private enabledFlag = true;
  private watched = new Set<string>();
  private watchedView: string | undefined;
  /** Rejected by the daemon (`limit`, `stale`, `unsupported`): not asked again while they stay expanded. */
  private rejectedIds = new Set<string>();
  /** Changes with every connect/disconnect/toggle: answers of an older epoch are dropped. */
  private epoch = 0;
  private syncing = false;
  private dirty = false;
  private buffered: TreeChange[] = [];
  private bufferedResync = false;
  private applying: Promise<void> = Promise.resolve();
  private version = 0;

  constructor(options: LiveRefreshOptions) {
    this.options = options;
    this.unsubscribe = [
      options.tree.subscribe(() => {
        this.scheduleSync();
      }),
      options.onNotification('tree.changed', (notification) => {
        this.onChanged(notification);
      }),
      options.picking.subscribe(() => {
        if (!options.picking.isActive) {
          this.flush();
        }
      }),
    ];
  }

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getVersion = (): number => this.version;

  get supported(): boolean {
    return this.options.supported();
  }

  /** The switch in the toolbar (default on). */
  get enabled(): boolean {
    return this.enabledFlag;
  }

  /** Watching right now: the daemon can and the switch is on. */
  get active(): boolean {
    return this.enabledFlag && this.options.supported();
  }

  /** Elements the daemon watches for this Inspector. */
  get watchedIds(): ReadonlySet<string> {
    return this.watched;
  }

  /** Changes waiting for the end of a pick. */
  get pendingCount(): number {
    return this.buffered.length + (this.bufferedResync ? 1 : 0);
  }

  /** Resolves when the updates received so far are applied (tests). */
  get idle(): Promise<void> {
    return this.applying;
  }

  setEnabled(enabled: boolean): void {
    if (enabled === this.enabledFlag) {
      return;
    }
    this.enabledFlag = enabled;
    this.epoch++;
    this.dropBuffer();
    if (enabled) {
      this.scheduleSync();
    } else {
      this.watched = new Set();
      this.watchedView = undefined;
      this.rejectedIds = new Set();
      // Always, also while the first tree.watch is still pending: the daemon then drops what it is still arming.
      if (this.options.supported()) {
        void this.options.request('tree.unwatch', {}).catch(() => undefined);
      }
    }
    this.changed();
  }

  /** A (new) daemon: its watch set is empty. */
  onConnected(): void {
    this.reset();
    this.scheduleSync();
  }

  /** The connection dropped: the daemon emptied the watch set (CLAUDE.md invariant 4a). */
  onDisconnected(): void {
    this.reset();
  }

  dispose(): void {
    for (const off of this.unsubscribe) {
      off();
    }
    this.epoch++;
  }

  private reset(): void {
    this.epoch++;
    this.watched = new Set();
    this.watchedView = undefined;
    this.rejectedIds = new Set();
    this.dropBuffer();
    this.changed();
  }

  private dropBuffer(): void {
    this.buffered = [];
    this.bufferedResync = false;
  }

  /** Coalesces tree changes into one `tree.watch` call at a time. */
  private scheduleSync(): void {
    if (!this.active) {
      return;
    }
    if (this.syncing) {
      this.dirty = true;
      return;
    }
    this.syncing = true;
    queueMicrotask(() => {
      void this.runSync();
    });
  }

  private async runSync(): Promise<void> {
    try {
      do {
        this.dirty = false;
        await this.syncOnce();
      } while (this.syncAgain());
    } finally {
      this.syncing = false;
    }
  }

  /** Read through a method: TypeScript would keep `dirty` narrowed to `false` across the `await`. */
  private syncAgain(): boolean {
    return this.dirty && this.active;
  }

  private async syncOnce(): Promise<void> {
    if (!this.active) {
      return;
    }
    const tree = this.options.tree;
    const desired = new Set(tree.expandedNodeIds(MAX_WATCHED));
    const view = tree.view;
    this.rejectedIds = new Set([...this.rejectedIds].filter((id) => desired.has(id))); // collapsed: may be asked again later
    const add = [...desired].filter((id) => !this.watched.has(id) && !this.rejectedIds.has(id));
    const remove = [...this.watched].filter((id) => !desired.has(id));
    if (add.length === 0 && remove.length === 0 && view === this.watchedView) {
      return;
    }
    const epoch = this.epoch;
    try {
      const result = await this.options.request('tree.watch', {
        ...(add.length === 0 ? {} : { add }),
        ...(remove.length === 0 ? {} : { remove }),
        view,
      });
      if (epoch !== this.epoch) {
        return;
      }
      const rejected = new Set((result.rejected ?? []).map((r) => r.elementId));
      const armed = add.filter((id) => !rejected.has(id));
      for (const id of rejected) {
        this.rejectedIds.add(id);
      }
      this.watched = new Set([...[...this.watched].filter((id) => !remove.includes(id)), ...armed]);
      this.watchedView = view;
      this.changed();
      // The children were loaded before the daemon watched them: a change in between would never be reported. Read once more.
      if (armed.length > 0) {
        this.receive(armed.map((id) => ({ elementId: id, kind: 'children' as const })), false);
      }
    } catch {
      // Connection trouble: the next tree change (or reconnect) tries again.
    }
  }

  private onChanged(notification: TreeChangedNotification): void {
    if (this.active) {
      this.receive(notification.changes, notification.resync === true);
    }
  }

  private receive(changes: readonly TreeChange[], resync: boolean): void {
    if (this.options.picking.isActive) {
      this.buffered.push(...changes);
      this.bufferedResync ||= resync;
      this.changed();
      return;
    }
    this.enqueue(changes, resync);
  }

  private flush(): void {
    if (this.pendingCount === 0) {
      return;
    }
    const changes = this.buffered;
    const resync = this.bufferedResync;
    this.dropBuffer();
    this.changed();
    if (this.active) {
      this.enqueue(changes, resync);
    }
  }

  /** Applies notifications one after another (in arrival order). */
  private enqueue(changes: readonly TreeChange[], resync: boolean): void {
    const epoch = this.epoch;
    // A failed update must not stop the ones after it.
    this.applying = this.applying.then(() => (epoch === this.epoch ? this.apply(changes, resync) : undefined)).catch(() => undefined);
  }

  private async apply(changes: readonly TreeChange[], resync: boolean): Promise<void> {
    const tree = this.options.tree;
    const removed = new Set<string>();
    const children = new Set<string>();
    for (const change of changes) {
      switch (change.kind) {
        case 'removed':
          removed.add(change.elementId);
          break;
        case 'children':
          children.add(change.elementId);
          break;
        case 'updated':
          if (change.node) {
            tree.updateNode(change.node);
          }
          break;
      }
    }
    for (const id of removed) {
      this.report(tree.removeNode(id));
    }
    if (resync) {
      for (const id of this.watched) {
        children.add(id);
      }
    }
    const updates = [...children].filter((id) => !removed.has(id)).map((id) => tree.updateChildren(id));
    for (const result of await Promise.all(updates)) {
      this.report(result);
    }
  }

  private report(removed: RemovedSelection | undefined): void {
    if (removed) {
      this.options.onSelectionRemoved(removed);
    }
  }

  private changed(): void {
    this.version++;
    for (const listener of [...this.listeners]) {
      listener();
    }
  }
}
