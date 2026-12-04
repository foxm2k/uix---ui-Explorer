import type { ElementPropertiesResult } from '../generated/protocol.ts';
import { describeElementError, type ElementError, type UixRequest } from '../inspector/requests.ts';
import { isRpcError } from '../rpc/errors.ts';

export type PropertyState =
  | { status: 'idle' }
  | { status: 'loading'; elementId: string }
  | { status: 'loaded'; elementId: string; result: ElementPropertiesResult }
  | { status: 'error'; elementId: string; error: ElementError }
  /** The element disappeared in a live update (S24); `elementId` = the nearest ancestor that is selected now. */
  | { status: 'removed'; elementId: string | undefined; label: string };

type Listener = () => void;

/**
 * Loads `element.properties` for the selected element (F4). A new selection aborts the previous request, which sends
 * `$/cancelRequest` to the daemon, so fast browsing through the tree never shows the properties of an older element.
 */
export class PropertyLoader {
  private readonly request: UixRequest;
  private readonly listeners = new Set<Listener>();
  private state: PropertyState = { status: 'idle' };
  private abort: AbortController | undefined;

  constructor(request: UixRequest) {
    this.request = request;
  }

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getState = (): PropertyState => this.state;

  /** The element shown or being loaded (`undefined` when idle). */
  get elementId(): string | undefined {
    return this.state.status === 'idle' ? undefined : this.state.elementId;
  }

  /** Shows "removed" for an element that disappeared (live refresh); the next selection loads properties again. */
  markRemoved(label: string, selectedId: string | undefined): void {
    this.abort?.abort();
    this.abort = undefined;
    this.setState({ status: 'removed', elementId: selectedId, label });
  }

  /** Loads the properties of `elementId` (again, if it is already shown). */
  async load(elementId: string): Promise<void> {
    this.abort?.abort();
    const abort = new AbortController();
    this.abort = abort;
    this.setState({ status: 'loading', elementId });
    try {
      const result = await this.request('element.properties', { elementId }, { signal: abort.signal });
      if (this.abort === abort) {
        this.setState({ status: 'loaded', elementId, result });
      }
    } catch (error) {
      if (this.abort !== abort || isRpcError(error, 'RequestCancelled')) {
        return; // superseded by a newer selection
      }
      this.setState({ status: 'error', elementId, error: describeElementError(error) });
    } finally {
      if (this.abort === abort) {
        this.abort = undefined;
      }
    }
  }

  /** Nothing selected: aborts a running request and empties the panel. */
  clear(): void {
    this.abort?.abort();
    this.abort = undefined;
    this.setState({ status: 'idle' });
  }

  private setState(state: PropertyState): void {
    this.state = state;
    for (const listener of [...this.listeners]) {
      listener();
    }
  }
}
