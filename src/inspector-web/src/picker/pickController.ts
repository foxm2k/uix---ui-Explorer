import type {
  NodeSummary,
  PickerCancelReason,
  PickerPickedNotification,
  UixNotificationMap,
} from '../generated/protocol.ts';
import { describeElementError, type UixRequest } from '../inspector/requests.ts';
import { isRpcError } from '../rpc/errors.ts';

export type PickState =
  | { status: 'idle'; message: string | undefined }
  | { status: 'starting' }
  | { status: 'picking'; hover: NodeSummary | undefined; cancelling: boolean };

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

/**
 * Live pick (F1) as seen by the GUI: `picker.start`, hover status from `picker.hover`, end by `picker.picked` or
 * `picker.cancelled`. While the picker runs, the daemon's hooks swallow the next click and Esc system-wide, so the
 * Cancel button is reachable by keyboard; a click into the Inspector itself counts as cancel (the daemon reports it as
 * a pick of an element of the Inspector's own processes, which is ignored).
 */
export class PickController {
  private readonly options: PickControllerOptions;
  private readonly listeners = new Set<Listener>();
  private readonly unsubscribe: (() => void)[];
  private state: PickState = { status: 'idle', message: undefined };

  constructor(options: PickControllerOptions) {
    this.options = options;
    this.unsubscribe = [
      options.onNotification('picker.hover', (n) => {
        if (this.state.status === 'picking') {
          this.setState({ ...this.state, hover: n.node });
        }
      }),
      options.onNotification('picker.picked', (n) => {
        this.onPicked(n);
      }),
      options.onNotification('picker.cancelled', (n) => {
        if (this.state.status !== 'idle') {
          this.finish(cancelMessages[n.reason]);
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

  async start(): Promise<void> {
    if (this.state.status !== 'idle') {
      return;
    }
    this.setState({ status: 'starting' });
    try {
      await this.options.request('picker.start', {});
      // A notification may already have ended the pick while the response was on its way.
      if (this.getState().status === 'starting') {
        this.setState({ status: 'picking', hover: undefined, cancelling: false });
      }
    } catch (error) {
      const message = isRpcError(error, 'PickerBusy')
        ? 'Another client is picking right now. Try again when it is done.'
        : `Pick could not start: ${describeElementError(error).message}`;
      this.setState({ status: 'idle', message });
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
        this.finish(cancelMessages.request);
      }
    }, CANCEL_CONFIRM_TIMEOUT_MS);
  }

  /** The connection dropped: the daemon ends the picker of a vanished client by itself (invariant 4a). */
  reset(message?: string): void {
    if (this.state.status !== 'idle') {
      this.setState({ status: 'idle', message: message ?? 'Pick ended: the connection to the daemon was lost.' });
    }
  }

  dispose(): void {
    for (const off of this.unsubscribe) {
      off();
    }
    this.listeners.clear();
  }

  private onPicked(pick: PickerPickedNotification): void {
    if (this.state.status === 'idle') {
      return; // not ours (another session's pick never reaches us, but stay defensive)
    }
    if (this.options.hostProcessIds().includes(pick.node.pid)) {
      this.finish('Pick cancelled (clicked into the Inspector).');
      return;
    }
    this.finish(undefined);
    this.options.onPicked(pick);
  }

  private finish(message: string | undefined): void {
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
