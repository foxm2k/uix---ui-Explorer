// S23: the rendered "Test action" panel (static markup): hidden without the capability, read-only status with the start command
// and a disabled Execute, the enabled policy, the masked text field, dry-run checks and policy, errors with hints and matches,
// and the typed text nowhere outside its input field (invariant 19).
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { ActionPolicyInfo } from '../generated/protocol.ts';
import { Workspace } from '../inspector/workspace.ts';
import { RpcError } from '../rpc/errors.ts';
import { FakeDaemon, sampleTree } from '../testing/fakeDaemon.ts';
import { ActionPanel } from './ActionPanel.tsx';
import { DetailsPane } from './DetailsPane.tsx';

const ENABLED: ActionPolicyInfo = { enabled: true, processes: ['Uix.TestApp.Wpf.exe', 'App.exe'], modes: ['semantic'], techs: [], sensitiveInput: 'deny' };
const OK = 'window[aid="MainWindow"] >> button[aid="OkButton"]';
const SECRET = 'Hidden-Pa55-xyz';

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
  return { daemon, workspace };
}

const render = (workspace: Workspace): string => renderToStaticMarkup(<ActionPanel workspace={workspace} />);

/** The markup without the value of the text input (the only place the typed text may be). */
function outsideInput(html: string): string {
  return html.replace(/<input[^>]*aria-label="Text to type"[^>]*>/, '');
}

describe('ActionPanel (S23)', () => {
  it('is absent without the actions capability', async () => {
    const { workspace } = await setup({ capabilities: ['picker'] });
    expect(render(workspace)).toBe('');
    expect(renderToStaticMarkup(<DetailsPane workspace={workspace} />)).not.toContain('Test action');
  });

  it('read-only: status with the start command, Dry run enabled, Execute disabled with the reason', async () => {
    const { workspace } = await setup();
    workspace.editor.setText(OK);
    const html = render(workspace);
    expect(html).toContain('aria-label="Test action"');
    expect(html).toContain('>Read-only daemon</span>');
    expect(html).toContain('Execute needs a daemon started with uix daemon --allow-actions --allow-process &lt;app.exe&gt; --replace.');
    expect(html).toMatch(/<button type="button" class="icon-button" title="Check the action[^"]*">.*Dry run<\/button>/);
    expect(html).toMatch(/<button type="button" class="icon-button danger" disabled="" title="Execute is off: the daemon is read-only \(Dry run works\)\.">/);
    expect(html).toContain('data-testid="execute-blocked">Execute is off: the daemon is read-only (Dry run works).</p>');
    expect(renderToStaticMarkup(<DetailsPane workspace={workspace} />)).toContain('aria-label="Test action"');
  });

  it('read-only dry run: plan, checks and the policy actionsDisabled with its hint', async () => {
    const { workspace } = await setup();
    workspace.editor.setText(OK);
    await workspace.actions.run(true);
    const html = render(workspace);
    expect(html).toContain('<strong>Dry run of click – nothing was done</strong>');
    expect(html).toContain('Target: button · OK (e:10)');
    expect(html).toContain('Would use semantic · uia.invoke · waited 0 ms');
    expect(html).toContain('Policy: actionsDisabled – the real action would be refused');
    expect(html).toContain('The daemon is read-only. Restart it with actions enabled:');
    expect(html).toContain('aria-label="Checks"');
    expect(html).toContain('<span>unique: ok</span>');
    expect(html).toContain('Highlight target');
  });

  it('enabled: policy line, Execute enabled, the executed result', async () => {
    const { workspace } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    let html = render(workspace);
    expect(html).toContain('>Actions enabled</span>');
    expect(html).toContain('Actions enabled for Uix.TestApp.Wpf.exe, App.exe · modes semantic · sensitive input deny');
    expect(html).toMatch(/<button type="button" class="icon-button danger" title="Run the action once on the target application">/);
    expect(html).not.toContain('execute-blocked');

    workspace.actions.update({ kind: 'invoke' });
    await workspace.actions.run(false);
    html = render(workspace);
    expect(html).toContain('<strong>Invoke executed</strong>');
    expect(html).toContain('semantic · uia.invoke · waited 0 ms');
    expect(html).not.toContain('Policy:'); // only dry runs report the policy
    // invoke offers no hardware mode
    expect(html).not.toContain('<option value="hardware">');
  });

  it('a running action shows Cancel and disables the form; a pick disables Execute', async () => {
    const { daemon, workspace } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    daemon.hold();
    const pending = workspace.actions.run(false);
    let html = render(workspace);
    expect(html).toContain('Cancel action');
    expect(html).toContain(`Running click on ${OK.replaceAll('"', '&quot;').replaceAll('>', '&gt;')}…`);
    expect(html).toMatch(/<fieldset class="action-form" disabled="">/);
    workspace.actions.cancel();
    daemon.release();
    await pending;
    html = render(workspace);
    expect(html).toContain('Click cancelled. If it was still waiting, nothing was done');
    expect(html).not.toContain('Cancel action');

    await workspace.startPick();
    html = render(workspace);
    expect(html).toContain('title="Execute waits until the pick has ended."');
  });

  it('errors: name, details, hint and the matches of an ambiguous selector', async () => {
    const { daemon, workspace } = await setup({ enabled: true });
    workspace.editor.setText('window >> button');
    workspace.actions.update({ timeoutMs: 0 });
    await workspace.actions.run(false);
    let html = render(workspace);
    expect(html).toContain('aria-label="Action error"');
    expect(html).toContain('Click failed: NotActionable (ambiguous (2 matches) · waited 0 ms · unmet: unique)');
    expect(html).toContain('More than one element matched');
    expect(html).toContain('<li>button · OK (e:10)</li>');
    expect(html).toContain('<li>button · Cancel (e:11)</li>');

    workspace.editor.setText(OK);
    daemon.failures.set('action.click', new RpcError(-32012, 'The window could not be activated.', { data: { reason: 'foregroundDenied', waitedMs: 12 } }));
    await workspace.actions.run(false);
    html = render(workspace);
    expect(html).toContain('Click failed: ActionFailed (foregroundDenied · waited 12 ms)');
    expect(html).toContain('bring it to the front, or use mode semantic');
  });

  it('type: the text field is masked; the text appears nowhere else (invariant 19)', async () => {
    const { daemon, workspace } = await setup({ enabled: true });
    workspace.editor.setText(OK);
    workspace.actions.update({ kind: 'type', text: SECRET });
    let html = render(workspace);
    expect(html).toMatch(/<input type="password" class="action-text" aria-label="Text to type"/);
    workspace.actions.update({ showText: true });
    expect(render(workspace)).toMatch(/<input type="text" class="action-text" aria-label="Text to type"/);
    workspace.actions.update({ sensitive: true });
    html = render(workspace);
    expect(html).toMatch(/<input type="password" class="action-text" aria-label="Text to type"/);
    expect(html).toMatch(/<input type="checkbox" disabled=""\/><span>Show text<\/span>/);

    // A dry run, an execution and a refusal: the text is only in the input.
    await workspace.actions.run(true);
    expect(outsideInput(render(workspace))).not.toContain(SECRET);
    await workspace.actions.run(false);
    html = render(workspace);
    expect(html).toContain('<strong>Type executed · verified</strong>');
    expect(outsideInput(html)).not.toContain(SECRET);
    daemon.failures.set('action.type', new RpcError(-32010, `refused ${SECRET}`, { data: { reason: 'sensitiveTarget' } }));
    await workspace.actions.run(false);
    html = render(workspace);
    expect(html).toContain('Type failed: ActionDenied (sensitiveTarget)');
    expect(html).toContain('--allow-sensitive-input');
    expect(outsideInput(html)).not.toContain(SECRET);
    expect(html).toContain(`refused &lt;redacted ${String(SECRET.length)} chars&gt;`);
  });

  it('shows that the result belongs to an element that is no longer selected', async () => {
    const { workspace } = await setup({ enabled: true });
    workspace.actions.update({ kind: 'focus', target: 'selection' });
    await workspace.revealElement('e:10');
    await workspace.actions.run(true);
    expect(render(workspace)).toContain('Target: button · OK (e:10)</p>');
    workspace.select('e:11');
    expect(render(workspace)).toContain('Target: button · OK (e:10) (no longer selected)</p>');
  });
});
