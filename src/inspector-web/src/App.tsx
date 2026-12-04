import { useEffect, useState } from 'react';
import type { ConnectionManager } from './connection/connectionManager.ts';
import { useConnectionState } from './connection/useConnection.ts';
import type { Workspace } from './inspector/workspace.ts';
import { DetailsPane } from './ui/DetailsPane.tsx';
import { StatusBar } from './ui/StatusBar.tsx';
import { driverStatusesOf } from './inspector/drivers.ts';
import { describePolicy } from './actions/actionText.ts';
import { Chips, DriverStatusList, StatusPanel } from './ui/StatusPanel.tsx';
import { Toolbar } from './ui/Toolbar.tsx';
import { TreePane } from './ui/TreePane.tsx';

export function App({ manager, workspace }: { manager: ConnectionManager; workspace: Workspace }) {
  const state = useConnectionState(manager);
  const [filter, setFilter] = useState('');

  // Esc in the page also cancels (while picking, the daemon's hook usually takes Esc first).
  useEffect(() => {
    const onKey = (event: KeyboardEvent): void => {
      if (event.key === 'Escape' && workspace.pick.isActive) {
        event.preventDefault();
        void workspace.pick.cancel();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => {
      window.removeEventListener('keydown', onKey);
    };
  }, [workspace]);

  const connected = state.status === 'connected';
  return (
    <div className="app">
      <header className="app-header">
        <h1>Uix Inspector</h1>
        <span className="spacer" />
        {connected && (
          <span className="header-facts">
            <span>{state.hello.serverVersion}</span>
            <span className="muted">{state.transport}</span>
            {state.daemonStarted && <span className="muted">daemon started by the Inspector</span>}
          </span>
        )}
        <span className={`status status-${state.status}`}>{connected ? 'Connected' : state.status === 'connecting' ? 'Connecting…' : 'Not connected'}</span>
      </header>
      {connected ? (
        <>
          <Toolbar workspace={workspace} filter={filter} onFilterChange={setFilter} />
          <main className="workspace">
            <TreePane workspace={workspace} filter={filter} />
            <div className="side">
              <DetailsPane workspace={workspace} />
              <footer className="daemon-info" aria-label="Daemon">
                <span className="muted">Protocol v{state.hello.protocolVersion}</span>
                <span className="muted">Drivers</span>
                <DriverStatusList statuses={driverStatusesOf(state.hello)} />
                <span className="muted">Capabilities</span>
                <Chips items={state.hello.capabilities} />
                {state.hello.capabilities.includes('actions') && (
                  <>
                    <span className="muted">Actions</span>
                    <span className={`badge ${state.hello.actionPolicy?.enabled === true ? 'badge-danger' : 'badge-ok'}`} title={describePolicy(state.hello.actionPolicy).detail}>
                      {state.hello.actionPolicy?.enabled === true ? 'enabled' : 'read-only'}
                    </span>
                  </>
                )}
              </footer>
            </div>
          </main>
          <StatusBar workspace={workspace} />
        </>
      ) : (
        <main className="app-main">
          <StatusPanel
            state={state}
            onReconnect={() => {
              manager.reconnect();
            }}
          />
        </main>
      )}
    </div>
  );
}
