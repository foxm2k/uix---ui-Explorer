import { Link2, LoaderCircle, RotateCcw, TriangleAlert } from 'lucide-react';
import type { ModelSegment } from '../generated/protocol.ts';
import type { ModelState, SelectorEditor } from '../selector/selectorEditor.ts';
import { OPERATORS } from '../selector/display.ts';
import { DiagnosticList } from './DiagnosticList.tsx';
import { useStoreState } from './useStore.ts';

/** Attribute panel (F8): ancestor chain as segments, attributes of the chosen segment; changes rebuild the text live. */
export function AttributePanel({ editor }: { editor: SelectorEditor }) {
  const state = useStoreState(editor);
  const model = state.model;
  return (
    <section className="panel attributes" aria-label="Attributes">
      <div className="panel-header">
        <h2>Attributes</h2>
        {model && <span className="muted small">{model.target.label}</span>}
        {model && <SyncBadge model={model} />}
      </div>
      {model ? (
        <AttributeEditor editor={editor} model={model} textEmpty={state.text.trim() === ''} />
      ) : (
        <p className="muted">Pick an element, or select one in the tree and use “Generate selector”.</p>
      )}
    </section>
  );
}

function SyncBadge({ model }: { model: ModelState }) {
  switch (model.sync) {
    case 'synced':
      return <span className="badge badge-ok">in sync</span>;
    case 'building':
      return (
        <span className="badge badge-ok">
          <LoaderCircle size={10} className="spin" aria-hidden="true" /> updating
        </span>
      );
    case 'relinking':
      return (
        <span className="badge badge-warn">
          <LoaderCircle size={10} className="spin" aria-hidden="true" /> relinking
        </span>
      );
    case 'outOfSync':
      return <span className="badge badge-warn">out of sync</span>;
  }
}

function AttributeEditor({ editor, model, textEmpty }: { editor: SelectorEditor; model: ModelState; textEmpty: boolean }) {
  const editable = model.sync === 'synced' || model.sync === 'building';
  const segments = model.model.segments;
  const selected = segments[model.selected];
  return (
    <>
      {!editable && (
        <div className="out-of-sync" role="status">
          <TriangleAlert size={16} aria-hidden="true" />
          <div>
            <p>
              <strong>The panel is out of sync:</strong> the selector text was edited by hand, so the panel no longer
              describes it. Relink to map the text back onto {model.target.label}, or reset the text to the panel.
            </p>
            {model.problem && <p className="error-text">{model.problem}</p>}
            <div className="actions-row">
              <button
                type="button"
                className="icon-button primary"
                onClick={() => void editor.relink()}
                disabled={model.sync === 'relinking' || textEmpty}
                title="Map the edited text onto the element's ancestors (selector.model)"
              >
                {model.sync === 'relinking' ? <LoaderCircle size={14} className="spin" /> : <Link2 size={14} />} Relink
              </button>
              <button type="button" className="icon-button" onClick={() => void editor.resetToPanel()} disabled={model.sync === 'relinking'} title="Discard the edits: the text is rebuilt from the panel">
                <RotateCcw size={14} /> Reset text to panel
              </button>
            </div>
          </div>
        </div>
      )}
      {editable && model.problem && <p className="error-text small">{model.problem}</p>}
      <DiagnosticList diagnostics={model.diagnostics} text={editor.getState().text} label="Panel diagnostics" />
      <fieldset className="attribute-body" disabled={!editable}>
        <legend className="visually-hidden">Selector segments and attributes</legend>
        <ol className="segments" aria-label="Segments (top-level window → element)">
          {segments.map((segment, index) => (
            <SegmentRow key={`${segment.elementId}|${String(index)}`} editor={editor} segment={segment} index={index} selected={index === model.selected} />
          ))}
        </ol>
        {selected && <SegmentDetails editor={editor} segment={selected} index={model.selected} count={segments.length} />}
      </fieldset>
    </>
  );
}

function summarize(segment: ModelSegment): string {
  const used = segment.attributes.filter((a) => a.included).map((a) => a.key);
  return used.length > 0 ? used.join(', ') : '';
}

function SegmentRow({ editor, segment, index, selected }: { editor: SelectorEditor; segment: ModelSegment; index: number; selected: boolean }) {
  const name = segment.attributes.find((a) => a.key === 'name')?.value ?? segment.attributes.find((a) => a.key === 'aid')?.value;
  return (
    <li className={`segment${selected ? ' selected' : ''}${segment.included ? '' : ' unused'}`}>
      <input
        type="checkbox"
        checked={segment.included}
        onChange={(event) => {
          editor.setSegmentIncluded(index, event.target.checked);
        }}
        aria-label={`Use segment ${String(index + 1)} (${segment.role})`}
      />
      <button
        type="button"
        className="segment-select"
        onClick={() => {
          editor.selectSegment(index);
        }}
        aria-pressed={selected}
        title="Show the attributes of this segment"
      >
        <span className="role">{segment.role}</span>
        {name && <span className="segment-name">{name}</span>}
        {segment.nth !== undefined && <span className="muted small">:nth({segment.nth})</span>}
        {summarize(segment) && <span className="muted small">[{summarize(segment)}]</span>}
      </button>
    </li>
  );
}

function SegmentDetails({ editor, segment, index, count }: { editor: SelectorEditor; segment: ModelSegment; index: number; count: number }) {
  return (
    <div className="segment-details" aria-label={`Attributes of segment ${String(index + 1)}`} role="group">
      <div className="segment-details-header">
        <span className="role">{segment.role}</span>
        <span className="muted small">
          segment {index + 1} of {count}
        </span>
        <span className="spacer" />
        <label className="field small">
          :nth
          <input
            type="number"
            min={1}
            className="nth-input"
            value={segment.nth ?? ''}
            placeholder="–"
            onChange={(event) => {
              const input = event.target;
              if (input.value === '' && !input.validity.valid) {
                return; // half-typed number ("-", "1e"): keep :nth until the input is a number again
              }
              editor.setNth(index, input.value === '' ? undefined : Number(input.value));
            }}
            aria-label={`Position (:nth) of segment ${String(index + 1)}`}
          />
        </label>
      </div>
      {segment.attributes.length === 0 ? (
        <p className="muted small">This element has no attributes; the segment uses its role (and :nth).</p>
      ) : (
        <table className="attribute-table">
          <thead>
            <tr>
              <th scope="col">Use</th>
              <th scope="col">Key</th>
              <th scope="col">Operator</th>
              <th scope="col">Value</th>
              <th scope="col" title="Ignore case (` i`)">
                Aa
              </th>
            </tr>
          </thead>
          <tbody>
            {segment.attributes.map((attribute) => (
              <tr key={attribute.key} className={attribute.included ? 'used' : undefined}>
                <td>
                  <input
                    type="checkbox"
                    checked={attribute.included}
                    onChange={(event) => {
                      editor.setAttributeIncluded(index, attribute.key, event.target.checked);
                    }}
                    aria-label={`Use ${attribute.key}`}
                  />
                </td>
                <td className="attr-key">
                  {attribute.key}
                  {attribute.volatile === true && (
                    <span className="badge badge-warn volatile" title="The value looks generated (GUID, number, hash, random token) and may change between runs; the generator avoids it.">
                      volatile
                    </span>
                  )}
                </td>
                <td>
                  <select
                    value={attribute.op}
                    onChange={(event) => {
                      const op = OPERATORS.find((o) => o.op === event.target.value)?.op;
                      if (op) {
                        editor.setOperator(index, attribute.key, op);
                      }
                    }}
                    aria-label={`Operator for ${attribute.key}`}
                  >
                    {OPERATORS.map((o) => (
                      <option key={o.op} value={o.op} title={o.title}>
                        {o.symbol}
                      </option>
                    ))}
                  </select>
                </td>
                <td className="attr-value">
                  <input
                    type="text"
                    value={attribute.value}
                    spellCheck={false}
                    onChange={(event) => {
                      editor.setValue(index, attribute.key, event.target.value);
                    }}
                    aria-label={`Value of ${attribute.key}`}
                  />
                </td>
                <td>
                  <input
                    type="checkbox"
                    checked={attribute.caseInsensitive}
                    onChange={(event) => {
                      editor.setCaseInsensitive(index, attribute.key, event.target.checked);
                    }}
                    aria-label={`Ignore case for ${attribute.key}`}
                  />
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}
