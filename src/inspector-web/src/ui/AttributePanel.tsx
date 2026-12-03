import { Link2, LoaderCircle, RotateCcw, TriangleAlert } from 'lucide-react';
import { useState } from 'react';
import type { ModelAttribute, ModelSegment } from '../generated/protocol.ts';
import type { Workspace } from '../inspector/workspace.ts';
import type { ModelState, SelectorEditor } from '../selector/selectorEditor.ts';
import { DEFAULT_FUZZY_THRESHOLD, operatorChoices, parseThreshold } from '../selector/display.ts';
import { AnchorSection } from './AnchorSection.tsx';
import { TechBadge } from './TechBadge.tsx';
import { DiagnosticList } from './DiagnosticList.tsx';
import { useStoreState } from './useStore.ts';

/**
 * Attribute panel (F8): ancestor chain as segments, attributes of the chosen segment; changes rebuild the text live.
 * With the `fuzzy` capability `~=` is offered (S11), with `spatial` the segment's anchors and "Pick anchor" (S12b), with
 * `multitech` the presence operator `exists` (S18); every segment shows its tech, `attr.*` keys of foreign drivers are listed
 * like any other attribute, and tech switches in the text come from `selector.build` (SPEC-PHASE3 §11).
 */
export function AttributePanel({ workspace }: { workspace: Workspace }) {
  const editor = workspace.editor;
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
        <AttributeEditor workspace={workspace} model={model} textEmpty={state.text.trim() === ''} />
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

function AttributeEditor({ workspace, model, textEmpty }: { workspace: Workspace; model: ModelState; textEmpty: boolean }) {
  const editor = workspace.editor;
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
        {selected && (
          <SegmentDetails
            editor={editor}
            segment={selected}
            index={model.selected}
            count={segments.length}
            fuzzySupported={workspace.fuzzySupported}
            existsSupported={workspace.multitechSupported}
          />
        )}
      </fieldset>
      {/* Outside the fieldset: its outcome message and "Cancel anchor pick" stay usable while out of sync (review S12b). */}
      {selected && (workspace.spatialSupported || (selected.anchors?.length ?? 0) > 0) && (
        <AnchorSection workspace={workspace} model={model} segment={selected} index={model.selected} spatialSupported={workspace.spatialSupported} />
      )}
    </>
  );
}

function summarize(segment: ModelSegment): string {
  const used = segment.attributes.filter((a) => a.included).map((a) => a.key);
  return used.length > 0 ? used.join(', ') : '';
}

function SegmentRow({ editor, segment, index, selected }: { editor: SelectorEditor; segment: ModelSegment; index: number; selected: boolean }) {
  // labeledby (S12a) names an unnamed field by its label; foreign drivers (S18) often have only vname or attr.* ids.
  const name = ['name', 'labeledby', 'vname', 'aid', 'attr.data-testid', 'attr.id']
    .map((key) => segment.attributes.find((a) => a.key === key && a.value !== '')?.value)
    .find((v) => v !== undefined);
  const anchors = segment.anchors?.filter((a) => a.included).length ?? 0;
  return (
    <li className={`segment${selected ? ' selected' : ''}${segment.included ? '' : ' unused'}`}>
      <input
        type="checkbox"
        checked={segment.included}
        onChange={(event) => {
          editor.setSegmentIncluded(index, event.target.checked);
        }}
        aria-label={segment.tech === 'uia' ? `Use segment ${String(index + 1)} (${segment.role})` : `Use segment ${String(index + 1)} (${segment.tech}::${segment.role})`}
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
        <TechBadge tech={segment.tech} />
        <span className="role">{segment.role}</span>
        {name && <span className="segment-name">{name}</span>}
        {anchors > 0 && <span className="muted small">{anchors === 1 ? '1 anchor' : `${String(anchors)} anchors`}</span>}
        {segment.nth !== undefined && <span className="muted small">:nth({segment.nth})</span>}
        {summarize(segment) && <span className="muted small">[{summarize(segment)}]</span>}
      </button>
    </li>
  );
}

function SegmentDetails({
  editor,
  segment,
  index,
  count,
  fuzzySupported,
  existsSupported,
}: {
  editor: SelectorEditor;
  segment: ModelSegment;
  index: number;
  count: number;
  fuzzySupported: boolean;
  existsSupported: boolean;
}) {
  return (
    <div className="segment-details" aria-label={`Attributes of segment ${String(index + 1)}`} role="group">
      <div className="segment-details-header">
        <TechBadge tech={segment.tech} />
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
                <td className="attr-op">
                  <select
                    value={attribute.op}
                    onChange={(event) => {
                      const op = operatorChoices(attribute.op, fuzzySupported, existsSupported).find((o) => o.op === event.target.value)?.op;
                      if (op) {
                        editor.setOperator(index, attribute.key, op);
                      }
                    }}
                    aria-label={`Operator for ${attribute.key}`}
                  >
                    {operatorChoices(attribute.op, fuzzySupported, existsSupported).map((o) => (
                      <option key={o.op} value={o.op} title={o.title}>
                        {o.symbol}
                      </option>
                    ))}
                  </select>
                  {attribute.op === 'fuzzy' && (
                    // Keyed by segment: rows are keyed by attribute key only, so without this another segment's field would
                    // inherit a half-typed draft (review S11).
                    <ThresholdInput key={`${String(index)}|${attribute.key}`} editor={editor} index={index} attribute={attribute} />
                  )}
                </td>
                <td className="attr-value">
                  {attribute.op === 'exists' ? (
                    // A presence filter `[key]` has no value (SPEC-PHASE3 §4.4); choosing another operator brings the value back.
                    <span className="muted small exists-note" title="Matches when the element has the attribute, also with an empty value">
                      present (any value)
                    </span>
                  ) : (
                    <input
                      type="text"
                      value={attribute.value}
                      spellCheck={false}
                      onChange={(event) => {
                        editor.setValue(index, attribute.key, event.target.value);
                      }}
                      aria-label={`Value of ${attribute.key}`}
                    />
                  )}
                </td>
                <td>
                  <input
                    type="checkbox"
                    disabled={attribute.op === 'exists'}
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

/**
 * Threshold of a `~=` attribute (S11): number field in 0.05 steps, empty = default 0.8. The typed text is kept locally,
 * so half-typed values ("0", "0.") stay in the field; only valid values (`parseThreshold`) go to the model.
 */
function ThresholdInput({ editor, index, attribute }: { editor: SelectorEditor; index: number; attribute: ModelAttribute }) {
  const [draft, setDraft] = useState(attribute.threshold === undefined ? '' : String(attribute.threshold));
  const [shown, setShown] = useState(attribute.threshold);
  if (attribute.threshold !== shown) {
    // The model changed from outside (relink, another element): follow it unless the draft already says the same.
    setShown(attribute.threshold);
    if (parseThreshold(draft) !== attribute.threshold) {
      setDraft(attribute.threshold === undefined ? '' : String(attribute.threshold));
    }
  }
  return (
    <input
      type="number"
      className="threshold-input"
      min={0.05}
      max={1}
      step={0.05}
      value={draft}
      placeholder={String(DEFAULT_FUZZY_THRESHOLD)}
      title={`Minimum similarity 0–1 (empty = ${String(DEFAULT_FUZZY_THRESHOLD)})`}
      onChange={(event) => {
        const input = event.target;
        if (input.value === '' && input.validity.badInput) {
          return; // the browser holds a half-typed number ("0."); wait until it is a number again
        }
        setDraft(input.value);
        const value = parseThreshold(input.value);
        if (value !== 'invalid') {
          editor.setThreshold(index, attribute.key, value);
        }
      }}
      aria-label={`Threshold for ${attribute.key}`}
    />
  );
}
