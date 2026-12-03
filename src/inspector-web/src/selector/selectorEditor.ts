import type {
  Diagnostic,
  FilterOp,
  ModelAnchor,
  ModelAttribute,
  ModelSegment,
  SelectorGenerateResult,
  SelectorModel,
  SelectorValidateResult,
  SpatialRelation,
} from '../generated/protocol.ts';
import { describeElementError, type UixRequest } from '../inspector/requests.ts';
import { isRpcError, selectorSyntaxData } from '../rpc/errors.ts';

/** Pause after the last keystroke before `selector.parse` (AK4: diagnostics ≤ 300 ms after the input). */
export const PARSE_DEBOUNCE_MS = 150;
/** Pause after the last panel change before the automatic validation (F8/AK7). */
export const AUTO_VALIDATE_DEBOUNCE_MS = 300;
/**
 * `maxResults` of the editor's validations: matches get an elementId in the daemon's registry (4096 entries, LRU), so a
 * broad selector must not push out the ids of the tree. 50 is also the highlight limit (F2).
 */
export const EDITOR_MAX_RESULTS = 50;
export const VALIDATE_TIMEOUT_MS = 5_000;

/** The element the selector model describes (from a pick or "Generate selector"). */
export interface EditorTarget {
  elementId: string;
  label: string;
}

export type ParseState =
  | { status: 'idle' }
  | { status: 'pending' }
  | { status: 'done'; text: string; ok: boolean; diagnostics: readonly Diagnostic[] }
  | { status: 'failed'; text: string; message: string };

export interface ValidateRun {
  text: string;
  highlight: boolean;
  /** Started by a panel change or a load, not by the user. */
  auto: boolean;
}

export interface ValidateDone {
  status: 'done';
  run: ValidateRun;
  result: SelectorValidateResult;
}

export type ValidateState =
  | { status: 'idle' }
  | { status: 'running'; run: ValidateRun; previous: ValidateDone | undefined }
  | ValidateDone
  | { status: 'failed'; run: ValidateRun; message: string; hint: string | undefined; diagnostics: readonly Diagnostic[] };

/**
 * Panel ↔ text: `synced` (the text is the build of the model), `building` (a panel change waits for `selector.build`),
 * `outOfSync` (the user edited the text; the panel shows an older state), `relinking` (`selector.model` with the text).
 */
export type SyncStatus = 'synced' | 'building' | 'outOfSync' | 'relinking';

/**
 * Outcome of "Pick anchor" (S12b) for a segment: `selector.anchor` is running, the anchor was added (with the daemon's
 * notes, e.g. that its selector needed `:nth`), or it could not be added (the model stays as it was).
 */
export type AnchorPickState =
  | { status: 'resolving'; segment: number; anchorLabel: string }
  | { status: 'added'; segment: number; anchorLabel: string; unique: boolean; diagnostics: readonly Diagnostic[] }
  | { status: 'failed'; segment: number; anchorLabel: string; message: string };

export interface ModelState {
  target: EditorTarget;
  model: SelectorModel;
  /** Segment whose attributes the panel lists. */
  selected: number;
  sync: SyncStatus;
  /** From the generator (pick or Generate); dropped once the panel changes the selection. */
  unique: boolean | undefined;
  alternatives: readonly string[];
  /** Diagnostics of the last build or relink. */
  diagnostics: readonly Diagnostic[];
  /** Why the panel is out of sync, or what went wrong (shown in the panel). */
  problem: string | undefined;
  /** The last "Pick anchor" of this model (S12b); absent before the first one. */
  anchorPick?: AnchorPickState | undefined;
}

export interface SelectorEditorState {
  text: string;
  /** Increments with every text change. */
  revision: number;
  parse: ParseState;
  validate: ValidateState;
  model: ModelState | undefined;
  /** A `selector.generate` is running for this element. */
  generating: EditorTarget | undefined;
  generateError: string | undefined;
}

type Listener = () => void;

const initialState: SelectorEditorState = {
  text: '',
  revision: 0,
  parse: { status: 'idle' },
  validate: { status: 'idle' },
  model: undefined,
  generating: undefined,
  generateError: undefined,
};

function notEditableMessage(sync: SyncStatus): string {
  return sync === 'relinking'
    ? 'The panel is being relinked to the text; pick the anchor again when it is done.'
    : 'The panel is out of sync with the text; relink first, then pick the anchor again.';
}

function hasErrors(diagnostics: readonly Diagnostic[]): boolean {
  return diagnostics.some((d) => d.severity === 'error');
}

/**
 * The shown validation no longer describes the text (edited since, or a panel change is being built). While a new run
 * is in progress, the previous result is shown and judged the same way (no false green during a slow run).
 */
export function isValidateStale(state: SelectorEditorState): boolean {
  const v = state.validate;
  const run = v.status === 'failed' ? v.run : shownValidation(state)?.run;
  return run !== undefined && (run.text !== state.text || state.model?.sync === 'building');
}

/** The validation result to show: the finished one, or the previous one while a new run is in progress. */
export function shownValidation(state: SelectorEditorState): ValidateDone | undefined {
  const v = state.validate;
  return v.status === 'done' ? v : v.status === 'running' ? v.previous : undefined;
}

/**
 * Diagnostics for the editor's markers, or `undefined` while a fresh answer for the current text is pending (the editor
 * then keeps its markers, mapped through the edits). Parse diagnostics plus those of a validation of the same text.
 */
export function editorDiagnostics(state: SelectorEditorState): readonly Diagnostic[] | undefined {
  if (state.text.trim() === '') {
    return [];
  }
  const parse = state.parse;
  if (parse.status !== 'done' || parse.text !== state.text) {
    return undefined;
  }
  const v = state.validate;
  const extra = v.status === 'done' && v.run.text === state.text ? v.result.diagnostics : v.status === 'failed' && v.run.text === state.text ? v.diagnostics : [];
  const seen = new Set<string>();
  const result: Diagnostic[] = [];
  for (const d of [...parse.diagnostics, ...extra]) {
    const key = `${d.code}|${String(d.start)}|${String(d.end)}`;
    if (!seen.has(key)) {
      seen.add(key);
      result.push(d);
    }
  }
  return result;
}

/**
 * State and flows of the selector editor (F6) and the attribute panel (F8), React-free:
 * - typing → debounced `selector.parse` (the previous one is aborted, → `$/cancelRequest`); never an automatic validate
 * - `validate()` (button, Ctrl+Enter) → `selector.validate` with a small `maxResults`, aborting a previous run; an
 *   edit marks the result stale at once
 * - panel changes → `selector.build` (sequenced: only the newest answer counts, and only while no edit came in between),
 *   then a debounced automatic validation
 * - an edit decouples the panel (`outOfSync`); `relink()` maps the text back via `selector.model` (best effort)
 * Selector text is only ever produced by the daemon (`selector.generate`/`selector.build`); this class never formats.
 */
export class SelectorEditor {
  private readonly request: UixRequest;
  private readonly listeners = new Set<Listener>();
  private state: SelectorEditorState = initialState;
  private parseTimer: ReturnType<typeof setTimeout> | undefined;
  private parseAbort: AbortController | undefined;
  private autoValidateTimer: ReturnType<typeof setTimeout> | undefined;
  private validateAbort: AbortController | undefined;
  private buildAbort: AbortController | undefined;
  private relinkAbort: AbortController | undefined;
  private generateAbort: AbortController | undefined;
  private anchorAbort: AbortController | undefined;
  private pendingBuild: Promise<void> | undefined;
  /** Values an `exists` operator replaced (`elementId|segment|key`), restored when the operator changes back. */
  private readonly stashedValues = new Map<string, string>();

  constructor(request: UixRequest) {
    this.request = request;
  }

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getState = (): SelectorEditorState => this.state;

  // ---------- text ----------

  /** The user edited the text: diagnostics follow (debounced), the panel is decoupled, a validation becomes stale. */
  setText(text: string): void {
    if (text === this.state.text) {
      return;
    }
    this.cancelAutoValidate();
    let model = this.state.model;
    if (model && model.sync !== 'outOfSync') {
      this.buildAbort?.abort();
      this.relinkAbort?.abort();
      this.anchorAbort?.abort();
      this.buildAbort = this.relinkAbort = this.anchorAbort = undefined;
      // Build/relink diagnostics refer to the old text; the editor's own diagnostics follow the new one. A running
      // "Pick anchor" is dropped: the panel no longer describes the text.
      model = { ...model, sync: 'outOfSync', diagnostics: [], problem: undefined, anchorPick: undefined };
    }
    this.state = { ...this.state, text, revision: this.state.revision + 1, model };
    this.scheduleParse();
    this.emit();
  }

  // ---------- load / generate ----------

  /** Shows a generated selector (from `picker.picked` or `selector.generate`): text and panel in sync. */
  load(target: EditorTarget, generated: Pick<SelectorGenerateResult, 'text' | 'unique' | 'alternatives' | 'model'>): void {
    this.abortAll();
    this.stashedValues.clear();
    const last = generated.model.segments.length - 1;
    this.state = {
      text: generated.text,
      revision: this.state.revision + 1,
      parse: { status: 'idle' },
      validate: { status: 'idle' },
      model: {
        target,
        model: generated.model,
        selected: Math.max(0, last),
        sync: 'synced',
        unique: generated.unique,
        alternatives: generated.alternatives,
        diagnostics: [],
        problem: undefined,
      },
      generating: undefined,
      generateError: undefined,
    };
    this.scheduleParse();
    this.scheduleAutoValidate();
    this.emit();
  }

  /**
   * "Generate selector" for an element selected in the tree. `replace` empties editor and panel first (a pick without a
   * selector: nothing of the previous element may stay on screen as if it described the new one).
   */
  async generate(target: EditorTarget, options: { replace?: boolean } = {}): Promise<void> {
    if (options.replace === true) {
      this.abortAll();
      this.state = { ...initialState, revision: this.state.revision + 1 };
    }
    this.generateAbort?.abort();
    const abort = new AbortController();
    this.generateAbort = abort;
    this.set({ generating: target, generateError: undefined });
    try {
      const result = await this.request('selector.generate', { elementId: target.elementId }, { signal: abort.signal });
      if (this.generateAbort === abort) {
        this.load(target, result);
      }
    } catch (error) {
      if (this.generateAbort !== abort || isRpcError(error, 'RequestCancelled')) {
        return;
      }
      const described = describeElementError(error);
      this.set({ generating: undefined, generateError: described.hint ?? described.message });
    } finally {
      if (this.generateAbort === abort) {
        this.generateAbort = undefined;
      }
    }
  }

  // ---------- validate ----------

  /** Validate (button or Ctrl+Enter): evaluates the current text; `highlight` marks all matches on screen (F6). */
  async validate(options: { highlight?: boolean } = {}): Promise<void> {
    this.cancelAutoValidate();
    if (this.pendingBuild) {
      await this.pendingBuild; // validate the text of the panel change just made, not the one before it
      this.cancelAutoValidate();
    }
    await this.runValidate({ text: this.state.text, highlight: options.highlight ?? true, auto: false });
  }

  /** Stops a running validation (`$/cancelRequest`); the previous result stays. */
  cancelValidate(): void {
    const v = this.state.validate;
    if (v.status !== 'running') {
      return;
    }
    this.validateAbort?.abort();
    this.validateAbort = undefined;
    this.set({ validate: v.previous ?? { status: 'idle' } });
  }

  // ---------- attribute panel ----------

  /** The panel accepts changes only while it describes the text. */
  get panelEditable(): boolean {
    const sync = this.state.model?.sync;
    return sync === 'synced' || sync === 'building';
  }

  selectSegment(index: number): void {
    const model = this.state.model;
    if (model && index >= 0 && index < model.model.segments.length && index !== model.selected) {
      this.set({ model: { ...model, selected: index } });
    }
  }

  setSegmentIncluded(index: number, included: boolean): void {
    this.editSegment(index, (s) => ({ ...s, included }));
  }

  /** `nth` ≥ 1, or `undefined` to remove `:nth`. */
  setNth(index: number, nth: number | undefined): void {
    if (nth !== undefined && (!Number.isInteger(nth) || nth < 1)) {
      return;
    }
    this.editSegment(index, (s) => {
      const next = { ...s };
      delete next.nth;
      return nth === undefined ? next : { ...next, nth };
    });
  }

  setAttributeIncluded(index: number, key: string, included: boolean): void {
    this.editAttribute(index, key, (a) => ({ ...a, included }), included);
  }

  /**
   * Changing the operator, value, case flag or threshold uses the attribute (and its segment). Leaving `~=` drops the
   * threshold (it only belongs to `fuzzy`); switching to `~=` starts with the default (no threshold, 0.8).
   * `exists` (presence filter `[key]`, SPEC-PHASE3 §5.3) has `value: ""` and no case flag; the value it replaced is kept
   * aside and comes back when another operator is chosen again.
   */
  setOperator(index: number, key: string, op: FilterOp): void {
    const segment = this.state.model?.model.segments[index];
    const current = segment?.attributes.find((a) => a.key === key);
    if (!segment || !current || current.op === op) {
      return;
    }
    const stashKey = `${segment.elementId}|${String(index)}|${key}`;
    if (op === 'exists' && current.value !== '') {
      this.stashedValues.set(stashKey, current.value);
    }
    const restored = current.op === 'exists' && current.value === '' ? this.stashedValues.get(stashKey) : undefined;
    this.editAttribute(index, key, (a) => {
      const next: ModelAttribute = { ...a, op, included: true };
      if (op !== 'fuzzy') {
        delete next.threshold;
      }
      if (op === 'exists') {
        next.value = '';
        next.caseInsensitive = false;
      } else if (restored !== undefined) {
        next.value = restored;
      }
      return next;
    }, true);
  }

  /** Threshold of a `~=` attribute, `0 < t ≤ 1` with at most 3 decimals; `undefined` = default 0.8. Other values are ignored. */
  setThreshold(index: number, key: string, threshold: number | undefined): void {
    if (threshold !== undefined && !(Number.isFinite(threshold) && threshold > 0 && threshold <= 1 && Math.round(threshold * 1000) / 1000 === threshold)) {
      return;
    }
    const attribute = this.state.model?.model.segments[index]?.attributes.find((a) => a.key === key);
    if (attribute?.op !== 'fuzzy' || attribute.threshold === threshold) {
      return;
    }
    this.editAttribute(index, key, (a) => {
      const next: ModelAttribute = { ...a, included: true };
      delete next.threshold;
      return threshold === undefined ? next : { ...next, threshold };
    }, true);
  }

  /** A value for an `exists` attribute turns it into `=` (a presence filter has no value). */
  setValue(index: number, key: string, value: string): void {
    this.editAttribute(index, key, (a) => ({ ...a, value, op: a.op === 'exists' ? 'eq' : a.op, included: true }), true);
  }

  /** Ignored for `exists` (` i` is not allowed after a presence filter). */
  setCaseInsensitive(index: number, key: string, caseInsensitive: boolean): void {
    if (this.state.model?.model.segments[index]?.attributes.find((a) => a.key === key)?.op === 'exists') {
      return;
    }
    this.editAttribute(index, key, (a) => ({ ...a, caseInsensitive, included: true }), true);
  }

  // ---------- spatial anchors (S12b) ----------

  /** Anchor checkbox; using an anchor uses its segment. */
  setAnchorIncluded(index: number, anchor: number, included: boolean): void {
    this.editAnchor(index, anchor, (a) => ({ ...a, included }), included);
  }

  setAnchorRelation(index: number, anchor: number, relation: SpatialRelation): void {
    this.editAnchor(index, anchor, (a) => ({ ...a, relation, included: true }), true);
  }

  /** The relative anchor selector as typed; `selector.build` checks it and reports errors at their position in the text. */
  setAnchorSelector(index: number, anchor: number, selector: string): void {
    this.editAnchor(index, anchor, (a) => ({ ...a, selector, included: true }), true);
  }

  /** `maxDistance` in physical pixels (an integer ≥ 1), or `undefined` for none (`near`: 100 px). Other values are ignored. */
  setAnchorMaxDistance(index: number, anchor: number, maxDistance: number | undefined): void {
    if (maxDistance !== undefined && !(Number.isInteger(maxDistance) && maxDistance >= 1)) {
      return;
    }
    if (this.state.model?.model.segments[index]?.anchors?.[anchor]?.maxDistance === maxDistance) {
      return;
    }
    this.editAnchor(index, anchor, (a) => {
      const next: ModelAnchor = { ...a, included: true };
      delete next.maxDistance;
      return maxDistance === undefined ? next : { ...next, maxDistance };
    }, true);
  }

  /** Removes an anchor; without anchors the segment has no `anchors` field (the v1 form). */
  removeAnchor(index: number, anchor: number): void {
    const anchors = this.state.model?.model.segments[index]?.anchors;
    if (!anchors || anchor < 0 || anchor >= anchors.length) {
      return;
    }
    this.editSegment(index, (s) => {
      const rest = (s.anchors ?? []).filter((_, i) => i !== anchor);
      const next = { ...s };
      delete next.anchors;
      return rest.length > 0 ? { ...next, anchors: rest } : next;
    });
  }

  /**
   * "Pick anchor" is possible for this segment: the panel describes the text and the segment exists. Not for the first
   * segment (the top-level window): its context is the desktop, and every element inside it is contained in it.
   */
  canPickAnchor(index: number): boolean {
    return index > 0 && this.panelEditable && this.state.model?.model.segments[index] !== undefined;
  }

  /**
   * After "Pick anchor" (S12b): `selector.anchor` for the segment's element and the picked anchor, in the context of the
   * previous used segment (SPEC-PHASE2 §8), then the anchor goes into the segment and the text is rebuilt. The answer
   * counts only while the panel still describes the same element and segment; on failure the model stays as it was.
   */
  async addAnchor(index: number, segmentElementId: string, anchorElementId: string, anchorLabel: string): Promise<void> {
    const model = this.state.model;
    const segment = model?.model.segments[index];
    if (!model || segment?.elementId !== segmentElementId) {
      return; // another model was loaded meanwhile: the anchor belongs to nothing shown
    }
    this.anchorAbort?.abort();
    this.anchorAbort = undefined;
    if (!this.panelEditable) {
      this.set({ model: { ...model, anchorPick: { status: 'failed', segment: index, anchorLabel, message: notEditableMessage(model.sync) } } });
      return;
    }
    const context = model.model.segments.slice(0, index).findLast((s) => s.included)?.elementId;
    const abort = new AbortController();
    this.anchorAbort = abort;
    this.set({ model: { ...model, anchorPick: { status: 'resolving', segment: index, anchorLabel } } });
    try {
      const result = await this.request(
        'selector.anchor',
        { elementId: segmentElementId, anchorElementId, ...(context === undefined ? {} : { contextElementId: context }) },
        { signal: abort.signal },
      );
      const current = this.state.model;
      const target = current?.model.segments[index];
      if (this.anchorAbort !== abort || !current || !target || current.target.elementId !== model.target.elementId || target.elementId !== segmentElementId) {
        return;
      }
      if (current.sync !== 'synced' && current.sync !== 'building') {
        // E.g. a panel build failed meanwhile (review S12b): never leave the pick "resolving".
        this.set({ model: { ...current, anchorPick: { status: 'failed', segment: index, anchorLabel, message: notEditableMessage(current.sync) } } });
        return;
      }
      const added: AnchorPickState = { status: 'added', segment: index, anchorLabel, unique: result.unique, diagnostics: result.diagnostics };
      const anchors = target.anchors ?? [];
      const same = anchors.findIndex((a) => a.relation === result.anchor.relation && a.selector === result.anchor.selector && a.maxDistance === result.anchor.maxDistance);
      if (same >= 0 && anchors[same]?.included === true) {
        this.set({ model: { ...current, anchorPick: { status: 'failed', segment: index, anchorLabel, message: 'This anchor is already part of the segment.' } } });
        return;
      }
      // The same anchor, but unused: use it again instead of adding a duplicate.
      this.editSegment(
        index,
        (s) => ({
          ...s,
          included: true,
          anchors: same >= 0 ? (s.anchors ?? []).map((a, i) => (i === same ? { ...a, included: true } : a)) : [...(s.anchors ?? []), result.anchor],
        }),
        added,
      );
    } catch (error) {
      if (this.anchorAbort !== abort || isRpcError(error, 'RequestCancelled')) {
        return;
      }
      const current = this.state.model;
      if (current) {
        const described = describeElementError(error);
        this.set({ model: { ...current, anchorPick: { status: 'failed', segment: index, anchorLabel, message: described.hint ?? described.message } } });
      }
    } finally {
      if (this.anchorAbort === abort) {
        this.anchorAbort = undefined;
      }
    }
  }

  /** Hides the outcome of the last "Pick anchor". */
  dismissAnchorPick(): void {
    const model = this.state.model;
    if (model?.anchorPick && model.anchorPick.status !== 'resolving') {
      this.set({ model: { ...model, anchorPick: undefined } });
    }
  }

  /** "Neu verknüpfen": maps the edited text onto the target's ancestor chain (`selector.model`, best effort, SPEC §5.6). */
  async relink(): Promise<void> {
    const model = this.state.model;
    const text = this.state.text;
    if (!model || text.trim() === '') {
      return;
    }
    const revision = this.state.revision;
    this.buildAbort?.abort();
    this.relinkAbort?.abort();
    this.anchorAbort?.abort();
    this.anchorAbort = undefined;
    const abort = new AbortController();
    this.relinkAbort = abort;
    this.set({ model: { ...model, sync: 'relinking', problem: undefined, anchorPick: undefined } });
    try {
      const result = await this.request('selector.model', { elementId: model.target.elementId, text }, { signal: abort.signal });
      const current = this.state.model;
      if (this.relinkAbort !== abort || this.state.revision !== revision || !current) {
        return;
      }
      if (hasErrors(result.diagnostics)) {
        // The daemon maps only an evaluable selector; the panel keeps its state until the text is fixed.
        this.set({
          model: { ...current, sync: 'outOfSync', diagnostics: result.diagnostics, problem: 'The text has errors. Fix them, then relink.' },
        });
        return;
      }
      const last = result.model.segments.length - 1;
      this.set({
        model: {
          ...current,
          model: result.model,
          selected: Math.max(0, last),
          sync: 'synced',
          unique: undefined,
          alternatives: [],
          diagnostics: result.diagnostics,
          problem: undefined,
        },
      });
    } catch (error) {
      if (this.relinkAbort !== abort || isRpcError(error, 'RequestCancelled')) {
        return;
      }
      const current = this.state.model;
      if (current) {
        const described = describeElementError(error);
        this.set({ model: { ...current, sync: 'outOfSync', problem: `Relinking failed: ${described.hint ?? described.message}` } });
      }
    } finally {
      if (this.relinkAbort === abort) {
        this.relinkAbort = undefined;
      }
    }
  }

  /** Discards free edits: the text becomes the build of the panel again. */
  async resetToPanel(): Promise<void> {
    await this.rebuild();
  }

  // ---------- connection ----------

  /** Connection lost: elementIds of that daemon are meaningless. The text stays (it is still a valid selector). */
  clearElements(): void {
    this.abortAll();
    this.state = { ...this.state, parse: { status: 'idle' }, validate: { status: 'idle' }, model: undefined, generating: undefined, generateError: undefined };
    this.emit();
  }

  /** (Re)connected: check the kept text again. */
  onConnected(): void {
    this.scheduleParse();
    this.emit();
  }

  dispose(): void {
    this.abortAll();
  }

  // ---------- internals ----------

  /** A panel change: the model changes at once, the text follows via `selector.build`. Ends the outcome of an older anchor pick. */
  private editSegment(index: number, change: (segment: ModelSegment) => ModelSegment, anchorPick?: AnchorPickState): void {
    const model = this.state.model;
    const segment = model?.model.segments[index];
    if (!model || !segment || !this.panelEditable) {
      return;
    }
    if (model.anchorPick?.status === 'resolving') {
      this.anchorAbort?.abort(); // the panel changed under the pending anchor: it would land on a different model
      this.anchorAbort = undefined;
    }
    const segments = model.model.segments.map((s, i) => (i === index ? change(s) : s));
    this.state = {
      ...this.state,
      model: { ...model, model: { segments }, selected: index, sync: 'building', unique: undefined, alternatives: [], problem: undefined, anchorPick },
    };
    this.emit();
    void this.rebuild();
  }

  private editAnchor(index: number, anchor: number, change: (anchor: ModelAnchor) => ModelAnchor, includeSegment: boolean): void {
    const anchors = this.state.model?.model.segments[index]?.anchors;
    if (!anchors || anchor < 0 || anchor >= anchors.length) {
      return;
    }
    this.editSegment(index, (s) => ({
      ...s,
      included: includeSegment ? true : s.included,
      anchors: (s.anchors ?? []).map((a, i) => (i === anchor ? change(a) : a)),
    }));
  }

  private editAttribute(index: number, key: string, change: (attribute: ModelAttribute) => ModelAttribute, includeSegment: boolean): void {
    const attributes = this.state.model?.model.segments[index]?.attributes;
    if (!attributes?.some((a) => a.key === key)) {
      return;
    }
    this.editSegment(index, (s) => ({
      ...s,
      included: includeSegment ? true : s.included,
      attributes: s.attributes.map((a) => (a.key === key ? change(a) : a)),
    }));
  }

  /** `selector.build` for the current model; only the newest build counts, and only if no edit came in between. */
  private rebuild(): Promise<void> {
    const build = this.runBuild();
    this.pendingBuild = build;
    void build.finally(() => {
      if (this.pendingBuild === build) {
        this.pendingBuild = undefined;
      }
    });
    return build;
  }

  private async runBuild(): Promise<void> {
    const model = this.state.model;
    if (!model) {
      return;
    }
    this.cancelAutoValidate();
    this.buildAbort?.abort();
    this.relinkAbort?.abort();
    this.relinkAbort = undefined;
    const abort = new AbortController();
    this.buildAbort = abort;
    if (model.sync !== 'building') {
      this.set({ model: { ...model, sync: 'building', problem: undefined } });
    }
    try {
      const result = await this.request('selector.build', { model: model.model }, { signal: abort.signal });
      const current = this.state.model;
      if (this.buildAbort !== abort || current?.sync !== 'building') {
        return;
      }
      clearTimeout(this.parseTimer);
      this.parseAbort?.abort();
      const empty = result.text.trim() === '';
      this.state = {
        ...this.state,
        text: result.text,
        revision: this.state.revision + 1,
        // The build analyses its text: its diagnostics are the parse result (positions in that text).
        parse: empty ? { status: 'idle' } : { status: 'done', text: result.text, ok: !hasErrors(result.diagnostics), diagnostics: result.diagnostics },
        model: { ...current, sync: 'synced', diagnostics: result.diagnostics },
      };
      this.emit();
      if (!empty && !hasErrors(result.diagnostics)) {
        this.scheduleAutoValidate();
      }
    } catch (error) {
      if (this.buildAbort !== abort || isRpcError(error, 'RequestCancelled')) {
        return;
      }
      const current = this.state.model;
      if (current) {
        const described = describeElementError(error);
        // A pending "Pick anchor" would land on a panel that no longer describes the text: drop it (review S12b).
        this.anchorAbort?.abort();
        this.anchorAbort = undefined;
        const anchorPick = current.anchorPick?.status === 'resolving' ? undefined : current.anchorPick;
        this.set({ model: { ...current, sync: 'outOfSync', problem: `The selector could not be built: ${described.message}`, anchorPick } });
      }
    } finally {
      if (this.buildAbort === abort) {
        this.buildAbort = undefined;
      }
    }
  }

  private scheduleParse(): void {
    clearTimeout(this.parseTimer);
    this.parseAbort?.abort();
    this.parseAbort = undefined;
    const text = this.state.text;
    if (text.trim() === '') {
      this.state = { ...this.state, parse: { status: 'idle' } };
      return;
    }
    if (this.state.parse.status !== 'pending') {
      this.state = { ...this.state, parse: { status: 'pending' } };
    }
    this.parseTimer = setTimeout(() => {
      this.parseTimer = undefined;
      void this.runParse(text);
    }, PARSE_DEBOUNCE_MS);
  }

  private async runParse(text: string): Promise<void> {
    const abort = new AbortController();
    this.parseAbort = abort;
    try {
      const result = await this.request('selector.parse', { text }, { signal: abort.signal });
      if (this.parseAbort === abort && this.state.text === text) {
        this.set({ parse: { status: 'done', text, ok: result.ok, diagnostics: result.diagnostics } });
      }
    } catch (error) {
      if (this.parseAbort !== abort || isRpcError(error, 'RequestCancelled') || this.state.text !== text) {
        return;
      }
      this.set({ parse: { status: 'failed', text, message: error instanceof Error ? error.message : String(error) } });
    } finally {
      if (this.parseAbort === abort) {
        this.parseAbort = undefined;
      }
    }
  }

  private scheduleAutoValidate(): void {
    this.cancelAutoValidate();
    this.autoValidateTimer = setTimeout(() => {
      this.autoValidateTimer = undefined;
      void this.runValidate({ text: this.state.text, highlight: false, auto: true });
    }, AUTO_VALIDATE_DEBOUNCE_MS);
  }

  private cancelAutoValidate(): void {
    clearTimeout(this.autoValidateTimer);
    this.autoValidateTimer = undefined;
  }

  private async runValidate(run: ValidateRun): Promise<void> {
    this.validateAbort?.abort();
    this.validateAbort = undefined;
    if (run.text.trim() === '') {
      this.set({ validate: { status: 'idle' } });
      return;
    }
    const abort = new AbortController();
    this.validateAbort = abort;
    this.set({ validate: { status: 'running', run, previous: shownValidation(this.state) } });
    try {
      const result = await this.request(
        'selector.validate',
        { text: run.text, maxResults: EDITOR_MAX_RESULTS, timeoutMs: VALIDATE_TIMEOUT_MS, highlight: run.highlight },
        { signal: abort.signal },
      );
      if (this.validateAbort === abort) {
        this.set({ validate: { status: 'done', run, result } });
      }
    } catch (error) {
      if (this.validateAbort !== abort || isRpcError(error, 'RequestCancelled')) {
        return;
      }
      const syntax = selectorSyntaxData(error);
      const message = error instanceof Error ? error.message : String(error);
      const diagnostics: Diagnostic[] = syntax ? [{ severity: 'error', code: 'SyntaxError', message, start: syntax.start, end: syntax.end }] : [];
      const described = describeElementError(error);
      this.set({ validate: { status: 'failed', run, message, hint: syntax ? undefined : described.hint, diagnostics } });
    } finally {
      if (this.validateAbort === abort) {
        this.validateAbort = undefined;
      }
    }
  }

  private abortAll(): void {
    clearTimeout(this.parseTimer);
    this.parseTimer = undefined;
    this.cancelAutoValidate();
    for (const abort of [this.parseAbort, this.validateAbort, this.buildAbort, this.relinkAbort, this.generateAbort, this.anchorAbort]) {
      abort?.abort();
    }
    this.parseAbort = this.validateAbort = this.buildAbort = this.relinkAbort = this.generateAbort = this.anchorAbort = undefined;
  }

  private set(patch: Partial<SelectorEditorState>): void {
    this.state = { ...this.state, ...patch };
    this.emit();
  }

  private emit(): void {
    for (const listener of [...this.listeners]) {
      listener();
    }
  }
}
