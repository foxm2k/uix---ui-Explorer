import { describe, expect, it, vi } from 'vitest';
import type { NodeSummary, RecordedStep } from '../generated/protocol.ts';
import { Workspace } from '../inspector/workspace.ts';
import { RpcError } from '../rpc/errors.ts';
import { FakeDaemon, sampleTree, settle } from '../testing/fakeDaemon.ts';
import { describeStep, EDIT_EXPORT_DELAY_MS } from './recorderStore.ts';

const ENABLED = { enabled: true, processes: ['App.exe'], modes: ['semantic' as const], techs: ['uia'], sensitiveInput: 'deny' as const };
const OK = 'window[aid="MainWindow"] >> button[aid="OkButton"]';
const NAME = 'window[aid="MainWindow"] >> edit[aid="NameBox"]';

async function setup(capabilities: string[] = ['picker', 'actions', 'recorder']) {
  const daemon = new FakeDaemon(sampleTree());
  daemon.actionPolicy = ENABLED;
  const workspace = new Workspace({
    request: daemon.request,
    onNotification: daemon.onNotification,
    hostProcessIds: () => [900],
    activateHost: () => undefined,
    capabilities: () => capabilities,
    actionPolicy: () => daemon.actionPolicy,
  });
  await workspace.onConnected();
  return { daemon, workspace, recorder: workspace.recorder };
}

const target: NodeSummary = { elementId: 'e:3', tech: 'uia', role: 'button', name: 'OK', pid: 42, isOffscreen: false };

function step(id: number, patch: Partial<RecordedStep> = {}): RecordedStep {
  return { id, kind: 'click', target, warnings: [], ...patch };
}

describe('RecorderStore (S27)', () => {
  it('records steps from notifications, takes the selector update and exports live', async () => {
    const { daemon, recorder } = await setup();
    await recorder.start();
    expect(recorder.getState().status).toBe('recording');
    expect(daemon.callsOf('recorder.start')).toHaveLength(1);

    daemon.recordStep(step(1));
    daemon.updateStep(step(1, { selector: OK, unique: true }));
    daemon.recordStep(step(2, { kind: 'type', selector: NAME, text: 'Ada' }));
    await settle();
    const steps = recorder.getState().steps;
    expect(steps.map((s) => s.step.selector)).toEqual([OK, NAME]);
    const exported = recorder.getState().export;
    expect(exported.status).toBe('done');
    expect(exported.status === 'done' && exported.code).toBe(`# python\nclick ${OK}\ntype ${NAME} "Ada"`);

    recorder.setLanguage('cli');
    await settle();
    expect(daemon.callsOf('code.export').at(-1)?.params).toMatchObject({ language: 'cli' });

    await recorder.stop();
    expect(recorder.getState().status).toBe('stopped');
    expect(recorder.getState().notice?.text).toBe('Recording stopped: 2 steps.');
  });

  it('keeps edits, deletions and order against later daemon updates', async () => {
    const { daemon, recorder } = await setup();
    await recorder.start();
    daemon.recordStep(step(1));
    daemon.recordStep(step(2, { kind: 'sendKeys', keys: 'Enter' }));
    daemon.recordStep(step(3));
    await settle();
    recorder.setSelector(1, 'window >> button[name="Mine"]');
    recorder.setKeys(2, 'Ctrl+S');
    recorder.deleteStep(3);
    recorder.moveStep(2, -1);
    daemon.updateStep(step(1, { selector: OK, unique: true }));
    daemon.updateStep(step(3, { selector: OK }));
    daemon.updateStep(step(2, { kind: 'sendKeys', keys: 'Enter', selector: NAME }));
    await recorder.stop();
    await settle();
    const steps = recorder.getState().steps.map((s) => s.step);
    expect(steps.map((s) => s.id)).toEqual([2, 1]);
    expect(steps[0]).toMatchObject({ keys: 'Ctrl+S', selector: NAME });
    expect(steps[1]).toMatchObject({ selector: 'window >> button[name="Mine"]', unique: true });
    const exported = recorder.getState().export;
    expect(exported.status === 'done' && exported.code).toBe(`# python\nsendKeys ${NAME} [Ctrl+S]\nclick window >> button[name="Mine"]`);

    // A moved step can't go past the ends.
    recorder.moveStep(2, -1);
    recorder.moveStep(1, 1);
    expect(recorder.getState().steps.map((s) => s.step.id)).toEqual([2, 1]);
  });

  it('pauses, resumes and follows the daemon state', async () => {
    const { daemon, recorder } = await setup();
    await recorder.start();
    await recorder.pause();
    expect(recorder.getState().status).toBe('paused');
    expect(daemon.recording).toBe('paused');
    await recorder.resume();
    expect(recorder.getState().status).toBe('recording');
    daemon.notify('recorder.state', { state: 'stopped', reason: 'shutdown' });
    expect(recorder.getState().status).toBe('stopped');
    expect(recorder.getState().notice?.text).toBe('The recording ended (shutdown).');
    expect(recorder.isActive).toBe(false);
  });

  it('locks pick and Execute while recording; dry runs stay possible', async () => {
    const { workspace, recorder, daemon } = await setup();
    workspace.editor.setText(OK);
    expect(workspace.actions.executeBlocked()).toBeUndefined();
    await recorder.start();
    expect(workspace.actions.executeBlocked()).toBe('Execute is locked while a recording runs (Dry run works).');
    expect(workspace.actions.dryRunBlocked()).toBeUndefined();
    await workspace.startPick();
    expect(daemon.callsOf('picker.start')).toHaveLength(0);
    expect(workspace.currentNotice?.text).toBe('Pick is locked while a recording runs.');
    await recorder.stop();
    expect(workspace.actions.executeBlocked()).toBeUndefined();
  });

  it('does not start during a pick and reports PickerBusy from the daemon', async () => {
    const { workspace, recorder, daemon } = await setup();
    await workspace.startPick();
    expect(recorder.startBlocked()).toBe('Recording waits until the pick has ended.');
    await recorder.start();
    expect(daemon.callsOf('recorder.start')).toHaveLength(0);
    await workspace.pick.cancel();
    daemon.notify('picker.cancelled', { reason: 'request' });
    await settle();

    daemon.failures.set('recorder.start', new RpcError(-32005, 'An action is being executed; recording is not possible until it ends.'));
    await recorder.start();
    expect(recorder.getState().status).toBe('idle');
    expect(recorder.getState().notice).toEqual({ level: 'error', text: 'Recording is not possible right now: An action is being executed; recording is not possible until it ends.' });
  });

  it('validates, highlights and opens a step in the editor', async () => {
    const { workspace, recorder, daemon } = await setup();
    await recorder.start();
    daemon.recordStep(step(1, { selector: OK }));
    daemon.recordStep(step(2, { selector: 'window >> button' }));
    daemon.recordStep(step(3));
    await settle();
    await recorder.check(1);
    await recorder.check(2, true);
    await recorder.check(3);
    const checks = recorder.getState().steps.map((s) => s.check);
    expect(checks[0]).toEqual({ status: 'done', count: 1, text: 'exactly one match' });
    expect(checks[1]).toMatchObject({ status: 'done' });
    expect(checks[1]?.status === 'done' && checks[1].text).toMatch(/matches \(actions need exactly one\), highlighted$/);
    expect(daemon.callsOf('selector.validate').at(-1)?.params).toMatchObject({ highlight: true });
    expect(checks[2]).toEqual({ status: 'error', text: 'The step has no selector.' });

    recorder.openInEditor(1);
    await settle();
    expect(workspace.editor.getState().text).toBe(OK);
  });

  it('a dropped connection ends the recording; steps stay', async () => {
    const { workspace, recorder, daemon } = await setup();
    await recorder.start();
    daemon.recordStep(step(1, { selector: OK }));
    workspace.onDisconnected();
    expect(recorder.getState().status).toBe('stopped');
    expect(recorder.getState().steps).toHaveLength(1);
    expect(recorder.getState().notice?.level).toBe('error');
    // Steps of a recording that ended are not appended by stray notifications.
    daemon.recordStep(step(2));
    expect(recorder.getState().steps).toHaveLength(1);
  });

  it('redacted steps carry no text and cannot get one', async () => {
    const { recorder, daemon } = await setup();
    await recorder.start();
    daemon.recordStep(step(1, { kind: 'type', selector: NAME, redacted: true, redactedReason: 'sensitive' }));
    await settle();
    recorder.setText(1, 'leak');
    await settle();
    const view = recorder.getState().steps[0];
    if (!view) {
      throw new Error('no step');
    }
    expect(view.step.text).toBeUndefined();
    expect(describeStep(view.step)).toBe('type into button · OK (redacted: sensitive)');
    const exported = recorder.getState().export;
    expect(exported.status === 'done' && exported.code).toBe(`# python\ntype ${NAME} <secret>`);
  });

  it('typing in a step field exports once after a pause, not per keystroke', async () => {
    const { daemon, recorder } = await setup();
    await recorder.start();
    daemon.recordStep(step(1, { selector: OK }));
    await settle();
    const before = daemon.callsOf('code.export').length;
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    try {
      for (const text of ['w', 'wi', 'win', 'window']) {
        recorder.setSelector(1, text);
        vi.advanceTimersByTime(EDIT_EXPORT_DELAY_MS - 50);
        await settle();
      }
      expect(daemon.callsOf('code.export')).toHaveLength(before);
      vi.advanceTimersByTime(EDIT_EXPORT_DELAY_MS);
      await settle();
      expect(daemon.callsOf('code.export')).toHaveLength(before + 1);
      const exported = recorder.getState().export;
      expect(exported.status === 'done' && exported.code).toBe('# python\nclick window');

      // A structural change exports at once and takes the pending edit along.
      recorder.setSelector(1, OK);
      recorder.setLanguage('csharp');
      await settle();
      expect(daemon.callsOf('code.export')).toHaveLength(before + 2);
      vi.advanceTimersByTime(EDIT_EXPORT_DELAY_MS * 2);
      await settle();
      expect(daemon.callsOf('code.export')).toHaveLength(before + 2);
    } finally {
      vi.useRealTimers();
    }
  });

  it('is unsupported without the capability', async () => {
    const { recorder, daemon } = await setup(['picker']);
    expect(recorder.startBlocked()).toBe('The daemon has no recorder.');
    await recorder.start();
    expect(daemon.callsOf('recorder.start')).toHaveLength(0);
  });
});
