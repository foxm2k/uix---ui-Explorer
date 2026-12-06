import type { ContentRequest } from '../shared/messages.ts';

/**
 * The part of `chrome.*` the service worker uses, behind an interface so Vitest can run the logic against a fake. Deliberately
 * small: no `debugger`, no tab/window creation, navigation or removal, no history/downloads (invariant 24, contract test).
 */
export interface FrameInfo {
  frameId: number;
  parentFrameId: number;
  documentId: string | undefined;
  url: string;
}

export interface TabInfo {
  id: number;
  windowId: number;
  active: boolean;
  url: string;
  title: string;
  width: number | undefined;
  height: number | undefined;
  discarded: boolean;
}

export interface WindowInfo {
  id: number;
  left: number | undefined;
  top: number | undefined;
  width: number | undefined;
  height: number | undefined;
  state: string | undefined;
  focused: boolean;
}

export interface BrowserApi {
  queryTabs(): Promise<TabInfo[]>;
  getTab(tabId: number): Promise<TabInfo | undefined>;
  getWindows(): Promise<WindowInfo[]>;
  getAllFrames(tabId: number): Promise<FrameInfo[] | undefined>;
  /** Origins the user granted (`permissions.contains`). */
  hasSiteAccess(url: string): Promise<boolean>;
  /**
   * Injects the bundled content script into one frame (idempotent in the script), bound to its document when known; rejects for
   * frames that cannot be scripted.
   */
  injectContentScript(tabId: number, frame: FrameInfo): Promise<void>;
  /** Sends to one frame; with a document id only that document receives it (a frame that navigated meanwhile rejects). */
  sendToFrame(tabId: number, frame: FrameInfo, message: ContentRequest): Promise<unknown>;
  randomId(): string;
}

function tabInfo(tab: chrome.tabs.Tab): TabInfo | undefined {
  if (tab.id === undefined || tab.id === chrome.tabs.TAB_ID_NONE) {
    return undefined;
  }

  return {
    id: tab.id,
    windowId: tab.windowId,
    active: tab.active,
    url: tab.url ?? tab.pendingUrl ?? '',
    title: tab.title ?? '',
    width: tab.width,
    height: tab.height,
    discarded: tab.discarded,
  };
}

/** Origin match pattern of a URL for `permissions.contains`, `undefined` for URLs without a host (`about:`, `data:` …). */
export function originPattern(url: string): string | undefined {
  try {
    const parsed = new URL(url);
    if ((parsed.protocol === 'http:' || parsed.protocol === 'https:') && parsed.hostname) {
      return `${parsed.protocol}//${parsed.hostname}/*`;
    }

    return parsed.protocol === 'file:' ? 'file:///*' : undefined;
  } catch {
    return undefined;
  }
}

export const chromeApi: BrowserApi = {
  async queryTabs() {
    const tabs = await chrome.tabs.query({});
    return tabs.map(tabInfo).filter((t): t is TabInfo => t !== undefined);
  },
  async getTab(tabId) {
    try {
      return tabInfo(await chrome.tabs.get(tabId));
    } catch {
      return undefined;
    }
  },
  async getWindows() {
    const windows = await chrome.windows.getAll({ populate: false });
    return windows.flatMap((w) =>
      w.id === undefined ? [] : [{ id: w.id, left: w.left, top: w.top, width: w.width, height: w.height, state: w.state, focused: w.focused }],
    );
  },
  async getAllFrames(tabId) {
    const frames = await chrome.webNavigation.getAllFrames({ tabId });
    return frames?.map((f) => ({ frameId: f.frameId, parentFrameId: f.parentFrameId, documentId: f.documentId, url: f.url }));
  },
  async hasSiteAccess(url) {
    const origin = originPattern(url);
    return origin !== undefined && (await chrome.permissions.contains({ origins: [origin] }));
  },
  async injectContentScript(tabId, frame) {
    const target = frame.documentId !== undefined ? { tabId, documentIds: [frame.documentId] } : { tabId, frameIds: [frame.frameId] };
    await chrome.scripting.executeScript({ target, files: ['content.js'], injectImmediately: true });
  },
  sendToFrame(tabId, frame, message) {
    return chrome.tabs.sendMessage(tabId, message, frame.documentId !== undefined ? { documentId: frame.documentId } : { frameId: frame.frameId });
  },
  randomId() {
    return crypto.randomUUID();
  },
};
