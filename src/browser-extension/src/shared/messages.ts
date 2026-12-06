import type { BridgeMetrics, BridgeNode } from '../generated/bridge.ts';

/**
 * Messages from the service worker to the content scripts of one tab (extension-internal, `tabs.sendMessage` with a frame id).
 * Content scripts accept nothing else and nothing from other senders (invariant 24).
 */
export type ContentRequest =
  | { uix: 'prepare'; nonce: string }
  | { uix: 'announce'; nonce: string; frameId: number }
  | { uix: 'snapshot'; nonce: string; maxNodes: number; expectChildren: number[] }
  | { uix: 'hitTest'; x: number; y: number };

export interface SnapshotReply {
  url: string;
  metrics: BridgeMetrics;
  nodes: BridgeNode[];
  truncated: boolean;
}

/** Hit test in one frame: an element, a child frame to continue in (point in its viewport), or nothing. */
export type HitReply = { kind: 'element'; index: number } | { kind: 'frame'; frameId: number; x: number; y: number } | { kind: 'none' };

/** Popup → service worker. */
export type PopupRequest = { uix: 'status' };

export interface PopupStatus {
  state: 'connected' | 'waitingForDaemon' | 'disconnected';
  detail: string;
  version: string;
}

const kinds = new Set(['prepare', 'announce', 'snapshot', 'hitTest']);

/** Narrows an unknown message to a content request (shape only; values are checked by the handlers). */
export function isContentRequest(message: unknown): message is ContentRequest {
  return typeof message === 'object' && message !== null && 'uix' in message && typeof message.uix === 'string' && kinds.has(message.uix);
}
