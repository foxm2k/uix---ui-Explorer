import { Crosshair, LoaderCircle, Trash2, X } from 'lucide-react';
import { useState } from 'react';
import type { ModelAnchor, ModelSegment } from '../generated/protocol.ts';
import type { Workspace } from '../inspector/workspace.ts';
import { DEFAULT_NEAR_DISTANCE, parseMaxDistance, relationChoices, segmentLabel } from '../selector/display.ts';
import type { ModelState } from '../selector/selectorEditor.ts';
import { useStoreState } from './useStore.ts';

/**
 * Spatial anchors of the selected segment (S12b, SPEC-PHASE2 §8): checkbox, relation, anchor selector, max distance and
 * remove per anchor, plus "Pick anchor". Every change goes through `selector.build` (via `SelectorEditor`); the picked
 * anchor comes from `selector.anchor`. Shown when the daemon reports `spatial` or the segment already has anchors.
 */
export function AnchorSection({
  workspace,
  model,
  segment,
  index,
  spatialSupported,
}: {
  workspace: Workspace;
  model: ModelState;
  segment: ModelSegment;
  index: number;
  spatialSupported: boolean;
}) {
  const pick = useStoreState(workspace.pick);
  const anchors = segment.anchors ?? [];
  const n = String(index + 1);
  const pickingHere = pick.status !== 'idle' && pick.anchorFor?.segment === index && pick.anchorFor.segmentElementId === segment.elementId;
  const outcome = model.anchorPick?.segment === index ? model.anchorPick : undefined;
  const label = segmentLabel(segment);
  const editable = model.sync === 'synced' || model.sync === 'building';
  const pickTitle = !spatialSupported
    ? 'The daemon does not support spatial anchors'
    : index === 0
      ? 'The top-level window has no anchors (every element inside it is contained in it)'
      : `Pick an element on screen (e.g. the label next to it) to locate ${label} relative to it`;

  return (
    <div className="anchors" role="group" aria-label={`Anchors of segment ${n}`}>
      <div className="anchors-header">
        <h3>Anchors</h3>
        <span className="muted small">position relative to another element</span>
        <span className="spacer" />
        {pickingHere ? (
          <button
            type="button"
            className="icon-button"
            onClick={() => void workspace.pick.cancel()}
            disabled={pick.status === 'starting' || pick.cancelling}
            title="Stop picking the anchor (Esc); nothing changes"
          >
            <X size={14} /> Cancel anchor pick
          </button>
        ) : (
          <button
            type="button"
            className="icon-button"
            onClick={() => void workspace.startAnchorPick(index)}
            disabled={!spatialSupported || !workspace.editor.canPickAnchor(index) || pick.status !== 'idle' || outcome?.status === 'resolving'}
            title={pickTitle}
          >
            <Crosshair size={14} /> Pick anchor
          </button>
        )}
      </div>
      {pickingHere && (
        <p className="anchor-banner" role="status">
          <Crosshair size={14} aria-hidden="true" />
          <span>
            Picking an anchor for <strong>{label}</strong>: click the element it should be located relative to (e.g. its
            label). The selector keeps targeting {label}. Esc cancels.
          </span>
        </p>
      )}
      {outcome && <AnchorOutcome workspace={workspace} outcome={outcome} />}
      {anchors.length === 0 ? (
        <p className="muted small">
          No anchors. Use “Pick anchor” to locate this element relative to another one, e.g. the label next to an unnamed field.
        </p>
      ) : (
        <fieldset className="attribute-body" disabled={!editable}>
          <legend className="visually-hidden">Anchors</legend>
          <table className="attribute-table anchor-table">
            <thead>
              <tr>
                <th scope="col">Use</th>
                <th scope="col">Relation</th>
                <th scope="col">Anchor selector</th>
                <th scope="col" title="Maximum distance in physical pixels (empty: none; :near uses 100 px)">
                  Max px
                </th>
                <th scope="col">
                  <span className="visually-hidden">Remove</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {anchors.map((anchor, a) => (
                <AnchorRow key={`${String(index)}|${String(a)}`} workspace={workspace} anchor={anchor} index={index} position={a} />
              ))}
            </tbody>
          </table>
        </fieldset>
      )}
    </div>
  );
}

function AnchorOutcome({ workspace, outcome }: { workspace: Workspace; outcome: NonNullable<ModelState['anchorPick']> }) {
  const dismiss = (
    <button
      type="button"
      className="icon-button ghost"
      onClick={() => {
        workspace.editor.dismissAnchorPick();
      }}
      title="Dismiss"
      aria-label="Dismiss the anchor message"
    >
      <X size={12} />
    </button>
  );
  switch (outcome.status) {
    case 'resolving':
      return (
        <p className="muted small anchor-outcome" role="status">
          <LoaderCircle size={12} className="spin" aria-hidden="true" /> {`Adding the anchor ${outcome.anchorLabel}…`}
        </p>
      );
    case 'failed':
      return (
        <div className="anchor-outcome error-text small" role="alert">
          <span>{`The anchor ${outcome.anchorLabel} could not be added: ${outcome.message}`}</span>
          {dismiss}
        </div>
      );
    case 'added':
      return (
        <div className="anchor-outcome small" role="status">
          <div className="anchor-outcome-line">
            <span className="ok-text">{`Anchor ${outcome.anchorLabel} added.`}</span>
            {!outcome.unique && <span className="badge badge-warn">anchor not unique</span>}
            {dismiss}
          </div>
          {outcome.diagnostics.length > 0 && (
            <ul className="diagnostics" aria-label="Anchor notes">
              {outcome.diagnostics.map((d) => (
                <li key={`${d.code}|${d.message}`} className={`diagnostic ${d.severity}`}>
                  <span className="diagnostic-code">{d.code}</span>
                  <span>{d.message}</span>
                </li>
              ))}
            </ul>
          )}
        </div>
      );
  }
}

function AnchorRow({ workspace, anchor, index, position }: { workspace: Workspace; anchor: ModelAnchor; index: number; position: number }) {
  const editor = workspace.editor;
  const n = String(position + 1);
  return (
    <tr className={anchor.included ? 'used' : undefined}>
      <td>
        <input
          type="checkbox"
          checked={anchor.included}
          onChange={(event) => {
            editor.setAnchorIncluded(index, position, event.target.checked);
          }}
          aria-label={`Use anchor ${n}`}
        />
      </td>
      <td className="attr-op">
        <select
          value={anchor.relation}
          onChange={(event) => {
            const relation = relationChoices(anchor.relation).find((r) => r.relation === event.target.value)?.relation;
            if (relation) {
              editor.setAnchorRelation(index, position, relation);
            }
          }}
          aria-label={`Relation of anchor ${n}`}
        >
          {relationChoices(anchor.relation).map((r) => (
            <option key={r.relation} value={r.relation} title={r.title}>
              {r.symbol}
            </option>
          ))}
        </select>
      </td>
      <td className="attr-value">
        <input
          type="text"
          value={anchor.selector}
          spellCheck={false}
          onChange={(event) => {
            editor.setAnchorSelector(index, position, event.target.value);
          }}
          aria-label={`Selector of anchor ${n}`}
          title="Relative selector, evaluated inside the previous used segment (no prefix = '>>', '>' = children)"
        />
      </td>
      <td>
        <MaxDistanceInput workspace={workspace} anchor={anchor} index={index} position={position} />
      </td>
      <td>
        <button
          type="button"
          className="icon-button ghost"
          onClick={() => {
            editor.removeAnchor(index, position);
          }}
          title="Remove this anchor"
          aria-label={`Remove anchor ${n}`}
        >
          <Trash2 size={14} />
        </button>
      </td>
    </tr>
  );
}

/**
 * `maxDistance` of an anchor: whole pixels ≥ 1, empty = none (`:near`: 100 px). The typed text is kept locally, only
 * valid values go to the model (like the threshold field of S11).
 */
function MaxDistanceInput({ workspace, anchor, index, position }: { workspace: Workspace; anchor: ModelAnchor; index: number; position: number }) {
  const [draft, setDraft] = useState(anchor.maxDistance === undefined ? '' : String(anchor.maxDistance));
  const [shown, setShown] = useState(anchor.maxDistance);
  if (anchor.maxDistance !== shown) {
    // The model changed from outside (relink, pick): follow it unless the draft already says the same.
    setShown(anchor.maxDistance);
    if (parseMaxDistance(draft) !== anchor.maxDistance) {
      setDraft(anchor.maxDistance === undefined ? '' : String(anchor.maxDistance));
    }
  }
  return (
    <input
      type="number"
      className="distance-input"
      min={1}
      step={1}
      value={draft}
      placeholder={anchor.relation === 'near' ? String(DEFAULT_NEAR_DISTANCE) : 'any'}
      onChange={(event) => {
        const input = event.target;
        if (input.value === '' && input.validity.badInput) {
          return; // half-typed number; wait until it is a number again
        }
        setDraft(input.value);
        const value = parseMaxDistance(input.value);
        if (value !== 'invalid') {
          workspace.editor.setAnchorMaxDistance(index, position, value);
        }
      }}
      aria-label={`Max distance of anchor ${String(position + 1)}`}
    />
  );
}
