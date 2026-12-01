// S12b: rendered anchor views (static markup): attribute panel section, status bar in anchor mode, validation table.
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { PickerPickedNotification } from '../generated/protocol.ts';
import { Workspace } from '../inspector/workspace.ts';
import { FakeDaemon, formTree, settle, summary } from '../testing/fakeDaemon.ts';
import { AttributePanel } from './AttributePanel.tsx';
import { DiagnosticList } from './DiagnosticList.tsx';
import { SegmentResults } from './SelectorPanel.tsx';
import { StatusBar } from './StatusBar.tsx';

function picked(daemon: FakeDaemon, id: string): PickerPickedNotification {
  const generated = daemon.generated(id);
  return { node: summary(daemon.element(id)), ancestors: daemon.path(id), selector: generated.text, unique: true, model: generated.model };
}

async function setup(capabilities: string[] = ['spatial'], target = 'e:31') {
  const daemon = new FakeDaemon(formTree());
  const workspace = new Workspace({
    request: daemon.request,
    onNotification: daemon.onNotification,
    hostProcessIds: () => [900],
    activateHost: () => undefined,
    capabilities: () => capabilities,
  });
  await workspace.onConnected();
  await workspace.pick.start();
  daemon.notify('picker.picked', picked(daemon, target));
  await settle(60);
  return { daemon, workspace };
}

const panel = (workspace: Workspace): string => renderToStaticMarkup(<AttributePanel workspace={workspace} />);

describe('AttributePanel: anchors (S12b)', () => {
  it('shows an empty anchor section with "Pick anchor" when the daemon reports spatial', async () => {
    const { workspace } = await setup();
    const html = panel(workspace);
    expect(html).toContain('aria-label="Anchors of segment 2"');
    expect(html).toContain('Pick anchor');
    expect(html).toContain('No anchors.');
    expect(html).not.toMatch(/<button[^>]*disabled=""[^>]*title="Pick an element on screen/);
  });

  it('hides the section without the capability (older daemon) unless the segment already has anchors', async () => {
    const { workspace } = await setup([]);
    expect(panel(workspace)).not.toContain('Anchors of segment');

    workspace.editor.setText('window >> edit:right-of(text[name="Vorname:"])');
    await workspace.editor.relink();
    const html = panel(workspace);
    expect(html).toContain('Anchors of segment 2');
    expect(html).toMatch(/<button[^>]*disabled=""[^>]*title="The daemon does not support spatial anchors"/);
  });

  it('lists each anchor with checkbox, relation, selector, max distance and remove; the segment row counts them', async () => {
    const { daemon, workspace } = await setup();
    await workspace.startAnchorPick(1);
    daemon.notify('picker.picked', picked(daemon, 'e:38'));
    await settle(60);
    const html = panel(workspace);
    expect(html).toContain('aria-label="Use anchor 1"');
    expect(html).toMatch(/<select aria-label="Relation of anchor 1">.*<option value="near" title="[^"]*" selected="">:near<\/option>/);
    expect(html).toContain('value="text[name=&quot;Hinweis&quot;]:nth(2)"');
    expect(html).toMatch(/aria-label="Max distance of anchor 1"/);
    expect(html).toContain('value="288"');
    expect(html).toContain('aria-label="Remove anchor 1"');
    expect(html).toContain('1 anchor');
    // The daemon's note about the ambiguous anchor is shown with the outcome.
    expect(html).toContain('Anchor text · Hinweis added.');
    expect(html).toContain('anchor not unique');
    expect(html).toContain('AmbiguousAnchor');
  });

  it('marks the anchor mode while picking (banner + cancel) and shows a failed pick', async () => {
    const { daemon, workspace } = await setup();
    await workspace.startAnchorPick(1);
    let html = panel(workspace);
    expect(html).toContain('Picking an anchor for <strong>edit</strong>');
    expect(html).toContain('Cancel anchor pick');
    expect(html).not.toContain('>Pick anchor<');

    const bar = renderToStaticMarkup(<StatusBar workspace={workspace} />);
    expect(bar).toContain('statusbar picking anchor');
    expect(bar).toContain('Picking anchor for edit');
    expect(bar).toContain('the target stays');

    daemon.notify('picker.picked', picked(daemon, 'e:31'));
    await settle(40);
    html = panel(workspace);
    expect(html).toContain('The anchor edit could not be added: The anchor is the element itself.');
    expect(html).toContain('role="alert"');
  });

  it('out of sync: the anchor outcome and its Dismiss stay usable (outside the disabled fieldset, review S12b)', async () => {
    const { workspace } = await setup();
    workspace.editor.setText('window >> edit');
    await workspace.editor.addAnchor(1, 'e:31', 'e:30', 'text · Vorname:');
    const html = panel(workspace);
    expect(html).toContain('The anchor text · Vorname: could not be added: The panel is out of sync');
    const fieldsetEnd = html.indexOf('</fieldset>');
    expect(fieldsetEnd).toBeGreaterThan(0);
    expect(html.indexOf('aria-label="Anchors of segment 2"')).toBeGreaterThan(fieldsetEnd);
    expect(html).toMatch(/<button type="button" class="icon-button ghost" title="Dismiss" aria-label="Dismiss the anchor message">/);
  });

  it('offers no anchor pick on the top-level window segment', async () => {
    const { workspace } = await setup();
    workspace.editor.selectSegment(0);
    const html = panel(workspace);
    expect(html).toMatch(/<button[^>]*disabled=""[^>]*title="The top-level window has no anchors/);
    await workspace.startAnchorPick(0);
    expect(workspace.pick.isActive).toBe(false);
  });

  it('shows labeledby as a regular attribute and names the unnamed segment by it', async () => {
    const { workspace } = await setup(['spatial'], 'e:36');
    const html = panel(workspace);
    expect(html).toContain('<span class="segment-name">Benutzername:</span>');
    expect(html).toContain('aria-label="Use labeledby"');
    expect(html).toContain('value="Benutzername:"');
  });
});

describe('Validation view: anchors per segment (S12b)', () => {
  it('lists each anchor with its count and marks missing and ambiguous anchors; warnings get a hint', async () => {
    const { workspace } = await setup();
    workspace.editor.setText('window >> edit:right-of(text[name="Nope"]):near(text[name="Hinweis"])');
    await workspace.editor.validate();
    const state = workspace.editor.getState();
    const html = renderToStaticMarkup(<SegmentResults state={state} />);
    expect(html).toContain('aria-label="Anchor matches of segment 2"');
    expect(html).toContain('anchor 1: text[name=&quot;Nope&quot;] → 0');
    expect(html).toContain('anchor 2: text[name=&quot;Hinweis&quot;] → 2');
    expect(html).toMatch(/class="anchor-missing".*not found/);
    expect(html).toMatch(/class="anchor-ambiguous".*ambiguous/);

    const result = state.validate.status === 'done' ? state.validate.result : undefined;
    const diagnostics = renderToStaticMarkup(<DiagnosticList diagnostics={result?.diagnostics ?? []} text={state.text} label="Validation diagnostics" />);
    expect(diagnostics).toContain('AnchorNotFound');
    expect(diagnostics).toContain('Check the anchor selector');
    expect(diagnostics).toContain('MissingBounds');
    expect(diagnostics).toContain('cannot be compared spatially');
  });
});
