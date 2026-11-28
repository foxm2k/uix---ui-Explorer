import { Crosshair, X } from 'lucide-react';
import { nodeLabel } from '../inspector/requests.ts';
import type { Workspace } from '../inspector/workspace.ts';
import { useStoreState, useStoreVersion } from './useStore.ts';

/** Bottom line: live hover while picking, otherwise the last pick message or notice. */
export function StatusBar({ workspace }: { workspace: Workspace }) {
  const pick = useStoreState(workspace.pick);
  useStoreVersion(workspace);
  const notice = workspace.currentNotice;

  if (pick.status !== 'idle') {
    return (
      <div className="statusbar picking" role="status">
        <Crosshair size={14} aria-hidden="true" />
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
            <span className="muted">Click to pick · Esc to cancel</span>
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
