import { Check, Copy, Highlighter, ListTree, LoaderCircle, Play, Square, WandSparkles } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { nodeLabel } from '../inspector/requests.ts';
import type { Workspace } from '../inspector/workspace.ts';
import {
  EDITOR_MAX_RESULTS,
  editorDiagnostics,
  isValidateStale,
  shownValidation,
  type SelectorEditorState,
} from '../selector/selectorEditor.ts';
import { DiagnosticList } from './DiagnosticList.tsx';
import { SelectorEditorField } from './SelectorEditorField.tsx';
import { TechBadge } from './TechBadge.tsx';
import { tokenizeSelector } from '../selector/selectorTokens.ts';
import { useStoreState, useStoreVersion } from './useStore.ts';

/** Selector editor (F6): CodeMirror text with live diagnostics, Generate/Validate/Copy, validation results. */
export function SelectorPanel({ workspace }: { workspace: Workspace }) {
  const editor = workspace.editor;
  const state = useStoreState(editor);
  useStoreVersion(workspace.tree);
  const selected = workspace.tree.selectedNode;
  const running = state.validate.status === 'running';
  const target = state.model?.target;

  return (
    <section className="panel selector-panel" aria-label="Selector">
      <div className="panel-header">
        <h2>Selector</h2>
        {target && <span className="muted small">{target.label}</span>}
        {state.model?.unique !== undefined && (
          <span className={`badge ${state.model.unique ? 'badge-ok' : 'badge-warn'}`}>{state.model.unique ? 'unique' : 'not unique'}</span>
        )}
        <span className="spacer" />
        <button
          type="button"
          className="icon-button"
          onClick={() => void workspace.generateForSelection()}
          disabled={selected === undefined || state.generating !== undefined}
          title={selected ? `Generate a selector for ${nodeLabel(selected.summary)}` : 'Select an element in the tree first'}
        >
          {state.generating ? <LoaderCircle size={14} className="spin" /> : <WandSparkles size={14} />} Generate selector
        </button>
        {running ? (
          <button type="button" className="icon-button" onClick={() => {
              editor.cancelValidate();
            }} title="Stop the validation">
            <Square size={14} /> Stop
          </button>
        ) : (
          <button
            type="button"
            className="icon-button primary"
            onClick={() => void editor.validate()}
            disabled={state.text.trim() === ''}
            title="Validate and highlight all matches (Ctrl+Enter)"
          >
            <Play size={14} /> Validate
          </button>
        )}
        <CopyButton text={state.text} />
      </div>
      <SelectorEditorField editor={editor} />
      <SyntaxStatus state={state} />
      <Alternatives workspace={workspace} state={state} />
      {state.generateError && (
        <p className="error-text small" role="alert">
          No selector: {state.generateError}
        </p>
      )}
      <ValidationView workspace={workspace} state={state} />
    </section>
  );
}

/** The tech a selector switches to (first `tech::` prefix, via the editor's tokenizer), only for the badge of an alternative. */
function switchedTech(text: string): string | undefined {
  const token = tokenizeSelector(text).find((t) => t.type === 'tech');
  return token === undefined ? undefined : text.slice(token.from, token.to);
}

/**
 * Further unique selectors of the generator (`alternatives`), e.g. the CDP selector of a UIA element in Chromium content
 * (SPEC-PHASE3 §5.2). "Use" puts one into the editor; the panel then describes the previous text until it is relinked.
 */
function Alternatives({ workspace, state }: { workspace: Workspace; state: SelectorEditorState }) {
  const alternatives = state.model?.alternatives ?? [];
  if (alternatives.length === 0) {
    return null;
  }
  return (
    <div className="alternatives" role="region" aria-label="Alternative selectors">
      <span className="muted small">Alternatives</span>
      <ul>
        {alternatives.map((text, index) => {
          const tech = switchedTech(text);
          return (
            <li key={text}>
              {tech && <TechBadge tech={tech} />}
              <code className="alternative-text">{text}</code>
              <span className="spacer" />
              <button
                type="button"
                className="icon-button ghost"
                onClick={() => {
                  workspace.editor.setText(text);
                }}
                aria-label={`Use alternative ${String(index + 1)}`}
                title="Put this selector into the editor (the attribute panel keeps the previous one until you relink)"
              >
                Use
              </button>
            </li>
          );
        })}
      </ul>
    </div>
  );
}

function CopyButton({ text }: { text: string }) {
  const [copied, setCopied] = useState<'idle' | 'copied' | 'failed'>('idle');
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  useEffect(
    () => () => {
      clearTimeout(timer.current);
    },
    [],
  );
  const copy = async (): Promise<void> => {
    setCopied((await copyText(text)) ? 'copied' : 'failed');
    clearTimeout(timer.current);
    timer.current = setTimeout(() => {
      setCopied('idle');
    }, 1500);
  };
  return (
    <button type="button" className="icon-button" onClick={() => void copy()} disabled={text === ''} title="Copy the selector">
      {copied === 'copied' ? <Check size={14} /> : <Copy size={14} />}
      {copied === 'copied' ? 'Copied' : copied === 'failed' ? 'Copy failed' : 'Copy'}
    </button>
  );
}

function SyntaxStatus({ state }: { state: SelectorEditorState }) {
  const diagnostics = editorDiagnostics(state);
  const parse = state.parse;
  if (state.text.trim() === '') {
    return <p className="muted small syntax-status">Type a selector, pick an element or generate one for the tree selection.</p>;
  }
  if (parse.status === 'failed' && parse.text === state.text) {
    return <p className="error-text small syntax-status">Could not check the selector: {parse.message}</p>;
  }
  if (!diagnostics) {
    return (
      <p className="muted small syntax-status" aria-live="polite">
        Checking…
      </p>
    );
  }
  if (diagnostics.length === 0) {
    return (
      <p className="small syntax-status ok-text" aria-live="polite">
        Syntax OK · Ctrl+Enter validates
      </p>
    );
  }
  return <DiagnosticList diagnostics={diagnostics} text={state.text} label="Selector diagnostics" />;
}

function plural(count: number, word: string, suffix = 's'): string {
  return `${String(count)} ${word}${count === 1 ? '' : suffix}`;
}

function ValidationView({ workspace, state }: { workspace: Workspace; state: SelectorEditorState }) {
  const v = state.validate;
  const shown = shownValidation(state);
  const stale = isValidateStale(state);
  if (v.status === 'idle') {
    return null;
  }
  return (
    <div className={`validation${stale ? ' stale' : ''}`} aria-label="Validation" role="region">
      <div className="validation-header">
        {v.status === 'running' && (
          <span className="muted small">
            <LoaderCircle size={12} className="spin" aria-hidden="true" /> Validating…
          </span>
        )}
        {v.status === 'failed' && (
          <span className="error-text small" role="alert">
            Validation failed: {v.hint ?? v.message}
          </span>
        )}
        {shown && (
          <span className={`validation-summary ${shown.result.count === 0 ? 'error-text' : shown.result.count === 1 ? 'ok-text' : 'warn-text'}`}>
            {plural(shown.result.count, 'match', 'es')} · {String(shown.result.durationMs)} ms
          </span>
        )}
        {shown?.result.truncated && <span className="muted small">first {String(EDITOR_MAX_RESULTS)} listed</span>}
        {shown && (
          <span className="muted small" title={shown.run.auto ? 'Validated automatically after a panel change or a pick' : 'Validated with Validate / Ctrl+Enter'}>
            {shown.run.auto ? 'automatic' : shown.result.highlightId ? 'highlighted' : 'validated'}
          </span>
        )}
        {stale && (
          <span className="badge badge-warn" title="The text changed since this validation. Press Ctrl+Enter to validate again.">
            outdated
          </span>
        )}
        <span className="spacer" />
        {shown && shown.result.matches.length > 0 && (
          <button type="button" className="icon-button" onClick={() => void workspace.highlightMatches()} title="Highlight all listed matches">
            <Highlighter size={14} /> Highlight all
          </button>
        )}
      </div>
      {shown && (
        <>
          <SegmentResults state={state} />
          <DiagnosticList diagnostics={shown.result.diagnostics} text={shown.run.text} label="Validation diagnostics" />
          <MatchList workspace={workspace} state={state} />
        </>
      )}
    </div>
  );
}

export function SegmentResults({ state }: { state: SelectorEditorState }) {
  const shown = shownValidation(state);
  if (!shown || shown.result.segments.length === 0) {
    return null;
  }
  const breaking = shown.result.segments.findIndex((s) => s.candidates === 0);
  return (
    <table className="segment-results" aria-label="Matches per segment">
      <thead>
        <tr>
          <th scope="col">#</th>
          <th scope="col">Segment</th>
          <th scope="col">Matches</th>
        </tr>
      </thead>
      <tbody>
        {shown.result.segments.map((segment) => (
          <tr key={segment.index} className={segment.index === breaking ? 'breaks' : segment.index > breaking && breaking >= 0 ? 'after-break' : ''}>
            <td className="muted">{segment.index + 1}</td>
            <td className="segment-text">
              {segment.text}
              {segment.anchors && segment.anchors.length > 0 && (
                <ul className="anchor-results" aria-label={`Anchor matches of segment ${String(segment.index + 1)}`}>
                  {segment.anchors.map((anchor) => (
                    <li key={anchor.index} className={anchor.candidates === 0 ? 'anchor-missing' : anchor.candidates > 1 ? 'anchor-ambiguous' : undefined}>
                      <span className="anchor-result">{`anchor ${String(anchor.index + 1)}: ${anchor.text} → ${String(anchor.candidates)}`}</span>
                      {anchor.candidates === 0 && <span className="badge badge-warn">not found</span>}
                      {anchor.candidates > 1 && <span className="badge badge-warn">ambiguous</span>}
                    </li>
                  ))}
                </ul>
              )}
            </td>
            <td className="segment-count">
              {segment.candidates}
              {segment.index === breaking && <span className="small"> – the selector breaks here</span>}
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function MatchList({ workspace, state }: { workspace: Workspace; state: SelectorEditorState }) {
  const shown = shownValidation(state);
  if (!shown || shown.result.matches.length === 0) {
    return null;
  }
  return (
    <ul className="matches" aria-label="Matches">
      {shown.result.matches.map((match) => {
        const label = nodeLabel(match);
        return (
          <li key={match.elementId} className={match.isOffscreen ? 'offscreen' : undefined}>
            <span className="role">{match.role}</span>
            <span className="match-name">{match.name ?? ''}</span>
            {match.aid && <span className="aid">#{match.aid}</span>}
            {match.process && <span className="muted small">{match.process}</span>}
            <span className="spacer" />
            <button type="button" className="icon-button ghost" onClick={() => void workspace.revealElement(match.elementId)} title={`Show ${label} in the tree`} aria-label={`Show ${label} in the tree`}>
              <ListTree size={14} />
            </button>
            <button type="button" className="icon-button ghost" onClick={() => void workspace.highlightElement(match.elementId, label)} title={`Highlight ${label}`} aria-label={`Highlight ${label}`}>
              <Highlighter size={14} />
            </button>
          </li>
        );
      })}
    </ul>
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
