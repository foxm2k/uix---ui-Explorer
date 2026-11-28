import { Crosshair, Highlighter, RefreshCw, Search, X } from 'lucide-react';
import type { TreeView } from '../generated/protocol.ts';
import type { Workspace } from '../inspector/workspace.ts';
import { useStoreState, useStoreVersion } from './useStore.ts';

const views: { value: TreeView; label: string }[] = [
  { value: 'control', label: 'Control view' },
  { value: 'raw', label: 'Raw view' },
  { value: 'content', label: 'Content view' },
];

export interface ToolbarProps {
  workspace: Workspace;
  filter: string;
  onFilterChange: (filter: string) => void;
}

/** Pick / cancel, view switch, refresh, filter and highlight. */
export function Toolbar({ workspace, filter, onFilterChange }: ToolbarProps) {
  const pick = useStoreState(workspace.pick);
  useStoreVersion(workspace.tree);
  const tree = workspace.tree;
  const picking = pick.status !== 'idle';
  const matches = filter.trim() === '' ? undefined : tree.countMatches(filter);

  return (
    <div className="toolbar" role="toolbar" aria-label="Inspector">
      {picking ? (
        <button
          type="button"
          className="icon-button primary"
          onClick={() => void workspace.pick.cancel()}
          disabled={pick.status === 'starting' || pick.cancelling}
          title="Cancel the pick (Esc)"
        >
          <X size={16} /> Cancel pick
        </button>
      ) : (
        <button type="button" className="icon-button primary" onClick={() => void workspace.startPick()} title="Pick an element on screen">
          <Crosshair size={16} /> Pick
        </button>
      )}
      <span className="separator" />
      <label className="field">
        <span className="visually-hidden">Tree view</span>
        <select value={tree.view} onChange={(event) => void workspace.setView(event.target.value as TreeView)} disabled={picking}>
          {views.map((v) => (
            <option key={v.value} value={v.value}>
              {v.label}
            </option>
          ))}
        </select>
      </label>
      <button type="button" className="icon-button" onClick={() => void workspace.refresh()} title="Reload the tree">
        <RefreshCw size={16} /> Refresh
      </button>
      <label className="field filter">
        <Search size={14} aria-hidden="true" />
        <span className="visually-hidden">Filter loaded elements</span>
        <input
          type="search"
          placeholder="Filter loaded elements"
          value={filter}
          onChange={(event) => {
            onFilterChange(event.target.value);
          }}
        />
        {matches !== undefined && <span className="muted small">{matches} found</span>}
      </label>
      <span className="spacer" />
      <button
        type="button"
        className="icon-button"
        onClick={() => void workspace.highlightSelected()}
        disabled={tree.selectedNode === undefined}
        title="Highlight the selected element on screen"
      >
        <Highlighter size={16} /> Highlight
      </button>
    </div>
  );
}
