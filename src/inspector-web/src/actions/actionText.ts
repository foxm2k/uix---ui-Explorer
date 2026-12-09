import type { ActionErrorData, ActionPolicyInfo, ActionResult, NodeSummary } from '../generated/protocol.ts';
import { isRpcError, type RpcError } from '../rpc/errors.ts';
import { nodeLabel } from '../inspector/requests.ts';

/** Verbs of the six actions for status lines (`ActionKind` → text). */
export const ACTION_VERB_TEXT = {
  click: 'click',
  invoke: 'invoke',
  focus: 'focus',
  type: 'type',
  sendKeys: 'send keys',
  select: 'select',
} as const;

/** The command that starts a daemon with actions (SPEC-PHASE4 §3.2); `--replace` takes over from a running read-only daemon. */
export const START_COMMAND = 'uix daemon --allow-actions --allow-process <app.exe> --replace';

/** What the Inspector shows about the daemon's action policy (`system.hello.actionPolicy`, SPEC-PHASE4 §3.8). */
export interface PolicyView {
  enabled: boolean;
  /** Badge text: "Actions enabled" or "Read-only daemon". */
  badge: string;
  /** One line: "Actions enabled for A.exe, B.exe · modes … · techs … · sensitive input deny", or what read-only means. */
  detail: string;
}

export function describePolicy(policy: ActionPolicyInfo | undefined): PolicyView {
  if (policy?.enabled !== true) {
    return {
      enabled: false,
      badge: 'Read-only daemon',
      detail: `Read-only: Dry run checks an action without doing anything. Execute needs a daemon started with ${START_COMMAND}.`,
    };
  }
  const processes = policy.processes.length > 0 ? policy.processes.join(', ') : '(none)';
  const parts = [`Actions enabled for ${processes}`, `modes ${policy.modes.join(', ')}`];
  if (policy.techs.length > 0) {
    parts.push(`techs ${policy.techs.join(', ')}`);
  }
  parts.push(`sensitive input ${policy.sensitiveInput}`);
  return { enabled: true, badge: 'Actions enabled', detail: parts.join(' · ') };
}

/** Explanation of an `ActionErrorData.reason` or a dry run's `policy` (same vocabulary, SPEC-PHASE4 §4.4), for the Inspector. */
export function reasonHint(reason: string | undefined): string | undefined {
  switch (reason) {
    case 'actionsDisabled':
      return `The daemon is read-only. Restart it with actions enabled: ${START_COMMAND}`;
    case 'notAllowlisted':
      return 'The target process is not on the daemon’s allowlist (--allow-process).';
    case 'protectedProcess':
      return 'Uix never acts on itself, sign-in or UAC UI, and on terminals, shells, Explorer or SAP Logon only if the allowlist confirms them with “!”.';
    case 'clientIntegrity':
      return 'The Inspector runs with lower rights than the daemon.';
    case 'sensitiveTarget':
      return 'The target is a password-like field; the daemon refuses typing into it unless it was started with --allow-sensitive-input.';
    case 'modeNotAllowed':
      return 'The daemon’s policy does not allow this mode (e.g. it was started with --no-hardware); try mode semantic.';
    case 'techNotAllowed':
      return 'The daemon’s policy does not allow actions for this technology.';
    case 'originNotAllowed':
      return 'The daemon’s policy does not allow actions on this web page (allowedOrigins).';
    case 'okCodeNotAllowed':
      return 'The target is SAP’s OK-code field (a command line for transactions); the policy allows typing there only with actions.sap.allowOkCode.';
    case 'blockedChord':
      return 'This key combination is never sent (Win key, Alt+Tab, Ctrl+Esc, Ctrl+Alt+…).';
    case 'accessDenied':
      return 'The target runs with higher rights (e.g. as administrator) than the daemon or the Inspector.';
    case 'notFound':
      return 'Nothing matched within the timeout: check the selector with Validate.';
    case 'ambiguous':
      return 'More than one element matched: make the selector unique (Generate selector) or act on the selected element.';
    case 'notVisible':
      return 'The element is not on screen (minimized, scrolled out or hidden).';
    case 'notEnabled':
      return 'The element is disabled.';
    case 'notEditable':
      return 'The element does not take text input (read-only or not a text field).';
    case 'notStable':
      return 'The element kept moving.';
    case 'occluded':
      return 'Another window covers the click point – maybe the Inspector itself: move it aside and try again.';
    case 'noSemanticEquivalent':
      return 'There is no semantic way for this action on this element; mode auto or hardware may work if the policy allows it.';
    case 'unsupported':
      return 'The element does not support this action.';
    case 'invalidSelector':
      return 'Fix the selector (see the diagnostics under the editor).';
    case 'foregroundDenied':
      return 'The window could not be brought to the front for keyboard input: bring it to the front, or use mode semantic.';
    case 'userInput':
      return 'Mouse or keyboard input during the action stopped it; nothing more was sent.';
    case 'desktopLocked':
      return 'The Windows session is locked.';
    case 'pickerActive':
      return 'A pick is running; hardware input waits until it ends.';
    case 'driverError':
      return 'The driver reported an error; see the daemon log.';
    case 'cancelled':
      return 'The action was cancelled.';
    case 'verifyFailed':
      return 'The re-read did not show the expected effect.';
    default:
      return undefined;
  }
}

/** Explanation of an `ActionResult.warnings` entry. */
export function warningText(warning: string): string {
  switch (warning) {
    case 'TargetBusy':
      return 'TargetBusy: the target may not answer until the action ends (e.g. while a modal dialog is open or SAP waits for its server).';
    case 'VerifyMismatch':
      return 'VerifyMismatch: a re-read did not show the expected effect.';
    case 'TargetMayBlock':
      return 'TargetMayBlock: the semantic call may block until a dialog closes.';
    case 'ForegroundChanged':
      return 'ForegroundChanged: another window is in front now.';
    case 'SyntheticEvents':
      return 'SyntheticEvents: the page got script events (isTrusted false) – popups, clipboard and file dialogs need mode hardware.';
    default:
      return warning;
  }
}

/** `button · OK (e:42, App.exe)` – the element an action resolved to. */
export function targetLabel(node: NodeSummary): string {
  return `${nodeLabel(node)} (${node.elementId}${node.process ? `, ${node.process}` : ''})`;
}

/** A failed action, prepared for display (SPEC-PHASE4 §4.4). */
export interface ActionErrorView {
  /** Symbolic code (`NotActionable`, `ActionsDisabled`, …) or `Error`. */
  name: string;
  message: string;
  reason: string | undefined;
  hint: string | undefined;
  /** `ambiguous (2 matches) · waited 512 ms · unmet: unique` – the details of `error.data`, empty without any. */
  details: string;
  matches: readonly NodeSummary[];
}

/** The `ActionErrorData` of an action error, if it has the documented shape (`reason` is a string). */
export function actionErrorData(error: unknown): ActionErrorData | undefined {
  if (!isRpcError(error) || typeof error.data !== 'object' || error.data === null) {
    return undefined;
  }
  const data = error.data as Record<string, unknown>;
  if (typeof data.reason !== 'string') {
    return undefined;
  }
  return {
    reason: data.reason,
    ...(typeof data.count === 'number' ? { count: data.count } : {}),
    ...(typeof data.waitedMs === 'number' ? { waitedMs: data.waitedMs } : {}),
    ...(typeof data.process === 'string' ? { process: data.process } : {}),
    ...(Array.isArray(data.unmet) ? { unmet: data.unmet.filter((u): u is string => typeof u === 'string') } : {}),
    ...(typeof data.partial === 'boolean' ? { partial: data.partial } : {}),
    ...(Array.isArray(data.matches) ? { matches: data.matches.filter(isNodeSummary) } : {}),
  };
}

function isNodeSummary(value: unknown): value is NodeSummary {
  if (typeof value !== 'object' || value === null) {
    return false;
  }
  const node = value as Record<string, unknown>;
  return typeof node.elementId === 'string' && typeof node.role === 'string';
}

function codeHint(error: RpcError | undefined, reason: string | undefined): string | undefined {
  switch (error?.codeName) {
    case 'ActionsDisabled':
      return reasonHint('actionsDisabled');
    case 'AccessDenied':
      return reasonHint('accessDenied');
    case 'PickerBusy':
      return 'A pick is running; hardware actions wait until it ends.';
    case 'ElementStale':
      return 'The element no longer exists: refresh the tree, or act on the selector instead.';
    case 'Timeout':
      return 'The application does not respond. Try again when it is responsive.';
    case 'SelectorSyntax':
      return reasonHint('invalidSelector');
    case 'ClientTimeout':
      return 'The daemon did not answer in time; whether the action ran is unknown (see the audit log).';
    case 'ConnectionClosed':
      return 'The connection to the daemon is gone; whether the action ran is unknown (see the audit log).';
    default:
      return reasonHint(reason);
  }
}

/**
 * Describes a failed action. `secret` is the text of a `type` run: should a message ever contain it (the daemon never puts it
 * into one, invariant 19), it is replaced, so the Inspector never shows it outside the input field.
 */
export function describeActionError(error: unknown, secret?: string): ActionErrorView {
  const rpc = isRpcError(error) ? error : undefined;
  const data = actionErrorData(error);
  const details: string[] = [];
  if (data) {
    details.push(data.count !== undefined && (data.reason === 'ambiguous' || data.reason === 'notFound') ? `${data.reason} (${plural(data.count, 'match', 'es')})` : data.reason);
    if (data.process) {
      details.push(data.process);
    }
    if (data.waitedMs !== undefined) {
      details.push(`waited ${String(data.waitedMs)} ms`);
    }
    if (data.unmet && data.unmet.length > 0) {
      details.push(`unmet: ${data.unmet.join(', ')}`);
    }
    if (data.partial === true) {
      details.push('partly done');
    }
  }
  const message = error instanceof Error ? error.message : String(error);
  return {
    name: rpc?.codeName ?? 'Error',
    message: redact(message, secret),
    reason: data?.reason,
    hint: codeHint(rpc, data?.reason),
    details: redact(details.join(' · '), secret),
    matches: data?.matches ?? [],
  };
}

/** A succeeded action or dry run, prepared for display. */
export interface ActionResultView {
  /** `Dry run – nothing was done` / `Executed` / `Dispatched` … headline. */
  headline: string;
  /** `semantic · uia.invoke · waited 120 ms` (a dry run: what it would use). */
  plan: string;
  target: string;
  /** `Policy: allowed` or `Policy: actionsDisabled – the real action would be refused.` (dry runs only). */
  policy: string | undefined;
  policyHint: string | undefined;
  checks: readonly { text: string; passed: boolean }[];
  warnings: readonly string[];
}

export function describeResult(verb: string, result: ActionResult, secret?: string): ActionResultView {
  const plan = `${result.mode} · ${result.method} · waited ${String(result.waitedMs)} ms`;
  let headline: string;
  if (result.dryRun) {
    headline = `Dry run of ${verb} – nothing was done`;
  } else if (result.dispatched === true) {
    headline = `${capitalized(verb)} dispatched (the call had not returned after 1 s)`;
  } else {
    headline = result.executed ? `${capitalized(verb)} executed` : `${capitalized(verb)} not executed`;
  }
  if (!result.dryRun && result.verified !== undefined) {
    headline += result.verified ? ' · verified' : ' · NOT verified';
  }
  return {
    headline,
    plan: result.dryRun ? `Would use ${plan}` : plan,
    target: redact(targetLabel(result.target), secret),
    policy: result.dryRun ? (result.policy === undefined ? 'Policy: allowed' : `Policy: ${result.policy} – the real action would be refused`) : undefined,
    policyHint: result.dryRun ? reasonHint(result.policy) : undefined,
    checks: result.checks.map((c) => ({
      passed: c.passed,
      text: redact(`${c.name}: ${c.passed ? 'ok' : 'failed'}${c.detail ? ` (${c.detail})` : ''}`, secret),
    })),
    warnings: result.warnings.map((w) => redact(warningText(w), secret)),
  };
}

/** Replaces every occurrence of `secret` (the typed text) with `<redacted N chars>`; texts shorter than 3 are left alone. */
export function redact(text: string, secret: string | undefined): string {
  if (secret === undefined || secret.length < 3 || !text.includes(secret)) {
    return text;
  }
  return text.split(secret).join(`<redacted ${String(secret.length)} chars>`);
}

function plural(count: number, word: string, suffix = 's'): string {
  return `${String(count)} ${word}${count === 1 ? '' : suffix}`;
}

function capitalized(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1);
}
