// S12b: "Pick anchor" end to end in the React-free classes (Workspace → PickController → SelectorEditor), fake daemon.
import { describe, expect, it, vi } from 'vitest';
import type { PickerPickedNotification } from '../generated/protocol.ts';
import { CANCEL_CONFIRM_TIMEOUT_MS } from '../picker/pickController.ts';
import { RpcError } from '../rpc/errors.ts';
import { FakeDaemon, formTree, settle, summary } from '../testing/fakeDaemon.ts';
import { Workspace } from './workspace.ts';

const WINDOW = 'window[aid="FormWindow"]';
const HOST_PID = 900;

function picked(daemon: FakeDaemon, id: string, pid?: number): PickerPickedNotification {
  const generated = daemon.generated(id);
  const node = summary(daemon.element(id));
  return {
    node: pid === undefined ? node : { ...node, pid },
    ancestors: daemon.path(id),
    selector: generated.text,
    unique: generated.unique,
    model: generated.model,
  };
}

/** Workspace with the form tree; the unnamed first-name field (e:31) is picked and its selector loaded. */
async function setup(capabilities: string[] = ['spatial']) {
  const daemon = new FakeDaemon(formTree());
  const activateHost = vi.fn();
  const workspace = new Workspace({
    request: daemon.request,
    onNotification: daemon.onNotification,
    hostProcessIds: () => [HOST_PID],
    activateHost,
    capabilities: () => capabilities,
  });
  await workspace.onConnected();
  await workspace.pick.start();
  daemon.notify('picker.picked', picked(daemon, 'e:31'));
  await settle(60);
  expect(workspace.editor.getState().text).toBe(`${WINDOW} > edit`);
  return { daemon, workspace, activateHost };
}

describe('Workspace: Pick anchor (S12b, AK-A2)', () => {
  it('reports the spatial capability', async () => {
    expect((await setup([])).workspace.spatialSupported).toBe(false);
    expect((await setup(['fuzzy', 'spatial'])).workspace.spatialSupported).toBe(true);
  });

  it('picks an anchor: visible anchor mode, selector.anchor, anchor in the segment, text rebuilt; the target stays', async () => {
    const { daemon, workspace, activateHost } = await setup();
    const selected = workspace.tree.selectedId;
    const properties = daemon.callsOf('element.properties').length;
    const ancestors = daemon.callsOf('tree.ancestors').length;

    await workspace.startAnchorPick(1);
    expect(daemon.callsOf('picker.start')).toHaveLength(2);
    expect(workspace.pick.getState()).toMatchObject({
      status: 'picking',
      anchorFor: { segment: 1, segmentElementId: 'e:31', targetLabel: 'edit' },
    });
    expect(workspace.pick.anchorFor?.targetLabel).toBe('edit');

    daemon.notify('picker.hover', { node: summary(daemon.element('e:30')) });
    expect(workspace.pick.getState()).toMatchObject({ status: 'picking', hover: { name: 'Vorname:' }, anchorFor: { segment: 1 } });

    daemon.notify('picker.picked', picked(daemon, 'e:30'));
    expect(workspace.pick.getState()).toEqual({ status: 'idle', message: undefined });
    await settle(60);

    expect(daemon.callsOf('selector.anchor')[0]?.params).toEqual({ elementId: 'e:31', anchorElementId: 'e:30', contextElementId: 'e:2' });
    const editor = workspace.editor.getState();
    expect(editor.text).toBe(`${WINDOW} > edit:right-of(text[name="Vorname:"])`);
    expect(editor.model).toMatchObject({ target: { elementId: 'e:31' }, sync: 'synced', anchorPick: { status: 'added', anchorLabel: 'text · Vorname:' } });
    // Not a new target: no load of the anchor's selector, no tree reveal, no properties of the anchor.
    expect(workspace.tree.selectedId).toBe(selected);
    expect(daemon.callsOf('element.properties')).toHaveLength(properties);
    expect(daemon.callsOf('tree.ancestors')).toHaveLength(ancestors);
    expect(activateHost).toHaveBeenCalledTimes(2); // the Inspector comes back to the front after each pick
  });

  it.each([
    ['Esc', 'user', 'Anchor pick cancelled (Esc). The selector is unchanged.'],
    ['the daemon shutting down', 'shutdown', 'Anchor pick ended: the daemon is shutting down. The selector is unchanged.'],
  ] as const)('cancelled by %s: editor and panel stay exactly as they were', async (_, reason, message) => {
    const { daemon, workspace } = await setup();
    const before = workspace.editor.getState();
    await workspace.startAnchorPick(1);
    daemon.notify('picker.cancelled', { reason });
    await settle(20);
    expect(workspace.pick.getState()).toEqual({ status: 'idle', message });
    expect(workspace.editor.getState()).toBe(before);
    expect(daemon.callsOf('selector.anchor')).toHaveLength(0);
  });

  it('the Cancel button ends the anchor pick without changes (also if the daemon never confirms)', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    try {
      const { daemon, workspace } = await setup();
      const before = workspace.editor.getState();
      await workspace.startAnchorPick(1);
      await workspace.pick.cancel();
      expect(daemon.callsOf('picker.cancel')).toHaveLength(1);
      vi.advanceTimersByTime(CANCEL_CONFIRM_TIMEOUT_MS); // (also fires the load's automatic validation)
      expect(workspace.pick.getState()).toEqual({ status: 'idle', message: 'Anchor pick cancelled. The selector is unchanged.' });
      expect(workspace.editor.getState().text).toBe(before.text);
      expect(workspace.editor.getState().model?.model).toBe(before.model?.model);
      expect(daemon.callsOf('selector.anchor')).toHaveLength(0);
    } finally {
      vi.useRealTimers();
    }
  });

  it('a click into the Inspector counts as cancel: no selector.anchor, nothing changes', async () => {
    const { daemon, workspace } = await setup();
    const before = workspace.editor.getState();
    await workspace.startAnchorPick(1);
    daemon.notify('picker.picked', picked(daemon, 'e:30', HOST_PID));
    await settle(20);
    expect(workspace.pick.getState()).toEqual({ status: 'idle', message: 'Anchor pick cancelled (clicked into the Inspector). The selector is unchanged.' });
    expect(daemon.callsOf('selector.anchor')).toHaveLength(0);
    expect(workspace.editor.getState()).toBe(before);
  });

  it('picking the element itself as anchor explains the error and leaves the selector unchanged', async () => {
    const { daemon, workspace } = await setup();
    const text = workspace.editor.getState().text;
    await workspace.startAnchorPick(1);
    daemon.notify('picker.picked', picked(daemon, 'e:31'));
    await settle(40);
    expect(workspace.editor.getState().text).toBe(text);
    expect(workspace.editor.getState().model?.anchorPick).toMatchObject({ status: 'failed', message: 'The anchor is the element itself.' });
    expect(daemon.callsOf('selector.build')).toHaveLength(0);
  });

  it('picker.start failing (another client picks) says that nothing changed', async () => {
    const { daemon, workspace } = await setup();
    daemon.failures.set('picker.start', new RpcError(-32005, 'busy'));
    await workspace.startAnchorPick(1);
    expect(workspace.pick.getState()).toEqual({
      status: 'idle',
      message: 'Another client is picking right now. Try again when it is done. The selector is unchanged.',
    });
  });

  it('is refused while the panel is out of sync, during another pick, or for a segment that does not exist', async () => {
    const { daemon, workspace } = await setup();
    await workspace.startAnchorPick(7);
    workspace.editor.setText('window >> edit');
    await workspace.startAnchorPick(1);
    expect(daemon.callsOf('picker.start')).toHaveLength(1); // only the initial pick
    await workspace.editor.relink();
    await workspace.startPick();
    await workspace.startAnchorPick(1);
    expect(daemon.callsOf('picker.start')).toHaveLength(2);
    expect(workspace.pick.anchorFor).toBeUndefined();
  });

  it('a normal pick after an anchor pick replaces the target again', async () => {
    const { daemon, workspace } = await setup();
    await workspace.startAnchorPick(1);
    daemon.notify('picker.picked', picked(daemon, 'e:30'));
    await settle(60);
    await workspace.startPick();
    expect(workspace.pick.anchorFor).toBeUndefined();
    daemon.notify('picker.picked', picked(daemon, 'e:36'));
    await settle(60);
    expect(workspace.editor.getState().text).toBe(`${WINDOW} > edit[labeledby="Benutzername:"]`);
    expect(workspace.tree.selectedId).toBe('e:36');
  });

  it('a lost connection ends the anchor pick and forgets the model', async () => {
    const { workspace } = await setup();
    await workspace.startAnchorPick(1);
    workspace.onDisconnected();
    expect(workspace.pick.getState()).toEqual({ status: 'idle', message: 'Pick ended: the connection to the daemon was lost.' });
    expect(workspace.editor.getState().model).toBeUndefined();
  });
});
