import type { ConnectionManager } from './connection/connectionManager.ts';
import { useConnectionState } from './connection/useConnection.ts';
import { StatusPanel } from './ui/StatusPanel.tsx';

export function App({ manager }: { manager: ConnectionManager }) {
  const state = useConnectionState(manager);
  return (
    <div className="app">
      <header className="app-header">
        <h1>Uix Inspector</h1>
      </header>
      <main className="app-main">
        <StatusPanel
          state={state}
          onReconnect={() => {
            manager.reconnect();
          }}
        />
        <p className="placeholder">Visual tree, properties and the selector editor follow in the next slices.</p>
      </main>
    </div>
  );
}
