// S18: rendered multi-tech views (static markup): tech badges in tree and panel, the exists operator without a value
// field, driver status with notes, the picker's driver choice, "Inspect with …" and the alternatives of the generator.
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { DriverStatus, PickerPickedNotification } from '../generated/protocol.ts';
import { Workspace } from '../inspector/workspace.ts';
import { FakeDaemon, multiTechTree, settle, summary } from '../testing/fakeDaemon.ts';
import { AttributePanel } from './AttributePanel.tsx';
import { SelectorPanel } from './SelectorPanel.tsx';
import { DriverStatusList } from './StatusPanel.tsx';
import { Toolbar } from './Toolbar.tsx';
import { TechBadge } from './TechBadge.tsx';

const STATUS: DriverStatus[] = [
  { tech: 'uia', state: 'ready' },
  { tech: 'cdp', state: 'unavailable', detail: 'No CDP endpoint: start the browser with --remote-debugging-port' },
  { tech: 'msaa', state: 'ready' },
  { tech: 'java', state: 'disabled' },
];

async function setup(capabilities = ['picker', 'fuzzy', 'spatial', 'multitech']) {
  const daemon = new FakeDaemon(multiTechTree());
  const workspace = new Workspace({
    request: daemon.request,
    onNotification: daemon.onNotification,
    hostProcessIds: () => [900],
    activateHost: () => undefined,
    capabilities: () => capabilities,
    drivers: () => ({ ready: ['uia', 'msaa', 'cdp'], status: STATUS.map((s) => (s.tech === 'cdp' ? { tech: 'cdp', state: 'ready' } : s)) }),
  });
  await workspace.onConnected();
  return { daemon, workspace };
}

function picked(daemon: FakeDaemon, id: string): PickerPickedNotification {
  const generated = daemon.generated(id);
  return { node: summary(daemon.element(id)), ancestors: daemon.path(id), selector: generated.text, unique: true, model: generated.model };
}

describe('DriverStatusList (S18)', () => {
  it('shows ready drivers as chips and the others with their state and reason', () => {
    const html = renderToStaticMarkup(<DriverStatusList statuses={STATUS} />);
    expect(html).toMatch(/<li class="chip"[^>]*>uia<\/li>/);
    expect(html).toMatch(/<li class="chip"[^>]*>msaa<\/li>/);
    expect(html).toContain('cdp – unavailable</li>');
    expect(html).toContain('java – disabled</li>');
    expect(html).toContain('aria-label="Driver notes"');
    expect(html).toContain('cdp: No CDP endpoint: start the browser with --remote-debugging-port');
    expect(html).not.toContain('java:'); // no detail, no note
  });
});

describe('tree and toolbar (S18)', () => {
  it('marks foreign nodes with their tech and attach points with the alternate techs', async () => {
    const { workspace } = await setup();
    await workspace.revealElement('e:52');
    const rows = workspace.tree.rows();
    const window = rows.find((r) => r.key === 'e:2');
    expect(window?.kind === 'node' && window.node.summary.alternateTechs).toEqual(['cdp', 'msaa']);
    const button = rows.find((r) => r.key === 'e:52');
    expect(button?.kind === 'node' && button.node.summary.tech).toBe('cdp');
    // The rows render TechBadge (the virtualizer itself needs a DOM): a foreign tech and an alternate one.
    expect(renderToStaticMarkup(<TechBadge tech="cdp" />)).toMatch(/<span class="tech-badge tech-cdp" title="Chromium[^"]*" role="img" aria-label="cdp">cdp<\/span>/);
    expect(renderToStaticMarkup(<TechBadge tech="msaa" alternate />)).toMatch(/class="tech-badge tech-msaa alternate" title="Also readable with msaa[^"]*" role="img" aria-label="\+msaa">\+msaa</);
    expect(renderToStaticMarkup(<TechBadge tech="x y" />)).toContain('class="tech-badge tech-other"');
  });

  it('offers the driver choice for the picker and "Inspect with …" for the selection', async () => {
    const { workspace } = await setup();
    await workspace.revealElement('e:41');
    const html = renderToStaticMarkup(<Toolbar workspace={workspace} filter="" onFilterChange={() => undefined} />);
    expect(html).toContain('aria-label="Pick driver"');
    expect(html).toContain('<option value="" selected="">Auto</option>');
    expect(html).toMatch(/<option value="msaa"[^>]*>msaa<\/option>/);
    expect(html).toMatch(/<option value="java" disabled=""[^>]*>java \(disabled\)<\/option>/);
    expect(html).toContain('Inspect with cdp');
    expect(html).toContain('Inspect with msaa');

    const old = await setup(['picker']);
    await old.workspace.revealElement('e:41');
    const plain = renderToStaticMarkup(<Toolbar workspace={old.workspace} filter="" onFilterChange={() => undefined} />);
    expect(plain).not.toContain('Pick driver');
    expect(plain).not.toContain('Inspect with');
  });
});

describe('attribute panel (S18)', () => {
  it('shows a tech badge per segment, attr.* keys and exists without a value field', async () => {
    const { daemon, workspace } = await setup();
    await workspace.pick.start();
    daemon.notify('picker.picked', picked(daemon, 'e:52'));
    await settle(80);
    const html = renderToStaticMarkup(<AttributePanel workspace={workspace} />);
    expect(html).toMatch(/<span class="tech-badge tech-uia host"[^>]*>uia<\/span><span class="role">window<\/span>/);
    expect(html).toMatch(/<span class="tech-badge tech-cdp"[^>]*>cdp<\/span><span class="role">button<\/span>/);
    expect(html).toContain('aria-label="Use segment 4 (cdp::button)"');
    expect(html).toContain('aria-label="Use attr.data-testid"');
    expect(html).toContain('aria-label="Value of attr.data-testid"');
    // attr.disabled is empty: offered as presence filter, no value input, case flag disabled.
    expect(html).not.toContain('aria-label="Value of attr.disabled"');
    expect(html).toContain('present (any value)');
    expect(html).toMatch(/<option value="exists"[^>]*selected=""[^>]*>exists<\/option>/);
    expect(html).toMatch(/<input type="checkbox" disabled=""[^>]*aria-label="Ignore case for attr.disabled"/);
  });

  it('offers exists only with multitech (or when already used)', async () => {
    const { daemon, workspace } = await setup(['picker', 'fuzzy']);
    await workspace.pick.start();
    daemon.notify('picker.picked', picked(daemon, 'e:41'));
    await settle(80);
    const html = renderToStaticMarkup(<AttributePanel workspace={workspace} />);
    expect(html).not.toContain('value="exists"');
  });
});

describe('selector panel (S18)', () => {
  it('lists the generator alternatives with their tech and a Use button', async () => {
    const { workspace } = await setup();
    workspace.editor.load(
      { elementId: 'e:41', label: 'button · Speichern' },
      {
        text: 'window[aid="BrowserWindow"] >> button[name="Speichern"]',
        unique: true,
        alternatives: ['window[aid="BrowserWindow"] >> cdp::button[attr.data-testid="save"]', 'window >> button[name="Speichern"]'],
        model: workspace.editor.getState().model?.model ?? { segments: [] },
      },
    );
    const html = renderToStaticMarkup(<SelectorPanel workspace={workspace} />);
    expect(html).toContain('aria-label="Alternative selectors"');
    expect(html).toMatch(/<span class="tech-badge tech-cdp"[^>]*>cdp<\/span><code class="alternative-text">window\[aid=&quot;BrowserWindow&quot;\] &gt;&gt; cdp::button/);
    expect(html).toContain('aria-label="Use alternative 2"');
    workspace.editor.setText('window[aid="BrowserWindow"] >> cdp::button[attr.data-testid="save"]');
    expect(workspace.editor.getState().model?.sync).toBe('outOfSync');
  });
});

describe('browser extension web:: (S29b)', () => {
  it('describes the web driver and hints at uix ext install while it is not connected', () => {
    const off = renderToStaticMarkup(<DriverStatusList statuses={[{ tech: 'uia', state: 'ready' }, { tech: 'web', state: 'unavailable', detail: 'No browser with the Uix extension is connected.' }]} />);
    expect(off).toContain('web – unavailable</li>');
    expect(off).toContain('web: No browser with the Uix extension is connected. Install the Uix extension');
    expect(off).toContain('uix ext install');

    const ready = renderToStaticMarkup(<DriverStatusList statuses={[{ tech: 'web', state: 'ready', detail: 'edge 139 (pid 700, extension 0.1.0)' }]} />);
    expect(ready).toMatch(/<li class="chip"[^>]*>web<\/li>/);
    expect(ready).toContain('title="Uix browser extension: DOM of Edge/Chrome pages without a debugging port');
    expect(ready).toContain('edge 139 (pid 700, extension 0.1.0)');
    expect(ready).toContain('web: Pages of sites without access stay empty: allow the site in the Uix extension popup');
    expect(ready).not.toContain('uix ext install');
  });

  it('shows the web badge with its own colour class and as alternate tech', () => {
    expect(renderToStaticMarkup(<TechBadge tech="web" />)).toMatch(/<span class="tech-badge tech-web" title="Uix browser extension[^"]*" role="img" aria-label="web">web<\/span>/);
    expect(renderToStaticMarkup(<TechBadge tech="web" alternate />)).toContain('title="Also readable with web: use “Inspect with web”');
  });

  it('offers "Inspect with web" in the toolbar next to cdp', async () => {
    const daemon = new FakeDaemon(multiTechTree({ web: true }));
    const workspace = new Workspace({
      request: daemon.request,
      onNotification: daemon.onNotification,
      hostProcessIds: () => [900],
      activateHost: () => undefined,
      capabilities: () => ['picker', 'fuzzy', 'spatial', 'multitech'],
      drivers: () => ({ ready: ['uia', 'cdp', 'msaa', 'web'], status: [...STATUS.map((s) => (s.tech === 'cdp' ? { tech: 'cdp', state: 'ready' as const } : s)), { tech: 'web', state: 'ready' }] }),
    });
    await workspace.onConnected();
    await workspace.revealElement('e:41');
    const html = renderToStaticMarkup(<Toolbar workspace={workspace} filter="" onFilterChange={() => undefined} />);
    expect(html).toContain('Inspect with cdp');
    expect(html).toContain('Inspect with web');
    expect(html).toMatch(/<option value="web"[^>]*>web<\/option>/);
  });
});

describe('SAP GUI Scripting sap:: (S30)', () => {
  it('describes the sap driver, hints at scripting while unavailable and at the SAP GUI prompt while ready', () => {
    const off = renderToStaticMarkup(<DriverStatusList statuses={[{ tech: 'sap', state: 'unavailable', detail: 'SAP Logon is not running' }]} />);
    expect(off).toContain('sap – unavailable</li>');
    expect(off).toContain('sap: SAP Logon is not running Enable scripting in the SAP GUI options');
    expect(off).toContain('sapgui/user_scripting');

    const ready = renderToStaticMarkup(<DriverStatusList statuses={[{ tech: 'sap', state: 'ready', detail: 'SAP GUI scripting: 1 SAP process(es)' }]} />);
    expect(ready).toMatch(/<li class="chip"[^>]*>sap<\/li>/);
    expect(ready).toContain('title="SAP GUI Scripting: SAP GUI for Windows screens, only on request');
    expect(ready).toContain('sap: Used only on request');
    expect(ready).not.toContain('Enable scripting');

    const disabled = renderToStaticMarkup(<DriverStatusList statuses={[{ tech: 'sap', state: 'disabled', detail: 'disabled in config.json' }]} />);
    expect(disabled).not.toContain('Used only on request');
  });

  it('shows the sap badge with its own colour class and as alternate tech', () => {
    expect(renderToStaticMarkup(<TechBadge tech="sap" />)).toMatch(/<span class="tech-badge tech-sap" title="SAP GUI Scripting[^"]*" role="img" aria-label="sap">sap<\/span>/);
    expect(renderToStaticMarkup(<TechBadge tech="sap" alternate />)).toContain('title="Also readable with sap: use “Inspect with sap”');
  });
});
