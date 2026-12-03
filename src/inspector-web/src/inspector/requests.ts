import type { UixMethodMap } from '../generated/protocol.ts';
import { isRpcError } from '../rpc/errors.ts';
import type { RequestOptions } from '../rpc/jsonRpcClient.ts';

/** A typed daemon request, as offered by `ConnectionManager.request` (injectable for tests). */
export type UixRequest = <K extends keyof UixMethodMap>(
  method: K,
  params: UixMethodMap[K]['params'],
  options?: RequestOptions,
) => Promise<UixMethodMap[K]['result']>;

export type ElementErrorKind = 'stale' | 'accessDenied' | 'timeout' | 'connection' | 'notCapturable' | 'other';

/** A failed element request, classified for display (message plus what the user can do about it). */
export interface ElementError {
  kind: ElementErrorKind;
  message: string;
  hint: string | undefined;
}

export function describeElementError(error: unknown): ElementError {
  const message = error instanceof Error ? error.message : String(error);
  if (isRpcError(error, 'ElementStale')) {
    return { kind: 'stale', message, hint: 'The element no longer exists. Refresh the tree.' };
  }
  if (isRpcError(error, 'AccessDenied')) {
    return {
      kind: 'accessDenied',
      message,
      hint: 'The element belongs to a process with higher privileges (e.g. "Run as administrator"). Start the daemon elevated to inspect it.',
    };
  }
  if (isRpcError(error, 'Timeout')) {
    return { kind: 'timeout', message, hint: 'The application does not respond. Try again when it is responsive.' };
  }
  if (isRpcError(error, 'NotCapturable')) {
    return {
      kind: 'notCapturable',
      message,
      hint: 'Nothing visible to capture: scroll the element into view or bring its window to the front.',
    };
  }
  if (isRpcError(error, 'UnsupportedTech')) {
    return { kind: 'other', message, hint: 'That driver is unknown or not ready here; see the driver status at the bottom of the window.' };
  }
  if (isRpcError(error, 'ConnectionClosed')) {
    return { kind: 'connection', message, hint: 'The connection to the daemon is gone.' };
  }
  return { kind: 'other', message, hint: undefined };
}

/** `role · name` (or just the role) for labels and status lines; elements of other drivers carry their tech (`cdp · button · OK`). */
export function nodeLabel(node: { role: string; name?: string; tech?: string }): string {
  const label = node.name ? `${node.role} · ${node.name}` : node.role;
  return node.tech === undefined || node.tech === 'uia' ? label : `${node.tech} · ${label}`;
}
