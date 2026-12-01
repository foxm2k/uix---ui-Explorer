// S12b: spatial anchors in the attribute panel (SelectorEditor), against the fake daemon's form tree.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { ModelSegment, SelectorBuildParams } from '../generated/protocol.ts';
import { RpcError } from '../rpc/errors.ts';
import { FakeDaemon, formTree, settle } from '../testing/fakeDaemon.ts';
import { AUTO_VALIDATE_DEBOUNCE_MS, SelectorEditor, isValidateStale, shownValidation, type EditorTarget } from './selectorEditor.ts';

const FIRST_NAME: EditorTarget = { elementId: 'e:31', label: 'edit' };
const USER_NAME: EditorTarget = { elementId: 'e:36', label: 'edit' };
const WINDOW = 'window[aid="FormWindow"]';

async function advance(ms: number): Promise<void> {
  vi.advanceTimersByTime(ms);
  await settle(40);
}

async function loaded(target: EditorTarget = FIRST_NAME) {
  const daemon = new FakeDaemon(formTree());
  const editor = new SelectorEditor(daemon.request);
  editor.load(target, daemon.generated(target.elementId));
  await advance(AUTO_VALIDATE_DEBOUNCE_MS);
  return { daemon, editor };
}

/** Adds the anchor as "Pick anchor" does and lets build and validation finish. */
async function withAnchor(anchorId = 'e:30', target: EditorTarget = FIRST_NAME) {
  const setup = await loaded(target);
  await setup.editor.addAnchor(1, target.elementId, anchorId, 'text · anchor');
  await settle();
  await advance(AUTO_VALIDATE_DEBOUNCE_MS);
  return setup;
}

function segment(editor: SelectorEditor, index = 1): ModelSegment | undefined {
  return editor.getState().model?.model.segments[index];
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
});

afterEach(() => {
  vi.useRealTimers();
});

describe('SelectorEditor: Pick anchor → selector.anchor → build (AK-A2)', () => {
  it('asks selector.anchor in the context of the previous used segment, adds the anchor and rebuilds the text at once', async () => {
    const { daemon, editor } = await loaded();
    expect(editor.getState().text).toBe(`${WINDOW} > edit`);
    const builds = daemon.callsOf('selector.build').length;

    const adding = editor.addAnchor(1, 'e:31', 'e:30', 'text · Vorname:');
    expect(editor.getState().model?.anchorPick).toEqual({ status: 'resolving', segment: 1, anchorLabel: 'text · Vorname:' });
    await adding;
    expect(daemon.callsOf('selector.anchor')[0]?.params).toEqual({ elementId: 'e:31', anchorElementId: 'e:30', contextElementId: 'e:2' });
    // The model changes at once; the text follows with exactly one build (no timer in between: AK-A2 ≤ 100 ms).
    expect(segment(editor)?.anchors).toEqual([{ relation: 'rightOf', selector: 'text[name="Vorname:"]', included: true, elementId: 'e:30' }]);
    expect(editor.getState().model?.sync).toBe('building');
    await settle();
    expect(daemon.callsOf('selector.build')).toHaveLength(builds + 1);
    expect(editor.getState().text).toBe(`${WINDOW} > edit:right-of(text[name="Vorname:"])`);
    expect(editor.getState().model).toMatchObject({
      sync: 'synced',
      anchorPick: { status: 'added', segment: 1, unique: true, diagnostics: [] },
    });

    // The debounced validation follows and reports the anchor count of the segment.
    await advance(AUTO_VALIDATE_DEBOUNCE_MS);
    const result = shownValidation(editor.getState())?.result;
    expect(result?.count).toBe(1);
    expect(result?.matches[0]?.elementId).toBe('e:31');
    expect(result?.segments[1]?.anchors).toEqual([{ index: 0, text: 'text[name="Vorname:"]', candidates: 1 }]);
  });

  it('without a previous used segment the context is left to the daemon (top-level window of the target)', async () => {
    const { daemon, editor } = await loaded();
    editor.setSegmentIncluded(0, false);
    await settle();
    await editor.addAnchor(1, 'e:31', 'e:30', 'text · Vorname:');
    expect(daemon.callsOf('selector.anchor')[0]?.params).toEqual({ elementId: 'e:31', anchorElementId: 'e:30' });
    await settle();
    expect(editor.getState().text).toBe('>> edit:right-of(text[name="Vorname:"])');
  });

  it('shows the daemon notes for an anchor that is not unique (:nth added, AmbiguousAnchor) and a far near with maxDistance', async () => {
    const { editor } = await withAnchor('e:38');
    expect(editor.getState().text).toBe(`${WINDOW} > edit:near(text[name="Hinweis"]:nth(2), 288)`);
    expect(editor.getState().model?.anchorPick).toMatchObject({
      status: 'added',
      unique: false,
      diagnostics: [expect.objectContaining({ code: 'AmbiguousAnchor', severity: 'warning' })],
    });
  });

  it('a failing selector.anchor (anchor = the element itself) explains it and leaves model and text unchanged', async () => {
    const { daemon, editor } = await loaded();
    const before = editor.getState();
    await editor.addAnchor(1, 'e:31', 'e:31', 'edit');
    await settle();
    const after = editor.getState();
    expect(after.text).toBe(before.text);
    expect(after.model?.model).toBe(before.model?.model);
    expect(after.model?.anchorPick).toEqual({ status: 'failed', segment: 1, anchorLabel: 'edit', message: 'The anchor is the element itself.' });
    expect(daemon.callsOf('selector.build')).toHaveLength(0);

    editor.dismissAnchorPick();
    expect(editor.getState().model?.anchorPick).toBeUndefined();
  });

  it('a panel edit while selector.anchor runs cancels it: the late anchor does not land on the changed model (review S12b)', async () => {
    const { daemon, editor } = await loaded();
    daemon.hold();
    const adding = editor.addAnchor(1, 'e:31', 'e:30', 'text · Vorname:');
    editor.setAttributeIncluded(0, 'name', true);
    expect(daemon.callsOf('selector.anchor')[0]?.signal?.aborted).toBe(true);
    expect(editor.getState().model?.anchorPick).toBeUndefined();
    daemon.release();
    await adding;
    await settle();
    expect(segment(editor)?.anchors).toBeUndefined();
    expect(daemon.callsOf('selector.build')).toHaveLength(1);
    expect(editor.getState().text).toBe('window[aid="FormWindow", name="Form"] > edit');
  });

  it('a panel build that fails while selector.anchor runs never leaves the pick "resolving" (review S12b)', async () => {
    const { daemon, editor } = await loaded();
    daemon.failures.set('selector.build', new RpcError(-32003, 'build timed out'));
    editor.setNth(1, 1); // panel change; its build fails …
    daemon.hold();
    const adding = editor.addAnchor(1, 'e:31', 'e:30', 'text · Vorname:'); // … while selector.anchor is still pending
    await settle();
    expect(editor.getState().model?.sync).toBe('outOfSync');
    expect(editor.getState().model?.anchorPick).toBeUndefined(); // no endless spinner
    expect(daemon.callsOf('selector.anchor')[0]?.signal?.aborted).toBe(true);
    daemon.release();
    await adding;
    await settle();
    expect(editor.getState().model?.anchorPick).toBeUndefined();
    expect(segment(editor)?.anchors).toBeUndefined();
  });

  it('re-picking an unused anchor uses it again instead of adding a duplicate', async () => {
    const { editor } = await withAnchor();
    editor.setAnchorIncluded(1, 0, false);
    await settle();
    expect(editor.getState().text).toBe(`${WINDOW} > edit`);
    await editor.addAnchor(1, 'e:31', 'e:30', 'text · Vorname:');
    await settle();
    expect(segment(editor)?.anchors).toEqual([expect.objectContaining({ relation: 'rightOf', included: true })]);
    expect(editor.getState().text).toBe(`${WINDOW} > edit:right-of(text[name="Vorname:"])`);
    expect(editor.getState().model?.anchorPick?.status).toBe('added');
  });

  it('no anchor pick for the top-level window segment (its context is the desktop)', async () => {
    const { editor } = await loaded();
    expect(editor.canPickAnchor(0)).toBe(false);
    expect(editor.canPickAnchor(1)).toBe(true);
  });

  it('a nearby near anchor has no maxDistance (only a far one gets it, SPEC-PHASE2 §6)', async () => {
    const { editor } = await withAnchor('e:37', USER_NAME);
    expect(editor.getState().text).toBe(`${WINDOW} > edit[labeledby="Benutzername:"]:near(text[name="Hinweis"]:nth(1))`);
  });

  it('the same anchor twice is not added again', async () => {
    const { daemon, editor } = await withAnchor();
    const builds = daemon.callsOf('selector.build').length;
    await editor.addAnchor(1, 'e:31', 'e:30', 'text · Vorname:');
    await settle();
    expect(segment(editor)?.anchors).toHaveLength(1);
    expect(editor.getState().model?.anchorPick).toMatchObject({ status: 'failed', message: 'This anchor is already part of the segment.' });
    expect(daemon.callsOf('selector.build')).toHaveLength(builds);
  });

  it('typing while selector.anchor runs cancels it: the anchor is dropped, the typed text stays', async () => {
    const { daemon, editor } = await loaded();
    daemon.hold();
    const adding = editor.addAnchor(1, 'e:31', 'e:30', 'text · Vorname:');
    editor.setText('window >> edit');
    expect(daemon.callsOf('selector.anchor')[0]?.signal?.aborted).toBe(true);
    daemon.release();
    await adding;
    await settle();
    expect(editor.getState().text).toBe('window >> edit');
    expect(editor.getState().model).toMatchObject({ sync: 'outOfSync', anchorPick: undefined });
    expect(segment(editor)?.anchors).toBeUndefined();
  });

  it('a new pick (load) while selector.anchor runs wins; the late anchor is ignored', async () => {
    const { daemon, editor } = await loaded();
    daemon.hold();
    const adding = editor.addAnchor(1, 'e:31', 'e:30', 'text · Vorname:');
    editor.load(USER_NAME, daemon.generated('e:36'));
    daemon.release();
    await adding;
    await settle();
    expect(editor.getState().text).toBe(`${WINDOW} > edit[labeledby="Benutzername:"]`);
    expect(segment(editor)?.anchors).toBeUndefined();
    expect(editor.getState().model?.anchorPick).toBeUndefined();
  });

  it('an anchor for a segment of an older model (other element) is ignored without a request', async () => {
    const { daemon, editor } = await loaded();
    await editor.addAnchor(1, 'e:33', 'e:32', 'text · Nachname:');
    expect(daemon.callsOf('selector.anchor')).toHaveLength(0);
    expect(editor.getState().model?.anchorPick).toBeUndefined();
  });

  it('out of sync: the anchor is not added and the panel says to relink first', async () => {
    const { daemon, editor } = await loaded();
    editor.setText('window >> edit');
    expect(editor.canPickAnchor(1)).toBe(false);
    await editor.addAnchor(1, 'e:31', 'e:30', 'text · Vorname:');
    expect(daemon.callsOf('selector.anchor')).toHaveLength(0);
    expect(editor.getState().model?.anchorPick).toMatchObject({ status: 'failed', message: expect.stringContaining('relink first') as string });
  });
});

describe('SelectorEditor: editing anchors in the panel', () => {
  it('relation, selector, max distance and the checkbox rebuild the text via selector.build', async () => {
    const { daemon, editor } = await withAnchor();

    editor.setAnchorRelation(1, 0, 'below');
    expect(editor.getState().model?.sync).toBe('building');
    expect(isValidateStale(editor.getState())).toBe(true);
    await settle();
    const build = daemon.callsOf('selector.build').at(-1)?.params as SelectorBuildParams;
    expect(build.model.segments[1]?.anchors?.[0]).toMatchObject({ relation: 'below', selector: 'text[name="Vorname:"]', included: true });
    expect(editor.getState().text).toBe(`${WINDOW} > edit:below(text[name="Vorname:"])`);

    editor.setAnchorSelector(1, 0, 'text[name="Kommentar:"]');
    await settle();
    expect(editor.getState().text).toBe(`${WINDOW} > edit:below(text[name="Kommentar:"])`);
    await advance(AUTO_VALIDATE_DEBOUNCE_MS);
    expect(shownValidation(editor.getState())?.result.matches.map((m) => m.elementId)).toEqual(['e:35']); // 10 px below the label

    editor.setAnchorMaxDistance(1, 0, 5);
    await settle();
    expect(editor.getState().text).toBe(`${WINDOW} > edit:below(text[name="Kommentar:"], 5)`);
    await advance(AUTO_VALIDATE_DEBOUNCE_MS);
    expect(shownValidation(editor.getState())?.result.count).toBe(0);
    editor.setAnchorMaxDistance(1, 0, 40);
    await settle();
    expect(editor.getState().text).toBe(`${WINDOW} > edit:below(text[name="Kommentar:"], 40)`);

    // Invalid distances are ignored (the field keeps them locally); undefined removes the limit.
    const builds = daemon.callsOf('selector.build').length;
    editor.setAnchorMaxDistance(1, 0, 0);
    editor.setAnchorMaxDistance(1, 0, 2.5);
    editor.setAnchorMaxDistance(1, 0, 40); // unchanged
    expect(daemon.callsOf('selector.build')).toHaveLength(builds);
    editor.setAnchorMaxDistance(1, 0, undefined);
    await settle();
    expect(segment(editor)?.anchors?.[0]).not.toHaveProperty('maxDistance');
    expect(editor.getState().text).toBe(`${WINDOW} > edit:below(text[name="Kommentar:"])`);

    editor.setAnchorIncluded(1, 0, false);
    await settle();
    expect(editor.getState().text).toBe(`${WINDOW} > edit`);
    expect(segment(editor)?.anchors?.[0]?.included).toBe(false);
    editor.setAnchorIncluded(1, 0, true);
    await settle();
    expect(editor.getState().text).toBe(`${WINDOW} > edit:below(text[name="Kommentar:"])`);
  });

  it('changing an unused anchor uses it and its segment', async () => {
    const { editor } = await withAnchor();
    editor.setAnchorIncluded(1, 0, false);
    editor.setSegmentIncluded(1, false);
    await settle();
    editor.setAnchorRelation(1, 0, 'near');
    await settle();
    expect(segment(editor)).toMatchObject({ included: true, anchors: [{ relation: 'near', included: true }] });
    expect(editor.getState().text).toBe(`${WINDOW} > edit:near(text[name="Vorname:"])`);
  });

  it('removing the last anchor drops the anchors field (the v1 form of the segment)', async () => {
    const { daemon, editor } = await withAnchor();
    editor.removeAnchor(1, 5); // out of range: nothing happens
    editor.removeAnchor(1, 0);
    await settle();
    expect(segment(editor)).not.toHaveProperty('anchors');
    const build = daemon.callsOf('selector.build').at(-1)?.params as SelectorBuildParams;
    expect(build.model.segments[1]).not.toHaveProperty('anchors');
    expect(editor.getState().text).toBe(`${WINDOW} > edit`);
  });

  it('an anchor selector that does not parse is reported by the build at its position; no automatic validation', async () => {
    const { daemon, editor } = await withAnchor();
    const validations = daemon.callsOf('selector.validate').length;
    editor.setAnchorSelector(1, 0, 'text[name=');
    await settle();
    const state = editor.getState();
    expect(state.text).toBe(`${WINDOW} > edit:right-of(text[name=)`);
    expect(state.model?.diagnostics).toEqual([expect.objectContaining({ severity: 'error', code: 'SyntaxError' })]);
    expect(state.model?.diagnostics[0]?.start).toBeGreaterThan(state.text.indexOf('right-of'));
    await advance(10 * AUTO_VALIDATE_DEBOUNCE_MS);
    expect(daemon.callsOf('selector.validate')).toHaveLength(validations);
  });

  it('only the newest build counts while anchors are edited quickly (sequencing as in S7)', async () => {
    const { daemon, editor } = await withAnchor();
    daemon.hold();
    editor.setAnchorSelector(1, 0, 'text[name="N');
    editor.setAnchorSelector(1, 0, 'text[name="Na');
    editor.setAnchorSelector(1, 0, 'text[name="Nachname:"]');
    const builds = daemon.callsOf('selector.build').slice(-3);
    expect(builds.map((c) => c.signal?.aborted)).toEqual([true, true, false]);
    daemon.release();
    await settle();
    expect(editor.getState().text).toBe(`${WINDOW} > edit:right-of(text[name="Nachname:"])`);
    await advance(AUTO_VALIDATE_DEBOUNCE_MS);
    expect(shownValidation(editor.getState())?.result.matches.map((m) => m.elementId)).toEqual(['e:33']);
  });

  it('anchor edits are refused while the panel is out of sync', async () => {
    const { daemon, editor } = await withAnchor();
    editor.setText(`${WINDOW} > edit`);
    const builds = daemon.callsOf('selector.build').length;
    editor.setAnchorRelation(1, 0, 'below');
    editor.removeAnchor(1, 0);
    await settle();
    expect(daemon.callsOf('selector.build')).toHaveLength(builds);
    expect(segment(editor)?.anchors).toHaveLength(1);
  });
});

describe('SelectorEditor: validation with anchors', () => {
  it('reports anchor counts per segment and the warnings AnchorNotFound, AmbiguousAnchor and MissingBounds', async () => {
    const { editor } = await loaded();
    editor.setText('window >> edit:right-of(text[name="Nope"])');
    await editor.validate();
    let result = shownValidation(editor.getState())?.result;
    expect(result?.count).toBe(0);
    expect(result?.segments[1]?.anchors).toEqual([{ index: 0, text: 'text[name="Nope"]', candidates: 0 }]);
    expect(result?.diagnostics.map((d) => d.code)).toContain('AnchorNotFound');
    const notFound = result?.diagnostics.find((d) => d.code === 'AnchorNotFound');
    expect(editor.getState().text.slice(notFound?.start, notFound?.end)).toBe('text[name="Nope"]');

    editor.setText('window >> edit:near(text[name="Hinweis"])');
    await editor.validate();
    result = shownValidation(editor.getState())?.result;
    expect(result?.segments[1]?.anchors).toEqual([{ index: 0, text: 'text[name="Hinweis"]', candidates: 2 }]);
    expect(result?.diagnostics.map((d) => d.code)).toEqual(['AmbiguousAnchor', 'MissingBounds']);
    expect(result?.diagnostics.every((d) => d.severity === 'warning')).toBe(true);
  });
});

describe('SelectorEditor: anchors and relink (out of sync)', () => {
  it('relink takes anchors of the text over structurally (included, no elementId); the panel can edit them again', async () => {
    const { editor } = await loaded();
    editor.setText('window >> edit:below(text[name="Kommentar:"], 40):nth(1)');
    expect(editor.getState().model?.sync).toBe('outOfSync');
    await editor.relink();
    const model = editor.getState().model;
    expect(model?.sync).toBe('synced');
    expect(segment(editor)).toMatchObject({
      included: true,
      nth: 1,
      anchors: [{ relation: 'below', selector: 'text[name="Kommentar:"]', maxDistance: 40, included: true }],
    });
    expect(segment(editor)?.anchors?.[0]).not.toHaveProperty('elementId');

    editor.setAnchorMaxDistance(1, 0, undefined);
    await settle();
    expect(editor.getState().text).toBe('window > edit:below(text[name="Kommentar:"]):nth(1)'); // the window segment has no filter
  });

  it('a relink drops the outcome of an earlier anchor pick and cancels a running one', async () => {
    const { daemon, editor } = await withAnchor();
    expect(editor.getState().model?.anchorPick?.status).toBe('added');
    daemon.hold();
    const adding = editor.addAnchor(1, 'e:31', 'e:32', 'text · Nachname:');
    editor.setText(`${WINDOW} > edit:right-of(text[name="Vorname:"])`);
    const relinking = editor.relink();
    daemon.release();
    await Promise.all([adding, relinking]);
    await settle();
    expect(editor.getState().model).toMatchObject({ sync: 'synced', anchorPick: undefined });
    expect(segment(editor)?.anchors).toEqual([{ relation: 'rightOf', selector: 'text[name="Vorname:"]', included: true }]);
  });
});

describe('SelectorEditor: labeledby (S12a) is a regular attribute', () => {
  it('shows, toggles and rewrites labeledby like any other attribute', async () => {
    const { daemon, editor } = await loaded(USER_NAME);
    expect(editor.getState().text).toBe(`${WINDOW} > edit[labeledby="Benutzername:"]`);
    expect(segment(editor)?.attributes).toEqual([{ key: 'labeledby', op: 'eq', value: 'Benutzername:', included: true, caseInsensitive: false }]);
    expect(shownValidation(editor.getState())?.result.matches.map((m) => m.elementId)).toEqual(['e:36']);

    editor.setOperator(1, 'labeledby', 'prefix');
    editor.setValue(1, 'labeledby', 'Benutzer');
    await settle();
    expect(editor.getState().text).toBe(`${WINDOW} > edit[labeledby^="Benutzer"]`);
    editor.setAttributeIncluded(1, 'labeledby', false);
    await settle();
    expect(editor.getState().text).toBe(`${WINDOW} > edit`);
    const build = daemon.callsOf('selector.build').at(-1)?.params as SelectorBuildParams;
    expect(build.model.segments[1]?.attributes[0]).toMatchObject({ key: 'labeledby', included: false });
  });
});
