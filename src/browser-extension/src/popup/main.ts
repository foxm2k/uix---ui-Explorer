import type { PopupStatus } from '../shared/messages.ts';
import { originPattern } from '../background/api.ts';

/** Popup (SPEC-PHASE6 §5.1): connection state, site access for the active tab or all sites, version. No Uix configuration. */

function byId(id: string): HTMLElement {
  const element = document.getElementById(id);
  if (element === null) {
    throw new Error(`missing #${id}`);
  }

  return element;
}

async function activeOrigin(): Promise<string | undefined> {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  return tab?.url ? originPattern(tab.url) : undefined;
}

async function refresh(): Promise<void> {
  const status = await chrome.runtime.sendMessage<{ uix: 'status' }, PopupStatus | undefined>({ uix: 'status' });
  byId('connection').textContent =
    status === undefined
      ? 'Connection: unknown'
      : status.state === 'connected'
        ? 'Connection: Uix daemon connected'
        : status.state === 'waitingForDaemon'
          ? 'Connection: native host running, no Uix daemon'
          : `Connection: not connected${status.detail ? ` (${status.detail})` : ''} – run "uix ext install"`;
  byId('version').textContent = `Version ${chrome.runtime.getManifest().version_name ?? chrome.runtime.getManifest().version}`;
  const origin = await activeOrigin();
  const all = await chrome.permissions.contains({ origins: ['<all_urls>'] });
  const site = origin !== undefined && (await chrome.permissions.contains({ origins: [origin] }));
  byId('site').textContent = all ? 'Site access: all sites' : site ? `Site access: ${origin}` : 'Site access: none for this site';
}

byId('grant-site').addEventListener('click', () => {
  void activeOrigin().then(async (origin) => {
    if (origin !== undefined) {
      await chrome.permissions.request({ origins: [origin] });
    }

    await refresh();
  });
});
byId('grant-all').addEventListener('click', () => {
  void chrome.permissions.request({ origins: ['<all_urls>'] }).then(refresh);
});
byId('revoke').addEventListener('click', () => {
  void activeOrigin().then(async (origin) => {
    await chrome.permissions.remove({ origins: origin === undefined ? ['<all_urls>'] : ['<all_urls>', origin] });
    await refresh();
  });
});

void refresh();
// S29b: the state follows a daemon that stops or starts while the popup is open (the host reports both, see host.daemonClosed).
setInterval(() => {
  void refresh();
}, 1000);
