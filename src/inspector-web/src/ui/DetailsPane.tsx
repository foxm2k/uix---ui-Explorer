import { LoaderCircle, RefreshCw, TriangleAlert } from 'lucide-react';
import { nodeLabel, type ElementError } from '../inspector/requests.ts';
import type { Workspace } from '../inspector/workspace.ts';
import { ActionPanel } from './ActionPanel.tsx';
import { AttributePanel } from './AttributePanel.tsx';
import { RecorderPanel } from './RecorderPanel.tsx';
import { SelectorPanel } from './SelectorPanel.tsx';
import { useStoreState, useStoreVersion } from './useStore.ts';

/** Right-hand side: selector editor (F6), test action (S23), recorder (S27), attribute panel (F8) and property panel (F4). */
export function DetailsPane({ workspace }: { workspace: Workspace }) {
  useStoreVersion(workspace.tree);
  return (
    <div className="details">
      <SelectorPanel workspace={workspace} />
      <ActionPanel workspace={workspace} />
      <RecorderPanel workspace={workspace} />
      <AttributePanel workspace={workspace} />
      {workspace.screenshotSupported && <ScreenshotView workspace={workspace} />}
      <PropertiesView workspace={workspace} />
    </div>
  );
}

/** Compact preview of the selected element as the user sees it (S10, `element.screenshot`). */
function ScreenshotView({ workspace }: { workspace: Workspace }) {
  const state = useStoreState(workspace.screenshot);
  return (
    <section className="panel" aria-label="Screenshot">
      <div className="panel-header">
        <h2>Screenshot</h2>
        {state.status === 'loaded' && <span className="muted small">{state.preview.area}</span>}
        {state.status === 'loading' && <LoaderCircle size={14} className="spin" aria-label="Capturing screenshot" />}
        <button
          type="button"
          className="icon-button push-right"
          disabled={state.status === 'idle'}
          onClick={() => {
            workspace.refreshScreenshot();
          }}
          aria-label="Refresh screenshot"
          title="Capture again"
        >
          <RefreshCw size={14} />
        </button>
      </div>
      {state.status === 'idle' && <p className="muted">Select an element to see it as it appears on screen.</p>}
      {state.status === 'error' && <ElementErrorView error={state.error} />}
      {state.status === 'loaded' && (
        <>
          <img
            id="screenshot-preview"
            className="screenshot-preview"
            src={state.preview.src}
            width={state.preview.width}
            height={state.preview.height}
            alt={`Screenshot of the element (${state.preview.area})`}
          />
          {state.preview.occluded && (
            <p className="muted small" role="note">
              Partly covered by another window: the image shows what is on top.
            </p>
          )}
        </>
      )}
    </section>
  );
}

function PropertiesView({ workspace }: { workspace: Workspace }) {
  const state = useStoreState(workspace.properties);
  // Title from the element whose properties are shown (not from the selection, which can move ahead of them).
  const shown = state.status === 'idle' || state.status === 'removed' ? undefined : workspace.tree.node(state.elementId);
  const title = state.status === 'removed' ? state.label : shown ? nodeLabel(shown.summary) : undefined;

  return (
    <section className="panel grow" aria-label="Properties">
      <div className="panel-header">
        <h2>Properties</h2>
        {title && <span className="muted small">{title}</span>}
        {state.status === 'loading' && <LoaderCircle size={14} className="spin" aria-label="Loading properties" />}
      </div>
      {state.status === 'idle' && <p className="muted">Select an element in the tree, or pick one on screen.</p>}
      {state.status === 'error' && <ElementErrorView error={state.error} onRefresh={() => void workspace.refresh()} />}
      {state.status === 'removed' && (
        <p className="muted" role="note">{`removed: ${state.label} no longer exists in the application. The selection moved to its parent.`}</p>
      )}
      {state.status === 'loaded' && (
        <>
          {state.result.patterns.length > 0 && (
            <ul className="chips patterns" aria-label="Supported patterns">
              {state.result.patterns.map((pattern) => (
                <li key={pattern} className="chip">
                  {pattern}
                </li>
              ))}
            </ul>
          )}
          <div className="table-scroll">
            <table className="properties">
              <thead>
                <tr>
                  <th scope="col">Property</th>
                  <th scope="col">Value</th>
                  <th scope="col">Type</th>
                </tr>
              </thead>
              <tbody>
                {state.result.properties.map((p) => (
                  <tr key={p.name}>
                    <td className="prop-name">{p.name}</td>
                    <td className="prop-value">{p.value ?? <span className="muted">(empty)</span>}</td>
                    <td className="muted small">{p.valueType}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </section>
  );
}

export function ElementErrorView({ error, onRefresh }: { error: ElementError; onRefresh?: () => void }) {
  return (
    <div className={`element-error kind-${error.kind}`} role="alert">
      <TriangleAlert size={16} aria-hidden="true" />
      <div>
        <p className="error-text">{error.hint ?? error.message}</p>
        {error.hint && <p className="muted small">{error.message}</p>}
        {error.kind === 'stale' && onRefresh && (
          <button type="button" className="icon-button" onClick={onRefresh}>
            <RefreshCw size={14} /> Refresh tree
          </button>
        )}
      </div>
    </div>
  );
}
