import type { ConnectionManager } from '../connection/connectionManager.ts';
import type { UixRequest } from './requests.ts';
import { Workspace } from './workspace.ts';

/**
 * Creates the workspace for a connection and keeps it in step: every (re)connect reloads the tree, a drop empties it
 * (a restarted daemon hands out new elementIds). Returns the workspace and a function that stops the binding.
 */
export function bindWorkspace(manager: ConnectionManager): { workspace: Workspace; unbind: () => void } {
  const request: UixRequest = (method, params, options) => manager.request(method, params, options);
  const workspace = new Workspace({
    request,
    onNotification: (method, handler) => manager.onNotification(method, handler),
    hostProcessIds: () => {
      const state = manager.getState();
      return state.status === 'connected' ? state.hostProcessIds : [];
    },
    activateHost: () => {
      manager.activateHost();
    },
    capabilities: () => {
      const state = manager.getState();
      return state.status === 'connected' ? state.hello.capabilities : [];
    },
    drivers: () => {
      const state = manager.getState();
      return state.status === 'connected' ? { ready: state.hello.drivers, status: state.hello.driverStatus } : { ready: [], status: [] };
    },
    actionPolicy: () => {
      const state = manager.getState();
      return state.status === 'connected' ? state.hello.actionPolicy : undefined;
    },
  });

  let connected = false;
  const sync = (): void => {
    const now = manager.getState().status === 'connected';
    if (now && !connected) {
      void workspace.onConnected();
    } else if (!now && connected) {
      workspace.onDisconnected();
    }
    connected = now;
  };
  const unsubscribe = manager.subscribe(sync);
  sync();
  return { workspace, unbind: unsubscribe };
}
