import type { Diagnostic } from '../generated/protocol.ts';
import { describePosition, diagnosticHint } from '../selector/display.ts';

/** Diagnostics (daemon codes and messages) with their position in `text`. */
export function DiagnosticList({ diagnostics, text, label }: { diagnostics: readonly Diagnostic[]; text: string; label: string }) {
  if (diagnostics.length === 0) {
    return null;
  }
  return (
    <ul className="diagnostics" aria-label={label} aria-live="polite">
      {diagnostics.map((d) => {
        const hint = diagnosticHint(d.code);
        return (
          <li key={`${d.code}|${String(d.start)}|${String(d.end)}|${d.message}`} className={`diagnostic ${d.severity}`}>
            <span className="diagnostic-code">{d.code}</span>
            {d.end > 0 || d.start > 0 ? <span className="muted">{describePosition(text, d.start)}</span> : null}
            <span>
              {d.message}
              {hint && <span className="diagnostic-hint"> {hint}</span>}
            </span>
          </li>
        );
      })}
    </ul>
  );
}
