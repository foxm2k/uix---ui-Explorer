import { ArrowDown, ArrowUp, Circle, Copy, Highlighter, ListChecks, LoaderCircle, Pause, Play, Square, SquarePen, Trash2 } from 'lucide-react';
import { useState } from 'react';
import type { Workspace } from '../inspector/workspace.ts';
import { describeStep, LANGUAGES, type RecorderStatus, type RecorderStepView } from '../recorder/recorderStore.ts';
import { useStoreState } from './useStore.ts';

const STATUS_TEXT: Record<RecorderStatus, string> = {
  idle: 'not recording',
  starting: 'starting…',
  recording: '● REC',
  paused: 'paused',
  stopping: 'stopping…',
  stopped: 'stopped',
};

/**
 * "Recorder" (S27, SPEC-PHASE5 §6.7): Start/Pause/Resume/Stop, the editable step list (selector, text, keys, move, delete, open in
 * the editor, validate, highlight) and the live code export with Copy. While it records, Pick and Execute are locked. Hidden
 * without the `recorder` capability.
 */
export function RecorderPanel({ workspace }: { workspace: Workspace }) {
  const recorder = workspace.recorder;
  const state = useStoreState(recorder);
  useStoreState(workspace.pick);
  useStoreState(workspace.actions);
  const [copied, setCopied] = useState(false);
  if (!workspace.recorderSupported) {
    return null;
  }
  const status = state.status;
  const startBlocked = recorder.startBlocked();
  const exported = state.export;

  return (
    <section className="panel recorder-panel" aria-label="Recorder">
      <div className="panel-header">
        <h2>Recorder</h2>
        <span className={`badge ${status === 'recording' ? 'badge-danger' : 'badge-ok'}`} data-testid="recorder-status">
          {STATUS_TEXT[status]}
        </span>
      </div>
      <div className="actions-row">
        {status === 'recording' || status === 'paused' || status === 'stopping' ? (
          <>
            {status === 'paused' ? (
              <button type="button" className="icon-button" onClick={() => void recorder.resume()} title="Install the hooks again">
                <Play size={14} /> Resume
              </button>
            ) : (
              <button type="button" className="icon-button" onClick={() => void recorder.pause()} disabled={status !== 'recording'} title="Remove the hooks until Resume">
                <Pause size={14} /> Pause
              </button>
            )}
            <button type="button" className="icon-button danger" onClick={() => void recorder.stop()} disabled={status === 'stopping'} title="End the recording">
              <Square size={14} /> Stop
            </button>
          </>
        ) : (
          <button
            type="button"
            className="icon-button danger"
            onClick={() => void recorder.start()}
            disabled={startBlocked !== undefined}
            title={startBlocked ?? 'Record clicks and typing in other applications as steps (a new recording replaces the steps)'}
          >
            {status === 'starting' ? <LoaderCircle size={14} className="spin" /> : <Circle size={14} />} Start recording
          </button>
        )}
      </div>
      {state.notice && (
        <p className={`small ${state.notice.level === 'error' ? 'error-text' : 'muted'}`} role="status" data-testid="recorder-notice">
          {state.notice.text}
        </p>
      )}
      {state.steps.length === 0 ? (
        <p className="muted small">{status === 'recording' ? 'Click or type in an application: each action becomes a step.' : 'No steps.'}</p>
      ) : (
        <ol className="recorder-steps" aria-label="Recorded steps">
          {state.steps.map((view, index) => (
            <StepItem key={view.step.id} workspace={workspace} view={view} index={index} last={index === state.steps.length - 1} />
          ))}
        </ol>
      )}
      {state.steps.length > 0 && (
        <div className="recorder-export">
          <div className="actions-row" role="tablist" aria-label="Export language">
            {LANGUAGES.map((language) => (
              <button
                key={language.value}
                type="button"
                role="tab"
                aria-selected={state.language === language.value}
                className={`icon-button ${state.language === language.value ? 'primary' : ''}`}
                onClick={() => {
                  setCopied(false);
                  recorder.setLanguage(language.value);
                }}
              >
                {language.label}
              </button>
            ))}
            <button
              type="button"
              className="icon-button push-right"
              disabled={exported.status !== 'done'}
              title="Copy the code"
              onClick={() => {
                if (exported.status === 'done') {
                  void navigator.clipboard.writeText(exported.code).then(() => {
                    setCopied(true);
                  });
                }
              }}
            >
              <Copy size={14} /> {copied ? 'Copied' : 'Copy'}
            </button>
          </div>
          {exported.status === 'loading' && <LoaderCircle size={14} className="spin" aria-label="Exporting code" />}
          {exported.status === 'error' && <p className="error-text small">{`Export failed: ${exported.message}`}</p>}
          {exported.status === 'done' && (
            <>
              <pre className="recorder-code" aria-label="Exported code" data-testid="recorder-code" tabIndex={0}>
                {exported.code}
              </pre>
              {exported.warnings.length > 0 && (
                <ul className="small muted" aria-label="Export warnings">
                  {exported.warnings.map((warning) => (
                    <li key={warning}>{warning}</li>
                  ))}
                </ul>
              )}
            </>
          )}
        </div>
      )}
    </section>
  );
}

function StepItem({ workspace, view, index, last }: { workspace: Workspace; view: RecorderStepView; index: number; last: boolean }) {
  const recorder = workspace.recorder;
  const step = view.step;
  const number = index + 1;
  const check = view.check;
  return (
    <li className="recorder-step">
      <div className="recorder-step-head">
        <span className="small">{`${String(number)}. ${describeStep(step)}`}</span>
        <span className="push-right recorder-step-buttons">
          <button type="button" className="icon-button" aria-label={`Move step ${String(number)} up`} disabled={index === 0} onClick={() => {
              recorder.moveStep(step.id, -1);
            }}>
            <ArrowUp size={12} />
          </button>
          <button type="button" className="icon-button" aria-label={`Move step ${String(number)} down`} disabled={last} onClick={() => {
              recorder.moveStep(step.id, 1);
            }}>
            <ArrowDown size={12} />
          </button>
          <button type="button" className="icon-button" aria-label={`Delete step ${String(number)}`} onClick={() => {
              recorder.deleteStep(step.id);
            }}>
            <Trash2 size={12} />
          </button>
        </span>
      </div>
      <input
        type="text"
        className="recorder-selector"
        aria-label={`Selector of step ${String(number)}`}
        placeholder={step.selector === undefined ? 'selector follows…' : ''}
        spellCheck={false}
        value={step.selector ?? ''}
        onChange={(e) => {
          recorder.setSelector(step.id, e.target.value);
        }}
      />
      {step.kind === 'type' && step.redacted !== true && (
        <input
          type="text"
          className="recorder-text"
          aria-label={`Text of step ${String(number)}`}
          spellCheck={false}
          autoComplete="off"
          value={step.text ?? ''}
          onChange={(e) => {
            recorder.setText(step.id, e.target.value);
          }}
        />
      )}
      {step.kind === 'sendKeys' && (
        <input
          type="text"
          className="recorder-text"
          aria-label={`Keys of step ${String(number)}`}
          spellCheck={false}
          value={step.keys ?? ''}
          onChange={(e) => {
            recorder.setKeys(step.id, e.target.value);
          }}
        />
      )}
      <div className="actions-row">
        <button type="button" className="icon-button" aria-label={`Open step ${String(number)} in the editor`} disabled={!step.selector} onClick={() => {
            recorder.openInEditor(step.id);
          }}>
          <SquarePen size={12} /> Editor
        </button>
        <button type="button" className="icon-button" aria-label={`Validate step ${String(number)}`} disabled={!step.selector} onClick={() => void recorder.check(step.id)}>
          <ListChecks size={12} /> Validate
        </button>
        <button type="button" className="icon-button" aria-label={`Highlight step ${String(number)}`} disabled={!step.selector} onClick={() => void recorder.check(step.id, true)}>
          <Highlighter size={12} /> Highlight
        </button>
        {check?.status === 'running' && <LoaderCircle size={12} className="spin" aria-label="Checking" />}
        {check && check.status !== 'running' && (
          <span className={`small ${check.status === 'error' || check.count !== 1 ? 'error-text' : 'muted'}`} data-testid={`step-check-${String(number)}`}>
            {check.text}
          </span>
        )}
      </div>
      {(step.warnings.length > 0 || step.unverified === true || step.unique === false || step.incomplete === true) && (
        <ul className="small muted recorder-warnings">
          {step.unique === false && <li>The selector is not unique.</li>}
          {step.unverified === true && <li>The selector was built from the saved ancestors (the element was gone): check it.</li>}
          {step.incomplete === true && <li>The text may be incomplete.</li>}
          {step.warnings.map((warning) => (
            <li key={warning}>{warning}</li>
          ))}
        </ul>
      )}
    </li>
  );
}
