import type {
  NodeSummary,
  PickerCancelReason,
  PickerPickedNotification,
  UixNotificationMap,
} from '../generated/protocol.ts';
import { describeElementError, type UixRequest } from '../inspector/requests.ts';
import { isRpcError } from '../rpc/errors.ts';

/**
 * "Pick anchor" (S12b): the pick chooses a spatial anchor for a segment of the selector model instead of a new target;
 * the picked element goes to `onAnchorPicked`, editor and tree stay as they are.
 */
export interface AnchorPickPurpose {
  /** Index of the segment in the selector model. */
  segment: number;
  /** The segment's element (`selector.anchor` target); the anchor is dropped if the model changed meanwhile. */
  segmentElementId: string;
  /** For the status line: "Picking anchor for …". */
  targetLabel: string;
}

export type PickState =
  | { status: 'idle'; message: string | undefined }
  | { status: 'starting'; anchorFor?: AnchorPickPurpose; tech?: string }
  | {
      status: 'picking';
      hover: NodeSummary | undefined;
      cancelling: boolean;
      /** F2 pause (S8): `Date.now()` value when picking resumes; clicks reach the application until then. */
      pausedUntil?: number;
      /** Set while picking an anchor (S12b). */
      anchorFor?: AnchorPickPurpose;
      /** Preferred driver (`picker.start { tech }`); absent = Auto. */
      tech?: string;
    };

export type Subscribe = <K extends keyof UixNotificationMap>(
  method: K,
  handler: (params: UixNotificationMap[K]) => void,
) => () => void;

export interface PickControllerOptions {
  request: UixRequest;
  onNotification: Subscribe;
  /** Processes of the Inspector itself (shell + WebView2); a "pick" there means the user clicked into the Inspector. */
  hostProcessIds: () => readonly number[];
  /** A real pick: reveal it in the tree, load properties, show the selector. */
  onPicked: (pick: PickerPickedNotification) => void;
  /** A real pick of an anchor (`start(anchorFor)`, S12b): add it to the segment; the target stays. */
  onAnchorPicked?: (pick: PickerPickedNotification, purpose: AnchorPickPurpose) => void;
  /** The pick ended (picked, cancelled or failed): e.g. bring the Inspector window back to the front. */
  onFinished?: () => void;
}

type Listener = () => void;

/** How long `cancel` waits for `picker.cancelled` before it ends the pick by itself. */
export const CANCEL_CONFIRM_TIMEOUT_MS = 2000;

const cancelMessages: Record<PickerCancelReason, string> = {
  user: 'Pick cancelled (Esc).',
  request: 'Pick cancelled.',
  shutdown: 'Pick ended: the daemon is shutting down.',
};

/** While picking an anchor, an end without a pick says that nothing changed (S12b). */
const UNCHANGED = ' The selector is unchanged.';

const anchorCancelMessages: Record<PickerCancelReason, string> = {
  user: `Anchor pick cancelled (Esc).${UNCHANGED}`,
  request: `Anchor pick cancelled.${UNCHANGED}`,
  shutdown: `Anchor pick ended: the daemon is shutting down.${UNCHANGED}`,
};

/**
 * Live pick (F1) as seen by the GUI: `picker.start`, hover status from `picker.hover`, end by `picker.picked` or
 * `picker.cancelled`; `picker.paused` (F2) marks a pause until the countdown ends or the next hover arrives. While the picker runs, the daemon's hooks swallow the next click and Esc system-wide, so the
 * Cancel button is reachable by keyboard; a click into the Inspector itself counts as cancel (the daemon reports it as
 * a pick of an element of the Inspector's own processes, which is ignored).
 */
export class PickController {
  private readonly options: PickControllerOptions;
  private readonly listeners = new Set<Listener>();
  private readonly unsubscribe: (() => void)[];
  private state: PickState = { status: 'idle', message: undefined };
  private pauseTimer: ReturnType<typeof setTimeout> | undefined;

  constructor(options: PickControllerOptions) {
    this.options = options;
    this.unsubscribe = [
      options.onNotification('picker.hover', (n) => {
        if (this.state.status === 'picking') {
          this.clearPauseTimer();
          this.setState({ ...this.state, hover: n.node, pausedUntil: undefined });
        }
      }),
      options.onNotification('picker.paused', (n) => {
        this.onPaused(n.durationMs);
      }),
      options.onNotification('picker.picked', (n) => {
        this.onPicked(n);
      }),
      options.onNotification('picker.cancelled', (n) => {
        if (this.state.status !== 'idle') {
          this.finish((this.anchorFor ? anchorCancelMessages : cancelMessages)[n.reason]);
        }
      }),
    ];
  }

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getState = (): PickState => this.state;

  get isActive(): boolean {
    return this.state.status !== 'idle';
  }

  /** The anchor pick in progress (S12b), if any. */
  get anchorFor(): AnchorPickPurpose | undefined {
    return this.state.status === 'idle' ? undefined : this.state.anchorFor;
  }

  /**
   * Starts a pick; with `anchorFor` the picked element becomes an anchor of that segment (S12b) instead of the new target.
   * `tech` is the preferred driver while hovering (`picker.start { tech }`, SPEC-PHASE3 §3.5): where it has nothing, the
   * daemon shows the UIA element; absent = the daemon's default choice.
   */
  async start(anchorFor?: AnchorPickPurpose, tech?: string): Promise<void> {
    if (this.state.status !== 'idle') {
      return;
    }
    const purpose = { ...(anchorFor === undefined ? {} : { anchorFor }), ...(tech === undefined ? {} : { tech }) };
    this.setState({ status: 'starting', ...purpose });
    try {
      await this.options.request('picker.start', tech === undefined ? {} : { tech });
      // A notification may already have ended the pick while the response was on its way.
      if (this.getState().status === 'starting') {
        this.setState({ status: 'picking', hover: undefined, cancelling: false, ...purpose });
      }
    } catch (error) {
      const message = isRpcError(error, 'PickerBusy')
        ? 'Another client is picking right now. Try again when it is done.'
        : `Pick could not start: ${describeElementError(error).message}`;
      this.setState({ status: 'idle', message: anchorFor ? `${message}${UNCHANGED}` : message });
    }
  }

  /** Cancel button / Esc in the page. The daemon answers with `picker.cancelled`, which ends the state. */
  async cancel(): Promise<void> {
    if (this.state.status !== 'picking' || this.state.cancelling) {
      return;
    }
    this.setState({ ...this.state, cancelling: true });
    try {
      await this.options.request('picker.cancel', {});
    } catch (error) {
      this.finish(`Cancel failed: ${describeElementError(error).message}`);
      return;
    }
    // The daemon confirms with picker.cancelled; if that never comes (picker already gone), do not stay stuck.
    setTimeout(() => {
      const state = this.getState();
      if (state.status === 'picking' && state.cancelling) {
        this.finish((state.anchorFor ? anchorCancelMessages : cancelMessages).request);
      }
    }, CANCEL_CONFIRM_TIMEOUT_MS);
  }

  /** The connection dropped: the daemon ends the picker of a vanished client by itself (invariant 4a). */
  reset(message?: string): void {
    this.clearPauseTimer();
    if (this.state.status !== 'idle') {
      this.setState({ status: 'idle', message: message ?? 'Pick ended: the connection to the daemon was lost.' });
    }
  }

  dispose(): void {
    this.clearPauseTimer();
    for (const off of this.unsubscribe) {
      off();
    }
    this.listeners.clear();
  }

  private onPicked(pick: PickerPickedNotification): void {
    if (this.state.status === 'idle') {
      return; // not ours (another session's pick never reaches us, but stay defensive)
    }
    const anchorFor = this.state.anchorFor;
    if (this.options.hostProcessIds().includes(pick.node.pid)) {
      this.finish(anchorFor ? `Anchor pick cancelled (clicked into the Inspector).${UNCHANGED}` : 'Pick cancelled (clicked into the Inspector).');
      return;
    }
    this.finish(undefined);
    if (anchorFor) {
      this.options.onAnchorPicked?.(pick, anchorFor);
    } else {
      this.options.onPicked(pick);
    }
  }

  private onPaused(durationMs: number): void {
    if (this.state.status !== 'picking') {
      return;
    }
    this.clearPauseTimer();
    const pausedUntil = Date.now() + durationMs;
    this.setState({ ...this.state, pausedUntil });
    // The daemon resumes on its own; end the countdown here even if no hover follows (mouse on the same element).
    this.pauseTimer = setTimeout(() => {
      this.pauseTimer = undefined;
      const state = this.getState();
      if (state.status === 'picking' && state.pausedUntil === pausedUntil) {
        this.setState({ ...state, pausedUntil: undefined });
      }
    }, durationMs);
  }

  private clearPauseTimer(): void {
    if (this.pauseTimer !== undefined) {
      clearTimeout(this.pauseTimer);
      this.pauseTimer = undefined;
    }
  }

  private finish(message: string | undefined): void {
    this.clearPauseTimer();
    this.setState({ status: 'idle', message });
    this.options.onFinished?.();
  }

  private setState(state: PickState): void {
    this.state = state;
    for (const listener of [...this.listeners]) {
      listener();
    }
  }
}
