import { useVirtualizer } from '@tanstack/react-virtual';
import { ChevronDown, ChevronRight, LoaderCircle, TriangleAlert } from 'lucide-react';
import { useEffect, useMemo, useRef, type KeyboardEvent } from 'react';
import type { Workspace } from '../inspector/workspace.ts';
import { navigateTree } from '../tree/treeNavigation.ts';
import { CHILD_PAGE_SIZE, type TreeRow } from '../tree/treeStore.ts';
import { HOST_TECH } from '../selector/display.ts';
import { TechBadge } from './TechBadge.tsx';
import { useStoreVersion } from './useStore.ts';

export const ROW_HEIGHT = 24;
const INDENT = 16;

const NAV_KEYS = new Set(['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Home', 'End']);

/** Virtualized visual tree (F3): lazy children, keyboard navigation, filter on loaded nodes. */
export function TreePane({ workspace, filter }: { workspace: Workspace; filter: string }) {
  const tree = workspace.tree;
  const version = useStoreVersion(tree);
  // The store mutates in place; `version` is what changes when the rows do.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const rows = useMemo(() => tree.rows(filter), [tree, filter, version]);
  const scrollRef = useRef<HTMLDivElement>(null);
  // TanStack Virtual returns a mutable instance, which the React Compiler cannot memoize; this component is not compiled.
  // eslint-disable-next-line react-hooks/incompatible-library
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scrollRef.current,
    estimateSize: () => ROW_HEIGHT,
    overscan: 16,
    getItemKey: (index) => rows[index]?.key ?? index,
  });

  // Scroll requests of the store (reveal after a pick) are handled once per request.
  const handledScroll = useRef(0);
  const target = tree.scrollTarget;
  useEffect(() => {
    if (target.seq === handledScroll.current || target.id === undefined) {
      return;
    }
    const index = rows.findIndex((r) => r.kind === 'node' && r.key === target.id);
    if (index >= 0) {
      handledScroll.current = target.seq;
      virtualizer.scrollToIndex(index, { align: 'center' });
    }
  }, [target, rows, virtualizer]);

  const selectedId = tree.selectedId;

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>): void => {
    if (!NAV_KEYS.has(event.key)) {
      return;
    }
    event.preventDefault();
    const action = navigateTree(rows, selectedId, event.key, (id) => {
      const node = tree.node(id);
      return node ? tree.mayHaveChildren(node) : false;
    });
    switch (action.type) {
      case 'select': {
        workspace.select(action.id);
        const index = rows.findIndex((r) => r.key === action.id);
        if (index >= 0) {
          virtualizer.scrollToIndex(index, { align: 'auto' });
        }
        break;
      }
      case 'expand':
        void tree.expand(action.id);
        break;
      case 'collapse':
        tree.collapse(action.id);
        break;
      case 'none':
        break;
    }
  };

  if (rows.length === 0) {
    return (
      <div className="tree tree-empty">
        {tree.isLoadingRoots && <p className="muted">Loading the tree…</p>}
        {tree.rootError && (
          <p className="error-text">
            {tree.rootError.message} {tree.rootError.hint}
          </p>
        )}
        {!tree.isLoadingRoots && !tree.rootError && filter.trim() !== '' && (
          <p className="muted">No loaded element matches “{filter.trim()}”. The filter searches only expanded parts of the tree.</p>
        )}
      </div>
    );
  }

  return (
    <div
      ref={scrollRef}
      className="tree"
      role="tree"
      aria-label="Visual tree"
      tabIndex={0}
      aria-activedescendant={selectedId !== undefined && rows.some((r) => r.key === selectedId) ? rowDomId(selectedId) : undefined}
      onKeyDown={onKeyDown}
    >
      <div className="tree-canvas" style={{ height: virtualizer.getTotalSize() }}>
        {virtualizer.getVirtualItems().map((item) => {
          const row = rows[item.index];
          return row ? (
            <TreeRowView
              key={item.key}
              row={row}
              top={item.start}
              selected={row.kind === 'node' && row.key === selectedId}
              workspace={workspace}
            />
          ) : null;
        })}
      </div>
    </div>
  );
}

function rowDomId(elementId: string): string {
  return `tree-${elementId.replace(/[^A-Za-z0-9_-]/g, '_')}`;
}

function TreeRowView({ row, top, selected, workspace }: { row: TreeRow; top: number; selected: boolean; workspace: Workspace }) {
  const tree = workspace.tree;
  const style = { transform: `translateY(${top}px)`, height: ROW_HEIGHT, paddingLeft: row.depth * INDENT + 4 };
  switch (row.kind) {
    case 'node': {
      const { node } = row;
      const s = node.summary;
      const expandable = tree.mayHaveChildren(node);
      return (
        <div
          id={rowDomId(s.elementId)}
          role="treeitem"
          aria-level={row.depth + 1}
          aria-selected={selected}
          aria-expanded={expandable ? node.expanded : undefined}
          className={`tree-row${selected ? ' selected' : ''}${row.match ? ' match' : ''}${s.isOffscreen ? ' offscreen' : ''}`}
          style={style}
          onClick={() => {
            workspace.select(s.elementId);
          }}
          onDoubleClick={() => {
            void tree.toggle(s.elementId);
          }}
        >
          <span
            className="twisty"
            aria-hidden="true"
            onClick={(event) => {
              event.stopPropagation();
              void tree.toggle(s.elementId);
            }}
          >
            {expandable && (node.expanded ? <ChevronDown size={14} /> : <ChevronRight size={14} />)}
          </span>
          {s.tech !== HOST_TECH && <TechBadge tech={s.tech} />}
          <span className="role">{s.role}</span>
          {s.name && <span className="name">{s.name}</span>}
          {s.aid && <span className="aid">#{s.aid}</span>}
          {s.alternateTechs?.map((tech) => <TechBadge key={tech} tech={tech} alternate />)}
        </div>
      );
    }
    case 'loading':
      return (
        <div className="tree-row meta" style={style}>
          <LoaderCircle size={14} className="spin" aria-hidden="true" />
          <span className="muted">Loading…</span>
        </div>
      );
    case 'more':
      return (
        <div className="tree-row meta" style={style}>
          <button
            type="button"
            className="link"
            onClick={() => {
              void tree.loadMore(row.parentId);
            }}
          >
            Load {Math.min(row.remaining, CHILD_PAGE_SIZE)} more ({row.remaining} not loaded)
          </button>
        </div>
      );
    case 'error':
      return (
        <div className="tree-row meta error" style={style} title={row.error.hint}>
          <TriangleAlert size={14} aria-hidden="true" />
          <span className="error-text">{row.error.hint ?? row.error.message}</span>
          <button
            type="button"
            className="link"
            onClick={() => {
              void tree.reloadChildren(row.parentId);
            }}
          >
            Retry
          </button>
        </div>
      );
  }
}
