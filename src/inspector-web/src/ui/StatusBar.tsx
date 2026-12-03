import { Crosshair, Pause, X } from 'lucide-react';
import { useEffect, useState } from 'react';
import { nodeLabel } from '../inspector/requests.ts';
import type { Workspace } from '../inspector/workspace.ts';
import { useStoreState, useStoreVersion } from './useStore.ts';

/** Whole seconds until `until` (re-renders every 250 ms while it is in the future). */
function useSecondsLeft(until: number | undefined): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (until === undefined) {
      return undefined;
    }
    const tick = () => {
      setNow(Date.now());
    };
    const first = setTimeout(tick, 0);
    const timer = setInterval(tick, 250);
    return () => {
      clearTimeout(first);
      clearInterval(timer);
    };
  }, [until]);
  return until === undefined ? 0 : Math.max(0, Math.ceil((until - now) / 1000));
}

/** Bottom line: live hover while picking, otherwise the last pick message or notice. */
export function StatusBar({ workspace }: { workspace: Workspace }) {
  const pick = useStoreState(workspace.pick);
  useStoreVersion(workspace);
  const notice = workspace.currentNotice;
  const secondsLeft = useSecondsLeft(pick.status === 'picking' ? pick.pausedUntil : undefined);

  if (pick.status === 'picking' && pick.pausedUntil !== undefined) {
    return (
      <div className="statusbar picking paused" role="status">
        <Pause size={14} aria-hidden="true" />
        <span className="hover-label" data-testid="pause">
          Paused (F2) · picking resumes in {secondsLeft} s
        </span>
        <span className="spacer" />
        <span className="muted">Clicks go to the app now, e.g. to open a menu · F2 restarts · Esc cancels</span>
      </div>
    );
  }

  if (pick.status !== 'idle') {
    const anchorFor = pick.anchorFor;
    return (
      <div className={`statusbar picking${anchorFor ? ' anchor' : ''}`} role="status">
        <Crosshair size={14} aria-hidden="true" />
        {anchorFor && <strong className="pick-mode">{`Picking anchor for ${anchorFor.targetLabel}`}</strong>}
        {pick.status === 'starting' ? (
          <span>Starting the picker…</span>
        ) : (
          <>
            <span className="hover-label" data-testid="hover">
              {pick.hover ? nodeLabel(pick.hover) : 'Move the mouse over an element'}
            </span>
            {pick.hover?.aid && <span className="aid">#{pick.hover.aid}</span>}
            {pick.hover?.process && <span className="muted">{pick.hover.process}</span>}
            <span className="spacer" />
            <span className="muted">
              {pick.tech ? `Preferring ${pick.tech} · ` : ''}
              {anchorFor ? 'Click the anchor (the target stays) · F2 pauses 3 s · Esc to cancel' : 'Click to pick · F2 pauses 3 s · Esc to cancel'}
            </span>
          </>
        )}
      </div>
    );
  }

  const message = notice?.text ?? pick.message;
  return (
    <div className={`statusbar${notice?.level === 'error' ? ' error' : ''}`} role="status">
      <span>{message ?? 'Ready'}</span>
      {notice?.hint && <span className="muted">{notice.hint}</span>}
      <span className="spacer" />
      {notice && (
        <button type="button" className="icon-button ghost" onClick={() => {
            workspace.dismissNotice();
          }} title="Dismiss">
          <X size={14} />
        </button>
      )}
    </div>
  );
}
