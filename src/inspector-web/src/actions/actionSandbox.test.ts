// S23 (SPEC-PHASE4 §11, AK-I1): the "Test action" logic against the fake daemon – dry run on a read-only daemon, execution on an
// enabled one, in-flight lock and cancel, picker lock, target fixed at the start, error data and redaction of the typed text.
import { describe, expect, it } from 'vitest';
import type { ActionPolicyInfo } from '../generated/protocol.ts';
import { Workspace } from '../inspector/workspace.ts';
import { RpcError } from '../rpc/errors.ts';
import type { RequestOptions } from '../rpc/jsonRpcClient.ts';
import { FakeDaemon, sampleTree, settle } from '../testing/fakeDaemon.ts';
import { CLIENT_GRACE_MS } from './actionSandbox.ts';
import { describeActionError, describePolicy, describeResult, redact, START_COMMAND, warningText } from './actionText.ts';

const ENABLED: ActionPolicyInfo = {
  enabled: true,
  processes: ['Uix.TestApp.Wpf.exe'],
  modes: ['semantic'],
  techs: ['uia', 'cdp', 'msaa', 'java'],
  sensitiveInput: 'deny',
};
const SECRET = 'Pa55-w0rd-S3cret';
const OK = 'window[aid="MainWindow"] >> button[aid="OkButton"]';

async function setup(options: { enabled?: boolean; capabilities?: string[] } = {}) {
  const daemon = new FakeDaemon(sampleTree());
  if (options.enabled === true) {
    daemon.actionPolicy = ENABLED;
  }
  const workspace = new Workspace({
    request: daemon.request,
    onNotification: daemon.onNotification,
    hostProcessIds: () => [900],
    activateHost: () => undefined,
    capabilities: () => options.capabilities ?? ['picker', 'actions'],
    actionPolicy: () => daemon.actionPolicy,
  });
  await workspace.onConnected();
  return { daemon, workspace, sandbox: workspace.actions };
}

function lastParams(daemon: FakeDaemon, method: Parameters<FakeDaemon['callsOf']>[0]): Record<string, unknown> {
  const call = daemon.callsOf(method).at(-1);
  if (!call) {
    throw new Error(`no ${method} call`);
  }
  return call.params as Record<string, unknown>;
}

describe('ActionSandbox on a read-only daemon (S23, AK-I1)', () => {
  it('blocks Execute with the reason and runs a dry run that reports actionsDisabled', async () => {
    const { daemon, workspace, sandbox } = await setup();
    workspace.editor.setText(OK);
    expect(workspace.actionsSupported).toBe(true);
    expect(sandbox.executeBlocked()).toBe('Execute is off: the daemon is read-only (Dry run works).');
    expect(sandbox.dryRunBlocked()).toBeUndefined();

    await sandbox.run(true);
    expect(lastParams(daemon, 'action.click')).toEqual({ selector: OK, timeoutMs: 5000, mode: 'auto', dryRun: true, button: 'left', clickCount: 1 });
    const run = sandbox.getState().run;
    expect(run.status).toBe('done');
    if (run.status !== 'done') {
      return;
    }
    expect(run.result.policy).toBe('actionsDisabled');
    expect(run.result.executed).toBe(false);
    const view = describeResult('click', run.result);
    expect(view.headline).toBe('Dry run of click – nothing was done');
    expect(view.policy).toBe('Policy: actionsDisabled – the real action would be refused');
    expect(view.policyHint).toContain(START_COMMAND);
    expect(view.checks.map((c) => c.text)).toEqual(['unique: ok', 'enabled: ok']);

    // Execute stays a no-op even if called directly: nothing reaches the daemon.
    const calls = daemon.callsOf('action.click').length;
    await sandbox.run(false);
    expect(daemon.callsOf('action.click')).toHaveLength(calls);
    expect(daemon.executed).toEqual([]);
  });

  it('describes the policy for the status line', () => {
    expect(describePolicy(undefined)).toMatchObject({ enabled: false, badge: 'Read-only daemon' });
    expect(describePolicy({ ...ENABLED, enabled: false }).detail).toContain(START_COMMAND);
    expect(describePolicy({ ...ENABLED, modes: ['semantic', 'hardware'] })).toEqual({
      enabled: true,
      badge: 'Actions enabled',
      detail: 'Actions enabled for Uix.TestApp.Wpf.exe · modes semantic, hardware · techs uia, cdp, msaa, java · sensitive input deny',
    });
  });

  it('shows ActionsDisabled with the start command if an execution is refused anyway (policy changed under the Inspector)', async () => {
    const { daemon, workspace, sandbox } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    daemon.actionPolicy = { ...ENABLED, enabled: true };
    daemon.failures.set('action.click', new RpcError(-32009, 'Actions are disabled.'));
    await sandbox.run(false);
    const run = sandbox.getState().run;
    expect(run.status === 'failed' && run.error).toMatchObject({ name: 'ActionsDisabled', hint: expect.stringContaining(START_COMMAND) as unknown });
  });
});

describe('ActionSandbox on an enabled daemon (S23, AK-I1)', () => {
  it('sends each action with its parameters as dry run and for real', async () => {
    const { daemon, workspace, sandbox } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    expect(sandbox.executeBlocked()).toBeUndefined();

    sandbox.update({ kind: 'click', button: 'right', double: true, mode: 'hardware' });
    await sandbox.run(true);
    expect(lastParams(daemon, 'action.click')).toMatchObject({ dryRun: true, button: 'right', clickCount: 2, mode: 'hardware' });
    await sandbox.run(false);
    expect(lastParams(daemon, 'action.click')).toMatchObject({ dryRun: false, button: 'right', clickCount: 2 });

    sandbox.update({ kind: 'invoke' });
    expect(sandbox.getState().form.mode).toBe('auto'); // invoke has no hardware way (§5.5)
    expect(sandbox.modes()).toEqual(['auto', 'semantic']);
    await sandbox.run(false);
    expect(lastParams(daemon, 'action.invoke')).toEqual({ selector: OK, timeoutMs: 5000, mode: 'auto', dryRun: false });

    sandbox.update({ kind: 'focus', target: 'selection' });
    await workspace.revealElement('e:11');
    await sandbox.run(false);
    expect(lastParams(daemon, 'action.focus')).toEqual({ elementId: 'e:11', timeoutMs: 5000, mode: 'auto', dryRun: false });
    const focus = sandbox.getState().run;
    expect(focus.status === 'done' && describeResult('focus', focus.result).headline).toBe('Focus executed · verified');

    sandbox.update({ kind: 'type', target: 'selector', text: SECRET, replace: false, sensitive: true, timeoutMs: 0 });
    await sandbox.run(false);
    expect(lastParams(daemon, 'action.type')).toEqual({ selector: OK, timeoutMs: 0, mode: 'auto', dryRun: false, text: SECRET, replace: false, sensitive: true });

    sandbox.update({ kind: 'sendKeys', keys: '  Ctrl+A Tab*2  ' });
    await sandbox.run(false);
    expect(lastParams(daemon, 'action.sendKeys')).toMatchObject({ keys: 'Ctrl+A Tab*2' });

    sandbox.update({ kind: 'select', selectHow: 'text', itemText: 'Beta', additive: true });
    await sandbox.run(false);
    expect(lastParams(daemon, 'action.select')).toMatchObject({ itemText: 'Beta', additive: true });
    expect(lastParams(daemon, 'action.select')).not.toHaveProperty('itemNth');
    sandbox.update({ selectHow: 'nth', itemNth: 2, additive: false });
    await sandbox.run(false);
    expect(lastParams(daemon, 'action.select')).toMatchObject({ itemNth: 2, additive: false });
    expect(lastParams(daemon, 'action.select')).not.toHaveProperty('itemText');
    sandbox.update({ selectHow: 'item' });
    await sandbox.run(false);
    expect(lastParams(daemon, 'action.select')).not.toHaveProperty('itemText');
    expect(lastParams(daemon, 'action.select')).not.toHaveProperty('itemNth');

    expect(daemon.executed.map((e) => e.method)).toEqual([
      'action.click',
      'action.invoke',
      'action.focus',
      'action.type',
      'action.sendKeys',
      'action.select',
      'action.select',
      'action.select',
    ]);
  });

  it('needs a target and valid parameters', async () => {
    const { workspace, sandbox } = await setup({ enabled: true });
    expect(sandbox.dryRunBlocked()).toContain('Type a selector in the editor first');
    sandbox.update({ target: 'selection' });
    expect(sandbox.executeBlocked()).toBe('Select an element in the tree first.');
    await workspace.revealElement('e:10');
    expect(sandbox.executeBlocked()).toBeUndefined();
    sandbox.update({ kind: 'type' });
    expect(sandbox.dryRunBlocked()).toBe('Enter the text to type.');
    sandbox.update({ kind: 'sendKeys', keys: ' ' });
    expect(sandbox.dryRunBlocked()).toContain('Enter the keys');
    sandbox.update({ kind: 'select', selectHow: 'text', itemText: '' });
    expect(sandbox.dryRunBlocked()).toContain('item text');
    sandbox.update({ selectHow: 'nth', itemNth: 0 });
    expect(sandbox.dryRunBlocked()).toBe('The item position starts at 1.');
    sandbox.update({ kind: 'click', timeoutMs: 60001 });
    expect(sandbox.dryRunBlocked()).toBe('The timeout must be 0–60000 ms.');
    sandbox.update({ timeoutMs: Number.NaN });
    expect(sandbox.dryRunBlocked()).toBe('The timeout must be 0–60000 ms.');
  });

  it('runs one action at a time and cancels with $/cancelRequest', async () => {
    const { daemon, workspace, sandbox } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    daemon.hold();
    const pending = sandbox.run(false);
    expect(sandbox.getState().run).toMatchObject({ status: 'running', kind: 'click', dryRun: false });
    expect(sandbox.dryRunBlocked()).toBe('An action is running.');
    expect(sandbox.executeBlocked()).toBe('An action is running.');
    await sandbox.run(true); // ignored: in flight
    expect(daemon.callsOf('action.click')).toHaveLength(1);

    sandbox.cancel();
    expect(daemon.callsOf('action.click')[0]?.signal?.aborted).toBe(true); // → $/cancelRequest
    expect(sandbox.getState().run.status).toBe('cancelled');
    daemon.release();
    await pending;
    await settle();
    expect(sandbox.getState().run.status).toBe('cancelled'); // a late answer does not override the cancel
    expect(daemon.executed).toEqual([]);
    expect(sandbox.executeBlocked()).toBeUndefined();
  });

  it('gives the client the daemon wait plus a grace period (and time for long texts)', async () => {
    const { daemon, workspace } = await setup({ enabled: true });
    const seen: (RequestOptions | undefined)[] = [];
    const spy = new Workspace({
      request: (method, params, options) => {
        seen.push(options);
        return daemon.request(method, params, options);
      },
      onNotification: daemon.onNotification,
      hostProcessIds: () => [],
      activateHost: () => undefined,
      capabilities: () => ['actions'],
      actionPolicy: () => ENABLED,
    });
    spy.editor.setText(OK);
    spy.actions.update({ timeoutMs: 1000 });
    await spy.actions.run(true);
    spy.actions.update({ kind: 'type', text: 'x'.repeat(200) });
    await spy.actions.run(true);
    const actions = seen.filter((o) => o?.signal !== undefined && o.timeoutMs !== undefined);
    expect(actions.map((o) => o?.timeoutMs)).toEqual([1000 + CLIENT_GRACE_MS, 1000 + CLIENT_GRACE_MS + 1000]);
    workspace.actions.dispose();
  });

  it('never executes while a pick runs (invariant 20); a dry run still works', async () => {
    const { daemon, workspace, sandbox } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    await workspace.startPick();
    expect(workspace.pick.isActive).toBe(true);
    expect(sandbox.executeBlocked()).toBe('Execute waits until the pick has ended.');
    await sandbox.run(false);
    expect(daemon.callsOf('action.click')).toHaveLength(0);
    await sandbox.run(true);
    expect(daemon.callsOf('action.click')).toHaveLength(1);

    daemon.notify('picker.cancelled', { reason: 'user' });
    expect(sandbox.executeBlocked()).toBeUndefined();
    await sandbox.run(false);
    expect(daemon.executed).toHaveLength(1);
  });

  it('keeps the target of a running action when the selection changes', async () => {
    const { daemon, workspace, sandbox } = await setup({ enabled: true });
    sandbox.update({ kind: 'invoke', target: 'selection' });
    await workspace.revealElement('e:10');
    daemon.hold();
    const pending = sandbox.run(false);
    workspace.select('e:11');
    workspace.editor.setText('window >> button');
    daemon.release();
    await pending;
    expect(lastParams(daemon, 'action.invoke').elementId).toBe('e:10');
    const run = sandbox.getState().run;
    expect(run.status).toBe('done');
    expect(run.status === 'done' && run.target).toEqual({ elementId: 'e:10', label: 'button · OK' });
    expect(run.status === 'done' && run.result.target.elementId).toBe('e:10');
    expect(daemon.executed.map((e) => e.params.elementId)).toEqual(['e:10']);
  });

  it('keeps "unknown whether it ran" across a reconnect when the connection dropped during Execute (review S23)', async () => {
    const { daemon, workspace, sandbox } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    daemon.failures.set('action.click', new RpcError(-31902, 'Connection closed.', { data: { reason: 'driverError', matches: [{ elementId: 'e:10', role: 'button' }] } }));
    await sandbox.run(false);
    await workspace.onConnected(); // the reconnect after the drop
    const run = sandbox.getState().run;
    expect(run.status).toBe('failed');
    expect(run.status === 'failed' && run.error.hint).toContain('whether the action ran is unknown');
    expect(run.status === 'failed' && run.error.matches).toEqual([]); // element ids of the old daemon are gone

    // Still in flight when the workspace reconnects: reported the same way, and a late answer changes nothing.
    daemon.failures.delete('action.click');
    daemon.hold();
    const pending = sandbox.run(false);
    const reconnected = workspace.onConnected(); // its tree reload is held as well
    const lost = sandbox.getState().run;
    expect(lost.status === 'failed' && lost.error).toMatchObject({ name: 'ConnectionClosed', hint: expect.stringContaining('audit log') as unknown });
    daemon.release();
    await Promise.all([pending, reconnected]);
    expect(sandbox.getState().run.status).toBe('failed');
  });

  it('redacts a result with the text of its own run, not with a later edit (review S23)', async () => {
    const { workspace, sandbox } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    sandbox.update({ kind: 'type', text: SECRET });
    await sandbox.run(true);
    sandbox.update({ text: 'something else' });
    const run = sandbox.getState().run;
    expect(run.status === 'done' && run.view.headline).toBe('Dry run of type – nothing was done');
    expect(JSON.stringify(run.status === 'done' ? run.view : undefined)).not.toContain(SECRET);
  });

  it('a reconnect drops the result of the earlier daemon', async () => {
    const { workspace, sandbox } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    await sandbox.run(true);
    expect(sandbox.getState().run.status).toBe('done');
    await workspace.onConnected();
    expect(sandbox.getState().run.status).toBe('idle');
  });
});

describe('action errors (S23)', () => {
  it.each([
    [new RpcError(-32010, 'Denied.', { data: { reason: 'sensitiveTarget' } }), 'ActionDenied', 'sensitiveTarget', '--allow-sensitive-input'],
    [new RpcError(-32010, 'Denied.', { data: { reason: 'notAllowlisted', process: 'notepad.exe' } }), 'ActionDenied', 'notAllowlisted · notepad.exe', 'allowlist'],
    [new RpcError(-32010, 'Denied.', { data: { reason: 'okCodeNotAllowed', process: 'saplogon.exe' } }), 'ActionDenied', 'okCodeNotAllowed · saplogon.exe', 'actions.sap.allowOkCode'],
    [new RpcError(-32011, 'Covered.', { data: { reason: 'occluded', waitedMs: 5000, unmet: ['receivesEvents'] } }), 'NotActionable', 'occluded · waited 5000 ms · unmet: receivesEvents', 'the Inspector itself'],
    [new RpcError(-32012, 'Stopped.', { data: { reason: 'userInput', partial: true } }), 'ActionFailed', 'userInput · partly done', 'nothing more was sent'],
    [new RpcError(-32012, 'Failed.', { data: { reason: 'cancelled', partial: true } }), 'ActionFailed', 'cancelled · partly done', 'cancelled'],
    [new RpcError(-32005, 'Busy.'), 'PickerBusy', '', 'pick'],
    [new RpcError(-32002, 'Gone.'), 'ElementStale', '', 'refresh the tree'],
    [new RpcError(-32004, 'UIPI.'), 'AccessDenied', '', 'administrator'],
    [new RpcError(-31902, 'Closed.'), 'ConnectionClosed', '', 'audit log'],
  ])('describes %s', async (error, name, details, hint) => {
    const { daemon, workspace, sandbox } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    daemon.failures.set('action.click', error);
    await sandbox.run(false);
    const run = sandbox.getState().run;
    expect(run.status).toBe('failed');
    if (run.status !== 'failed') {
      return;
    }
    expect(run.error.name).toBe(name);
    expect(run.error.details).toBe(details);
    expect(run.error.hint).toContain(hint);
  });

  it('lists the matches of an ambiguous selector', async () => {
    const { workspace, sandbox } = await setup({ enabled: true });
    workspace.editor.setText('window >> button');
    sandbox.update({ timeoutMs: 0 });
    await sandbox.run(false);
    const run = sandbox.getState().run;
    expect(run.status === 'failed' && run.error).toMatchObject({ name: 'NotActionable', reason: 'ambiguous', details: 'ambiguous (2 matches) · waited 0 ms · unmet: unique' });
    expect(run.status === 'failed' && run.error.matches.map((m) => m.elementId)).toEqual(['e:10', 'e:11']);
  });

  it('never shows the typed text, even if a message contained it (invariant 19)', async () => {
    const { daemon, workspace, sandbox } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    sandbox.update({ kind: 'type', text: SECRET });
    daemon.failures.set('action.type', new RpcError(-32011, `cannot type ${SECRET} here`, { data: { reason: 'notEditable', unmet: [`editable ${SECRET}`] } }));
    await sandbox.run(false);
    const run = sandbox.getState().run;
    expect(run.status).toBe('failed');
    expect(JSON.stringify(run)).not.toContain(SECRET);
    expect(run.status === 'failed' && run.error.message).toBe(`cannot type <redacted ${String(SECRET.length)} chars> here`);

    expect(redact('ab ab', 'ab')).toBe('ab ab'); // too short to tell apart from ordinary words
    expect(describeActionError(new Error(`x ${SECRET} y`), SECRET).message).toBe(`x <redacted ${String(SECRET.length)} chars> y`);
  });

  it('a sensitive text is always masked', async () => {
    const { sandbox } = await setup({ enabled: true });
    sandbox.update({ kind: 'type', showText: true });
    expect(sandbox.getState().form.showText).toBe(true);
    sandbox.update({ sensitive: true });
    expect(sandbox.getState().form.showText).toBe(false);
    sandbox.update({ showText: true });
    expect(sandbox.getState().form.showText).toBe(false);
  });
});

describe('web actions (S29b)', () => {
  it('explains SyntheticEvents of semantic web:: results', () => {
    expect(warningText('SyntheticEvents')).toBe(
      'SyntheticEvents: the page got script events (isTrusted false) – popups, clipboard and file dialogs need mode hardware.',
    );
    expect(warningText('SomethingNew')).toBe('SomethingNew');
  });
});
