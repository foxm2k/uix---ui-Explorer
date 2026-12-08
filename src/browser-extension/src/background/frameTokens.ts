import type { FrameLink } from '../shared/messages.ts';
import type { FrameInfo } from './api.ts';

/**
 * Frame handshake, service-worker side (`content/frames.ts`). Child frames report the one-time tokens their parent posted into them;
 * the browser stamps each report with the reporting frame's `tabId`, `frameId` and `documentId` (`runtime.onMessage` sender), so the
 * identity of a frame never comes from a page. A token links an element to a frame only if nothing about it is ambiguous.
 */

interface Report {
  tabId: number;
  frameId: number;
  documentId: string | undefined;
  at: number;
}

const KeepMs = 10_000;
const MaxReportsPerToken = 4;
/**
 * Tokens kept at once (S29a review: a page can post any number of well-formed tokens into its iframes). Beyond it new tokens are
 * dropped: a handshake then leaves frames unlinked (skipped, never misattributed) until the flood is older than `KeepMs`.
 */
export const MaxTokens = 1024;

export class FrameTokenInbox {
  private readonly reports = new Map<string, Report[]>();
  private readonly waiters = new Set<() => void>();
  private readonly now: () => number;

  constructor(now: () => number = () => Date.now()) {
    this.now = now;
  }

  /** A report from a content script (sender data from the browser). */
  report(token: string, tabId: number, frameId: number, documentId: string | undefined): void {
    this.prune();
    const known = this.reports.get(token);
    if (known === undefined && this.reports.size >= MaxTokens) {
      return;
    }

    const list = known ?? [];
    if (list.length < MaxReportsPerToken) {
      list.push({ tabId, frameId, documentId, at: this.now() });
    }

    this.reports.set(token, list);
    for (const wake of [...this.waiters]) {
      wake();
    }
  }

  /** Waits until each of `frames` reported one of `tokens`, at most `ms`. */
  async waitFor(tabId: number, tokens: readonly string[], frames: readonly number[], ms: number): Promise<void> {
    const done = (): boolean => {
      const reported = new Set<number>();
      for (const token of tokens) {
        for (const r of this.reports.get(token) ?? []) {
          if (r.tabId === tabId) {
            reported.add(r.frameId);
          }
        }
      }

      return frames.every((f) => reported.has(f));
    };
    if (frames.length === 0 || done()) {
      return;
    }

    await new Promise<void>((resolve) => {
      const finish = (): void => {
        this.waiters.delete(check);
        clearTimeout(timer);
        resolve();
      };
      const check = (): void => {
        if (done()) {
          finish();
        }
      };
      const timer = setTimeout(finish, ms);
      this.waiters.add(check);
    });
  }

  /**
   * Step 3: the confirmed links per parent frame. A token counts only if exactly one report exists for it (in this tab), the
   * reporting frame is a child of the parent that issued the token, its document is the one `webNavigation` names, and that frame
   * reported no other token of this handshake. Everything else stays unlinked (the frame is skipped, never misattributed). The
   * tokens are used up.
   */
  resolve(tabId: number, issued: ReadonlyMap<number, readonly string[]>, frames: readonly FrameInfo[]): Map<number, FrameLink[]> {
    const byId = new Map(frames.map((f) => [f.frameId, f]));
    const all = [...issued.values()].flat();
    const tokensPerFrame = new Map<number, number>();
    for (const token of all) {
      for (const r of this.reports.get(token) ?? []) {
        tokensPerFrame.set(r.frameId, (tokensPerFrame.get(r.frameId) ?? 0) + 1);
      }
    }

    const result = new Map<number, FrameLink[]>();
    for (const [parent, tokens] of issued) {
      const links: FrameLink[] = [];
      for (const token of tokens) {
        const reports = this.reports.get(token) ?? [];
        const only = reports.length === 1 ? reports[0] : undefined;
        const frame = only !== undefined ? byId.get(only.frameId) : undefined;
        if (
          only !== undefined &&
          frame !== undefined &&
          only.tabId === tabId &&
          frame.parentFrameId === parent &&
          frame.documentId !== undefined &&
          frame.documentId === only.documentId &&
          tokensPerFrame.get(only.frameId) === 1
        ) {
          links.push({ token, frameId: only.frameId });
        }
      }

      result.set(parent, links);
    }

    for (const token of all) {
      this.reports.delete(token);
    }

    return result;
  }

  private prune(): void {
    const limit = this.now() - KeepMs;
    for (const [token, list] of this.reports) {
      if (list.every((r) => r.at < limit)) {
        this.reports.delete(token);
      }
    }
  }
}
