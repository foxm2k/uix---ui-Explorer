import { Crosshair, Highlighter, LoaderCircle, RefreshCw, ScanSearch, Search, X } from 'lucide-react';
import type { TreeView } from '../generated/protocol.ts';
import type { Workspace } from '../inspector/workspace.ts';
import { nodeLabel } from '../inspector/requests.ts';
import { techTitle } from '../selector/display.ts';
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

/**
 * Pick / cancel (with the preferred driver, SPEC-PHASE3 §3.5), view switch, refresh, filter, highlight and
 * "Inspect with …" for the selection (SPEC-PHASE3 §11).
 */
export function Toolbar({ workspace, filter, onFilterChange }: ToolbarProps) {
  const pick = useStoreState(workspace.pick);
  useStoreVersion(workspace.tree);
  useStoreVersion(workspace);
  useStoreVersion(workspace.live);
  useStoreState(workspace.recorder);
  const recording = workspace.recorder.isActive;
  const tree = workspace.tree;
  const picking = pick.status !== 'idle';
  const matches = filter.trim() === '' ? undefined : tree.countMatches(filter);
  const selected = tree.selectedNode;
  const inspectTechs = workspace.inspectTechs(selected);
  const ready = workspace.readyTechs;
  const pickTech = workspace.pickTech !== undefined && ready.includes(workspace.pickTech) ? workspace.pickTech : '';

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
        <button
          type="button"
          className="icon-button primary"
          onClick={() => void workspace.startPick()}
          disabled={recording}
          title={recording ? 'Pick is locked while a recording runs' : 'Pick an element on screen'}
        >
          <Crosshair size={16} /> Pick
        </button>
      )}
      {workspace.multitechSupported && (
        <label className="field" title="Driver the picker prefers while hovering; where it has nothing, the UIA element is shown">
          <span className="small muted">with</span>
          <select
            aria-label="Pick driver"
            value={pickTech}
            disabled={picking}
            onChange={(event) => {
              workspace.setPickTech(event.target.value === '' ? undefined : event.target.value);
            }}
          >
            <option value="">Auto</option>
            {workspace.driverStatuses.map((d) => (
              <option key={d.tech} value={d.tech} disabled={d.state !== 'ready'} title={d.detail ?? techTitle(d.tech)}>
                {d.state === 'ready' ? d.tech : `${d.tech} (${d.state})`}
              </option>
            ))}
          </select>
        </label>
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
      {workspace.live.supported && (
        <label className="field" title="Watch the expanded nodes and update them when the application changes (paused during a pick)">
          <input
            type="checkbox"
            checked={workspace.live.enabled}
            onChange={(event) => {
              workspace.live.setEnabled(event.target.checked);
            }}
          />
          <span className="small">Live refresh</span>
          {workspace.live.pendingCount > 0 && <span className="muted small">{`${String(workspace.live.pendingCount)} waiting`}</span>}
        </label>
      )}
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
      {inspectTechs.map((tech) => (
        <button
          key={tech}
          type="button"
          className="icon-button"
          onClick={() => void workspace.inspectWith(tech)}
          disabled={picking || workspace.inspecting !== undefined}
          title={`Inspect the ${tech} element at the centre of ${selected ? nodeLabel(selected.summary) : 'the selection'} (${techTitle(tech)})`}
        >
          {workspace.inspecting === tech ? <LoaderCircle size={16} className="spin" /> : <ScanSearch size={16} />} {`Inspect with ${tech}`}
        </button>
      ))}
    </div>
  );
}
