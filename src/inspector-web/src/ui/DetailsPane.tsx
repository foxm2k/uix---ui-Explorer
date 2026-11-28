import { Check, Copy, LoaderCircle, RefreshCw, TriangleAlert } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { nodeLabel, type ElementError } from '../inspector/requests.ts';
import type { SelectorPreview, Workspace } from '../inspector/workspace.ts';
import { useStoreState, useStoreVersion } from './useStore.ts';

/** Right-hand side: selector preview of the last pick (S7 brings the editor) and the property panel (F4). */
export function DetailsPane({ workspace }: { workspace: Workspace }) {
  useStoreVersion(workspace);
  useStoreVersion(workspace.tree);
  const preview = workspace.selectorPreview;
  return (
    <div className="details">
      {preview && <SelectorPreviewView key={`${preview.elementId}|${preview.text ?? ''}`} preview={preview} />}
      <PropertiesView workspace={workspace} />
    </div>
  );
}

function SelectorPreviewView({ preview }: { preview: SelectorPreview }) {
  const [copied, setCopied] = useState<'idle' | 'copied' | 'failed'>('idle');
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  useEffect(
    () => () => {
      clearTimeout(timer.current);
    },
    [],
  );
  const text = preview.text;
  const copy = async (): Promise<void> => {
    if (text === undefined) {
      return;
    }
    setCopied((await copyText(text)) ? 'copied' : 'failed');
    clearTimeout(timer.current);
    timer.current = setTimeout(() => {
      setCopied('idle');
    }, 1500);
  };
  return (
    <section className="panel" aria-label="Selector">
      <div className="panel-header">
        <h2>Selector</h2>
        <span className="muted small">{preview.label}</span>
        {preview.unique !== undefined && (
          <span className={`badge ${preview.unique ? 'badge-ok' : 'badge-warn'}`}>{preview.unique ? 'unique' : 'not unique'}</span>
        )}
        <span className="spacer" />
        <button type="button" className="icon-button" onClick={() => void copy()} disabled={text === undefined} title="Copy selector">
          {copied === 'copied' ? <Check size={14} /> : <Copy size={14} />}
          {copied === 'copied' ? 'Copied' : copied === 'failed' ? 'Copy failed' : 'Copy'}
        </button>
      </div>
      {text === undefined ? (
        <p className="muted">No selector: the generator did not finish in time. Pick the element again.</p>
      ) : (
        <pre className="selector" data-testid="selector-preview">
          {text}
        </pre>
      )}
    </section>
  );
}

function PropertiesView({ workspace }: { workspace: Workspace }) {
  const state = useStoreState(workspace.properties);
  // Title from the element whose properties are shown (not from the selection, which can move ahead of them).
  const shown = state.status === 'idle' ? undefined : workspace.tree.node(state.elementId);
  const title = shown ? nodeLabel(shown.summary) : undefined;

  return (
    <section className="panel grow" aria-label="Properties">
      <div className="panel-header">
        <h2>Properties</h2>
        {title && <span className="muted small">{title}</span>}
        {state.status === 'loading' && <LoaderCircle size={14} className="spin" aria-label="Loading properties" />}
      </div>
      {state.status === 'idle' && <p className="muted">Select an element in the tree, or pick one on screen.</p>}
      {state.status === 'error' && <ElementErrorView error={state.error} onRefresh={() => void workspace.refresh()} />}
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

async function copyText(text: string): Promise<boolean> {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false; // e.g. no clipboard permission; the text stays selectable
  }
}
