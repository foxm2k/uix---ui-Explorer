import { useSyncExternalStore } from 'react';
import type { ConnectionManager, ConnectionState } from './connectionManager.ts';

export function useConnectionState(manager: ConnectionManager): ConnectionState {
  return useSyncExternalStore(manager.subscribe, manager.getState);
}
