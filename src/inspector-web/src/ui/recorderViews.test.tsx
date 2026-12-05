// S27: the rendered "Recorder" panel (static markup): hidden without the capability, Start while idle, Pause/Stop while
// recording, the step list with editable selector/text/keys, redacted steps without a text field, the export tabs with code,
// and the locked Pick button while recording.
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { NodeSummary } from '../generated/protocol.ts';
import { Workspace } from '../inspector/workspace.ts';
import { FakeDaemon, sampleTree, settle } from '../testing/fakeDaemon.ts';
import { DetailsPane } from './DetailsPane.tsx';
import { RecorderPanel } from './RecorderPanel.tsx';
import { Toolbar } from './Toolbar.tsx';

const SECRET = 'Never-Shown-42';
const target: NodeSummary = { elementId: 'e:3', tech: 'uia', role: 'edit', name: 'Name', pid: 42, isOffscreen: false };

async function setup(capabilities: string[] = ['picker', 'recorder']) {
  const daemon = new FakeDaemon(sampleTree());
  const workspace = new Workspace({
    request: daemon.request,
    onNotification: daemon.onNotification,
    hostProcessIds: () => [900],
    activateHost: () => undefined,
    capabilities: () => capabilities,
  });
  await workspace.onConnected();
  return { daemon, workspace };
}

const render = (workspace: Workspace): string => renderToStaticMarkup(<RecorderPanel workspace={workspace} />);

describe('RecorderPanel (S27)', () => {
  it('is hidden without the recorder capability', async () => {
    const { workspace } = await setup(['picker']);
    expect(render(workspace)).toBe('');
    expect(renderToStaticMarkup(<DetailsPane workspace={workspace} />)).not.toContain('Recorder');
  });

  it('offers Start while idle', async () => {
    const { workspace } = await setup();
    const html = render(workspace);
    expect(html).toContain('aria-label="Recorder"');
    expect(html).toContain('Start recording');
    expect(html).toContain('not recording');
    expect(html).not.toContain('Pause');
  });

  it('shows the steps, the export and locks Pick while recording', async () => {
    const { workspace, daemon } = await setup();
    await workspace.recorder.start();
    daemon.recordStep({ id: 1, kind: 'click', target, selector: 'window >> edit[aid="Name"]', warnings: [] });
    daemon.recordStep({ id: 2, kind: 'type', target, selector: 'window >> edit[aid="Name"]', text: 'Ada', warnings: [] });
    daemon.recordStep({ id: 3, kind: 'type', target, selector: 'window >> edit[aid="Pw"]', redacted: true, redactedReason: 'sensitive', warnings: [] });
    daemon.recordStep({ id: 4, kind: 'sendKeys', target, keys: 'Enter', unverified: true, unique: false, warnings: ['drag not recorded'] });
    await settle();
    const html = render(workspace);
    expect(html).toContain('● REC');
    expect(html).toContain('Pause');
    expect(html).toContain('Stop');
    expect(html).toContain('aria-label="Recorded steps"');
    expect(html).toContain('aria-label="Selector of step 1"');
    expect(html).toContain('aria-label="Text of step 2"');
    expect(html).toContain('value="Ada"');
    expect(html).not.toContain('aria-label="Text of step 3"');
    expect(html).toContain('type into edit · Name (redacted: sensitive)');
    expect(html).toContain('aria-label="Keys of step 4"');
    expect(html).toContain('The selector is not unique.');
    expect(html).toContain('built from the saved ancestors');
    expect(html).toContain('drag not recorded');
    expect(html).toContain('role="tab"');
    expect(html).toContain('aria-label="Exported code"');
    expect(html).toContain('# python');

    const toolbar = renderToStaticMarkup(<Toolbar workspace={workspace} filter="" onFilterChange={() => undefined} />);
    expect(toolbar).toContain('Pick is locked while a recording runs');
    expect(html).not.toContain(SECRET);
  });
});
