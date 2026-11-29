import { describe, expect, it } from 'vitest';
import { RpcError } from '../rpc/errors.ts';
import { FAKE_PNG_BASE64, FakeDaemon, sampleTree, settle } from '../testing/fakeDaemon.ts';
import { Workspace } from '../inspector/workspace.ts';
import { PREVIEW_MAX_DIMENSION, ScreenshotLoader, toPreview } from './screenshotLoader.ts';

describe('ScreenshotLoader', () => {
  it('captures the element with the preview size and shows it as a data URL', async () => {
    const daemon = new FakeDaemon(sampleTree());
    const loader = new ScreenshotLoader(daemon.request);
    await loader.load('e:10');

    expect(daemon.callsOf('element.screenshot').map((c) => c.params)).toEqual([
      { elementId: 'e:10', maxDimension: PREVIEW_MAX_DIMENSION },
    ]);
    const state = loader.getState();
    expect(state.status === 'loaded' && state.preview).toEqual({
      src: `data:image/png;base64,${FAKE_PNG_BASE64}`,
      width: 80,
      height: 40,
      occluded: false,
      area: '10,20 80x40',
    });
  });

  it('aborts the previous capture on a new selection', async () => {
    const daemon = new FakeDaemon(sampleTree());
    const loader = new ScreenshotLoader(daemon.request);
    daemon.hold();
    const first = loader.load('e:10');
    const second = loader.load('e:11');
    expect(daemon.callsOf('element.screenshot').map((c) => c.signal?.aborted)).toEqual([true, false]);
    daemon.release();
    await Promise.all([first, second]);
    const state = loader.getState();
    expect(state.status === 'loaded' && state.elementId).toBe('e:11');
  });

  it('explains NotCapturable and keeps other errors', async () => {
    const daemon = new FakeDaemon(sampleTree());
    daemon.failures.set('element.screenshot:e:10', new RpcError(-32008, 'Element e:10 is offscreen'));
    const loader = new ScreenshotLoader(daemon.request);
    await loader.load('e:10');
    const state = loader.getState();
    expect(state.status === 'error' && state.error.kind).toBe('notCapturable');
    expect(state.status === 'error' && state.error.hint).toContain('scroll the element into view');
  });

  it('reports occlusion and clears', async () => {
    const daemon = new FakeDaemon(sampleTree());
    daemon.occluded.add('e:10');
    const loader = new ScreenshotLoader(daemon.request);
    await loader.load('e:10');
    const state = loader.getState();
    expect(state.status === 'loaded' && state.preview.occluded).toBe(true);
    loader.clear();
    expect(loader.getState()).toEqual({ status: 'idle' });
  });

  it('maps a scaled result to a preview without touching the image data', () => {
    expect(
      toPreview({ mimeType: 'image/png', data: 'AAAA', width: 480, height: 120, rect: { x: -5, y: 7, width: 1920, height: 480 }, scale: 0.25 }),
    ).toEqual({ src: 'data:image/png;base64,AAAA', width: 480, height: 120, occluded: false, area: '-5,7 1920x480' });
  });
});

describe('Workspace screenshot preview', () => {
  function workspaceWith(capabilities: string[]) {
    const daemon = new FakeDaemon(sampleTree());
    const workspace = new Workspace({
      request: daemon.request,
      onNotification: daemon.onNotification,
      hostProcessIds: () => [],
      activateHost: () => {},
      capabilities: () => capabilities,
    });
    return { daemon, workspace };
  }

  it('follows the selection when the daemon can capture', async () => {
    const { daemon, workspace } = workspaceWith(['tree', 'screenshot']);
    await workspace.onConnected();
    expect(workspace.screenshotSupported).toBe(true);
    workspace.select('e:1');
    await settle();
    expect(daemon.callsOf('element.screenshot').map((c) => (c.params as { elementId: string }).elementId)).toEqual(['e:1']);
    expect(workspace.screenshot.getState().status).toBe('loaded');

    // The same selection again does not capture again; Refresh does.
    workspace.select('e:1');
    await settle();
    expect(daemon.callsOf('element.screenshot')).toHaveLength(1);
    workspace.refreshScreenshot();
    await settle();
    expect(daemon.callsOf('element.screenshot')).toHaveLength(2);

    workspace.select(undefined);
    expect(workspace.screenshot.getState()).toEqual({ status: 'idle' });
  });

  it('never captures without the screenshot capability (older daemon)', async () => {
    const { daemon, workspace } = workspaceWith(['tree']);
    await workspace.onConnected();
    expect(workspace.screenshotSupported).toBe(false);
    workspace.select('e:1');
    workspace.refreshScreenshot();
    await settle();
    expect(daemon.callsOf('element.screenshot')).toHaveLength(0);
    expect(workspace.screenshot.getState()).toEqual({ status: 'idle' });
  });

  it('is emptied when the connection drops', async () => {
    const { workspace } = workspaceWith(['screenshot']);
    await workspace.onConnected();
    workspace.select('e:1');
    await settle();
    workspace.onDisconnected();
    expect(workspace.screenshot.getState()).toEqual({ status: 'idle' });
  });
});
