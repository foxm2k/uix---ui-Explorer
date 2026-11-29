import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { RpcError } from '../rpc/errors.ts';
import { FakeDaemon, sampleTree, settle } from '../testing/fakeDaemon.ts';
import {
  AUTO_VALIDATE_DEBOUNCE_MS,
  EDITOR_MAX_RESULTS,
  PARSE_DEBOUNCE_MS,
  SelectorEditor,
  editorDiagnostics,
  isValidateStale,
  shownValidation,
  type EditorTarget,
} from './selectorEditor.ts';

const CANCEL: EditorTarget = { elementId: 'e:11', label: 'button · Cancel' };
const INVOICE: EditorTarget = { elementId: 'e:1000', label: 'listitem · Rechnung 0' };

function setup() {
  const daemon = new FakeDaemon(sampleTree());
  const editor = new SelectorEditor(daemon.request);
  return { daemon, editor };
}

/** Lets debounce timers fire and the fake daemon's answers arrive. */
async function advance(ms: number): Promise<void> {
  vi.advanceTimersByTime(ms);
  await settle(40);
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
});

afterEach(() => {
  vi.useRealTimers();
});

describe('SelectorEditor: typing and live diagnostics (AK4)', () => {
  it('debounces selector.parse and never validates while typing', async () => {
    const { daemon, editor } = setup();
    for (const text of ['w', 'wi', 'win', 'window', 'window >', 'window > button']) {
      editor.setText(text);
      await advance(PARSE_DEBOUNCE_MS - 50);
    }
    expect(daemon.callsOf('selector.parse')).toHaveLength(0);
    expect(editor.getState().parse.status).toBe('pending');
    expect(editorDiagnostics(editor.getState())).toBeUndefined(); // the editor keeps its (mapped) markers meanwhile

    await advance(50);
    expect(daemon.callsOf('selector.parse').map((c) => c.params)).toEqual([{ text: 'window > button' }]);
    expect(editor.getState().parse).toMatchObject({ status: 'done', ok: true, text: 'window > button' });
    expect(editorDiagnostics(editor.getState())).toEqual([]);

    await advance(10 * AUTO_VALIDATE_DEBOUNCE_MS);
    expect(daemon.callsOf('selector.validate')).toHaveLength(0);
  });

  it('shows a syntax error with its position within 300 ms of the last keystroke', async () => {
    const { editor } = setup();
    editor.setText('window ? button');
    await advance(PARSE_DEBOUNCE_MS); // + the parse round trip, well below 300 ms
    expect(PARSE_DEBOUNCE_MS).toBeLessThan(300);
    const diagnostics = editorDiagnostics(editor.getState());
    expect(diagnostics).toEqual([expect.objectContaining({ severity: 'error', code: 'SyntaxError', start: 7, end: 8 })]);
    expect(editor.getState().parse).toMatchObject({ status: 'done', ok: false });
  });

  it('reports semantic errors from the daemon (unknown key) as diagnostics', async () => {
    const { editor } = setup();
    editor.setText('button[colour="red"]');
    await advance(PARSE_DEBOUNCE_MS);
    expect(editorDiagnostics(editor.getState())).toEqual([expect.objectContaining({ code: 'UnknownKey', start: 7, end: 13 })]);
  });

  it('aborts a running parse when the text changes and drops answers for old text', async () => {
    const { daemon, editor } = setup();
    editor.setText('window');
    daemon.hold();
    vi.advanceTimersByTime(PARSE_DEBOUNCE_MS);
    await settle();
    const first = daemon.callsOf('selector.parse')[0];
    expect(first).toBeDefined();
    editor.setText('window >');
    expect(first?.signal?.aborted).toBe(true); // → $/cancelRequest
    daemon.release();
    await settle();
    expect(editor.getState().parse.status).toBe('pending'); // the old answer is not shown for the new text

    await advance(PARSE_DEBOUNCE_MS);
    expect(editor.getState().parse).toMatchObject({ status: 'done', text: 'window >', ok: false });
  });

  it('shows nothing for an empty text and does not ask the daemon', async () => {
    const { daemon, editor } = setup();
    editor.setText('a');
    editor.setText('   ');
    await advance(PARSE_DEBOUNCE_MS);
    expect(daemon.callsOf('selector.parse')).toHaveLength(0);
    expect(editor.getState().parse.status).toBe('idle');
    expect(editorDiagnostics(editor.getState())).toEqual([]);
  });
});

describe('SelectorEditor: validate and highlight', () => {
  it('validates on demand with a small maxResults and highlight, with count, segments, duration and matches', async () => {
    const { daemon, editor } = setup();
    editor.setText('window[aid="MainWindow"] >> button');
    await editor.validate();
    expect(daemon.callsOf('selector.validate')[0]?.params).toEqual({
      text: 'window[aid="MainWindow"] >> button',
      maxResults: EDITOR_MAX_RESULTS,
      timeoutMs: 5000,
      highlight: true,
    });
    expect(EDITOR_MAX_RESULTS).toBeLessThanOrEqual(50);
    const shown = shownValidation(editor.getState());
    expect(shown?.result).toMatchObject({ count: 2, durationMs: 7, highlightId: 'h:7' });
    expect(shown?.result.segments).toEqual([
      { index: 0, text: 'window[aid="MainWindow"]', candidates: 1 },
      { index: 1, text: 'button', candidates: 2 },
    ]);
    expect(shown?.result.matches.map((m) => m.elementId)).toEqual(['e:10', 'e:11']);
  });

  it('shows per segment where a selector breaks', async () => {
    const { editor } = setup();
    editor.setText('window >> list > button');
    await editor.validate({ highlight: false });
    expect(shownValidation(editor.getState())?.result.segments.map((s) => s.candidates)).toEqual([2, 1, 0]);
  });

  it('aborts the previous validation when a new one starts (and on Stop)', async () => {
    const { daemon, editor } = setup();
    editor.setText('window >> button');
    daemon.hold();
    const first = editor.validate();
    const second = editor.validate();
    const signals = daemon.callsOf('selector.validate').map((c) => c.signal?.aborted);
    expect(signals).toEqual([true, false]);
    daemon.release();
    await Promise.all([first, second]);
    expect(editor.getState().validate.status).toBe('done');

    daemon.hold();
    const third = editor.validate();
    expect(editor.getState().validate).toMatchObject({ status: 'running', previous: { status: 'done' } });
    editor.cancelValidate();
    expect(daemon.callsOf('selector.validate')[2]?.signal?.aborted).toBe(true);
    expect(editor.getState().validate.status).toBe('done'); // back to the previous result
    daemon.release();
    await third;
    expect(editor.getState().validate.status).toBe('done');
  });

  it('marks a result stale as soon as the text is edited (no false green)', async () => {
    const { editor } = setup();
    editor.setText('window >> button[aid="OkButton"]');
    await editor.validate();
    expect(isValidateStale(editor.getState())).toBe(false);
    editor.setText('window >> button[aid="OkButton"');
    expect(isValidateStale(editor.getState())).toBe(true);
    expect(shownValidation(editor.getState())?.result.count).toBe(1); // still visible, but marked
    editor.setText('window >> button[aid="OkButton"]');
    expect(isValidateStale(editor.getState())).toBe(false); // the same text again
  });

  // Regression (review): while a new run was in progress, the previous result showed as current.
  it('keeps the previous result marked stale while a new run is in progress', async () => {
    const { daemon, editor } = setup();
    editor.setText('window >> button');
    await editor.validate();
    editor.setText('window >> list');
    daemon.hold();
    const running = editor.validate();
    expect(editor.getState().validate.status).toBe('running');
    expect(shownValidation(editor.getState())?.run.text).toBe('window >> button');
    expect(isValidateStale(editor.getState())).toBe(true);
    editor.setText('window >> list > listitem'); // typing during the run
    expect(isValidateStale(editor.getState())).toBe(true);
    daemon.release();
    await running;
    expect(isValidateStale(editor.getState())).toBe(true); // the finished run was for 'window >> list'
  });

  it('shows a syntax error of validate with its position', async () => {
    const { editor } = setup();
    editor.setText('window >> ?');
    await editor.validate();
    const state = editor.getState();
    expect(state.validate).toMatchObject({ status: 'failed', diagnostics: [{ code: 'SyntaxError', start: 10, end: 11 }] });
  });

  it('explains a timeout', async () => {
    const { daemon, editor } = setup();
    daemon.failures.set('selector.validate', new RpcError(-32003, 'The selector evaluation took longer than 5000 ms.'));
    editor.setText('window >> button');
    await editor.validate();
    expect(editor.getState().validate).toMatchObject({ status: 'failed', hint: expect.stringContaining('respond') as unknown });
  });
});

describe('SelectorEditor: attribute panel → text (AK7)', () => {
  async function loaded(target = INVOICE) {
    const { daemon, editor } = setup();
    editor.load(target, daemon.generated(target.elementId));
    await advance(AUTO_VALIDATE_DEBOUNCE_MS);
    return { daemon, editor };
  }

  it('after a load (pick/generate) the panel is the generated model and a validation follows', async () => {
    const { daemon, editor } = await loaded();
    const state = editor.getState();
    expect(state.text).toBe('window[aid="MainWindow"] >> listitem[name="Rechnung 0"]');
    expect(state.model).toMatchObject({ target: INVOICE, sync: 'synced', unique: true, selected: 2 });
    expect(state.model?.model).toEqual(daemon.generated('e:1000').model);
    expect(daemon.callsOf('selector.parse')).toHaveLength(1);
    expect(daemon.callsOf('selector.validate')[0]?.params).toMatchObject({ highlight: false, maxResults: EDITOR_MAX_RESULTS });
    expect(state.validate).toMatchObject({ status: 'done', run: { auto: true } });
  });

  it('a toggled attribute rebuilds the text via selector.build and validates automatically', async () => {
    const { daemon, editor } = await loaded();
    editor.setAttributeIncluded(2, 'name', false);
    expect(editor.getState().model?.sync).toBe('building');
    expect(isValidateStale(editor.getState())).toBe(true);
    await settle();
    const build = daemon.callsOf('selector.build')[0]?.params as { model: { segments: { attributes: { included: boolean }[] }[] } };
    expect(build.model.segments[2]?.attributes[0]?.included).toBe(false);
    expect(editor.getState().text).toBe('window[aid="MainWindow"] >> listitem');
    expect(editor.getState().model).toMatchObject({ sync: 'synced', unique: undefined });
    expect(daemon.callsOf('selector.parse')).toHaveLength(1); // the build's diagnostics are used, no extra parse
    expect(editorDiagnostics(editor.getState())).toEqual([]);

    expect(daemon.callsOf('selector.validate')).toHaveLength(1);
    await advance(AUTO_VALIDATE_DEBOUNCE_MS);
    expect(daemon.callsOf('selector.validate')).toHaveLength(2);
    expect(shownValidation(editor.getState())?.result.count).toBe(3);
  });

  it('deselecting an intermediate segment turns > into >>', async () => {
    const { editor } = await loaded();
    editor.setSegmentIncluded(1, true);
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] > list > listitem[name="Rechnung 0"]');
    editor.setSegmentIncluded(1, false);
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] >> listitem[name="Rechnung 0"]');
  });

  it('operator, value, case flag and :nth go into the model; changing them uses the attribute', async () => {
    const { daemon, editor } = await loaded();
    editor.setAttributeIncluded(1, 'aid', false);
    editor.setOperator(1, 'aid', 'prefix');
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] > list[aid^="InvoiceList"] > listitem[name="Rechnung 0"]');
    editor.setValue(2, 'name', 'Rechnung "1"');
    editor.setCaseInsensitive(2, 'name', true);
    editor.setNth(2, 2);
    editor.setNth(2, 0); // ignored
    await settle();
    expect(editor.getState().text).toBe(String.raw`window[aid="MainWindow"] > list[aid^="InvoiceList"] > listitem[name="Rechnung \"1\"" i]:nth(2)`);
    editor.setNth(2, undefined);
    await settle();
    expect(editor.getState().text).not.toContain(':nth');
    expect(daemon.callsOf('selector.build').length).toBeGreaterThanOrEqual(5);
  });

  it('~= with a threshold goes into the model; leaving ~= drops the threshold (S11)', async () => {
    const { daemon, editor } = await loaded();
    editor.setOperator(2, 'name', 'fuzzy');
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] >> listitem[name~="Rechnung 0"]');
    expect(editor.getState().model?.model.segments[2]?.attributes.find((a) => a.key === 'name')?.threshold).toBeUndefined();

    editor.setThreshold(2, 'name', 0.65);
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] >> listitem[name~="Rechnung 0" 0.65]');
    const built = daemon.callsOf('selector.build').at(-1)?.params as { model: { segments: { attributes: { key: string; threshold?: number }[] }[] } };
    expect(built.model.segments[2]?.attributes.find((a) => a.key === 'name')?.threshold).toBe(0.65);

    const builds = daemon.callsOf('selector.build').length;
    for (const invalid of [0, -1, 1.5, 0.1234, Number.NaN]) {
      editor.setThreshold(2, 'name', invalid);
    }
    editor.setThreshold(2, 'name', 0.65); // unchanged
    await settle();
    expect(daemon.callsOf('selector.build')).toHaveLength(builds);

    editor.setThreshold(2, 'name', undefined); // empty field = default 0.8
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] >> listitem[name~="Rechnung 0"]');

    editor.setThreshold(2, 'name', 0.9);
    editor.setOperator(2, 'name', 'eq');
    await settle();
    const name = editor.getState().model?.model.segments[2]?.attributes.find((a) => a.key === 'name');
    expect(name).toMatchObject({ op: 'eq', included: true });
    expect(name && 'threshold' in name).toBe(false);
    expect(editor.getState().text).toBe('window[aid="MainWindow"] >> listitem[name="Rechnung 0"]');

    editor.setThreshold(2, 'name', 0.7); // only meaningful for ~=
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] >> listitem[name="Rechnung 0"]');
  });

  it('a fuzzy selector validates through the daemon (S11)', async () => {
    const { daemon, editor } = await loaded();
    editor.setOperator(2, 'name', 'fuzzy');
    editor.setValue(2, 'name', 'Rechnung O');
    await settle();
    await editor.validate();
    expect(daemon.callsOf('selector.validate').at(-1)?.params).toMatchObject({ text: 'window[aid="MainWindow"] >> listitem[name~="Rechnung O"]' });
    expect(shownValidation(editor.getState())?.result.count).toBeGreaterThanOrEqual(1);
  });

  // Regression (review): Ctrl+Enter right after a panel change validated the text from before the change.
  it('validate waits for a pending build and evaluates its text', async () => {
    const { daemon, editor } = await loaded();
    daemon.hold();
    editor.setAttributeIncluded(2, 'name', false);
    const validating = editor.validate();
    daemon.release();
    await settle();
    daemon.release();
    await validating;
    const runs = daemon.callsOf('selector.validate').map((c) => (c.params as { text: string; highlight: boolean }));
    expect(runs.at(-1)).toMatchObject({ text: 'window[aid="MainWindow"] >> listitem', highlight: true });
    await advance(AUTO_VALIDATE_DEBOUNCE_MS);
    expect(daemon.callsOf('selector.validate')).toHaveLength(runs.length); // no extra automatic run afterwards
  });

  it('only the newest build counts (request sequencing)', async () => {
    const { daemon, editor } = await loaded();
    daemon.hold();
    editor.setSegmentIncluded(1, true);
    editor.setAttributeIncluded(1, 'aid', true);
    const builds = daemon.callsOf('selector.build');
    expect(builds.map((c) => c.signal?.aborted)).toEqual([true, false]);
    daemon.release();
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] > list[aid="InvoiceList"] > listitem[name="Rechnung 0"]');
    expect(editor.getState().model?.sync).toBe('synced');
  });

  it('ignores a late answer that ignores the abort', async () => {
    const daemon = new FakeDaemon(sampleTree());
    let lateBuild: ((value: { text: string; diagnostics: [] }) => void) | undefined;
    let builds = 0;
    const editor = new SelectorEditor((method, params, options) => {
      if (method === 'selector.build' && builds++ === 0) {
        return new Promise((resolve) => {
          lateBuild = resolve;
        });
      }
      return daemon.request(method, params, options);
    });
    editor.load(INVOICE, daemon.generated('e:1000'));
    editor.setSegmentIncluded(1, true);
    editor.setSegmentIncluded(1, false);
    await settle();
    lateBuild?.({ text: 'window >> stale', diagnostics: [] });
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] >> listitem[name="Rechnung 0"]');
  });

  it('shows an empty model as EmptyModel without validating', async () => {
    const { daemon, editor } = await loaded();
    editor.setSegmentIncluded(0, false);
    await settle();
    editor.setSegmentIncluded(2, false);
    await settle();
    await advance(AUTO_VALIDATE_DEBOUNCE_MS);
    expect(editor.getState().text).toBe('');
    expect(editor.getState().model?.diagnostics).toEqual([expect.objectContaining({ code: 'EmptyModel' })]);
    expect(daemon.callsOf('selector.validate')).toHaveLength(1); // only the one after the load
  });
});

describe('SelectorEditor: free edits → out of sync → relink (§5.6)', () => {
  async function loaded(target: EditorTarget = CANCEL) {
    const { daemon, editor } = setup();
    editor.load(target, daemon.generated(target.elementId));
    await advance(AUTO_VALIDATE_DEBOUNCE_MS);
    return { daemon, editor };
  }

  it('typing decouples the panel; panel changes are refused until relinked', async () => {
    const { daemon, editor } = await loaded();
    editor.setText('window[aid="MainWindow"] >> button[name="Cancel"]');
    expect(editor.getState().model?.sync).toBe('outOfSync');
    expect(editor.panelEditable).toBe(false);
    editor.setAttributeIncluded(1, 'name', true);
    await settle();
    expect(daemon.callsOf('selector.build')).toHaveLength(0);
    expect(editor.getState().text).toBe('window[aid="MainWindow"] >> button[name="Cancel"]');
  });

  it('typing right after a load cancels its automatic validation', async () => {
    const { daemon, editor } = setup();
    editor.load(CANCEL, daemon.generated('e:11'));
    await advance(AUTO_VALIDATE_DEBOUNCE_MS - 100);
    editor.setText('window >> button');
    await advance(10 * AUTO_VALIDATE_DEBOUNCE_MS);
    expect(daemon.callsOf('selector.validate')).toHaveLength(0);
  });

  it('drops the build diagnostics when the text is edited (their positions refer to the old text)', async () => {
    const { editor } = await loaded();
    editor.setSegmentIncluded(0, false);
    editor.setSegmentIncluded(1, false);
    await settle();
    expect(editor.getState().model?.diagnostics).toEqual([expect.objectContaining({ code: 'EmptyModel' })]);
    editor.setText('window');
    expect(editor.getState().model?.diagnostics).toEqual([]);
  });

  it('a build that finishes after the user typed is dropped', async () => {
    const { daemon, editor } = await loaded();
    daemon.hold();
    editor.setAttributeIncluded(1, 'name', true);
    editor.setText('window >> button');
    expect(daemon.callsOf('selector.build')[0]?.signal?.aborted).toBe(true);
    daemon.release();
    await settle();
    expect(editor.getState().text).toBe('window >> button');
    expect(editor.getState().model?.sync).toBe('outOfSync');
  });

  it('relink maps the text onto the element (selector.model) and syncs the panel', async () => {
    const { daemon, editor } = await loaded();
    editor.setText('window[aid="MainWindow"] >> button[name^="Can" i]');
    await editor.relink();
    expect(daemon.callsOf('selector.model')[0]?.params).toEqual({
      elementId: 'e:11',
      text: 'window[aid="MainWindow"] >> button[name^="Can" i]',
    });
    const model = editor.getState().model;
    expect(model).toMatchObject({ sync: 'synced', diagnostics: [], problem: undefined });
    expect(model?.model.segments[1]?.attributes).toEqual([
      { key: 'aid', op: 'eq', value: 'CancelButton', included: false, caseInsensitive: false },
      { key: 'name', op: 'prefix', value: 'Can', included: true, caseInsensitive: true },
    ]);
    expect(editor.getState().text).toBe('window[aid="MainWindow"] >> button[name^="Can" i]'); // the text stays as typed

    editor.setAttributeIncluded(1, 'aid', true); // the panel is live again
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] > button[aid="CancelButton", name^="Can" i]');
  });

  it('relink maps a fuzzy filter with its threshold (S11)', async () => {
    const { editor } = await loaded();
    editor.setText('window[aid="MainWindow"] >> button[name~="Cancle" 0.6 i]');
    await editor.relink();
    expect(editor.getState().model?.model.segments[1]?.attributes.find((a) => a.key === 'name')).toEqual({
      key: 'name',
      op: 'fuzzy',
      value: 'Cancle',
      included: true,
      caseInsensitive: true,
      threshold: 0.6,
    });
    editor.setThreshold(1, 'name', 0.75);
    await settle();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] > button[name~="Cancle" 0.75 i]'); // neighbours in the chain
  });

  it('relink reports mapping warnings (unmapped segment, target not mapped)', async () => {
    const { editor } = await loaded();
    editor.setText('window >> pane >> button');
    await editor.relink();
    expect(editor.getState().model).toMatchObject({ sync: 'synced', diagnostics: [{ code: 'UnmappedSegment', severity: 'warning' }] });

    editor.setText('window >> list');
    await editor.relink();
    expect(editor.getState().model?.diagnostics).toEqual([expect.objectContaining({ code: 'TargetNotMapped' })]);
  });

  it('relink with errors in the text keeps the panel out of sync and says why', async () => {
    const { editor } = await loaded();
    const before = editor.getState().model?.model;
    editor.setText('window >> button[');
    await editor.relink();
    const model = editor.getState().model;
    expect(model).toMatchObject({ sync: 'outOfSync', problem: expect.stringContaining('errors') as unknown });
    expect(model?.diagnostics[0]?.code).toBe('SyntaxError');
    expect(model?.model).toBe(before);
  });

  it('relink of a vanished element explains it', async () => {
    const { daemon, editor } = await loaded();
    editor.setText('window >> button');
    daemon.failures.set('selector.model:e:11', new RpcError(-32002, 'Unknown or expired elementId'));
    await editor.relink();
    expect(editor.getState().model).toMatchObject({ sync: 'outOfSync', problem: expect.stringContaining('no longer exists') as unknown });
  });

  it('typing during a relink cancels it', async () => {
    const { daemon, editor } = await loaded();
    editor.setText('window >> button');
    daemon.hold();
    const relink = editor.relink();
    expect(editor.getState().model?.sync).toBe('relinking');
    editor.setText('window >> button[name="x"]');
    expect(daemon.callsOf('selector.model')[0]?.signal?.aborted).toBe(true);
    daemon.release();
    await relink;
    expect(editor.getState().model?.sync).toBe('outOfSync');
  });

  it('reset to panel discards the edits', async () => {
    const { editor } = await loaded();
    editor.setText('window >> anything');
    await editor.resetToPanel();
    expect(editor.getState().text).toBe('window[aid="MainWindow"] > button[aid="CancelButton"]');
    expect(editor.getState().model?.sync).toBe('synced');
  });
});

describe('SelectorEditor: generate and connection', () => {
  it('generate fills editor and panel; a pick (load) meanwhile wins', async () => {
    const { daemon, editor } = setup();
    daemon.hold();
    const generating = editor.generate({ elementId: 'e:10', label: 'button · OK' });
    expect(editor.getState().generating?.elementId).toBe('e:10');
    editor.load(CANCEL, daemon.generated('e:11'));
    expect(daemon.callsOf('selector.generate')[0]?.signal?.aborted).toBe(true);
    daemon.release();
    await generating;
    expect(editor.getState().model?.target).toEqual(CANCEL);
    expect(editor.getState().generating).toBeUndefined();
  });

  it('clearElements keeps the text but forgets ids and aborts requests; onConnected checks the text again', async () => {
    const { daemon, editor } = setup();
    editor.load(CANCEL, daemon.generated('e:11'));
    daemon.hold();
    const validating = editor.validate();
    editor.clearElements();
    expect(daemon.callsOf('selector.validate')[0]?.signal?.aborted).toBe(true);
    expect(editor.getState()).toMatchObject({ model: undefined, validate: { status: 'idle' }, parse: { status: 'idle' } });
    expect(editor.getState().text).toBe('window[aid="MainWindow"] > button[aid="CancelButton"]');
    daemon.release();
    await validating;
    await advance(AUTO_VALIDATE_DEBOUNCE_MS);
    expect(daemon.callsOf('selector.validate')).toHaveLength(1); // the load's automatic validation was cancelled too

    editor.onConnected();
    await advance(PARSE_DEBOUNCE_MS);
    expect(editor.getState().parse).toMatchObject({ status: 'done', ok: true });
  });
});
