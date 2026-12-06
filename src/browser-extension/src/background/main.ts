import type { ExtHello } from '../generated/bridge.ts';
import { BRIDGE_VERSION } from '../generated/bridge.ts';
import type { PopupStatus } from '../shared/messages.ts';
import { chromeApi } from './api.ts';
import { domHitTest, domSnapshot, tabsList } from './commands.ts';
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

const handlers: Handlers = {
  'tabs.list': () => tabsList(chromeApi),
  'dom.snapshot': (params) => domSnapshot(chromeApi, { tabId: params.tabId as number, maxNodes: (params.maxNodes as number | undefined) ?? undefined }),
  'dom.hitTest': (params) => domHitTest(chromeApi, { tabId: params.tabId as number, x: params.x as number, y: params.y as number }),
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
    extensionVersion: chrome.runtime.getManifest().version,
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

// The popup asks for the connection state (extension-internal; no external messaging exists, invariant 24).
chrome.runtime.onMessage.addListener((message: unknown, sender, sendResponse: (status: PopupStatus) => void) => {
  if (sender.id !== chrome.runtime.id || sender.tab !== undefined || typeof message !== 'object' || message === null || !('uix' in message) || message.uix !== 'status') {
    return false;
  }

  sendResponse({
    state: connection.daemonConnected ? 'connected' : connection.connected ? 'waitingForDaemon' : 'disconnected',
    detail: connection.error,
    version: chrome.runtime.getManifest().version,
  });
  return false;
});

void chrome.alarms.create(KeepAliveAlarm, { periodInMinutes: 0.5 });
connection.start();
