import type { ExtHello } from '../generated/bridge.ts';
import { BRIDGE_VERSION } from '../generated/bridge.ts';
import type { ActClickParams, ActFocusParams, ActScrollParams, ActSelectParams, ActTypeParams, DomStateParams } from '../generated/bridge.ts';
import type { PopupStatus } from '../shared/messages.ts';
import { isFrameTokenReport } from '../shared/messages.ts';
import { actClick, actFocus, actScroll, actSelect, actType, domState } from './actions.ts';
import { chromeApi } from './api.ts';
import { domHitTest, domSnapshot, tabsList } from './commands.ts';
import { FrameTokenInbox } from './frameTokens.ts';
import { BridgeConnection, type TransportFactory } from './connection.ts';
import { KeepAliveAlarm } from './names.ts';
import { nativeTransport } from './nativeTransport.ts';
import type { Handlers } from './rpc.ts';
import { testTransport } from './testTransport.ts';

/**
 * Service worker (SPEC-PHASE6 §5.2). Every listener is registered synchronously at the top level so that a stopped worker is woken by
 * the event (tabs, navigation, alarm) and reconnects. The worker keeps no state that a restart would lose, except the random profile
 * id in `storage.local`.
 */

const factory: TransportFactory = __UIX_TEST__ ? testTransport : nativeTransport;

const inbox = new FrameTokenInbox();

/** Full product version (e.g. 1.0.0-rc.1): the manifest's `version` is numeric only, `version_name` carries the SemVer. */
function fullVersion(): string {
  const manifest = chrome.runtime.getManifest();
  return manifest.version_name ?? manifest.version;
}

// Parameters are checked by `rpc.checkParams` before a handler runs.
const handlers: Handlers = {
  'tabs.list': () => tabsList(chromeApi),
  'dom.snapshot': (params) => domSnapshot(chromeApi, { tabId: params.tabId as number, maxNodes: (params.maxNodes as number | undefined) ?? undefined }, inbox),
  'dom.hitTest': (params) => domHitTest(chromeApi, { tabId: params.tabId as number, x: params.x as number, y: params.y as number }),
  'dom.state': (params) => domState(chromeApi, params as unknown as DomStateParams),
  'act.click': (params) => actClick(chromeApi, params as unknown as ActClickParams),
  'act.type': (params) => actType(chromeApi, params as unknown as ActTypeParams),
  'act.select': (params) => actSelect(chromeApi, params as unknown as ActSelectParams),
  'act.focus': (params) => actFocus(chromeApi, params as unknown as ActFocusParams),
  'act.scroll': (params) => actScroll(chromeApi, params as unknown as ActScrollParams),
};

async function profileId(): Promise<string> {
  const stored = await chrome.storage.local.get('profileId');
  const existing = stored.profileId;
  if (typeof existing === 'string' && existing.length > 0) {
    return existing;
  }

  const id = crypto.randomUUID();
  await chrome.storage.local.set({ profileId: id });
  return id;
}

async function hello(): Promise<ExtHello> {
  const agent = navigator.userAgent;
  const edge = /Edg\/([\d.]+)/.exec(agent);
  const chromium = /Chrom(?:e|ium)\/([\d.]+)/.exec(agent);
  return {
    bridgeVersion: BRIDGE_VERSION,
    extensionVersion: fullVersion(),
    profileId: await profileId(),
    browserName: edge ? 'edge' : 'chromium',
    browserVersion: edge?.[1] ?? chromium?.[1] ?? '',
  };
}

const connection = new BridgeConnection(factory, hello, handlers, {
  setTimeout: (callback, ms) => setTimeout(callback, ms),
  clearTimeout: (handle) => {
    clearTimeout(handle as ReturnType<typeof setTimeout>);
  },
  now: () => Date.now(),
});

function wake(tabId?: number): void {
  connection.start();
  connection.notify('tabs.changed', tabId === undefined ? {} : { tabId });
}

chrome.runtime.onStartup.addListener(() => {
  connection.start();
});
chrome.runtime.onInstalled.addListener(() => {
  connection.start();
});
chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === KeepAliveAlarm) {
    connection.start();
  }
});
chrome.tabs.onCreated.addListener((tab) => {
  wake(tab.id);
});
chrome.tabs.onUpdated.addListener((tabId) => {
  wake(tabId);
});
chrome.tabs.onActivated.addListener((info) => {
  wake(info.tabId);
});
chrome.tabs.onRemoved.addListener((tabId) => {
  wake(tabId);
});
chrome.webNavigation.onCommitted.addListener((details) => {
  wake(details.tabId);
});

// Frame handshake step 2: a content script reports a token; the frame's identity is what the browser says about the sender.
chrome.runtime.onMessage.addListener((message: unknown, sender) => {
  if (sender.id === chrome.runtime.id && sender.tab?.id !== undefined && sender.frameId !== undefined && isFrameTokenReport(message)) {
    inbox.report(message.token, sender.tab.id, sender.frameId, sender.documentId);
  }

  return false;
});

// The popup asks for the connection state (extension-internal; no external messaging exists, invariant 24).
chrome.runtime.onMessage.addListener((message: unknown, sender, sendResponse: (status: PopupStatus) => void) => {
  if (sender.id !== chrome.runtime.id || sender.tab !== undefined || typeof message !== 'object' || message === null || !('uix' in message) || message.uix !== 'status') {
    return false;
  }

  sendResponse({
    state: connection.daemonConnected ? 'connected' : connection.connected ? 'waitingForDaemon' : 'disconnected',
    detail: connection.error,
    version: fullVersion(),
  });
  return false;
});

void chrome.alarms.create(KeepAliveAlarm, { periodInMinutes: 0.5 });
connection.start();
