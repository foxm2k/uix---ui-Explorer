import { useEffect, useState } from 'react';
import type { ConnectionState } from '../connection/connectionManager.ts';
import type { DriverStatus } from '../generated/protocol.ts';
import { driverHint, driverStatusesOf } from '../inspector/drivers.ts';
import { techTitle } from '../selector/display.ts';

const statusLabels: Record<ConnectionState['status'], string> = {
  connecting: 'Connecting…',
  connected: 'Connected',
  disconnected: 'Disconnected',
  incompatible: 'Incompatible daemon',
  unavailable: 'No bridge',
};

export interface StatusPanelProps {
  state: ConnectionState;
  onReconnect: () => void;
  /** Current time for the retry countdown; ticks by itself when omitted. */
  now?: number;
}

/** Connection status plus the `system.hello` details of the daemon. */
export function StatusPanel({ state, onReconnect, now }: StatusPanelProps) {
  const clock = useClock(now === undefined && state.status === 'disconnected' && state.nextRetryAt !== undefined);
  const currentTime = now ?? clock;

  return (
    <section className="card" aria-labelledby="status-title">
      <div className="card-header">
        <h2 id="status-title">Daemon</h2>
        <span className={`status status-${state.status}`} role="status">
          {statusLabels[state.status]}
        </span>
      </div>
      <StatusBody state={state} now={currentTime} />
      {(state.status === 'disconnected' || state.status === 'incompatible') && (
        <div className="actions">
          <button type="button" onClick={onReconnect}>
            Reconnect
          </button>
          <span className="hint">Starts the daemon if it is not running.</span>
        </div>
      )}
    </section>
  );
}

function StatusBody({ state, now }: { state: ConnectionState; now: number }) {
  switch (state.status) {
    case 'connecting':
      return (
        <p className="muted">
          {state.autoStart ? 'Connecting to the daemon (starting it if needed)…' : 'Trying to reconnect…'}
          {state.attempt > 1 && ` Attempt ${state.attempt}.`}
        </p>
      );
    case 'connected':
      return (
        <dl className="facts">
          <dt>Server version</dt>
          <dd data-testid="server-version">{state.hello.serverVersion}</dd>
          <dt>Protocol</dt>
          <dd>v{state.hello.protocolVersion}</dd>
          <dt>Bridge</dt>
          <dd>
            {state.transport}
            {state.daemonStarted && <span className="muted note">daemon started by the Inspector</span>}
          </dd>
          <dt>Drivers</dt>
          <dd>
            <DriverStatusList statuses={driverStatusesOf(state.hello)} />
          </dd>
          <dt>Capabilities</dt>
          <dd>
            <Chips items={state.hello.capabilities} />
          </dd>
        </dl>
      );
    case 'disconnected': {
      const seconds = state.nextRetryAt === undefined ? undefined : Math.max(0, Math.ceil((state.nextRetryAt - now) / 1000));
      return (
        <>
          <p className="error-text">{state.reason}</p>
          {seconds !== undefined && <p className="muted">Retrying in {seconds} s (without starting the daemon).</p>}
        </>
      );
    }
    case 'incompatible':
      return (
        <>
          <p className="error-text">{state.reason}</p>
          <p className="muted">Server version {state.hello.serverVersion}</p>
        </>
      );
    case 'unavailable':
      return <p className="error-text">{state.reason}</p>;
  }
}

/**
 * Drivers with their state (SPEC-PHASE3 §3.1): ready ones as plain chips, the others marked with their state, and for
 * those the daemon's reason as a note (e.g. how to start the browser with a debugging port, or to enable the Java Access
 * Bridge). The detail of a ready driver (e.g. the CDP endpoints) is its tooltip. Drivers with something for the user to do get a hint
 * as note as well (S29b: `web` – `uix ext install` while no browser is connected, site access in the extension popup once ready).
 */
export function DriverStatusList({ statuses }: { statuses: readonly DriverStatus[] }) {
  if (statuses.length === 0) {
    return <span className="muted">none</span>;
  }
  const notes = statuses
    .map((d) => ({ tech: d.tech, text: [d.state !== 'ready' ? d.detail : undefined, driverHint(d)].filter((t) => t !== undefined && t !== '').join(' ') }))
    .filter((n) => n.text !== '');
  return (
    <span className="driver-status">
      <ul className="chips" aria-label="Driver status">
        {statuses.map((d) => {
          const text = d.state === 'ready' ? d.tech : `${d.tech} – ${d.state}`;
          // aria-label = the visible text: with only a title, Chromium names the list item after the tooltip (UIA, desktop tests).
          return (
            <li
              key={d.tech}
              className={d.state === 'ready' ? 'chip' : `chip chip-off driver-${d.state}`}
              title={`${techTitle(d.tech)}: ${d.state}${d.detail ? ` – ${d.detail}` : ''}`}
              aria-label={text}
            >
              {text}
            </li>
          );
        })}
      </ul>
      {notes.length > 0 && (
        <ul className="driver-notes" aria-label="Driver notes">
          {notes.map((n) => (
            <li key={n.tech} className="small muted">{`${n.tech}: ${n.text}`}</li>
          ))}
        </ul>
      )}
    </span>
  );
}

export function Chips({ items }: { items: readonly string[] }) {
  if (items.length === 0) {
    return <span className="muted">none</span>;
  }
  return (
    <ul className="chips">
      {items.map((item) => (
        <li key={item} className="chip">
          {item}
        </li>
      ))}
    </ul>
  );
}

function useClock(active: boolean): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!active) {
      return;
    }
    const timer = setInterval(() => {
      setNow(Date.now());
    }, 500);
    return () => {
      clearInterval(timer);
    };
  }, [active]);
  return now;
}
