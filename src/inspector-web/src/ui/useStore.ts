import { useSyncExternalStore } from 'react';

interface VersionedStore {
  subscribe: (listener: () => void) => () => void;
  getVersion: () => number;
}

/** Re-renders when a store (TreeStore, Workspace, …) changes; returns its version for memo dependencies. */
export function useStoreVersion(store: VersionedStore): number {
  return useSyncExternalStore(store.subscribe, store.getVersion);
}

interface StateStore<T> {
  subscribe: (listener: () => void) => () => void;
  getState: () => T;
}

/** Current state of a store with `getState` (PropertyLoader, PickController). */
export function useStoreState<T>(store: StateStore<T>): T {
  return useSyncExternalStore(store.subscribe, store.getState);
}
