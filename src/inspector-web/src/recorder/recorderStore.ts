import type { CodeLanguage, RecordedStep, RecorderStateNotification } from '../generated/protocol.ts';
import type { Subscribe } from '../picker/pickController.ts';
import type { UixRequest } from '../inspector/requests.ts';
import { isRpcError } from '../rpc/errors.ts';

/** Where the recording stands (client view; `starting`/`stopping` while the request runs). */
export type RecorderStatus = 'idle' | 'starting' | 'recording' | 'paused' | 'stopping' | 'stopped';

/** Result of "Validate" or "Highlight" for one step. */
export type StepCheck = { status: 'running' } | { status: 'done'; count: number; text: string } | { status: 'error'; text: string };

/** A step as the user sees and edits it. Fields the user edited are kept when the daemon later updates the step. */
export interface RecorderStepView {
  step: RecordedStep;
  edited: { selector: boolean; text: boolean; keys: boolean };
  check?: StepCheck;
}

export type ExportState =
  | { status: 'empty' }
  | { status: 'loading'; language: CodeLanguage }
  | { status: 'done'; language: CodeLanguage; code: string; warnings: readonly string[] }
  | { status: 'error'; language: CodeLanguage; message: string };

export interface RecorderNotice {
  level: 'info' | 'error';
  text: string;
}

export interface RecorderViewState {
  status: RecorderStatus;
  steps: readonly RecorderStepView[];
  language: CodeLanguage;
  export: ExportState;
  notice?: RecorderNotice;
}

/** What the recorder needs from the workspace. */
export interface RecorderHost {
  request: UixRequest;
  onNotification: Subscribe;
  /** The daemon reports the `recorder` capability. */
  supported: () => boolean;
  /** A pick is running: no recording then (the daemon would answer `PickerBusy`). */
  isPicking: () => boolean;
  /** A test action is running (an executed one excludes a recording). */
  isActing: () => boolean;
  /** "Open in editor": the selector goes into the selector editor (and is validated there). */
  openInEditor: (selector: string) => void;
}

export const LANGUAGES: readonly { value: CodeLanguage; label: string }[] = [
  { value: 'python', label: 'Python' },
  { value: 'csharp', label: 'C#' },
  { value: 'cli', label: 'PowerShell' },
];

const STEP_TIMEOUT_MS = 5000;
const EXPORT_TIMEOUT_MS = 10000;
/** Typing in a step's selector/text/keys field exports once the user pauses, not per keystroke. */
export const EDIT_EXPORT_DELAY_MS = 150;

type Listener = () => void;

/**
 * The Inspector's recorder view (S27, SPEC-PHASE5 §6.7): Start/Pause/Resume/Stop over `recorder.*`, the live step list from
 * `recorder.step`/`recorder.stepUpdated`, editing (selector, text, keys, delete, move), per-step Validate/Highlight and the live
 * code export (`code.export`, stateless, always with the edited steps). Typed text exists only in the steps themselves; notices and
 * check results never repeat it (invariant 19). A dropped connection ends the recording on the daemon (hooks out), the steps stay.
 */
export class RecorderStore {
  private readonly host: RecorderHost;
  private readonly listeners = new Set<Listener>();
  private readonly deleted = new Set<number>();
  private state: RecorderViewState = { status: 'idle', steps: [], language: 'python', export: { status: 'empty' } };
  private unsubscribe: (() => void)[] = [];
  private exportQueued = false;
  private exportTimer: ReturnType<typeof setTimeout> | undefined;
  private exportGeneration = 0;

  constructor(host: RecorderHost) {
    this.host = host;
    this.unsubscribe = [
      host.onNotification('recorder.step', (params) => {
        this.onStep(params.step);
      }),
      host.onNotification('recorder.stepUpdated', (params) => {
        this.onStepUpdated(params.step);
      }),
      host.onNotification('recorder.state', (params) => {
        this.onState(params);
      }),
    ];
  }

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getState = (): RecorderViewState => this.state;

  /** A recording runs on the daemon (also while paused or being started/stopped): pick and Execute are locked. */
  get isActive(): boolean {
    const status = this.state.status;
    return status === 'starting' || status === 'recording' || status === 'paused' || status === 'stopping';
  }

  /** Why Start is not possible now, or `undefined`. */
  startBlocked(): string | undefined {
    if (!this.host.supported()) {
      return 'The daemon has no recorder.';
    }
    if (this.isActive) {
      return 'A recording is running.';
    }
    if (this.host.isPicking()) {
      return 'Recording waits until the pick has ended.';
    }
    if (this.host.isActing()) {
      return 'Recording waits until the test action has ended.';
    }
    return undefined;
  }

  /** Starts a new recording; earlier steps are replaced. */
  async start(): Promise<void> {
    if (this.startBlocked() !== undefined) {
      return;
    }
    this.deleted.clear();
    this.setState({ ...this.state, status: 'starting', steps: [], export: { status: 'empty' }, notice: undefined });
    try {
      await this.host.request('recorder.start', {});
      if (this.state.status === 'starting') {
        this.setState({ ...this.state, status: 'recording', notice: { level: 'info', text: 'Recording: clicks and typing in other applications become steps.' } });
      }
    } catch (error) {
      const text = isRpcError(error, 'PickerBusy')
        ? `Recording is not possible right now: ${message(error)}`
        : `Recording could not start: ${message(error)}`;
      this.setState({ ...this.state, status: 'idle', notice: { level: 'error', text } });
    }
  }

  async pause(): Promise<void> {
    if (this.state.status !== 'recording') {
      return;
    }
    await this.call('recorder.pause', 'paused', 'Pause');
  }

  async resume(): Promise<void> {
    if (this.state.status !== 'paused') {
      return;
    }
    await this.call('recorder.resume', 'recording', 'Resume');
  }

  /** Ends the recording; the daemon's final steps (with selectors) are merged into the edited list. */
  async stop(): Promise<void> {
    const status = this.state.status;
    if (status !== 'recording' && status !== 'paused') {
      return;
    }
    this.setState({ ...this.state, status: 'stopping' });
    try {
      const result = await this.host.request('recorder.stop', {}, { timeoutMs: 15000 });
      for (const step of result.steps) {
        this.merge(step, true);
      }
      this.setState({ ...this.state, status: 'stopped', notice: { level: 'info', text: `Recording stopped: ${countSteps(this.state.steps.length)}.` } });
    } catch (error) {
      this.setState({ ...this.state, status: 'stopped', notice: { level: 'error', text: `Stop failed: ${message(error)}` } });
    }
    this.queueExport();
  }

  /** The connection dropped: the daemon ended the recording (hooks out); the steps stay for editing and export later. */
  onDisconnected(): void {
    if (this.isActive) {
      this.setState({ ...this.state, status: 'stopped', notice: { level: 'error', text: 'The connection to the daemon was lost; the recording ended.' } });
    }
    this.setState({ ...this.state, steps: this.state.steps.map((s) => ({ ...s, check: undefined })) });
  }

  onConnected(): void {
    this.queueExport();
  }

  setLanguage(language: CodeLanguage): void {
    if (language !== this.state.language) {
      this.setState({ ...this.state, language });
      this.queueExport();
    }
  }

  deleteStep(id: number): void {
    this.deleted.add(id);
    this.setSteps(this.state.steps.filter((s) => s.step.id !== id));
  }

  /** Moves a step up (-1) or down (+1). */
  moveStep(id: number, delta: -1 | 1): void {
    const steps = [...this.state.steps];
    const index = steps.findIndex((s) => s.step.id === id);
    const target = index + delta;
    if (index < 0 || target < 0 || target >= steps.length) {
      return;
    }
    const [moved] = steps.splice(index, 1);
    if (moved) {
      steps.splice(target, 0, moved);
    }
    this.setSteps(steps);
  }

  setSelector(id: number, selector: string): void {
    this.edit(id, (view) => ({ ...view, step: { ...view.step, selector }, edited: { ...view.edited, selector: true }, check: undefined }), true);
  }

  setText(id: number, text: string): void {
    this.edit(id, (view) => (view.step.redacted === true ? view : { ...view, step: { ...view.step, text }, edited: { ...view.edited, text: true } }), true);
  }

  setKeys(id: number, keys: string): void {
    this.edit(id, (view) => ({ ...view, step: { ...view.step, keys }, edited: { ...view.edited, keys: true } }), true);
  }

  openInEditor(id: number): void {
    const selector = this.view(id)?.step.selector;
    if (selector !== undefined && selector.trim() !== '') {
      this.host.openInEditor(selector);
    }
  }

  /** Counts the matches of the step's selector (`selector.validate`); `highlight` also marks them on screen. */
  async check(id: number, highlight = false): Promise<void> {
    const selector = this.view(id)?.step.selector?.trim();
    if (selector === undefined || selector === '') {
      this.setCheck(id, { status: 'error', text: 'The step has no selector.' });
      return;
    }
    this.setCheck(id, { status: 'running' });
    try {
      const result = await this.host.request('selector.validate', { text: selector, timeoutMs: STEP_TIMEOUT_MS, maxResults: 1, ...(highlight ? { highlight: true } : {}) });
      const problem = result.diagnostics.find((d) => d.severity === 'error');
      if (problem) {
        this.setCheck(id, { status: 'error', text: problem.message });
        return;
      }
      const text = result.count === 1 ? 'exactly one match' : result.count === 0 ? 'no match' : `${String(result.count)} matches (actions need exactly one)`;
      this.setCheck(id, { status: 'done', count: result.count, text: highlight && result.count > 0 ? `${text}, highlighted` : text });
    } catch (error) {
      this.setCheck(id, { status: 'error', text: message(error) });
    }
  }

  dispose(): void {
    for (const off of this.unsubscribe) {
      off();
    }
    this.unsubscribe = [];
    this.listeners.clear();
    this.cancelDelayedExport();
  }

  // ---------------------------------------------------------------- notifications

  private onStep(step: RecordedStep): void {
    if (!this.isActive || this.deleted.has(step.id)) {
      return;
    }
    this.merge(step, true);
  }

  private onStepUpdated(step: RecordedStep): void {
    if (this.deleted.has(step.id)) {
      return;
    }
    this.merge(step, false);
  }

  private onState(params: RecorderStateNotification): void {
    if (params.state === 'stopped') {
      if (this.state.status === 'recording' || this.state.status === 'paused') {
        // Ended by the daemon (e.g. shutdown), not by our Stop.
        this.setState({ ...this.state, status: 'stopped', notice: { level: 'info', text: `The recording ended${params.reason ? ` (${params.reason})` : ''}.` } });
      }
      return;
    }
    if (this.state.status === 'recording' || this.state.status === 'paused') {
      this.setState({ ...this.state, status: params.state });
    }
  }

  /** Adds a step (`append`) or updates it; fields the user edited stay as they are. */
  private merge(step: RecordedStep, append: boolean): void {
    const index = this.state.steps.findIndex((s) => s.step.id === step.id);
    if (index < 0) {
      if (append && !this.deleted.has(step.id)) {
        this.setSteps([...this.state.steps, { step, edited: { selector: false, text: false, keys: false } }]);
      }
      return;
    }
    const current = this.state.steps[index];
    if (!current) {
      return;
    }
    // Fields the user edited keep the user's value (also when the user cleared them).
    const merged: RecordedStep = {
      ...withoutEditable(step),
      ...pick(current.edited.selector ? current.step.selector : step.selector, 'selector'),
      ...pick(current.edited.text ? current.step.text : step.text, 'text'),
      ...pick(current.edited.keys ? current.step.keys : step.keys, 'keys'),
    };
    const steps = [...this.state.steps];
    steps[index] = { ...current, step: merged };
    this.setSteps(steps);
  }

  // ---------------------------------------------------------------- export

  /**
   * Exports the current steps: structural changes (new steps, stop, delete, move, language) in the next microtask (coalesced per
   * tick); typing in a step's field (`delayed`) once the user pauses for {@link EDIT_EXPORT_DELAY_MS}, not per keystroke.
   */
  private queueExport(delayed = false): void {
    if (delayed) {
      this.cancelDelayedExport();
      this.exportTimer = setTimeout(() => {
        this.exportTimer = undefined;
        this.queueExport();
      }, EDIT_EXPORT_DELAY_MS);
      return;
    }
    this.cancelDelayedExport(); // an immediate export includes the pending edit
    if (this.exportQueued) {
      return;
    }
    this.exportQueued = true;
    queueMicrotask(() => {
      this.exportQueued = false;
      void this.runExport();
    });
  }

  private cancelDelayedExport(): void {
    if (this.exportTimer !== undefined) {
      clearTimeout(this.exportTimer);
      this.exportTimer = undefined;
    }
  }

  private async runExport(): Promise<void> {
    const generation = ++this.exportGeneration;
    const language = this.state.language;
    const steps = this.state.steps.map((s) => s.step);
    if (steps.length === 0) {
      this.setState({ ...this.state, export: { status: 'empty' } });
      return;
    }
    if (!this.host.supported()) {
      return;
    }
    if (this.state.export.status !== 'done' || this.state.export.language !== language) {
      this.setState({ ...this.state, export: { status: 'loading', language } });
    }
    try {
      const result = await this.host.request('code.export', { steps, language }, { timeoutMs: EXPORT_TIMEOUT_MS });
      if (generation === this.exportGeneration) {
        this.setState({ ...this.state, export: { status: 'done', language, code: result.code, warnings: result.warnings } });
      }
    } catch (error) {
      if (generation === this.exportGeneration) {
        this.setState({ ...this.state, export: { status: 'error', language, message: message(error) } });
      }
    }
  }

  // ---------------------------------------------------------------- helpers

  private async call(method: 'recorder.pause' | 'recorder.resume', next: 'paused' | 'recording', label: string): Promise<void> {
    try {
      await this.host.request(method, {});
      if (this.state.status === 'recording' || this.state.status === 'paused') {
        this.setState({ ...this.state, status: next, notice: undefined });
      }
    } catch (error) {
      this.setState({ ...this.state, notice: { level: 'error', text: `${label} failed: ${message(error)}` } });
    }
  }

  private view(id: number): RecorderStepView | undefined {
    return this.state.steps.find((s) => s.step.id === id);
  }

  private edit(id: number, change: (view: RecorderStepView) => RecorderStepView, typing = false): void {
    const steps = this.state.steps.map((s) => (s.step.id === id ? change(s) : s));
    this.setSteps(steps, typing);
  }

  private setCheck(id: number, check: StepCheck): void {
    this.setState({ ...this.state, steps: this.state.steps.map((s) => (s.step.id === id ? { ...s, check } : s)) });
  }

  private setSteps(steps: RecorderStepView[], typing = false): void {
    this.setState({ ...this.state, steps });
    this.queueExport(typing);
  }

  private setState(state: RecorderViewState): void {
    this.state = state;
    for (const listener of [...this.listeners]) {
      listener();
    }
  }
}

/** The step without the fields the user can edit (they are set again by `merge`). */
function withoutEditable(step: RecordedStep): RecordedStep {
  const copy: RecordedStep = { ...step };
  delete copy.selector;
  delete copy.text;
  delete copy.keys;
  return copy;
}

function pick<K extends 'selector' | 'text' | 'keys'>(value: string | undefined, key: K): Partial<Record<K, string>> {
  return value === undefined ? {} : ({ [key]: value } as Partial<Record<K, string>>);
}

function message(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}

function countSteps(count: number): string {
  return count === 1 ? '1 step' : `${String(count)} steps`;
}

/** Short description of a step for the list: what happened, never the typed text. */
export function describeStep(step: RecordedStep): string {
  const target = step.target ? `${step.target.role}${step.target.name ? ` · ${step.target.name}` : ''}` : 'unknown element';
  switch (step.kind) {
    case 'click':
      return `click ${target}${step.modifiers?.length ? ` with ${step.modifiers.join('+')}` : ''}`;
    case 'doubleClick':
      return `double-click ${target}`;
    case 'rightClick':
      return `right-click ${target}`;
    case 'type':
      return step.redacted === true ? `type into ${target} (redacted: ${step.redactedReason ?? 'sensitive'})` : `type into ${target}`;
    case 'sendKeys':
      return `keys ${step.keys ?? ''} to ${target}`;
  }
}
