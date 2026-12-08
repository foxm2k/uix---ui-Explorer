// S18 (SPEC-PHASE3 §11): multi-tech in the Inspector logic – driver status, picker driver choice, "Inspect with …",
// tree badges for stitched and unstitched foreign content, cross-tech selectors with attr.* and the presence filter.
import { describe, expect, it } from 'vitest';
import type { DriverStatus, PickerPickedNotification } from '../generated/protocol.ts';
import { FakeDaemon, multiTechTree, settle, summary } from '../testing/fakeDaemon.ts';
import { Workspace } from './workspace.ts';

const READY: DriverStatus[] = [
  { tech: 'uia', state: 'ready' },
  { tech: 'cdp', state: 'ready', detail: 'http://127.0.0.1:9222' },
  { tech: 'msaa', state: 'ready' },
  { tech: 'java', state: 'unavailable', detail: 'Java Access Bridge is off: run jabswitch -enable' },
];

async function setup(options: { capabilities?: string[]; status?: DriverStatus[] | undefined; ready?: string[] } = {}) {
  const daemon = new FakeDaemon(multiTechTree());
  const status = 'status' in options ? options.status : READY;
  const workspace = new Workspace({
    request: daemon.request,
    onNotification: daemon.onNotification,
    hostProcessIds: () => [900],
    activateHost: () => undefined,
    capabilities: () => options.capabilities ?? ['picker', 'tree', 'fuzzy', 'spatial', 'multitech'],
    drivers: () => ({ ready: options.ready ?? ['uia', 'cdp', 'msaa'], status }),
  });
  await workspace.onConnected();
  return { daemon, workspace };
}

function picked(daemon: FakeDaemon, id: string): PickerPickedNotification {
  const generated = daemon.generated(id);
  return { node: summary(daemon.element(id)), ancestors: daemon.path(id), selector: generated.text, unique: true, model: generated.model };
}

describe('driver status (S18)', () => {
  it('lists driverStatus of system.hello and the ready drivers', async () => {
    const { workspace } = await setup();
    expect(workspace.driverStatuses.map((d) => `${d.tech}:${d.state}`)).toEqual(['uia:ready', 'cdp:ready', 'msaa:ready', 'java:unavailable']);
    expect(workspace.readyTechs).toEqual(['uia', 'cdp', 'msaa']);
    expect(workspace.multitechSupported).toBe(true);
  });

  it('falls back to the ready drivers of an older daemon without driverStatus', async () => {
    const { workspace } = await setup({ status: undefined, ready: ['uia'], capabilities: ['picker'] });
    expect(workspace.driverStatuses).toEqual([{ tech: 'uia', state: 'ready' }]);
    expect(workspace.multitechSupported).toBe(false);
  });
});

describe('picker driver choice (S18)', () => {
  it('sends picker.start { tech } with the chosen driver, nothing for Auto', async () => {
    const { daemon, workspace } = await setup();
    await workspace.startPick();
    expect(daemon.callsOf('picker.start').at(-1)?.params).toEqual({});
    expect(workspace.pick.getState()).not.toHaveProperty('tech');
    await workspace.pick.cancel();
    daemon.notify('picker.cancelled', { reason: 'request' });

    workspace.setPickTech('cdp');
    await workspace.startPick();
    expect(daemon.callsOf('picker.start').at(-1)?.params).toEqual({ tech: 'cdp' });
    expect(workspace.pick.getState()).toMatchObject({ status: 'picking', tech: 'cdp' });
  });

  it('falls back to Auto when the chosen driver is not ready, and without the multitech capability', async () => {
    const { daemon, workspace } = await setup();
    workspace.setPickTech('java'); // unavailable
    await workspace.startPick();
    expect(daemon.callsOf('picker.start').at(-1)?.params).toEqual({});

    const old = await setup({ capabilities: ['picker'] });
    old.workspace.setPickTech('cdp');
    await old.workspace.startPick();
    expect(old.daemon.callsOf('picker.start').at(-1)?.params).toEqual({});
  });

  it('prefers the segment tech for an anchor pick of a foreign segment', async () => {
    const { daemon, workspace } = await setup();
    await workspace.pick.start();
    daemon.notify('picker.picked', picked(daemon, 'e:52'));
    await settle(80);
    const segments = workspace.editor.getState().model?.model.segments ?? [];
    expect(segments.map((s) => s.tech)).toEqual(['uia', 'cdp', 'cdp', 'cdp']);
    await workspace.startAnchorPick(segments.length - 1);
    expect(daemon.callsOf('picker.start').at(-1)?.params).toEqual({ tech: 'cdp' });
  });
});

describe('Inspect with … (S18)', () => {
  it('offers the alternate techs of the window for the window and the UIA elements inside it, never for foreign nodes', async () => {
    const { daemon, workspace } = await setup();
    await workspace.revealElement('e:41'); // UIA button inside the browser window
    expect(workspace.tree.selectedId).toBe('e:41');
    expect(workspace.inspectTechs(workspace.tree.node('e:2'))).toEqual(['cdp', 'msaa']);
    expect(workspace.inspectTechs(workspace.tree.selectedNode)).toEqual(['cdp', 'msaa']);

    await workspace.revealElement('e:52'); // stitched CDP content: listed by tree.children
    expect(workspace.tree.selectedId).toBe('e:52');
    expect(workspace.inspectTechs(workspace.tree.selectedNode)).toEqual([]);
    expect(daemon.callsOf('tree.children').some((c) => (c.params as { elementId: string }).elementId === 'e:2')).toBe(true);
  });

  it('only offers ready drivers, and nothing without multitech', async () => {
    const limited = await setup({ ready: ['uia', 'msaa'], status: [{ tech: 'uia', state: 'ready' }, { tech: 'cdp', state: 'unavailable' }, { tech: 'msaa', state: 'ready' }] });
    await limited.workspace.revealElement('e:41');
    expect(limited.workspace.inspectTechs(limited.workspace.tree.selectedNode)).toEqual(['msaa']);

    const old = await setup({ capabilities: ['picker'] });
    await old.workspace.revealElement('e:41');
    expect(old.workspace.inspectTechs(old.workspace.tree.selectedNode)).toEqual([]);
  });

  it('offers OCR for UIA elements with a rectangle when the OCR driver is ready (S25), never for the desktop or foreign nodes', async () => {
    const ocr = await setup({ ready: ['uia', 'cdp', 'msaa', 'ocr'], status: [...READY, { tech: 'ocr', state: 'ready', detail: 'language de-DE' }] });
    await ocr.workspace.revealElement('e:41');
    expect(ocr.workspace.inspectTechs(ocr.workspace.tree.selectedNode)).toEqual(['cdp', 'msaa', 'ocr']);
    expect(ocr.workspace.inspectTechs(ocr.workspace.tree.node('e:1'))).toEqual([]); // desktop root
    await ocr.workspace.revealElement('e:52');
    expect(ocr.workspace.inspectTechs(ocr.workspace.tree.selectedNode)).toEqual([]);

    const off = await setup({ status: [...READY, { tech: 'ocr', state: 'unavailable', detail: 'No OCR language' }] });
    await off.workspace.revealElement('e:41');
    expect(off.workspace.inspectTechs(off.workspace.tree.selectedNode)).toEqual(['cdp', 'msaa']);
  });

  it('inspects the CDP element at the centre of a UIA element: revealed, selected, properties and a cross-tech selector', async () => {
    const { daemon, workspace } = await setup();
    await workspace.revealElement('e:41');
    await workspace.inspectWith('cdp');
    await settle(80);
    expect(daemon.callsOf('element.fromPoint').at(-1)?.params).toEqual({ x: 160, y: 215, tech: 'cdp' });
    expect(workspace.tree.selectedId).toBe('e:52');
    expect(workspace.currentNotice?.text).toBe('Inspecting cdp · button · Speichern (the cdp element at the centre of button · Speichern).');
    expect(workspace.properties.elementId).toBe('e:52');
    const editor = workspace.editor.getState();
    expect(editor.text).toBe('window[aid="BrowserWindow"] >> cdp::button[name="Speichern"]');
    expect(editor.model?.target.label).toBe('cdp · button · Speichern');
    expect(editor.model?.model.segments.at(-1)?.attributes.map((a) => `${a.key} ${a.op}`)).toEqual(['name eq', 'attr.data-testid eq', 'attr.disabled exists']);
    expect(workspace.inspecting).toBeUndefined();
  });

  it('shows an unstitched MSAA element under its window (tree.children does not list it) with its own subtree', async () => {
    const { daemon, workspace } = await setup();
    await workspace.revealElement('e:2');
    await workspace.inspectWith('msaa');
    await settle(80);
    expect(daemon.callsOf('element.fromPoint').at(-1)?.params).toEqual({ x: 400, y: 300, tech: 'msaa' });
    // The centre of the window is the MSAA client (e:60): attached under the window, after the UIA/CDP children.
    expect(workspace.tree.selectedId).toBe('e:60');
    expect(workspace.tree.node('e:2')?.childIds).toEqual(['e:40', 'e:50']);
    const rows = workspace.tree.rows().filter((r) => r.kind === 'node').map((r) => `${String(r.depth)}:${r.key}`);
    expect(rows).toEqual(['0:e:1', '1:e:2', '2:e:40', '2:e:50', '2:e:60']);
    const client = workspace.tree.node('e:60');
    expect(client && workspace.tree.mayHaveChildren(client)).toBe(true);
    await workspace.tree.expand('e:60');
    expect(workspace.tree.node('e:60')?.childIds).toEqual(['e:61']);
    expect(workspace.editor.getState().text).toBe('window[aid="BrowserWindow"] > msaa::client');
    expect(workspace.tree.rows('msaa').filter((r) => r.kind === 'node' && r.match).map((r) => r.key)).toEqual(['e:60', 'e:61']);
  });

  it('explains a point without an element of that driver and keeps the selection', async () => {
    const { workspace } = await setup();
    await workspace.revealElement('e:41');
    const before = workspace.editor.getState().text;
    await workspace.inspectWith('java');
    expect(workspace.currentNotice).toMatchObject({ level: 'error', text: 'No java element at the centre of button · Speichern.' });
    expect(workspace.tree.selectedId).toBe('e:41');
    expect(workspace.editor.getState().text).toBe(before);
  });
});

describe('Inspect with: guards (S18 review)', () => {
  it('refuses an element of another window at the centre (e.g. the Inspector covering the element)', async () => {
    const { daemon, workspace } = await setup();
    daemon.addChild('e:1', {
      id: 'e:3', role: 'window', name: 'Uix Inspector', pid: 900, rect: { x: 100, y: 150, width: 200, height: 200 },
      children: [{ id: 'e:70', role: 'client', tech: 'msaa', unstitched: true, pid: 900, rect: { x: 100, y: 150, width: 200, height: 200 } }],
    }, true);
    await workspace.revealElement('e:41');
    const before = workspace.editor.getState().text;
    await workspace.inspectWith('msaa');
    expect(workspace.currentNotice).toMatchObject({ level: 'error', text: 'The msaa element at the centre of button · Speichern belongs to another window (window · Uix Inspector).' });
    expect(workspace.tree.selectedId).toBe('e:41');
    expect(workspace.editor.getState().text).toBe(before);
    expect(daemon.callsOf('selector.generate')).toHaveLength(0);
  });

  it('drops a late answer when the user selected another element meanwhile', async () => {
    const { daemon, workspace } = await setup();
    await workspace.revealElement('e:41');
    const before = workspace.editor.getState().text;
    daemon.hold();
    const inspecting = workspace.inspectWith('cdp');
    await settle(10);
    workspace.select('e:2');
    daemon.release();
    await inspecting;
    await settle(40);
    expect(workspace.tree.selectedId).toBe('e:2');
    expect(workspace.editor.getState().text).toBe(before);
    expect(daemon.callsOf('selector.generate')).toHaveLength(0);
    expect(workspace.inspecting).toBeUndefined();
  });
});

describe('cross-tech selectors in editor and panel (S18)', () => {
  it('panel edits on a CDP segment rebuild the text with the tech switch, attr.* and the presence filter', async () => {
    const { daemon, workspace } = await setup();
    await workspace.pick.start();
    daemon.notify('picker.picked', picked(daemon, 'e:52'));
    await settle(80);
    const editor = workspace.editor;
    const last = (editor.getState().model?.model.segments.length ?? 1) - 1;
    editor.setAttributeIncluded(last, 'name', false);
    editor.setAttributeIncluded(last, 'attr.data-testid', true);
    editor.setAttributeIncluded(last, 'attr.disabled', true);
    await settle(80);
    expect(editor.getState().text).toBe('window[aid="BrowserWindow"] >> cdp::button[attr.data-testid="save", attr.disabled]');
    expect(daemon.callsOf('selector.build').at(-1)?.params).toMatchObject({ model: { segments: [{ tech: 'uia' }, { tech: 'cdp' }, { tech: 'cdp' }, { tech: 'cdp' }] } });

    // The validation counts one match across the tech switch.
    await editor.validate();
    const v = editor.getState().validate;
    expect(v.status === 'done' && v.result.count).toBe(1);

    // exists ↔ = keeps the value aside and brings it back.
    editor.setOperator(last, 'attr.data-testid', 'exists');
    await settle(80);
    expect(editor.getState().text).toBe('window[aid="BrowserWindow"] >> cdp::button[attr.data-testid, attr.disabled]');
    const attribute = () => editor.getState().model?.model.segments[last]?.attributes.find((a) => a.key === 'attr.data-testid');
    expect(attribute()).toMatchObject({ op: 'exists', value: '', caseInsensitive: false });
    editor.setCaseInsensitive(last, 'attr.data-testid', true); // not allowed after [key]
    expect(attribute()?.caseInsensitive).toBe(false);
    editor.setOperator(last, 'attr.data-testid', 'prefix');
    await settle(80);
    expect(attribute()).toMatchObject({ op: 'prefix', value: 'save' });
    expect(editor.getState().text).toBe('window[aid="BrowserWindow"] >> cdp::button[attr.data-testid^="save", attr.disabled]');

    // Typing a value into a presence filter turns it into "=".
    editor.setValue(last, 'attr.disabled', 'disabled');
    expect(editor.getState().model?.model.segments[last]?.attributes.find((a) => a.key === 'attr.disabled')).toMatchObject({ op: 'eq', value: 'disabled' });
  });

  it('relinks hand-written cross-tech text onto the chain, tech by tech', async () => {
    const { daemon, workspace } = await setup();
    await workspace.pick.start();
    daemon.notify('picker.picked', picked(daemon, 'e:52'));
    await settle(80);
    const editor = workspace.editor;
    editor.setText('window >> cdp::form > button[attr.disabled]');
    expect(editor.getState().model?.sync).toBe('outOfSync');
    await editor.relink();
    const model = editor.getState().model;
    expect(model?.sync).toBe('synced');
    expect(model?.diagnostics).toEqual([]);
    expect(model?.model.segments.filter((s) => s.included).map((s) => `${s.tech}::${s.role}`)).toEqual(['uia::window', 'cdp::form', 'cdp::button']);
    expect(model?.model.segments.at(-1)?.attributes.find((a) => a.key === 'attr.disabled')).toMatchObject({ op: 'exists', included: true });

    // attr.* is not UIA vocabulary: the fake daemon reports UnknownKey like the real one.
    editor.setText('window[attr.id="x"]');
    await editor.relink();
    expect(editor.getState().model?.diagnostics.map((d) => d.code)).toEqual(['UnknownKey']);
  });
});

describe('browser extension web:: (S29b)', () => {
  const WEB_READY: DriverStatus[] = [...READY, { tech: 'web', state: 'ready', detail: 'edge 139 (pid 700, extension 0.1.0)' }];

  async function webSetup(status: DriverStatus[] = WEB_READY, ready = ['uia', 'cdp', 'msaa', 'web']) {
    const daemon = new FakeDaemon(multiTechTree({ web: true }));
    const workspace = new Workspace({
      request: daemon.request,
      onNotification: daemon.onNotification,
      hostProcessIds: () => [900],
      activateHost: () => undefined,
      capabilities: () => ['picker', 'tree', 'fuzzy', 'spatial', 'multitech'],
      drivers: () => ({ ready, status }),
    });
    await workspace.onConnected();
    return { daemon, workspace };
  }

  it('offers "Inspect with web" next to cdp (coexistence) and the web driver in the picker choice', async () => {
    const { workspace } = await webSetup();
    await workspace.revealElement('e:41');
    expect(workspace.inspectTechs(workspace.tree.selectedNode)).toEqual(['cdp', 'msaa', 'web']);
    expect(workspace.readyTechs).toContain('web');
  });

  it('inspects the web element at the centre of a UIA element with a web:: selector', async () => {
    const { daemon, workspace } = await webSetup();
    await workspace.revealElement('e:41');
    await workspace.inspectWith('web');
    await settle(80);
    expect(daemon.callsOf('element.fromPoint').at(-1)?.params).toEqual({ x: 160, y: 215, tech: 'web' });
    expect(workspace.tree.selectedId).toBe('e:72');
    expect(workspace.currentNotice?.text).toBe('Inspecting web · button · Speichern (the web element at the centre of button · Speichern).');
    expect(workspace.editor.getState().text).toBe('window[aid="BrowserWindow"] >> web::button[name="Speichern"]');
  });

  it('does not offer web while no browser with the extension is connected', async () => {
    const { workspace } = await webSetup([...READY, { tech: 'web', state: 'unavailable', detail: 'No browser with the Uix extension is connected' }], ['uia', 'cdp', 'msaa']);
    await workspace.revealElement('e:41');
    expect(workspace.inspectTechs(workspace.tree.selectedNode)).toEqual(['cdp', 'msaa']);
  });
});
