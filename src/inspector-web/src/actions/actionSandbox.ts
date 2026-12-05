import type { ActionMode, ActionPolicyInfo, ActionResult, MouseButton, UixMethodMap } from '../generated/protocol.ts';
import type { UixRequest } from '../inspector/requests.ts';
import { ClientErrorCodes, isRpcError, RpcError } from '../rpc/errors.ts';
import { ACTION_VERB_TEXT, describeActionError, describeResult, type ActionErrorView, type ActionResultView } from './actionText.ts';

/** The six actions of SPEC-PHASE4 §5. */
export type ActionKind = 'click' | 'invoke' | 'focus' | 'type' | 'sendKeys' | 'select';

export const ACTION_KINDS: readonly ActionKind[] = ['click', 'invoke', 'focus', 'type', 'sendKeys', 'select'];

/** Verb for status lines ("Dry run of send keys …"). */
export const ACTION_VERBS: Record<ActionKind, string> = ACTION_VERB_TEXT;

/** Where the target comes from: the selector in the editor (with auto-waiting) or the element selected in the tree. */
export type TargetSource = 'selector' | 'selection';

/** `select` (SPEC-PHASE4 §5.6): the target itself is the item, or an item of the target container by text or position. */
export type SelectHow = 'item' | 'text' | 'nth';

export interface ActionForm {
  kind: ActionKind;
  target: TargetSource;
  mode: ActionMode;
  /** How long the daemon waits for the target (0–60000; 0 = one check). */
  timeoutMs: number;
  button: MouseButton;
  double: boolean;
  /** The text of `type`. Shown only in the (masked) input field; never in results, errors or status lines (invariant 19). */
  text: string;
  /** `type`: replace the content (default) or append. */
  replace: boolean;
  /** `type`: treat the target as sensitive (`sensitive: true`); the input stays masked. */
  sensitive: boolean;
  /** `type`: show the text in the input field (never while `sensitive`). */
  showText: boolean;
  keys: string;
  selectHow: SelectHow;
  itemText: string;
  itemNth: number;
  additive: boolean;
}

export const DEFAULT_ACTION_TIMEOUT_MS = 5000;
/** The client waits this much longer than the daemon may (like the Python client, SPEC-PHASE4 §10). */
export const CLIENT_GRACE_MS = 5000;

export const DEFAULT_FORM: ActionForm = {
  kind: 'click',
  target: 'selector',
  mode: 'auto',
  timeoutMs: DEFAULT_ACTION_TIMEOUT_MS,
  button: 'left',
  double: false,
  text: '',
  replace: true,
  sensitive: false,
  showText: false,
  keys: '',
  selectHow: 'text',
  itemText: '',
  itemNth: 1,
  additive: false,
};

/** The target of one run, fixed when it starts (a later selection or edit does not change it). */
export interface ActionTarget {
  elementId?: string;
  selector?: string;
  /** For the status line: `button · OK` or the selector text. */
  label: string;
}

interface RunInfo {
  /** Increases with every run (lets the view tell runs apart). */
  id: number;
  kind: ActionKind;
  dryRun: boolean;
  target: ActionTarget;
}

export type ActionRun =
  | { status: 'idle' }
  | ({ status: 'running' } & RunInfo)
  | ({ status: 'done'; result: ActionResult; /** Prepared when the run ended, redacted with that run's text. */ view: ActionResultView } & RunInfo)
  | ({ status: 'failed'; error: ActionErrorView } & RunInfo)
  | ({ status: 'cancelled' } & RunInfo);

export interface ActionSandboxState {
  form: ActionForm;
  run: ActionRun;
}

/** What the sandbox needs from the workspace. */
export interface ActionSandboxHost {
  request: UixRequest;
  /** `system.hello.actionPolicy`; absent or `enabled: false` = read-only daemon. */
  policy: () => ActionPolicyInfo | undefined;
  /** A pick is running (starting or picking): no execution then (invariant 20, SPEC-PHASE4 §5.9). */
  isPicking: () => boolean;
  /** A recording runs (S27): executed actions are excluded then (`PickerBusy`); dry runs stay possible. Absent = never. */
  isRecording?: () => boolean;
  /** The current target of a source, `undefined` if there is none (no selection, empty editor). */
  target: (source: TargetSource) => ActionTarget | undefined;
}

type Listener = () => void;

/**
 * "Test action" (S23, SPEC-PHASE4 §11): one action at a time against the selector in the editor or the selected element. Dry run
 * works on every daemon with the `actions` capability (also read-only ones: policy violations come back as `policy`, §3.7);
 * Execute only on a daemon whose policy is enabled and never while a pick runs. Cancel aborts the request (`$/cancelRequest`).
 * The text of `type` stays in the form; every displayed string of its run goes through `redact`.
 */
export class ActionSandbox {
  private readonly host: ActionSandboxHost;
  private readonly listeners = new Set<Listener>();
  private state: ActionSandboxState = { form: DEFAULT_FORM, run: { status: 'idle' } };
  private abort: AbortController | undefined;
  private runs = 0;

  constructor(host: ActionSandboxHost) {
    this.host = host;
  }

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getState = (): ActionSandboxState => this.state;

  get running(): boolean {
    return this.state.run.status === 'running';
  }

  /** Changes form fields. Invoke and focus have no hardware way (§5.5, §5.7): their mode falls back to auto. */
  update(patch: Partial<ActionForm>): void {
    const form = { ...this.state.form, ...patch };
    if ((form.kind === 'invoke' || form.kind === 'focus') && form.mode === 'hardware') {
      form.mode = 'auto';
    }
    if (form.sensitive) {
      form.showText = false;
    }
    this.setState({ ...this.state, form });
  }

  /** Modes the chosen action can take. */
  modes(): readonly ActionMode[] {
    const kind = this.state.form.kind;
    return kind === 'invoke' || kind === 'focus' ? ['auto', 'semantic'] : ['auto', 'semantic', 'hardware'];
  }

  /** Why the form cannot run (missing target or parameter), or `undefined`. */
  formProblem(): string | undefined {
    const form = this.state.form;
    if (!this.host.target(form.target)) {
      return form.target === 'selector' ? 'Type a selector in the editor first (or choose the selected element as target).' : 'Select an element in the tree first.';
    }
    if (!Number.isInteger(form.timeoutMs) || form.timeoutMs < 0 || form.timeoutMs > 60000) {
      return 'The timeout must be 0–60000 ms.';
    }
    switch (form.kind) {
      case 'type':
        if (form.text.length === 0) {
          return 'Enter the text to type.';
        }
        if (form.text.length > 65536) {
          return 'The text is too long (at most 65536 characters).';
        }
        break;
      case 'sendKeys':
        if (form.keys.trim() === '') {
          return 'Enter the keys, e.g. Ctrl+A or Tab*2 Enter.';
        }
        break;
      case 'select':
        if (form.selectHow === 'text' && form.itemText === '') {
          return 'Enter the item text (exact, case-sensitive).';
        }
        if (form.selectHow === 'nth' && (!Number.isInteger(form.itemNth) || form.itemNth < 1)) {
          return 'The item position starts at 1.';
        }
        break;
      default:
        break;
    }
    return undefined;
  }

  /** Why a dry run cannot start now, or `undefined`. */
  dryRunBlocked(): string | undefined {
    return this.running ? 'An action is running.' : this.formProblem();
  }

  /** Why Execute cannot start now, or `undefined` (read-only daemon first: that is the reason that does not go away by itself). */
  executeBlocked(): string | undefined {
    if (this.host.policy()?.enabled !== true) {
      return 'Execute is off: the daemon is read-only (Dry run works).';
    }
    if (this.host.isPicking()) {
      return 'Execute waits until the pick has ended.';
    }
    if (this.host.isRecording?.() === true) {
      return 'Execute is locked while a recording runs (Dry run works).';
    }
    return this.dryRunBlocked();
  }

  /** Runs the action as a dry run or for real; one at a time. */
  async run(dryRun: boolean): Promise<void> {
    if ((dryRun ? this.dryRunBlocked() : this.executeBlocked()) !== undefined) {
      return;
    }
    const form = this.state.form;
    const target = this.host.target(form.target);
    if (!target) {
      return;
    }
    const abort = new AbortController();
    this.abort = abort;
    const info: RunInfo = { id: ++this.runs, kind: form.kind, dryRun, target };
    const secret = form.kind === 'type' ? form.text : undefined;
    this.setRun({ status: 'running', ...info });
    const options = { signal: abort.signal, timeoutMs: form.timeoutMs + CLIENT_GRACE_MS + (secret?.length ?? 0) * 5 };
    try {
      const result = await this.send(form, target, dryRun, options);
      if (this.abort === abort) {
        this.setRun({ status: 'done', result, view: describeResult(ACTION_VERBS[info.kind], result, secret), ...info });
      }
    } catch (error) {
      if (this.abort !== abort) {
        return; // cancelled or superseded: the state already says so
      }
      this.setRun(isRpcError(error, 'RequestCancelled') ? { status: 'cancelled', ...info } : { status: 'failed', error: describeActionError(error, secret), ...info });
    } finally {
      if (this.abort === abort) {
        this.abort = undefined;
      }
    }
  }

  /** Cancel button: aborts the request (`$/cancelRequest`); waiting ends without an action, a dispatched action is not undone. */
  cancel(): void {
    const run = this.state.run;
    if (run.status !== 'running') {
      return;
    }
    this.abort?.abort();
    this.abort = undefined;
    this.setRun({ status: 'cancelled', id: run.id, kind: run.kind, dryRun: run.dryRun, target: run.target });
  }

  /**
   * A (re)connect: results of an earlier daemon refer to its elementIds and are dropped. A run that ended with the connection (or
   * is still in flight) stays as a failure, without element ids: whether it ran is unknown, which the user must see.
   */
  reset(): void {
    const run = this.state.run;
    this.abort?.abort();
    this.abort = undefined;
    if (run.status === 'running') {
      const lost = new RpcError(ClientErrorCodes.ConnectionClosed, 'The connection to the daemon was lost while the action ran.');
      this.setRun({ status: 'failed', error: describeActionError(lost), id: run.id, kind: run.kind, dryRun: run.dryRun, target: run.target });
    } else if (run.status === 'failed' && (run.error.name === 'ConnectionClosed' || run.error.name === 'ClientTimeout')) {
      this.setRun({ ...run, error: { ...run.error, matches: [] } });
    } else {
      this.setRun({ status: 'idle' });
    }
  }

  dispose(): void {
    this.abort?.abort();
    this.abort = undefined;
    this.listeners.clear();
  }

  private send(
    form: ActionForm,
    target: ActionTarget,
    dryRun: boolean,
    options: { signal: AbortSignal; timeoutMs: number },
  ): Promise<ActionResult> {
    const common = {
      ...(target.elementId === undefined ? {} : { elementId: target.elementId }),
      ...(target.selector === undefined ? {} : { selector: target.selector }),
      timeoutMs: form.timeoutMs,
      mode: form.mode,
      dryRun,
    };
    switch (form.kind) {
      case 'click': {
        const params: UixMethodMap['action.click']['params'] = { ...common, button: form.button, clickCount: form.double ? 2 : 1 };
        return this.host.request('action.click', params, options);
      }
      case 'invoke':
        return this.host.request('action.invoke', common, options);
      case 'focus':
        return this.host.request('action.focus', common, options);
      case 'type':
        return this.host.request('action.type', { ...common, text: form.text, replace: form.replace, sensitive: form.sensitive }, options);
      case 'sendKeys':
        return this.host.request('action.sendKeys', { ...common, keys: form.keys.trim() }, options);
      case 'select': {
        const params: UixMethodMap['action.select']['params'] = {
          ...common,
          ...(form.selectHow === 'text' ? { itemText: form.itemText } : {}),
          ...(form.selectHow === 'nth' ? { itemNth: form.itemNth } : {}),
          additive: form.additive,
        };
        return this.host.request('action.select', params, options);
      }
    }
  }

  private setRun(run: ActionRun): void {
    this.setState({ ...this.state, run });
  }

  private setState(state: ActionSandboxState): void {
    this.state = state;
    for (const listener of [...this.listeners]) {
      listener();
    }
  }
}
