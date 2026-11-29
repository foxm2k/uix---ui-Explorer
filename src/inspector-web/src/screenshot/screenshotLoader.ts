import type { ElementScreenshotResult } from '../generated/protocol.ts';
import { describeElementError, type ElementError, type UixRequest } from '../inspector/requests.ts';
import { isRpcError } from '../rpc/errors.ts';

/** Longest edge of the preview image (S10): small enough to be cheap on every selection, sharp in the details pane. */
export const PREVIEW_MAX_DIMENSION = 480;

export interface ScreenshotPreview {
  /** `data:` URL of the PNG; the build CSP allows `img-src 'self' data:` (nothing else had to be opened). */
  src: string;
  width: number;
  height: number;
  /** Another window covers part of the element, so the image shows that window. */
  occluded: boolean;
  /** The captured area in physical pixels, `x,y wxh`. */
  area: string;
}

export type ScreenshotState =
  | { status: 'idle' }
  | { status: 'loading'; elementId: string }
  | { status: 'loaded'; elementId: string; preview: ScreenshotPreview }
  | { status: 'error'; elementId: string; error: ElementError };

type Listener = () => void;

export function toPreview(result: ElementScreenshotResult): ScreenshotPreview {
  const r = result.rect;
  return {
    src: `data:${result.mimeType};base64,${result.data}`,
    width: result.width,
    height: result.height,
    occluded: result.occluded ?? false,
    area: `${r.x},${r.y} ${r.width}x${r.height}`,
  };
}

/**
 * Loads `element.screenshot` (S10) for the selected element as a compact preview. Like the property panel, a new
 * selection aborts the running capture (`$/cancelRequest`), so only the image of the current selection is shown.
 */
export class ScreenshotLoader {
  private readonly request: UixRequest;
  private readonly listeners = new Set<Listener>();
  private state: ScreenshotState = { status: 'idle' };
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

  getState = (): ScreenshotState => this.state;

  /** The element shown or being captured (`undefined` when idle). */
  get elementId(): string | undefined {
    return this.state.status === 'idle' ? undefined : this.state.elementId;
  }

  /** Captures `elementId` (again, if it is already shown: the screen may have changed). */
  async load(elementId: string): Promise<void> {
    this.abort?.abort();
    const abort = new AbortController();
    this.abort = abort;
    this.setState({ status: 'loading', elementId });
    try {
      const result = await this.request(
        'element.screenshot',
        { elementId, maxDimension: PREVIEW_MAX_DIMENSION },
        { signal: abort.signal },
      );
      if (this.abort === abort) {
        this.setState({ status: 'loaded', elementId, preview: toPreview(result) });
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

  /** Nothing selected (or no screenshot support): aborts a running capture and empties the preview. */
  clear(): void {
    this.abort?.abort();
    this.abort = undefined;
    this.setState({ status: 'idle' });
  }

  private setState(state: ScreenshotState): void {
    this.state = state;
    for (const listener of [...this.listeners]) {
      listener();
    }
  }
}
