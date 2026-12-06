import { describe, expect, it } from 'vitest';
import { BridgeErrorCodes } from '../generated/bridge.ts';
import type { ContentRequest, HitReply, SnapshotReply } from '../shared/messages.ts';
import type { BrowserApi, FrameInfo, TabInfo } from './api.ts';
import { originPattern } from './api.ts';
import { BridgeError, domHitTest, domSnapshot, FrameTimeoutMs, tabsList } from './commands.ts';

const metrics = { devicePixelRatio: 1, visible: true, innerWidth: 800, innerHeight: 600 };

class FakeApi implements BrowserApi {
  tabs: TabInfo[] = [{ id: 1, windowId: 10, active: true, url: 'http://localhost:5000/', title: 'T', width: 800, height: 600, discarded: false }];
  frames: FrameInfo[] = [
    { frameId: 0, parentFrameId: -1, documentId: 'D0', url: 'http://localhost:5000/' },
    { frameId: 4, parentFrameId: 0, documentId: 'D4', url: 'http://127.0.0.1:5000/oopif.html' },
    { frameId: 7, parentFrameId: 4, documentId: 'D7', url: 'http://localhost:5000/frame.html' },
  ];
  access = true;
  scriptable = true;
  unreachable = new Set<number>();
  /** Frames whose renderer hangs: injection and messages never settle (until `wake`). */
  hung = new Set<number>();
  private sleepers: (() => void)[] = [];
  log: string[] = [];
  hits = new Map<number, HitReply>();

  queryTabs = () => Promise.resolve(this.tabs);
  getTab = (tabId: number) => Promise.resolve(this.tabs.find((t) => t.id === tabId));
  getWindows = () => Promise.resolve([{ id: 10, left: 0, top: 0, width: 1000, height: 800, state: 'normal', focused: true }]);
  getAllFrames = () => Promise.resolve(this.frames);
  hasSiteAccess = () => Promise.resolve(this.access);
  randomId = () => 'nonce-1';

  injectContentScript(_tabId: number, frame: FrameInfo): Promise<void> {
    this.log.push(`inject:${frame.frameId}`);
    if (this.hung.has(frame.frameId)) {
      return this.never();
    }

    return this.scriptable || frame.frameId !== 0 ? Promise.resolve() : Promise.reject(new Error('Cannot access a chrome:// URL'));
  }

  /** Lets every hanging call settle (the renderer recovered). */
  wake(): void {
    this.hung.clear();
    for (const wake of this.sleepers.splice(0)) {
      wake();
    }
  }

  private never<T>(): Promise<T> {
    return new Promise<T>((_, reject) => {
      this.sleepers.push(() => {
        reject(new Error('recovered too late'));
      });
    });
  }

  sendToFrame(_tabId: number, frame: FrameInfo, message: ContentRequest): Promise<unknown> {
    const frameId = frame.frameId;
    this.log.push(`${message.uix}:${frameId}`);
    this.log.push(`doc:${frame.documentId ?? '?'}`);
    if (this.hung.has(frameId)) {
      return this.never();
    }

    if (this.unreachable.has(frameId)) {
      return Promise.reject(new Error('Could not establish connection.'));
    }

    switch (message.uix) {
      case 'prepare':
      case 'announce':
        return Promise.resolve(true);
      case 'snapshot': {
        const nodes = Array.from({ length: Math.min(3, message.maxNodes) }, (_, i) => ({ index: i + 1, parent: i, kind: 'element' as const, role: 'div' }));
        const reply: SnapshotReply = { url: 'page-side url is not used', metrics, nodes, truncated: message.maxNodes < 3 };
        this.log.push(`expect:${frameId}:${message.expectChildren.join(',')}`);
        return Promise.resolve(reply);
      }
      case 'hitTest':
        return Promise.resolve(this.hits.get(frameId) ?? { kind: 'none' });
    }
  }
}

describe('tabsList', () => {
  it('reports tabs and windows in DIP without undefined fields', async () => {
    const api = new FakeApi();
    api.tabs.push({ id: 2, windowId: 10, active: false, url: 'about:blank', title: '', width: undefined, height: undefined, discarded: true });
    const result = await tabsList(api);
    expect(result.tabs[1]).toEqual({ tabId: 2, windowId: 10, active: false, url: 'about:blank', title: '', discarded: true });
    expect(result.windows).toEqual([{ windowId: 10, left: 0, top: 0, width: 1000, height: 800, state: 'normal', focused: true }]);
  });
});

describe('domSnapshot', () => {
  it('links frames first (prepare, announce), then snapshots parents before children with browser-side URLs', async () => {
    const api = new FakeApi();
    const result = await domSnapshot(api, { tabId: 1 });
    expect(result.frames.map((f) => [f.frameId, f.parentFrameId, f.documentId, f.url])).toEqual([
      [0, -1, 'D0', 'http://localhost:5000/'],
      [4, 0, 'D4', 'http://127.0.0.1:5000/oopif.html'],
      [7, 4, 'D7', 'http://localhost:5000/frame.html'],
    ]);
    const firstSnapshot = api.log.findIndex((l) => l.startsWith('snapshot'));
    expect(api.log.slice(0, firstSnapshot).filter((l) => l.startsWith('prepare'))).toHaveLength(3);
    expect(api.log.slice(0, firstSnapshot).filter((l) => l.startsWith('announce')).sort()).toEqual(['announce:4', 'announce:7']);
    expect(api.log).toContain('expect:0:4');
    expect(api.log).toContain('expect:4:7');
    expect(result.truncated).toBe(false);
  });

  it('names the reason instead of reading a page without site access or a non-scriptable page', async () => {
    const api = new FakeApi();
    api.access = false;
    expect(await domSnapshot(api, { tabId: 1 })).toEqual({ tabId: 1, frames: [], skipped: [expect.stringContaining('no site access')], truncated: false });
    expect(api.log).toEqual([]);

    api.access = true;
    api.scriptable = false;
    expect((await domSnapshot(api, { tabId: 1 })).skipped?.[0]).toContain('cannot be scripted');
  });

  it('skips frames it cannot reach and stops at the node budget', async () => {
    const api = new FakeApi();
    api.unreachable.add(7);
    const result = await domSnapshot(api, { tabId: 1, maxNodes: 4 });
    expect(result.frames.map((f) => f.frameId)).toEqual([0, 4]);
    expect(result.truncated).toBe(true);
    expect(result.skipped).toEqual(['web frame http://localhost:5000/frame.html (no site access or not scriptable)']);
  });

  it('skips a hung child frame after its deadline and addresses every message to the frame document', async () => {
    const api = new FakeApi();
    api.hung.add(4);
    const started = Date.now();
    const result = await domSnapshot(api, { tabId: 1 });
    expect(Date.now() - started).toBeLessThan(FrameTimeoutMs * 3);
    expect(result.frames.map((f) => f.frameId)).toEqual([0, 7]);
    expect(result.skipped).toEqual(['web frame http://127.0.0.1:5000/oopif.html (not responding)']);
    expect(api.log.filter((l) => l.startsWith('doc:')).every((l) => ['doc:D0', 'doc:D7'].includes(l))).toBe(true);
    api.wake();
  });

  it('answers Timeout for a hung main frame, at once while the late call is pending, and reads again after recovery', async () => {
    const api = new FakeApi();
    api.hung.add(0);
    await expect(domSnapshot(api, { tabId: 1 })).rejects.toMatchObject({ code: BridgeErrorCodes.Timeout });
    const injections = api.log.filter((l) => l === 'inject:0').length;
    const started = Date.now();
    await expect(domHitTest(api, { tabId: 1, x: 1, y: 1 })).rejects.toMatchObject({ code: BridgeErrorCodes.Timeout });
    expect(Date.now() - started).toBeLessThan(FrameTimeoutMs / 2);
    expect(api.log.filter((l) => l === 'inject:0').length).toBe(injections); // no new call piles up on the hung renderer

    api.wake();
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect((await domSnapshot(api, { tabId: 1 })).frames.map((f) => f.frameId)).toEqual([0, 4, 7]);
  });

  it('reports a closed tab as TabGone', async () => {
    const api = new FakeApi();
    await expect(domSnapshot(api, { tabId: 99 })).rejects.toEqual(new BridgeError(BridgeErrorCodes.TabGone, 'Tab 99 is closed.'));
  });
});

describe('domHitTest', () => {
  it('follows linked frames down to the element and names its document', async () => {
    const api = new FakeApi();
    api.hits.set(0, { kind: 'frame', frameId: 4, x: 10, y: 20 });
    api.hits.set(4, { kind: 'element', index: 42 });
    expect(await domHitTest(api, { tabId: 1, x: 300, y: 400 })).toEqual({ frameId: 4, documentId: 'D4', index: 42 });
    expect(api.log.filter((l) => l.startsWith('hitTest'))).toEqual(['hitTest:0', 'hitTest:4']);

    api.hits.clear();
    expect(await domHitTest(api, { tabId: 1, x: 1, y: 1 })).toEqual({ frameId: -1, index: -1 });
  });
});

describe('originPattern', () => {
  it('builds host patterns for web origins only', () => {
    expect(originPattern('https://user:pw@example.com:8443/a?b')).toBe('https://example.com/*');
    expect(originPattern('http://[::1]:5000/')).toBe('http://[::1]/*');
    expect(originPattern('chrome://settings')).toBeUndefined();
    expect(originPattern('about:blank')).toBeUndefined();
    expect(originPattern('not a url')).toBeUndefined();
  });
});
