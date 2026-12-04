import { CircleCheck, CircleX, FlaskConical, Highlighter, LoaderCircle, Square, TriangleAlert, Zap } from 'lucide-react';
import { ACTION_KINDS, ACTION_VERBS, type ActionForm, type ActionRun, type SelectHow, type TargetSource } from '../actions/actionSandbox.ts';
import { describePolicy, targetLabel } from '../actions/actionText.ts';
import type { ActionMode, MouseButton } from '../generated/protocol.ts';
import { nodeLabel } from '../inspector/requests.ts';
import type { Workspace } from '../inspector/workspace.ts';
import { useStoreState, useStoreVersion } from './useStore.ts';

const KIND_LABELS: Record<ActionForm['kind'], string> = {
  click: 'click',
  invoke: 'invoke',
  focus: 'focus',
  type: 'type',
  sendKeys: 'send keys',
  select: 'select',
};

/**
 * "Test action" (S23, SPEC-PHASE4 §11) under the selector editor: action, target, mode and parameters; "Dry run" checks
 * everything without doing anything (also on a read-only daemon), "Execute" runs it once – only on a daemon started with
 * `--allow-actions` and not while a pick runs. Hidden without the `actions` capability. The text of `type` is masked in its
 * field and appears nowhere else (invariant 19).
 */
export function ActionPanel({ workspace }: { workspace: Workspace }) {
  const sandbox = workspace.actions;
  const state = useStoreState(sandbox);
  // Availability depends on the selection, the editor text and the picker.
  useStoreVersion(workspace.tree);
  useStoreState(workspace.editor);
  useStoreState(workspace.pick);
  if (!workspace.actionsSupported) {
    return null;
  }
  const policy = describePolicy(workspace.actionPolicy);
  const form = state.form;
  const running = state.run.status === 'running';
  const dryRunBlocked = sandbox.dryRunBlocked();
  const executeBlocked = sandbox.executeBlocked();
  const update = (patch: Partial<ActionForm>): void => {
    sandbox.update(patch);
  };

  return (
    <section className="panel action-panel" aria-label="Test action">
      <div className="panel-header">
        <h2>Test action</h2>
        <span className={`badge ${policy.enabled ? 'badge-danger' : 'badge-ok'}`} data-testid="action-policy-badge">
          {policy.badge}
        </span>
      </div>
      <p className="muted small action-policy" data-testid="action-policy">
        {policy.detail}
      </p>
      <fieldset className="action-form" disabled={running}>
        <legend className="visually-hidden">Action and target</legend>
        <label className="field">
          <span className="small muted">Action</span>
          <select aria-label="Action" value={form.kind} onChange={(e) => {
              update({ kind: e.target.value as ActionForm['kind'] });
            }}>
            {ACTION_KINDS.map((kind) => (
              <option key={kind} value={kind}>
                {KIND_LABELS[kind]}
              </option>
            ))}
          </select>
        </label>
        <label className="field">
          <span className="small muted">Target</span>
          <select aria-label="Action target" value={form.target} onChange={(e) => {
              update({ target: e.target.value as TargetSource });
            }}>
            <option value="selector">selector in the editor</option>
            <option value="selection">selected element</option>
          </select>
        </label>
        <label className="field">
          <span className="small muted">Mode</span>
          <select aria-label="Action mode" value={form.mode} onChange={(e) => {
              update({ mode: e.target.value as ActionMode });
            }}>
            {sandbox.modes().map((mode) => (
              <option key={mode} value={mode}>
                {mode}
              </option>
            ))}
          </select>
        </label>
        <label className="field">
          <span className="small muted">Wait</span>
          <input
            type="number"
            className="timeout-input"
            aria-label="Action timeout (ms)"
            min={0}
            max={60000}
            step={500}
            value={form.timeoutMs}
            onChange={(e) => {
              update({ timeoutMs: e.target.value === '' ? Number.NaN : Number(e.target.value) });
            }}
          />
          <span className="small muted">ms</span>
        </label>
      </fieldset>
      <fieldset className="action-form action-params" disabled={running}>
        <legend className="visually-hidden">Parameters</legend>
        <ActionParams form={form} update={update} />
      </fieldset>
      <div className="actions-row">
        <button
          type="button"
          className="icon-button"
          onClick={() => void sandbox.run(true)}
          disabled={dryRunBlocked !== undefined}
          title={dryRunBlocked ?? 'Check the action: resolve, wait and check everything, but do nothing'}
        >
          <FlaskConical size={14} /> Dry run
        </button>
        <button
          type="button"
          className="icon-button danger"
          onClick={() => void sandbox.run(false)}
          disabled={executeBlocked !== undefined}
          title={executeBlocked ?? 'Run the action once on the target application'}
        >
          <Zap size={14} /> Execute
        </button>
        {running && (
          <button type="button" className="icon-button" onClick={() => {
              sandbox.cancel();
            }} title="Stop waiting (a dispatched action is not undone)">
            <Square size={14} /> Cancel action
          </button>
        )}
      </div>
      {executeBlocked !== undefined && !running && (
        <p className="muted small" role="note" data-testid="execute-blocked">
          {executeBlocked}
        </p>
      )}
      <ActionOutcome workspace={workspace} run={state.run} />
    </section>
  );
}

function ActionParams({ form, update }: { form: ActionForm; update: (patch: Partial<ActionForm>) => void }) {
  switch (form.kind) {
    case 'click':
      return (
        <>
          <label className="field">
            <span className="small muted">Button</span>
            <select aria-label="Mouse button" value={form.button} onChange={(e) => {
                update({ button: e.target.value as MouseButton });
              }}>
              <option value="left">left</option>
              <option value="right">right</option>
              <option value="middle">middle</option>
            </select>
          </label>
          <label className="field">
            <input type="checkbox" checked={form.double} onChange={(e) => {
                update({ double: e.target.checked });
              }} />
            <span>Double click</span>
          </label>
        </>
      );
    case 'type': {
      const masked = form.sensitive || !form.showText;
      return (
        <>
          <input
            type={masked ? 'password' : 'text'}
            className="action-text"
            aria-label="Text to type"
            placeholder="Text to type"
            autoComplete="off"
            spellCheck={false}
            value={form.text}
            onChange={(e) => {
              update({ text: e.target.value });
            }}
          />
          <select aria-label="Type mode" value={form.replace ? 'replace' : 'append'} onChange={(e) => {
              update({ replace: e.target.value === 'replace' });
            }}>
            <option value="replace">replace</option>
            <option value="append">append</option>
          </select>
          <label className="field" title="Mark the target as sensitive (like a password field): the daemon refuses unless it allows sensitive input">
            <input type="checkbox" checked={form.sensitive} onChange={(e) => {
                update({ sensitive: e.target.checked });
              }} />
            <span>Sensitive</span>
          </label>
          <label className="field">
            <input type="checkbox" checked={form.showText} disabled={form.sensitive} onChange={(e) => {
                update({ showText: e.target.checked });
              }} />
            <span>Show text</span>
          </label>
        </>
      );
    }
    case 'sendKeys':
      return (
        <input
          type="text"
          className="action-text"
          aria-label="Keys"
          placeholder="Keys, e.g. Ctrl+A Tab*2 Enter"
          autoComplete="off"
          spellCheck={false}
          value={form.keys}
          onChange={(e) => {
            update({ keys: e.target.value });
          }}
        />
      );
    case 'select':
      return (
        <>
          <select aria-label="Select how" value={form.selectHow} onChange={(e) => {
              update({ selectHow: e.target.value as SelectHow });
            }}>
            <option value="text">item by text</option>
            <option value="nth">item by position</option>
            <option value="item">the target is the item</option>
          </select>
          {form.selectHow === 'text' && (
            <input type="text" className="action-text" aria-label="Item text" placeholder="Item text (exact)" value={form.itemText} onChange={(e) => {
                update({ itemText: e.target.value });
              }} />
          )}
          {form.selectHow === 'nth' && (
            <input type="number" className="nth-input" aria-label="Item position" min={1} value={form.itemNth} onChange={(e) => {
                update({ itemNth: e.target.value === '' ? Number.NaN : Number(e.target.value) });
              }} />
          )}
          <label className="field">
            <input type="checkbox" checked={form.additive} onChange={(e) => {
                update({ additive: e.target.checked });
              }} />
            <span>Add to the selection</span>
          </label>
        </>
      );
    case 'invoke':
    case 'focus':
      return <span className="muted small">{form.kind === 'invoke' ? 'Always semantic (Invoke / default action).' : 'Always semantic (sets the keyboard focus).'}</span>;
  }
}

/** Result of the last run: plan, checks and policy of a dry run, outcome of an execution, or the error with a hint. */
function ActionOutcome({ workspace, run }: { workspace: Workspace; run: ActionRun }) {
  if (run.status === 'idle') {
    return null;
  }
  const verb = ACTION_VERBS[run.kind];
  const what = `${run.dryRun ? 'Dry run of ' : ''}${verb}`;
  // The run's own target; the selection may have moved on since it started.
  const targetNote = run.target.elementId !== undefined && workspace.tree.selectedId !== run.target.elementId ? ' (no longer selected)' : '';
  if (run.status === 'running') {
    return (
      <div className="action-outcome" role="status" aria-live="polite">
        <LoaderCircle size={14} className="spin" aria-hidden="true" />
        <span>{`Running ${what} on ${run.target.label}${targetNote}…`}</span>
      </div>
    );
  }
  if (run.status === 'cancelled') {
    return (
      <div className="action-outcome" role="status">
        <span>{`${capitalized(what)} cancelled. If it was still waiting, nothing was done; the audit log shows how far it got.`}</span>
      </div>
    );
  }
  if (run.status === 'failed') {
    const error = run.error;
    return (
      <div className="action-outcome failed" role="alert" aria-label="Action error">
        <p className="error-text">
          <CircleX size={14} aria-hidden="true" /> {`${capitalized(what)} failed: ${error.name}${error.details ? ` (${error.details})` : ''}`}
        </p>
        {error.hint && <p className="small">{error.hint}</p>}
        <p className="muted small">{error.message}</p>
        {error.matches.length > 0 && (
          <ul className="action-matches" aria-label="Matching elements">
            {error.matches.map((m, index) => (
              <li key={index}>{targetLabel(m)}</li>
            ))}
          </ul>
        )}
      </div>
    );
  }
  const view = run.view;
  const target = run.result.target;
  return (
    <div className={`action-outcome ${run.result.dryRun ? 'dry' : 'executed'}`} role="region" aria-label="Action result">
      <p className={run.result.dryRun ? '' : 'ok-text'}>
        <strong>{view.headline}</strong>
      </p>
      <p className="small">{`Target: ${view.target}${targetNote}`}</p>
      <p className="small">{view.plan}</p>
      {view.policy !== undefined && <p className={`small ${run.result.policy === undefined ? 'ok-text' : 'warn-text'}`}>{view.policy}</p>}
      {view.policyHint && <p className="muted small">{view.policyHint}</p>}
      {view.checks.length > 0 && (
        <ul className="action-checks" aria-label="Checks">
          {view.checks.map((check, index) => (
            <li key={index} className={check.passed ? 'ok-text' : 'error-text'}>
              {check.passed ? <CircleCheck size={12} aria-hidden="true" /> : <CircleX size={12} aria-hidden="true" />}
              <span>{check.text}</span>
            </li>
          ))}
        </ul>
      )}
      {view.warnings.length > 0 && (
        <ul className="action-warnings" aria-label="Warnings">
          {view.warnings.map((warning, index) => (
            <li key={index} className="warn-text">
              <TriangleAlert size={12} aria-hidden="true" />
              <span>{warning}</span>
            </li>
          ))}
        </ul>
      )}
      <button
        type="button"
        className="icon-button ghost"
        onClick={() => void workspace.highlightElement(target.elementId, nodeLabel(target))}
        title="Highlight the element this action resolved to"
      >
        <Highlighter size={14} /> Highlight target
      </button>
    </div>
  );
}

function capitalized(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1);
}
