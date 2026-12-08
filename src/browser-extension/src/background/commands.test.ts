import { describe, expect, it } from 'vitest';
import { BridgeErrorCodes } from '../generated/bridge.ts';
import type { ContentRequest, FrameLink, HitReply, SnapshotReply } from '../shared/messages.ts';
import type { BrowserApi, FrameInfo, TabInfo } from './api.ts';
import { originPattern } from './api.ts';
import { BridgeError, domHitTest, domSnapshot, FrameTimeoutMs, LinkWaitMs, tabsList } from './commands.ts';
import { FrameTokenInbox, MaxTokens } from './frameTokens.ts';
import { actClick, actFocus, actScroll, actSelect, actType, domState } from './actions.ts';

const metrics = { devicePixelRatio: 1, visible: true, innerWidth: 800, innerHeight: 600 };

/**
 * Fake browser: the content scripts are emulated. `link` answers one token per child frame and lets each child report its token
 * to the inbox as the browser would (sender = the child's own frame and document), unless a test changes the reports (`reports`).
 */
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
  /** Frames that take a message and then close the channel without an answer (e.g. the click navigated them). */
  closesChannel = new Set<number>();
  /** Frames whose renderer hangs: injection and messages never settle (until `wake`). */
  hung = new Set<number>();
  private sleepers: (() => void)[] = [];
  log: string[] = [];
  hits = new Map<number, HitReply>();
  readonly inbox = new FrameTokenInbox();
  /** Who reports a token posted into child frame `frameId`: by default the child itself (tab 1, its document). */
  reports: (token: string, child: FrameInfo) => { tabId: number; frameId: number; documentId: string | undefined }[] = (_, child) => [
    { tabId: 1, frameId: child.frameId, documentId: child.documentId },
  ];
  binds = new Map<number, FrameLink[]>();
  /** Answers of the emulated content script to `state` and `act`. */
  stateReply: unknown = { found: true, enabled: true, editable: true, focusable: true, focused: false, sensitive: false };
  actReply: unknown = { outcome: 'done', verified: true };
  sent: ContentRequest[] = [];
  private counter = 0;

  queryTabs = () => Promise.resolve(this.tabs);
  getTab = (tabId: number) => Promise.resolve(this.tabs.find((t) => t.id === tabId));
  getWindows = () => Promise.resolve([{ id: 10, left: 0, top: 0, width: 1000, height: 800, state: 'normal', focused: true }]);
  getAllFrames = () => Promise.resolve(this.frames);
  hasSiteAccess = () => Promise.resolve(this.access);
  randomId = () => `handshake-${++this.counter}`;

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
    this.sent.push(message);
    if (this.hung.has(frameId)) {
      return this.never();
    }

    if (this.unreachable.has(frameId)) {
      return Promise.reject(new Error('Could not establish connection. Receiving end does not exist.'));
    }

    if (this.closesChannel.has(frameId)) {
      return Promise.reject(new Error('The message port closed before a response was received.'));
    }

    switch (message.uix) {
      case 'link': {
        const tokens: string[] = [];
        for (const child of this.frames.filter((c) => c.parentFrameId === frameId)) {
          const token = (++this.counter).toString(16).padStart(32, '0');
          tokens.push(token);
          if (!this.unreachable.has(child.frameId) && !this.hung.has(child.frameId)) {
            for (const r of this.reports(token, child)) {
              this.inbox.report(token, r.tabId, r.frameId, r.documentId);
            }
          }
        }

        return Promise.resolve({ tokens });
      }
      case 'bind':
        this.binds.set(frameId, message.links);
        return Promise.resolve(true);
      case 'snapshot': {
        const nodes = Array.from({ length: Math.min(3, message.maxNodes) }, (_, i) => ({ index: i + 1, parent: i, kind: 'element' as const, role: 'div' }));
        const reply: SnapshotReply = { url: 'page-side url is not used', metrics, nodes, truncated: message.maxNodes < 3 };
        return Promise.resolve(reply);
      }
      case 'hitTest':
        return Promise.resolve(this.hits.get(frameId) ?? { kind: 'none' });
      case 'state':
        return Promise.resolve(this.stateReply);
      case 'act':
        return Promise.resolve(this.actReply);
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
  it('links frames first (link, bind), then snapshots parents before children with browser-side URLs', async () => {
    const api = new FakeApi();
    const result = await domSnapshot(api, { tabId: 1 }, api.inbox);
    expect(result.frames.map((f) => [f.frameId, f.parentFrameId, f.documentId, f.url])).toEqual([
      [0, -1, 'D0', 'http://localhost:5000/'],
      [4, 0, 'D4', 'http://127.0.0.1:5000/oopif.html'],
      [7, 4, 'D7', 'http://localhost:5000/frame.html'],
    ]);
    const firstSnapshot = api.log.findIndex((l) => l.startsWith('snapshot'));
    expect(api.log.slice(0, firstSnapshot).filter((l) => l.startsWith('link'))).toHaveLength(3);
    expect(api.log.slice(0, firstSnapshot).filter((l) => l.startsWith('bind')).sort()).toEqual(['bind:0', 'bind:4']);
    expect(api.binds.get(0)?.map((l) => l.frameId)).toEqual([4]);
    expect(api.binds.get(4)?.map((l) => l.frameId)).toEqual([7]);
    expect(result.truncated).toBe(false);
  });

  it('names the reason instead of reading a page without site access or a non-scriptable page', async () => {
    const api = new FakeApi();
    api.access = false;
    expect(await domSnapshot(api, { tabId: 1 }, api.inbox)).toEqual({ tabId: 1, frames: [], skipped: [expect.stringContaining('no site access')], truncated: false });
    expect(api.log).toEqual([]);

    api.access = true;
    api.scriptable = false;
    expect((await domSnapshot(api, { tabId: 1 }, api.inbox)).skipped?.[0]).toContain('cannot be scripted');
  });

  it('skips frames it cannot reach and stops at the node budget', async () => {
    const api = new FakeApi();
    api.unreachable.add(7);
    const result = await domSnapshot(api, { tabId: 1, maxNodes: 4 }, api.inbox);
    expect(result.frames.map((f) => f.frameId)).toEqual([0, 4]);
    expect(result.truncated).toBe(true);
    expect(result.skipped).toEqual(['web frame http://localhost:5000/frame.html (no site access or not scriptable)']);
  });

  it('skips a hung child frame after its deadline and addresses every message to the frame document', async () => {
    const api = new FakeApi();
    api.hung.add(4);
    const started = Date.now();
    const result = await domSnapshot(api, { tabId: 1 }, api.inbox);
    expect(Date.now() - started).toBeLessThan(FrameTimeoutMs * 3);
    expect(result.frames.map((f) => f.frameId)).toEqual([0, 7]);
    expect(result.skipped).toEqual(['web frame http://127.0.0.1:5000/oopif.html (not responding)']);
    expect(api.log.filter((l) => l.startsWith('doc:')).every((l) => ['doc:D0', 'doc:D7'].includes(l))).toBe(true);
    api.wake();
  });

  it('answers Timeout for a hung main frame, at once while the late call is pending, and reads again after recovery', async () => {
    const api = new FakeApi();
    api.hung.add(0);
    await expect(domSnapshot(api, { tabId: 1 }, api.inbox)).rejects.toMatchObject({ code: BridgeErrorCodes.Timeout });
    const injections = api.log.filter((l) => l === 'inject:0').length;
    const started = Date.now();
    await expect(domHitTest(api, { tabId: 1, x: 1, y: 1 })).rejects.toMatchObject({ code: BridgeErrorCodes.Timeout });
    expect(Date.now() - started).toBeLessThan(FrameTimeoutMs / 2);
    expect(api.log.filter((l) => l === 'inject:0').length).toBe(injections); // no new call piles up on the hung renderer

    api.wake();
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect((await domSnapshot(api, { tabId: 1 }, api.inbox)).frames.map((f) => f.frameId)).toEqual([0, 4, 7]);
  });

  it('reports a closed tab as TabGone', async () => {
    const api = new FakeApi();
    await expect(domSnapshot(api, { tabId: 99 }, api.inbox)).rejects.toEqual(new BridgeError(BridgeErrorCodes.TabGone, 'Tab 99 is closed.'));
  });
});

describe('frame handshake (S29a)', () => {
  const linked = async (api: FakeApi) => {
    await domSnapshot(api, { tabId: 1 }, api.inbox);
    return { top: api.binds.get(0)?.map((l) => l.frameId) ?? [], oop: api.binds.get(4)?.map((l) => l.frameId) ?? [] };
  };

  it('posts fresh tokens per handshake and never reuses one', async () => {
    const api = new FakeApi();
    await linked(api);
    const first = api.binds.get(0)?.[0]?.token;
    await linked(api);
    expect(api.binds.get(0)?.[0]?.token).not.toBe(first);
  });

  it('leaves a frame unlinked when a page forwards its token to another frame (two reports)', async () => {
    const api = new FakeApi();
    // The page in frame 4 relays the token it saw to its own child 7, whose content script reports it too.
    api.reports = (_, child) =>
      child.frameId === 4
        ? [
            { tabId: 1, frameId: 4, documentId: 'D4' },
            { tabId: 1, frameId: 7, documentId: 'D7' },
          ]
        : [{ tabId: 1, frameId: child.frameId, documentId: child.documentId }];
    // 4 is unlinked (two reports); 7 reported two tokens of the handshake, so it stays unlinked as well.
    expect(await linked(api)).toEqual({ top: [], oop: [] });
  });

  it('rejects a token reported by a frame that is not a child of the issuing frame', async () => {
    const api = new FakeApi();
    // Frame 4 suppresses its own report (page stops the event); only grandchild 7 reports the top frame's token.
    api.reports = (_, child) => (child.frameId === 4 ? [{ tabId: 1, frameId: 7, documentId: 'D7' }] : []);
    expect(await linked(api)).toEqual({ top: [], oop: [] });
  });

  it('rejects reports from another document, another tab, or a frame that navigated', async () => {
    for (const forged of [
      { tabId: 1, frameId: 4, documentId: 'D-other' },
      { tabId: 2, frameId: 4, documentId: 'D4' },
      { tabId: 1, frameId: 4, documentId: undefined },
    ]) {
      const api = new FakeApi();
      api.reports = (_, child) => (child.frameId === 4 ? [forged] : [{ tabId: 1, frameId: child.frameId, documentId: child.documentId }]);
      expect((await linked(api)).top).toEqual([]);
    }
  });

  it('keeps at most MaxTokens tokens: a flood of posted tokens leaves frames unlinked, never misattributed', () => {
    // S29a review: a page can post any number of well-formed tokens into its iframes, and each one used to be kept for 10 s.
    let clock = 0;
    const inbox = new FrameTokenInbox(() => clock);
    for (let i = 0; i < MaxTokens + 500; i++) {
      inbox.report(`flood-${i.toString()}`, 1, 4, 'D4');
    }

    inbox.report('real', 1, 4, 'D4');
    const frames = [
      { frameId: 0, parentFrameId: -1, documentId: 'D0', url: 'http://localhost/' },
      { frameId: 4, parentFrameId: 0, documentId: 'D4', url: 'http://localhost/f' },
    ];
    expect(inbox.resolve(1, new Map([[0, ['real']]]), frames).get(0)).toEqual([]);

    // Once the flood is older than the keep time, handshakes work again.
    clock += 11_000;
    inbox.report('again', 1, 4, 'D4');
    expect(inbox.resolve(1, new Map([[0, ['again']]]), frames).get(0)).toEqual([{ token: 'again', frameId: 4 }]);
  });

  it('waits only briefly for frames that never report', async () => {
    const api = new FakeApi();
    api.reports = () => [];
    const started = Date.now();
    const result = await domSnapshot(api, { tabId: 1 }, api.inbox);
    expect(Date.now() - started).toBeLessThan(LinkWaitMs * 3);
    expect(result.frames.map((f) => f.frameId)).toEqual([0, 4, 7]); // read, but not linked: the daemon skips them as unlinked
    expect(api.binds.get(0)).toEqual([]);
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

function frame(api: FakeApi, i: number): FrameInfo {
  const f = api.frames[i];
  if (f === undefined) {
    throw new Error(`no frame ${i}`);
  }

  return f;
}

describe('dom.state and act.* (S29a)', () => {
  const target = { tabId: 1, frameId: 4, documentId: 'D4', index: 9, topDocumentId: 'D0', frameUrl: 'http://127.0.0.1:5000/oopif.html', topUrl: 'http://localhost:5000/' };

  it('sends an action only to the approved document after checking both URLs from webNavigation', async () => {
    const api = new FakeApi();
    expect(await actClick(api, { target, button: 'right', clickCount: 2 })).toEqual({ outcome: 'done', verified: true });
    expect(api.log).toEqual(['act:4', 'doc:D4']);
    expect(api.sent[0]).toEqual({ uix: 'act', action: 'click', index: 9, button: 'right', clickCount: 2, ctrl: false, shift: false, alt: false });
  });

  it('answers DocumentChanged and sends nothing when the frame or the tab navigated (also within the document)', async () => {
    for (const change of [
      (a: FakeApi) => (a.frames[1] = { ...frame(a, 1), documentId: 'D4b' }),
      (a: FakeApi) => (a.frames[1] = { ...frame(a, 1), url: 'http://127.0.0.1:5000/oopif.html#elsewhere' }),
      (a: FakeApi) => (a.frames[0] = { ...frame(a, 0), url: 'http://evil.example/' }),
      (a: FakeApi) => (a.frames[0] = { ...frame(a, 0), documentId: 'D0b' }),
      (a: FakeApi) => a.frames.splice(1, 1),
    ]) {
      const api = new FakeApi();
      change(api);
      await expect(actType(api, { target, text: 'geheim' })).rejects.toMatchObject({ code: BridgeErrorCodes.DocumentChanged });
      expect(api.sent).toEqual([]);
    }
  });

  it('refuses without site access and for a closed tab, before anything is sent', async () => {
    const api = new FakeApi();
    api.access = false;
    await expect(actFocus(api, { target })).rejects.toMatchObject({ code: BridgeErrorCodes.NoSiteAccess });
    await expect(actFocus(api, { target: { ...target, tabId: 5 } })).rejects.toMatchObject({ code: BridgeErrorCodes.TabGone });
    expect(api.sent).toEqual([]);
  });

  it('distinguishes not delivered (nothing ran) from no answer in time (may have run)', async () => {
    const api = new FakeApi();
    api.unreachable.add(4);
    await expect(actScroll(api, { target })).rejects.toMatchObject({ code: BridgeErrorCodes.NotDelivered });

    api.unreachable.clear();
    // S29a review: a channel that closes after the page got the action (a click that navigates) is not "nothing ran".
    api.closesChannel.add(4);
    await expect(actClick(api, { target, button: 'left', clickCount: 1 })).rejects.toMatchObject({ code: BridgeErrorCodes.Timeout });
    api.closesChannel.clear();

    api.actReply = { nonsense: true };
    await expect(actSelect(api, { target })).rejects.toMatchObject({ code: BridgeErrorCodes.Refused });
  });

  it('passes on only the known result fields and never anything from the page', async () => {
    const api = new FakeApi();
    api.actReply = { outcome: 'done', verified: false, fallback: true, value: 'page secret', scrolled: 'yes' };
    expect(await actType(api, { target, text: 'x' })).toEqual({ outcome: 'done', verified: false, fallback: true });

    api.stateReply = { found: true, enabled: true, sensitive: true, value: 'page secret' };
    expect(await domState(api, { target: { tabId: 1, frameId: 4, documentId: 'D4', index: 9 } })).toEqual({
      found: true,
      enabled: true,
      editable: false,
      focusable: false,
      focused: false,
      sensitive: true,
    });
  });

  it('reads the state without the action checks and reports a missing receiver as not found', async () => {
    const api = new FakeApi();
    api.frames[0] = { ...frame(api, 0), url: 'http://elsewhere/' }; // state reads do not care about the approved URLs
    expect((await domState(api, { target: { tabId: 1, frameId: 4, documentId: 'D4', index: 9 } })).found).toBe(true);
    api.unreachable.add(4);
    expect(await domState(api, { target: { tabId: 1, frameId: 4, documentId: 'D4', index: 9 } })).toEqual({ found: false });
    await expect(domState(api, { target: { tabId: 1, frameId: 4, documentId: 'D-old', index: 9 } })).rejects.toMatchObject({ code: BridgeErrorCodes.DocumentChanged });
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
