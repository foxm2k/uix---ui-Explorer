import type { NodeSummary, TreeView } from '../generated/protocol.ts';
import { describeElementError, type ElementError, type UixRequest } from '../inspector/requests.ts';

/** Children per `tree.children` request; more come with "load more" (SPEC: limit 1–5000). */
export const CHILD_PAGE_SIZE = 500;

/**
 * Upper bound of children a reveal pages through to find the next path element. Well below the daemon's element
 * registry (4096 entries, LRU): paging further would evict the ids of the tree that is being revealed.
 */
export const MAX_REVEAL_CHILDREN = 2_000;

export interface TreeNode {
  readonly summary: NodeSummary;
  readonly parentId: string | undefined;
  readonly depth: number;
  /** `undefined` = not loaded yet. */
  childIds: string[] | undefined;
  /** All children of this view (`tree.children.total`); may exceed `childIds.length`. */
  total: number | undefined;
  /**
   * Elements of another driver shown under this node although `tree.children` does not list them (SPEC-PHASE3 §3.2: a
   * driver without stitching, e.g. `msaa`), added when a path into them is revealed ("Inspect with …", a validation match).
   * A reload (Refresh, view switch) starts from `tree.children` again; reveal the element again to show it.
   */
  attachedIds?: string[];
  loading: boolean;
  expanded: boolean;
  error: ElementError | undefined;
}

export type TreeRow =
  | { kind: 'node'; key: string; depth: number; node: TreeNode; match: boolean }
  | { kind: 'more'; key: string; depth: number; parentId: string; remaining: number }
  | { kind: 'loading'; key: string; depth: number; parentId: string }
  | { kind: 'error'; key: string; depth: number; parentId: string; error: ElementError };

/** The selected element disappeared in a live update (S24): the selection moved to `selectedId`, its nearest ancestor. */
export interface RemovedSelection {
  removed: NodeSummary;
  selectedId: string | undefined;
}

/** Upper bound of children a live update reloads at once (`tree.children` limit). */
export const MAX_LIVE_CHILDREN = 5_000;

export interface RevealResult {
  /** The whole path was found and the target is selected. */
  complete: boolean;
  /** The deepest node of the path that is in the tree (selected when the path is incomplete). */
  selectedId: string | undefined;
}

type Listener = () => void;

/**
 * State of the visual tree (F3), independent of React. Loads lazily (`tree.roots`, `tree.children` only for expanded
 * nodes, paged), keeps expansion across a refresh or view switch, filters only the nodes already loaded (never a
 * desktop-wide query) and can reveal a path such as `picker.picked.ancestors`.
 * Responses that arrive after a refresh or view switch are dropped (generation counter).
 */
export class TreeStore {
  private readonly request: UixRequest;
  private readonly listeners = new Set<Listener>();
  private nodes = new Map<string, TreeNode>();
  private rootIds: string[] = [];
  private rootsLoading = false;
  private rootsError: ElementError | undefined;
  private generation = 0;
  private version = 0;
  private pendingChildren = new Map<string, Promise<void>>();
  private currentView: TreeView = 'control';
  private selected: string | undefined;
  /** Expanded elementIds; survives refreshes and view switches (also overlapping ones), unlike the nodes. */
  private readonly expandedIds = new Set<string>();
  private scrollRequest = { id: undefined as string | undefined, seq: 0 };

  constructor(request: UixRequest) {
    this.request = request;
  }

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  /** Changes with every state change (for `useSyncExternalStore`). */
  getVersion = (): number => this.version;

  get view(): TreeView {
    return this.currentView;
  }

  get selectedId(): string | undefined {
    return this.selected;
  }

  get selectedNode(): TreeNode | undefined {
    return this.selected === undefined ? undefined : this.nodes.get(this.selected);
  }

  get roots(): readonly string[] {
    return this.rootIds;
  }

  get isLoadingRoots(): boolean {
    return this.rootsLoading;
  }

  get rootError(): ElementError | undefined {
    return this.rootsError;
  }

  /** Last "scroll this node into view" request; `seq` increases with every request. */
  get scrollTarget(): { id: string | undefined; seq: number } {
    return this.scrollRequest;
  }

  get loadedCount(): number {
    return this.nodes.size;
  }

  node(id: string): TreeNode | undefined {
    return this.nodes.get(id);
  }

  /** False only if the node is known to have no children. */
  mayHaveChildren(node: TreeNode): boolean {
    if ((node.attachedIds?.length ?? 0) > 0) {
      return true;
    }
    if (node.childIds !== undefined) {
      return node.childIds.length > 0 || (node.total ?? 0) > 0;
    }
    return node.summary.hasChildren !== false;
  }

  select(id: string | undefined, scroll = false): void {
    if (id !== undefined && !this.nodes.has(id)) {
      return;
    }
    this.selected = id;
    if (scroll && id !== undefined) {
      this.scrollRequest = { id, seq: this.scrollRequest.seq + 1 };
    }
    this.changed();
  }

  /** Reloads everything (roots, then the children of every node that was expanded and still exists). */
  async refresh(): Promise<void> {
    const generation = this.reset();
    await this.loadRoots(generation);
    await this.reexpand(this.rootIds, this.expandedIds, generation);
    if (generation === this.generation && this.selected !== undefined && !this.nodes.has(this.selected)) {
      this.selected = undefined; // the selected element is gone
      this.changed();
    }
  }

  /** Switches the view (control/raw/content) and reloads; expansion is kept where the same elements appear. */
  async setView(view: TreeView): Promise<void> {
    if (view === this.currentView) {
      return;
    }
    this.currentView = view;
    await this.refresh();
  }

  /** Forgets all nodes (e.g. after the connection dropped: elementIds of another daemon are meaningless). */
  clear(): void {
    this.reset();
    this.expandedIds.clear();
    this.selected = undefined;
    this.changed();
  }

  async toggle(id: string): Promise<void> {
    const node = this.nodes.get(id);
    if (!node) {
      return;
    }
    if (node.expanded) {
      this.collapse(id);
    } else {
      await this.expand(id);
    }
  }

  async expand(id: string): Promise<void> {
    const node = this.nodes.get(id);
    if (!node || node.expanded) {
      return;
    }
    node.expanded = true;
    this.expandedIds.add(id);
    this.changed();
    if (node.childIds === undefined || node.error !== undefined) {
      await this.loadChildren(id);
    }
  }

  collapse(id: string): void {
    const node = this.nodes.get(id);
    if (!node?.expanded) {
      return;
    }
    node.expanded = false;
    this.expandedIds.delete(id);
    this.changed();
  }

  /** Loads the next page of children (the "load more" row). */
  async loadMore(id: string): Promise<void> {
    await this.loadChildren(id, true);
  }

  /** Reloads the children of one node (e.g. after an error). */
  async reloadChildren(id: string): Promise<void> {
    const node = this.nodes.get(id);
    if (!node) {
      return;
    }
    node.childIds = undefined;
    node.total = undefined;
    await this.loadChildren(id);
  }

  /** Expanded nodes in tree order whose parents are expanded too (what the live refresh watches), at most `max`. */
  expandedNodeIds(max: number): string[] {
    const result: string[] = [];
    const visit = (id: string): void => {
      const node = this.nodes.get(id);
      if (result.length >= max || !node?.expanded) {
        return;
      }
      result.push(id);
      for (const child of this.shownChildren(node)) {
        visit(child);
      }
    };
    for (const id of this.rootIds) {
      visit(id);
    }
    return result;
  }

  /**
   * Live refresh (S24): reloads the children of `id` in place. Children that stay keep their node, expansion and loaded
   * children (identity = elementId); children that are gone disappear with their subtree; selection and scroll position
   * stay. Without loaded children there is nothing to update. Errors keep the old children (the next change or a manual
   * Refresh shows the current state).
   */
  async updateChildren(id: string): Promise<RemovedSelection | undefined> {
    await this.pendingChildren.get(id);
    const node = this.nodes.get(id);
    if (!node || node.childIds === undefined) {
      return undefined;
    }
    const generation = this.generation;
    const limit = Math.min(MAX_LIVE_CHILDREN, Math.max(CHILD_PAGE_SIZE, node.childIds.length));
    const page = await this.request('tree.children', { elementId: id, view: this.currentView, offset: 0, limit }).catch(() => undefined);
    const current = this.nodes.get(id);
    if (page === undefined || generation !== this.generation || current?.childIds === undefined) {
      return undefined;
    }
    const ids: string[] = [];
    for (const summary of page.nodes) {
      if (!ids.includes(summary.elementId)) {
        this.addNode(summary, id, current.depth + 1);
        ids.push(summary.elementId);
      }
    }
    const kept = new Set([...ids, ...(current.attachedIds ?? [])]);
    const removed = this.selectionWithin(current.childIds.filter((child) => !kept.has(child)));
    for (const child of current.childIds) {
      if (!kept.has(child)) {
        this.prune(child);
      }
    }
    current.childIds = ids;
    current.total = page.total;
    current.error = undefined;
    return this.finishRemoval(removed, id);
  }

  /** Live refresh: the element is gone; it disappears with its subtree (a selection inside moves to the nearest ancestor). */
  removeNode(id: string): RemovedSelection | undefined {
    const node = this.nodes.get(id);
    if (!node) {
      return undefined;
    }
    const removed = this.selectionWithin([id]);
    const parent = node.parentId === undefined ? undefined : this.nodes.get(node.parentId);
    if (parent) {
      if (parent.childIds?.includes(id)) {
        parent.childIds = parent.childIds.filter((child) => child !== id);
        parent.total = parent.total === undefined ? undefined : Math.max(0, parent.total - 1);
      }
      if (parent.attachedIds?.includes(id)) {
        parent.attachedIds = parent.attachedIds.filter((child) => child !== id);
      }
    } else {
      this.rootIds = this.rootIds.filter((root) => root !== id);
    }
    this.prune(id);
    return this.finishRemoval(removed, node.parentId);
  }

  /** Live refresh: new properties of a shown element (name, rectangle, …); its place in the tree stays. */
  updateNode(summary: NodeSummary): void {
    const node = this.nodes.get(summary.elementId);
    if (node) {
      this.nodes.set(summary.elementId, { ...node, summary });
      this.changed();
    }
  }

  /** The selected node if it is one of `ids` or below one of them. */
  private selectionWithin(ids: readonly string[]): NodeSummary | undefined {
    for (let current = this.selected === undefined ? undefined : this.nodes.get(this.selected); current; ) {
      if (ids.includes(current.summary.elementId)) {
        return this.selectedNode?.summary;
      }
      current = current.parentId === undefined ? undefined : this.nodes.get(current.parentId);
    }
    return undefined;
  }

  private finishRemoval(removed: NodeSummary | undefined, ancestorId: string | undefined): RemovedSelection | undefined {
    if (removed === undefined) {
      this.changed();
      return undefined;
    }
    const selectedId = ancestorId !== undefined && this.nodes.has(ancestorId) ? ancestorId : undefined;
    this.selected = selectedId;
    this.changed();
    return { removed, selectedId };
  }

  /** Forgets a node and everything below it (also its expansion: a later element never gets the same elementId). */
  private prune(id: string): void {
    const node = this.nodes.get(id);
    if (!node) {
      return;
    }
    for (const child of [...(node.childIds ?? []), ...(node.attachedIds ?? [])]) {
      this.prune(child);
    }
    this.nodes.delete(id);
    this.expandedIds.delete(id);
    this.pendingChildren.delete(id);
  }

  /**
   * Expands the path (top → target, as `tree.ancestors`/`picker.picked.ancestors`), selects the target and asks the
   * view to scroll to it. Pages through large child lists as needed. Returns how far it got.
   */
  async reveal(path: readonly NodeSummary[]): Promise<RevealResult> {
    const generation = this.generation;
    const first = path[0];
    if (!first) {
      return { complete: false, selectedId: undefined };
    }
    if (!this.rootIds.includes(first.elementId)) {
      await this.loadRoots(generation);
    }
    if (generation !== this.generation || !this.rootIds.includes(first.elementId)) {
      return { complete: false, selectedId: undefined };
    }

    let deepest = first.elementId;
    for (let i = 0; i + 1 < path.length; i++) {
      const parentId = path[i]?.elementId ?? '';
      const childId = path[i + 1]?.elementId ?? '';
      const found = await this.findChild(parentId, childId, generation);
      if (generation !== this.generation) {
        return { complete: false, selectedId: undefined };
      }
      const parent = this.nodes.get(parentId);
      if (parent) {
        parent.expanded = true;
        this.expandedIds.add(parentId);
      }
      if (!found && !this.attachForeign(parentId, path[i + 1])) {
        this.select(deepest, true);
        return { complete: false, selectedId: deepest };
      }
      deepest = childId;
    }
    this.select(deepest, true);
    return { complete: true, selectedId: deepest };
  }

  /**
   * A path step into another driver that `tree.children` does not list (no stitching, e.g. an `msaa` entry root under its
   * window): the element is shown under its parent from now on, marked by its tech badge. Same-tech gaps (an element that
   * vanished, a different view) are not bridged.
   */
  private attachForeign(parentId: string, child: NodeSummary | undefined): boolean {
    const parent = this.nodes.get(parentId);
    if (!parent || !child || child.tech === parent.summary.tech) {
      return false;
    }
    if (!parent.attachedIds?.includes(child.elementId)) {
      parent.attachedIds = [...(parent.attachedIds ?? []), child.elementId];
    }
    this.addNode(child, parentId, parent.depth + 1);
    parent.expanded = true;
    this.expandedIds.add(parentId);
    this.changed();
    return true;
  }

  /** Children as shown: those of `tree.children`, then attached elements of other drivers (without duplicates). */
  private shownChildren(node: TreeNode): readonly string[] {
    const attached = node.attachedIds?.filter((id) => !(node.childIds?.includes(id) ?? false)) ?? [];
    return attached.length === 0 ? (node.childIds ?? []) : [...(node.childIds ?? []), ...attached];
  }

  /**
   * Flattened rows for the view. Without a filter: the expanded tree with "loading", "error" and "load more" rows.
   * With a filter: every loaded node that matches or has a loaded matching descendant, regardless of expansion;
   * nothing is fetched for filtering.
   */
  rows(filter = ''): TreeRow[] {
    const rows: TreeRow[] = [];
    const needle = filter.trim().toLowerCase();
    if (needle.length === 0) {
      for (const id of this.rootIds) {
        this.pushExpanded(id, rows);
      }
      return rows;
    }

    const visible = new Set<string>();
    const matching = new Set<string>();
    const mark = (id: string): boolean => {
      const node = this.nodes.get(id);
      if (!node) {
        return false;
      }
      let any = false;
      for (const child of this.shownChildren(node)) {
        any = mark(child) || any;
      }
      if (matches(node.summary, needle)) {
        matching.add(id);
        any = true;
      }
      if (any) {
        visible.add(id);
      }
      return any;
    };
    for (const id of this.rootIds) {
      mark(id);
    }
    const push = (id: string): void => {
      const node = this.nodes.get(id);
      if (!node || !visible.has(id)) {
        return;
      }
      rows.push({ kind: 'node', key: id, depth: node.depth, node, match: matching.has(id) });
      for (const child of this.shownChildren(node)) {
        push(child);
      }
    };
    for (const id of this.rootIds) {
      push(id);
    }
    return rows;
  }

  /** Number of matching rows for the filter (exactly the rows marked as match). */
  countMatches(filter: string): number {
    if (filter.trim().length === 0) {
      return 0;
    }
    return this.rows(filter).filter((r) => r.kind === 'node' && r.match).length;
  }

  private pushExpanded(id: string, rows: TreeRow[]): void {
    const node = this.nodes.get(id);
    if (!node) {
      return;
    }
    rows.push({ kind: 'node', key: id, depth: node.depth, node, match: false });
    if (!node.expanded) {
      return;
    }
    for (const child of this.shownChildren(node)) {
      this.pushExpanded(child, rows);
    }
    const depth = node.depth + 1;
    if (node.error) {
      rows.push({ kind: 'error', key: `${id}#error`, depth, parentId: id, error: node.error });
    } else if (node.loading) {
      rows.push({ kind: 'loading', key: `${id}#loading`, depth, parentId: id });
    } else if (node.childIds !== undefined && node.total !== undefined && node.childIds.length < node.total) {
      rows.push({ kind: 'more', key: `${id}#more`, depth, parentId: id, remaining: node.total - node.childIds.length });
    }
  }

  private reset(): number {
    this.generation++;
    this.nodes = new Map();
    this.pendingChildren = new Map();
    this.rootIds = [];
    this.rootsError = undefined;
    this.rootsLoading = false;
    // The selection is kept by id; refresh() drops it if the element is gone.
    return this.generation;
  }

  private async loadRoots(generation: number): Promise<void> {
    this.rootsLoading = true;
    this.rootsError = undefined;
    this.changed();
    try {
      const result = await this.request('tree.roots', { view: this.currentView });
      if (generation !== this.generation) {
        return;
      }
      this.rootIds = [];
      for (const summary of result.nodes) {
        this.addNode(summary, undefined, 0);
        this.rootIds.push(summary.elementId);
      }
    } catch (error) {
      if (generation === this.generation) {
        this.rootsError = describeElementError(error);
      }
    } finally {
      if (generation === this.generation) {
        this.rootsLoading = false;
        this.changed();
      }
    }
  }

  private async reexpand(ids: readonly string[], expanded: ReadonlySet<string>, generation: number): Promise<void> {
    for (const id of ids) {
      if (generation !== this.generation) {
        return;
      }
      const node = this.nodes.get(id);
      if (!node || !expanded.has(id)) {
        continue;
      }
      node.expanded = true;
      await this.loadChildren(id);
      await this.reexpand(this.nodes.get(id)?.childIds ?? [], expanded, generation);
    }
  }

  private loadChildren(id: string, more = false): Promise<void> {
    const pending = this.pendingChildren.get(id);
    if (pending) {
      return pending;
    }
    const node = this.nodes.get(id);
    if (!node || (more && node.childIds === undefined)) {
      return Promise.resolve();
    }
    const generation = this.generation;
    const offset = more ? (node.childIds?.length ?? 0) : 0;
    node.loading = true;
    node.error = undefined;
    this.changed();

    const task = (async () => {
      try {
        const page = await this.request('tree.children', {
          elementId: id,
          view: this.currentView,
          offset,
          limit: CHILD_PAGE_SIZE,
        });
        // Re-read: a reload of an ancestor may have replaced the node object meanwhile.
        const current = this.nodes.get(id);
        if (generation !== this.generation || !current) {
          return;
        }
        const ids = more ? [...(current.childIds ?? [])] : [];
        for (const summary of page.nodes) {
          if (!ids.includes(summary.elementId)) {
            this.addNode(summary, id, current.depth + 1);
            ids.push(summary.elementId);
          }
        }
        current.childIds = ids;
        current.total = page.total;
      } catch (error) {
        const current = this.nodes.get(id);
        if (generation === this.generation && current) {
          current.error = describeElementError(error);
        }
      } finally {
        const current = this.nodes.get(id);
        if (current) {
          current.loading = false;
        }
        node.loading = false;
        if (generation === this.generation) {
          this.pendingChildren.delete(id);
          this.changed();
        }
      }
    })();
    this.pendingChildren.set(id, task);
    return task;
  }

  private async findChild(parentId: string, childId: string, generation: number): Promise<boolean> {
    const parent = (): TreeNode | undefined => this.nodes.get(parentId);
    let fresh = false;
    if (parent()?.childIds === undefined || parent()?.error !== undefined) {
      await this.loadChildren(parentId);
      fresh = true;
    }
    while (generation === this.generation) {
      const node = parent();
      if (!node) {
        return false;
      }
      const ids = node.childIds;
      if (ids?.includes(childId)) {
        return true;
      }
      const loadedAll = ids !== undefined && ids.length >= (node.total ?? 0);
      if (loadedAll && !fresh && !node.error) {
        // The cached list predates the pick (e.g. a window or popup opened since): load it once more.
        // Siblings keep their children and expansion (addNode keeps nodes at the same place).
        node.childIds = undefined;
        node.total = undefined;
        await this.loadChildren(parentId);
        fresh = true;
        continue;
      }
      if (ids === undefined || loadedAll || ids.length >= MAX_REVEAL_CHILDREN || node.error) {
        return false;
      }
      const before = ids.length;
      await this.loadChildren(parentId, true);
      if ((parent()?.childIds?.length ?? 0) === before) {
        return false; // no progress (error or an empty page)
      }
    }
    return false;
  }

  private addNode(summary: NodeSummary, parentId: string | undefined, depth: number): void {
    // A node that is loaded again at the same place keeps its children and expansion (load more, re-reveal).
    const existing = this.nodes.get(summary.elementId);
    const keep = existing !== undefined && existing.parentId === parentId ? existing : undefined;
    this.nodes.set(summary.elementId, {
      summary,
      parentId,
      depth,
      childIds: keep?.childIds,
      total: keep?.total,
      ...(keep?.attachedIds === undefined ? {} : { attachedIds: keep.attachedIds }),
      loading: false,
      expanded: keep?.expanded ?? false,
      error: undefined,
    });
  }

  private changed(): void {
    this.version++;
    for (const listener of [...this.listeners]) {
      listener();
    }
  }
}

/** Case-insensitive substring match on role, name, aid, class and a foreign tech (what the tree shows). */
export function matches(node: NodeSummary, needle: string): boolean {
  return [node.role, node.name, node.aid, node.class, node.tech === 'uia' ? undefined : node.tech].some((value) => value?.toLowerCase().includes(needle) ?? false);
}
