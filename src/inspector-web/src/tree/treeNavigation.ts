import type { TreeRow } from './treeStore.ts';

export type TreeAction =
  | { type: 'select'; id: string }
  | { type: 'expand'; id: string }
  | { type: 'collapse'; id: string }
  | { type: 'none' };

const NONE: TreeAction = { type: 'none' };

/**
 * Keyboard navigation of the tree (WAI-ARIA tree pattern) on the visible rows:
 * Up/Down = previous/next node, Home/End = first/last, Right = expand, or go to the first child when expanded,
 * Left = collapse, or go to the parent when collapsed. Non-node rows ("load more", errors) are skipped.
 */
export function navigateTree(
  rows: readonly TreeRow[],
  selectedId: string | undefined,
  key: string,
  mayHaveChildren: (id: string) => boolean,
): TreeAction {
  const nodes = rows.filter((r): r is Extract<TreeRow, { kind: 'node' }> => r.kind === 'node');
  if (nodes.length === 0) {
    return NONE;
  }
  const index = nodes.findIndex((r) => r.node.summary.elementId === selectedId);
  const first = nodes[0];
  const last = nodes[nodes.length - 1];
  if (index < 0) {
    // Nothing (visible) selected yet: any navigation key starts at the top.
    return first && ['ArrowDown', 'ArrowUp', 'Home', 'End', 'ArrowRight', 'ArrowLeft'].includes(key)
      ? { type: 'select', id: (key === 'End' ? last : first)?.node.summary.elementId ?? '' }
      : NONE;
  }
  const current = nodes[index];
  if (!current) {
    return NONE;
  }
  const id = current.node.summary.elementId;
  switch (key) {
    case 'ArrowDown': {
      const next = nodes[index + 1];
      return next ? { type: 'select', id: next.node.summary.elementId } : NONE;
    }
    case 'ArrowUp': {
      const previous = nodes[index - 1];
      return previous ? { type: 'select', id: previous.node.summary.elementId } : NONE;
    }
    case 'Home':
      return first ? { type: 'select', id: first.node.summary.elementId } : NONE;
    case 'End':
      return last ? { type: 'select', id: last.node.summary.elementId } : NONE;
    case 'ArrowRight': {
      if (!current.node.expanded && mayHaveChildren(id)) {
        return { type: 'expand', id };
      }
      const next = nodes[index + 1];
      return next && next.node.parentId === id ? { type: 'select', id: next.node.summary.elementId } : NONE;
    }
    case 'ArrowLeft': {
      if (current.node.expanded) {
        return { type: 'collapse', id };
      }
      const parentId = current.node.parentId;
      return parentId !== undefined && nodes.some((r) => r.node.summary.elementId === parentId)
        ? { type: 'select', id: parentId }
        : NONE;
    }
    default:
      return NONE;
  }
}
