import { describe, expect, it, vi } from 'vitest';
import type { PickerPickedNotification } from '../generated/protocol.ts';
import { CANCEL_CONFIRM_TIMEOUT_MS, PickController } from '../picker/pickController.ts';
import { PropertyLoader } from '../properties/propertyLoader.ts';
import { RpcError } from '../rpc/errors.ts';
import { FakeDaemon, sampleTree, settle, summary } from '../testing/fakeDaemon.ts';
import { Workspace } from './workspace.ts';

describe('PropertyLoader', () => {
  it('loads element.properties for the selection', async () => {
    const daemon = new FakeDaemon(sampleTree());
    const loader = new PropertyLoader(daemon.request);
    await loader.load('e:10');
    const state = loader.getState();
    expect(state.status).toBe('loaded');
    expect(state.status === 'loaded' && state.result.properties[0]).toEqual({ name: 'Name', value: 'OK', valueType: 'string' });
  });

  it('aborts the previous request on a new selection, so stale data never shows', async () => {
    const daemon = new FakeDaemon(sampleTree());
    const loader = new PropertyLoader(daemon.request);
    daemon.hold();
    const first = loader.load('e:10');
    const second = loader.load('e:11');
    const third = loader.load('e:12');
    const signals = daemon.callsOf('element.properties').map((c) => c.signal);
    expect(signals.map((s) => s?.aborted)).toEqual([true, true, false]); // → $/cancelRequest for the first two
    daemon.release();
    await Promise.all([first, second, third]);
    const state = loader.getState();
    expect(state.status === 'loaded' && state.elementId).toBe('e:12');
  });

  it('keeps the newest answer even if an older one would arrive later', async () => {
    let resolveOld: ((value: { properties: []; patterns: [] }) => void) | undefined;
    const daemon = new FakeDaemon(sampleTree());
    const loader = new PropertyLoader((method, params, options) => {
      if ((params as { elementId?: string }).elementId === 'e:10') {
        // An old request that ignores the abort and answers late.
        return new Promise((resolve) => {
          resolveOld = resolve;
        });
      }
      return daemon.request(method, params, options);
    });
    const old = loader.load('e:10');
    await loader.load('e:11');
    resolveOld?.({ properties: [], patterns: [] });
    await old;
    const state = loader.getState();
    expect(state.status === 'loaded' && state.elementId).toBe('e:11');
  });

  it.each([
    [-32002, 'stale', 'Refresh'],
    [-32004, 'accessDenied', 'administrator'],
    [-32003, 'timeout', 'respond'],
  ])('shows error %d as %s with a hint', async (code, kind, hint) => {
    const daemon = new FakeDaemon(sampleTree());
    daemon.failures.set('element.properties:e:10', new RpcError(code, 'failed'));
    const loader = new PropertyLoader(daemon.request);
    await loader.load('e:10');
    const state = loader.getState();
    expect(state.status).toBe('error');
    expect(state.status === 'error' && state.error.kind).toBe(kind);
    expect(state.status === 'error' && state.error.hint).toContain(hint);
  });

  it('clear aborts and empties', async () => {
    const daemon = new FakeDaemon(sampleTree());
    const loader = new PropertyLoader(daemon.request);
    daemon.hold();
    const pending = loader.load('e:10');
    loader.clear();
    daemon.release();
    await pending;
    expect(loader.getState()).toEqual({ status: 'idle' });
  });
});

function picked(daemon: FakeDaemon, id: string, extra: Partial<PickerPickedNotification> = {}): PickerPickedNotification {
  const generated = daemon.generated(id);
  return {
    node: summary(daemon.element(id)),
    ancestors: daemon.path(id),
    selector: generated.text,
    unique: generated.unique,
    model: generated.model,
    ...extra,
  };
}

describe('PickController', () => {
  function setup(hostPids: number[] = [900]) {
    const daemon = new FakeDaemon(sampleTree());
    const onPicked = vi.fn();
    const onFinished = vi.fn();
    const pick = new PickController({
      request: daemon.request,
      onNotification: daemon.onNotification,
      hostProcessIds: () => hostPids,
      onPicked,
      onFinished,
    });
    return { daemon, pick, onPicked, onFinished };
  }

  it('starts, follows hover and delivers the pick', async () => {
    const { daemon, pick, onPicked, onFinished } = setup();
    await pick.start();
    expect(pick.getState()).toEqual({ status: 'picking', hover: undefined, cancelling: false });
    expect(daemon.callsOf('picker.start')).toHaveLength(1);

    daemon.notify('picker.hover', { node: summary(daemon.element('e:10')) });
    const state = pick.getState();
    expect(state.status === 'picking' && state.hover?.name).toBe('OK');

    const result = picked(daemon, 'e:11');
    daemon.notify('picker.picked', result);
    expect(pick.getState()).toEqual({ status: 'idle', message: undefined });
    expect(onPicked).toHaveBeenCalledWith(result);
    expect(onFinished).toHaveBeenCalledTimes(1);
  });

  it('shows an F2 pause until its countdown ends or the next hover arrives (S8)', async () => {
    vi.useFakeTimers();
    try {
      const { daemon, pick } = setup();
      await pick.start();
      vi.setSystemTime(10_000);
      daemon.notify('picker.paused', { durationMs: 3000 });
      expect(pick.getState()).toMatchObject({ status: 'picking', pausedUntil: 13_000 });

      vi.advanceTimersByTime(2999);
      expect(pick.getState()).toMatchObject({ pausedUntil: 13_000 });
      vi.advanceTimersByTime(1);
      expect(pick.getState()).toMatchObject({ status: 'picking', pausedUntil: undefined });

      // F2 again, then a hover (the daemon resumed): the pause ends at once, the hover shows.
      daemon.notify('picker.paused', { durationMs: 3000 });
      expect(pick.getState()).toMatchObject({ pausedUntil: 16_000 });
      daemon.notify('picker.hover', { node: summary(daemon.element('e:10')) });
      const state = pick.getState();
      expect(state.status === 'picking' && [state.pausedUntil, state.hover?.name]).toEqual([undefined, 'OK']);

      // A pause notification outside a pick is ignored; the end of a pick drops the pause timer.
      daemon.notify('picker.paused', { durationMs: 3000 });
      daemon.notify('picker.cancelled', { reason: 'user' });
      vi.advanceTimersByTime(5000);
      expect(pick.getState()).toEqual({ status: 'idle', message: 'Pick cancelled (Esc).' });
      daemon.notify('picker.paused', { durationMs: 3000 });
      expect(pick.getState().status).toBe('idle');
    } finally {
      vi.useRealTimers();
    }
  });

  it('cancel asks the daemon and ends on picker.cancelled', async () => {
    const { daemon, pick, onPicked, onFinished } = setup();
    await pick.start();
    await pick.cancel();
    expect(daemon.callsOf('picker.cancel')).toHaveLength(1);
    expect(pick.getState()).toMatchObject({ status: 'picking', cancelling: true });
    await pick.cancel(); // no second request
    expect(daemon.callsOf('picker.cancel')).toHaveLength(1);

    daemon.notify('picker.cancelled', { reason: 'request' });
    expect(pick.getState()).toEqual({ status: 'idle', message: 'Pick cancelled.' });
    expect(onPicked).not.toHaveBeenCalled();
    expect(onFinished).toHaveBeenCalledTimes(1);
  });

  it('reports Esc (handled by the daemon hook) as a user cancel', async () => {
    const { daemon, pick } = setup();
    await pick.start();
    daemon.notify('picker.cancelled', { reason: 'user' });
    expect(pick.getState()).toEqual({ status: 'idle', message: 'Pick cancelled (Esc).' });
  });

  it('treats a pick inside the Inspector itself as cancel', async () => {
    const { daemon, pick, onPicked, onFinished } = setup([200]);
    await pick.start();
    daemon.notify('picker.picked', picked(daemon, 'e:10')); // pid 200 = "the Inspector"
    expect(onPicked).not.toHaveBeenCalled();
    expect(onFinished).toHaveBeenCalled();
    expect(pick.getState()).toEqual({ status: 'idle', message: 'Pick cancelled (clicked into the Inspector).' });
  });

  it('ends a cancel by itself when picker.cancelled never comes', async () => {
    vi.useFakeTimers();
    try {
      const { pick, onFinished } = setup();
      await pick.start();
      await pick.cancel();
      expect(pick.getState()).toMatchObject({ status: 'picking', cancelling: true });
      vi.advanceTimersByTime(CANCEL_CONFIRM_TIMEOUT_MS);
      expect(pick.getState()).toEqual({ status: 'idle', message: 'Pick cancelled.' });
      expect(onFinished).toHaveBeenCalledTimes(1);
    } finally {
      vi.useRealTimers();
    }
  });

  it('accepts a pick that arrives while the start response is still on its way', async () => {
    const { daemon, pick, onPicked } = setup();
    daemon.hold();
    const starting = pick.start();
    expect(pick.getState().status).toBe('starting');
    const result = picked(daemon, 'e:10');
    daemon.notify('picker.picked', result);
    daemon.release();
    await starting;
    expect(onPicked).toHaveBeenCalledWith(result);
    expect(pick.getState().status).toBe('idle'); // not set back to "picking" by the late response
  });

  it('explains PickerBusy', async () => {
    const { daemon, pick } = setup();
    daemon.failures.set('picker.start', new RpcError(-32005, 'busy'));
    await pick.start();
    const state = pick.getState();
    expect(state.status === 'idle' && state.message).toContain('Another client');
  });

  it('ignores notifications while idle and resets on a lost connection', async () => {
    const { daemon, pick, onPicked } = setup();
    daemon.notify('picker.picked', picked(daemon, 'e:10'));
    daemon.notify('picker.hover', { node: summary(daemon.element('e:10')) });
    expect(onPicked).not.toHaveBeenCalled();
    expect(pick.getState().status).toBe('idle');

    await pick.start();
    pick.reset();
    const state = pick.getState();
    expect(state.status === 'idle' && state.message).toContain('connection');
  });
});

describe('Workspace', () => {
  function setup() {
    const daemon = new FakeDaemon(sampleTree());
    const activateHost = vi.fn();
    const workspace = new Workspace({
      request: daemon.request,
      onNotification: daemon.onNotification,
      hostProcessIds: () => [900],
      activateHost,
    });
    return { daemon, workspace, activateHost };
  }

  it('offers the fuzzy operator only with the fuzzy capability (S11)', () => {
    const { workspace } = setup();
    expect(workspace.fuzzySupported).toBe(false); // no capabilities (older daemon, tests)
    let capabilities: string[] = ['selectors'];
    const daemon = new FakeDaemon(sampleTree());
    const connected = new Workspace({
      request: daemon.request,
      onNotification: daemon.onNotification,
      hostProcessIds: () => [],
      activateHost: () => undefined,
      capabilities: () => capabilities,
    });
    expect(connected.fuzzySupported).toBe(false);
    capabilities = ['selectors', 'fuzzy'];
    expect(connected.fuzzySupported).toBe(true);
  });

  it('loads the tree on connect and properties on selection', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    expect(workspace.tree.roots).toEqual(['e:1']);
    await workspace.tree.expand('e:1');
    workspace.select('e:2');
    await settle();
    const state = workspace.properties.getState();
    expect(state.status === 'loaded' && state.elementId).toBe('e:2');
    expect(daemon.callsOf('element.properties')).toHaveLength(1);
  });

  it('applies a pick: reveal, select, properties, selector in editor and panel, window to the front', async () => {
    const { daemon, workspace, activateHost } = setup();
    await workspace.onConnected();
    await workspace.pick.start();
    daemon.notify('picker.picked', picked(daemon, 'e:11'));
    await settle(60);

    expect(workspace.tree.selectedId).toBe('e:11');
    expect(workspace.tree.node('e:2')?.expanded).toBe(true);
    expect(workspace.tree.scrollTarget.id).toBe('e:11');
    const state = workspace.properties.getState();
    expect(state.status === 'loaded' && state.elementId).toBe('e:11');
    const editor = workspace.editor.getState();
    expect(editor.text).toBe('window[aid="MainWindow"] > button[aid="CancelButton"]');
    expect(editor.model).toMatchObject({ target: { elementId: 'e:11', label: 'button · Cancel' }, sync: 'synced', unique: true, selected: 1 });
    expect(editor.model?.model).toEqual(picked(daemon, 'e:11').model); // AK7: the panel is exactly the generated state
    expect(activateHost).toHaveBeenCalledTimes(1);
    expect(daemon.callsOf('tree.ancestors')).toHaveLength(0); // control view: the pick's own path is used
  });

  it('uses tree.ancestors for the raw view', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    await workspace.tree.setView('raw');
    await workspace.pick.start();
    daemon.notify('picker.picked', picked(daemon, 'e:10'));
    await settle(80);
    expect(daemon.callsOf('tree.ancestors')[0]?.params).toEqual({ elementId: 'e:10', view: 'raw' });
    expect(workspace.tree.selectedId).toBe('e:10');
    expect(workspace.tree.node('e:3')?.expanded).toBe(true); // the raw-only pane is part of the raw path
  });

  it('says so when the selector could not be generated', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    await workspace.pick.start();
    const { node, ancestors } = picked(daemon, 'e:10');
    daemon.notify('picker.picked', { node, ancestors });
    await settle(60);
    expect(workspace.currentNotice?.text).toContain('could not be generated');
    expect(workspace.currentNotice?.text).toContain('Generate selector');
    expect(workspace.editor.getState().model?.target.elementId).toBe('e:10'); // generated again with the full budget
  });

  // Regression (review): editor and panel kept describing the previous element ("in sync").
  it('a later pick without selector replaces the previous selector and generates it again', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    await workspace.pick.start();
    daemon.notify('picker.picked', picked(daemon, 'e:11'));
    await settle(60);
    expect(workspace.editor.getState().model?.target.elementId).toBe('e:11');

    await workspace.pick.start();
    const { node, ancestors } = picked(daemon, 'e:10');
    daemon.notify('picker.picked', { node, ancestors });
    expect(workspace.editor.getState()).toMatchObject({ text: '', model: undefined, generating: { elementId: 'e:10' } });
    await settle(80);
    expect(daemon.callsOf('selector.generate').at(-1)?.params).toEqual({ elementId: 'e:10' });
    expect(workspace.editor.getState().model).toMatchObject({ target: { elementId: 'e:10' }, sync: 'synced' });
    expect(workspace.editor.getState().text).toBe('window[aid="MainWindow"] > button[aid="OkButton"]');
  });

  it('highlights the selected element and reports a stale one with a hint', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    await workspace.tree.expand('e:1');
    workspace.select('e:5');
    await workspace.highlightSelected();
    expect(daemon.callsOf('highlight.show')[0]?.params).toEqual({ targets: [{ elementId: 'e:5' }] });
    expect(workspace.currentNotice?.level).toBe('info');

    daemon.failures.set('e:5', new RpcError(-32002, 'Unknown or expired elementId'));
    await workspace.highlightSelected();
    expect(workspace.currentNotice).toMatchObject({ level: 'error' });
    expect(workspace.currentNotice?.hint).toContain('Refresh');
  });

  // Regression (desktop E2E): the highlight notice hid the "Pick cancelled." message of a later pick.
  // Regression (review): the panel must follow the selection, also when the user clicks during a reveal.
  it('keeps the property panel on the selected element', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    await workspace.tree.expand('e:1');
    workspace.select('e:2');
    await settle();
    workspace.select('e:2'); // clicking the selected row again does not reload
    expect(daemon.callsOf('element.properties')).toHaveLength(1);

    await workspace.pick.start();
    daemon.hold();
    daemon.notify('picker.picked', picked(daemon, 'e:11'));
    daemon.release();
    workspace.select('e:5'); // the user clicks elsewhere while the path is being revealed
    await settle(80);
    const state = workspace.properties.getState();
    expect(state.status !== 'idle' && state.elementId).toBe(workspace.tree.selectedId);
  });

  it('re-reveals the selection after a view switch', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    await workspace.tree.reveal(daemon.path('e:10'));
    workspace.select('e:10');
    await settle();
    await workspace.setView('raw');
    await settle(40);
    expect(workspace.tree.view).toBe('raw');
    expect(workspace.tree.selectedId).toBe('e:10');
    expect(workspace.tree.node('e:3')?.expanded).toBe(true); // the raw-only pane on the way to e:10
    const state = workspace.properties.getState();
    expect(state.status === 'loaded' && state.elementId).toBe('e:10');
  });

  it('clears an older notice when a new pick starts', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    workspace.select('e:1');
    await workspace.highlightSelected();
    expect(workspace.currentNotice).toBeDefined();
    await workspace.startPick();
    expect(workspace.currentNotice).toBeUndefined();
    daemon.notify('picker.cancelled', { reason: 'request' });
    const state = workspace.pick.getState();
    expect(state.status === 'idle' && state.message).toBe('Pick cancelled.');
  });

  it('generates a selector for the tree selection (no pick needed)', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    await workspace.tree.reveal(daemon.path('e:10'));
    await workspace.generateForSelection();
    expect(daemon.callsOf('selector.generate')[0]?.params).toEqual({ elementId: 'e:10' });
    const editor = workspace.editor.getState();
    expect(editor.text).toBe('window[aid="MainWindow"] > button[aid="OkButton"]');
    expect(editor.model).toMatchObject({ target: { elementId: 'e:10', label: 'button · OK' }, sync: 'synced' });
  });

  it('explains why the desktop root has no selector', async () => {
    const { workspace } = setup();
    await workspace.onConnected();
    workspace.select('e:1');
    await workspace.generateForSelection();
    expect(workspace.editor.getState().generateError).toContain('root element');
    expect(workspace.editor.getState().model).toBeUndefined();
  });

  it('shows a validation match in the tree and highlights single matches or all of them', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    workspace.editor.setText('window >> button');
    await workspace.editor.validate();
    await workspace.revealElement('e:11');
    expect(workspace.tree.selectedId).toBe('e:11');
    expect(workspace.tree.node('e:2')?.expanded).toBe(true);
    await settle();
    const props = workspace.properties.getState();
    expect(props.status === 'loaded' && props.elementId).toBe('e:11');

    await workspace.highlightElement('e:11', 'button · Cancel');
    expect(daemon.callsOf('highlight.show').at(-1)?.params).toEqual({ targets: [{ elementId: 'e:11' }] });
    await workspace.highlightMatches();
    expect(daemon.callsOf('highlight.show').at(-1)?.params).toEqual({ targets: [{ elementId: 'e:10' }, { elementId: 'e:11' }] });
    expect(workspace.currentNotice?.text).toBe('Highlighted 2 matches.');

    daemon.failures.set('tree.ancestors:e:11', new RpcError(-32002, 'gone'));
    await workspace.revealElement('e:11');
    expect(workspace.currentNotice).toMatchObject({ level: 'error' });
  });

  it('forgets everything on disconnect', async () => {
    const { daemon, workspace } = setup();
    await workspace.onConnected();
    workspace.select('e:1');
    workspace.editor.load({ elementId: 'e:10', label: 'button · OK' }, daemon.generated('e:10'));
    await workspace.pick.start();
    workspace.onDisconnected();
    expect(workspace.editor.getState()).toMatchObject({ model: undefined, validate: { status: 'idle' } });
    expect(workspace.editor.getState().text).toBe('window[aid="MainWindow"] > button[aid="OkButton"]'); // the text stays
    expect(workspace.tree.roots).toEqual([]);
    expect(workspace.tree.selectedId).toBeUndefined();
    expect(workspace.properties.getState()).toEqual({ status: 'idle' });
    expect(workspace.pick.getState().status).toBe('idle');
  });
});
