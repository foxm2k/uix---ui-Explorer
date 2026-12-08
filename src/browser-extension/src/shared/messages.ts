import type { ActButton, ActResult, BridgeMetrics, BridgeNode, DomStateResult } from '../generated/bridge.ts';

/**
 * Messages from the service worker to the content scripts of one tab (extension-internal, `tabs.sendMessage` addressed to one
 * document). Content scripts accept nothing else and nothing from other senders (invariant 24).
 */
export type ContentRequest =
  /** Frame handshake, step 1: a fresh one-time token per frame element, posted into its child window; answers the tokens. */
  | { uix: 'link'; handshake: string }
  /** Frame handshake, step 3: which tokens the browser confirmed for which child frame (`sender.frameId`). */
  | { uix: 'bind'; handshake: string; links: FrameLink[] }
  | { uix: 'snapshot'; maxNodes: number }
  | { uix: 'hitTest'; x: number; y: number }
  /** Pure read: the state of one node (no focus, no scroll). */
  | { uix: 'state'; index: number }
  /** S29a, only after the service worker checked `daemon.hello.actions`, the documents and the URLs. */
  | ActRequest;

export type ActRequest =
  | { uix: 'act'; action: 'click'; index: number; button: ActButton; clickCount: number; ctrl: boolean; shift: boolean; alt: boolean; offsetX?: number; offsetY?: number }
  | { uix: 'act'; action: 'type'; index: number; text: string; replace: boolean; sensitive: boolean }
  | { uix: 'act'; action: 'select'; index: number; additive: boolean }
  | { uix: 'act'; action: 'focus'; index: number }
  | { uix: 'act'; action: 'scroll'; index: number };

export interface FrameLink {
  token: string;
  frameId: number;
}

export interface LinkReply {
  tokens: string[];
}

export interface SnapshotReply {
  url: string;
  metrics: BridgeMetrics;
  nodes: BridgeNode[];
  truncated: boolean;
}

/** Hit test in one frame: an element, a child frame to continue in (point in its viewport), or nothing. */
export type HitReply = { kind: 'element'; index: number } | { kind: 'frame'; frameId: number; x: number; y: number } | { kind: 'none' };

export type StateReply = DomStateResult;

export type ActReply = ActResult;

/**
 * Content script → service worker (`runtime.sendMessage`): a frame reports the handshake token its parent posted into it. The
 * service worker takes the frame's identity from `sender.frameId`/`sender.documentId` (set by the browser, not by the page).
 */
export interface FrameTokenReport {
  uix: 'frameToken';
  token: string;
}

/** Popup → service worker. */
export type PopupRequest = { uix: 'status' };

export interface PopupStatus {
  state: 'connected' | 'waitingForDaemon' | 'disconnected';
  detail: string;
  version: string;
}

const kinds = new Set(['link', 'bind', 'snapshot', 'hitTest', 'state', 'act']);
const actions = new Set(['click', 'type', 'select', 'focus', 'scroll']);

/** Narrows an unknown message to a content request (shape only; values are checked by the handlers). */
export function isContentRequest(message: unknown): message is ContentRequest {
  if (typeof message !== 'object' || message === null || !('uix' in message) || typeof message.uix !== 'string' || !kinds.has(message.uix)) {
    return false;
  }

  return message.uix !== 'act' || ('action' in message && typeof message.action === 'string' && actions.has(message.action));
}

/** A token as the content script creates it: 32 lower-case hex digits from `crypto.getRandomValues` (also in insecure contexts). */
export const TokenPattern = /^[0-9a-f]{32}$/;

export function isFrameTokenReport(message: unknown): message is FrameTokenReport {
  return (
    typeof message === 'object' &&
    message !== null &&
    'uix' in message &&
    message.uix === 'frameToken' &&
    'token' in message &&
    typeof message.token === 'string' &&
    TokenPattern.test(message.token)
  );
}
