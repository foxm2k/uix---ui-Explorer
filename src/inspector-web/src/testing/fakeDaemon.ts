// Test double of the daemon for the inspector logic (tree, properties, picker, selectors). Only imported by tests.
import type { ActionCheck, ActionPolicyInfo, ActionResult, NodeSummary, RecordedStep, SelectorGenerateResult, UixMethodMap, UixNotificationMap } from '../generated/protocol.ts';
import type { UixRequest } from '../inspector/requests.ts';
import { RpcError } from '../rpc/errors.ts';
import type { RequestOptions } from '../rpc/jsonRpcClient.ts';
import {
  fakeSelectorAnchor,
  fakeSelectorBuild,
  fakeSelectorGenerate,
  fakeSelectorModel,
  fakeSelectorParse,
  fakeSelectorValidate,
  type FakeSelectorTree,
} from './fakeSelectors.ts';

export interface FakeRect {
  x: number;
  y: number;
  width: number;
  height: number;
}

export interface FakeElement {
  id: string;
  role: string;
  name?: string;
  aid?: string;
  /** UIA key `labeledby` (S12a): name of the label element. */
  labeledBy?: string;
  /** Screen rectangle for spatial anchors (S12a); absent = no rectangle (offscreen). */
  rect?: FakeRect;
  pid?: number;
  children?: FakeElement[];
  /** Present only in the raw view (e.g. a pane the control view skips). */
  rawOnly?: boolean;
  /** Driver of the element (SPEC-PHASE3); absent = `uia`. Children of another tech hang under their attach point. */
  tech?: string;
  /** `NodeSummary.alternateTechs` at an attach point (drivers that claim its window). */
  alternateTechs?: string[];
  /** Free attributes `attr.<name>` of a foreign element (CDP: HTML attributes); `""` = present but empty. */
  attrs?: Record<string, string>;
  /** Not listed by `tree.children` of its parent (a driver without stitching, e.g. `msaa`); paths and selectors still see it. */
  unstitched?: boolean;
}

export interface Call {
  method: keyof UixMethodMap;
  params: unknown;
  signal: AbortSignal | undefined;
}

type AnyHandler = (params: unknown) => void;

/** A 1x1 PNG (what the fake `element.screenshot` returns as `data`). */
export const FAKE_PNG_BASE64 = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgYGAAAAAEAAH2FzhVAAAAAElFTkSuQmCC';

export function summary(element: FakeElement): NodeSummary {
  return {
    elementId: element.id,
    tech: element.tech ?? 'uia',
    role: element.role,
    ...(element.name === undefined ? {} : { name: element.name }),
    ...(element.aid === undefined ? {} : { aid: element.aid }),
    pid: element.pid ?? 100,
    ...(element.rect === undefined ? {} : { rect: element.rect }),
    ...(element.alternateTechs === undefined ? {} : { alternateTechs: element.alternateTechs }),
    isOffscreen: false,
    hasChildren: (element.children?.length ?? 0) > 0,
  };
}

/**
 * In-memory daemon: answers tree/element/picker/highlight requests from a fixed element tree. Requests can be held
 * (`hold`) to test ordering and cancellation; `failures` makes a method fail for an elementId.
 */
export class FakeDaemon {
  readonly calls: Call[] = [];
  readonly failures = new Map<string, RpcError>();
  /** `element.screenshot` reports these elements as covered by another window. */
  readonly occluded = new Set<string>();
  /** The action policy (`system.hello.actionPolicy`); read-only by default: dry runs answer, executions fail with `ActionsDisabled`. */
  actionPolicy: ActionPolicyInfo = { enabled: false, processes: [], modes: [], techs: [], sensitiveInput: 'deny' };
  /** Actions that were really executed (not dry runs), in order. */
  readonly executed: { method: keyof UixMethodMap; params: Record<string, unknown> }[] = [];
  /** Elements watched by `tree.watch` (S24) and the view of the last call. */
  readonly watched = new Set<string>();
  watchedView: string | undefined;
  /** `tree.watch` rejects these ids with `limit` (as the daemon at its limits). */
  readonly rejectWatch = new Set<string>();
  /** The fake recording (S27): `undefined` = none. */
  recording: 'recording' | 'paused' | undefined;
  /** Steps `recorder.stop` returns (tests add them with `recordStep`). */
  readonly recordedSteps: RecordedStep[] = [];
  private readonly byId = new Map<string, { element: FakeElement; parent: FakeElement | undefined }>();
  private readonly handlers = new Map<string, Set<AnyHandler>>();
  private holding = false;
  private held: (() => void)[] = [];
  readonly root: FakeElement;

  constructor(root: FakeElement) {
    this.root = root;
    this.index(root, undefined);
  }

  /** The UI changed: a new element (e.g. a window or popup) appears under `parentId` (`inFront`: first child = top of the z-order for hit tests). */
  addChild(parentId: string, child: FakeElement, inFront = false): void {
    const parent = this.element(parentId);
    if (inFront) {
      (parent.children ??= []).unshift(child);
    } else {
      (parent.children ??= []).push(child);
    }
    this.index(child, parent);
  }

  /** The UI changed: an element (and everything below it) disappears. */
  removeElement(id: string): void {
    const entry = this.byId.get(id);
    if (entry?.parent) {
      entry.parent.children = entry.parent.children?.filter((child) => child.id !== id);
    }
    const forget = (element: FakeElement): void => {
      this.byId.delete(element.id);
      for (const child of element.children ?? []) {
        forget(child);
      }
    };
    if (entry) {
      forget(entry.element);
    }
  }

  /** The UI changed: an element gets another name (same elementId). */
  rename(id: string, name: string): void {
    this.element(id).name = name;
  }

  private index(element: FakeElement, parent: FakeElement | undefined): void {
    this.byId.set(element.id, { element, parent });
    for (const child of element.children ?? []) {
      this.index(child, element);
    }
  }

  /** Requests wait until `release()` (in arrival order). */
  hold(): void {
    this.holding = true;
  }

  release(): void {
    this.holding = false;
    const held = this.held;
    this.held = [];
    for (const run of held) {
      run();
    }
  }

  callsOf(method: keyof UixMethodMap): Call[] {
    return this.calls.filter((c) => c.method === method);
  }

  request: UixRequest = <K extends keyof UixMethodMap>(
    method: K,
    params: UixMethodMap[K]['params'],
    options?: RequestOptions,
  ): Promise<UixMethodMap[K]['result']> => {
    const signal = options?.signal;
    this.calls.push({ method, params, signal });
    return new Promise((resolve, reject) => {
      const run = (): void => {
        if (signal?.aborted) {
          reject(new RpcError(-32800, 'Request cancelled'));
          return;
        }
        try {
          resolve(this.answer(method, params));
        } catch (error) {
          reject(error instanceof Error ? error : new Error(String(error)));
        }
      };
      signal?.addEventListener('abort', () => {
        reject(new RpcError(-32800, 'Request cancelled'));
      });
      if (this.holding) {
        this.held.push(run);
      } else {
        queueMicrotask(run);
      }
    });
  };

  onNotification = <K extends keyof UixNotificationMap>(
    method: K,
    handler: (params: UixNotificationMap[K]) => void,
  ): (() => void) => {
    let set = this.handlers.get(method);
    if (!set) {
      set = new Set();
      this.handlers.set(method, set);
    }
    const wrapped = handler as AnyHandler;
    set.add(wrapped);
    return () => {
      set.delete(wrapped);
    };
  };

  /** The user did something while recording: a new step (`recorder.step`), as the daemon reports it. */
  recordStep(step: RecordedStep): void {
    this.recordedSteps.push(step);
    this.notify('recorder.step', { step });
  }

  /** The daemon updated a step (`recorder.stepUpdated`, e.g. its selector is ready). */
  updateStep(step: RecordedStep): void {
    const index = this.recordedSteps.findIndex((s) => s.id === step.id);
    if (index >= 0) {
      this.recordedSteps[index] = step;
    }
    this.notify('recorder.stepUpdated', { step });
  }

  notify<K extends keyof UixNotificationMap>(method: K, params: UixNotificationMap[K]): void {
    for (const handler of [...(this.handlers.get(method) ?? [])]) {
      handler(params);
    }
  }

  /** The tree as the fake selector engine sees it (control view, root → element chains). */
  private get selectorTree(): FakeSelectorTree {
    return { root: this.root, chain: (id) => this.path(id).map((node) => this.element(node.elementId)) };
  }

  /** What `selector.generate` answers for `id` (e.g. for a `picker.picked` notification). */
  generated(id: string): SelectorGenerateResult {
    return fakeSelectorGenerate(this.selectorTree, id);
  }

  /** Control-View path root → element, as `tree.ancestors`/`picker.picked.ancestors`. */
  path(id: string, view: 'control' | 'raw' | 'content' = 'control'): NodeSummary[] {
    const result: NodeSummary[] = [];
    for (let entry = this.byId.get(id); entry; entry = entry.parent ? this.byId.get(entry.parent.id) : undefined) {
      if (view !== 'raw' && entry.element.rawOnly) {
        continue;
      }
      result.unshift(summary(entry.element));
    }
    return result;
  }

  /** Deepest element of `tech` whose rectangle contains the point (unstitched elements included). */
  private deepestAt(element: FakeElement, x: number, y: number, tech: string): FakeElement | undefined {
    for (const child of element.children ?? []) {
      const deeper = this.deepestAt(child, x, y, tech);
      if (deeper) {
        return deeper;
      }
    }
    const r = element.rect;
    const inside = r !== undefined && x >= r.x && y >= r.y && x < r.x + r.width && y < r.y + r.height;
    return inside && (element.tech ?? 'uia') === tech ? element : undefined;
  }

  element(id: string): FakeElement {
    const entry = this.byId.get(id);
    if (!entry) {
      throw new Error(`unknown fake element ${id}`);
    }
    return entry.element;
  }

  private children(element: FakeElement, view: string): FakeElement[] {
    const result: FakeElement[] = [];
    for (const child of element.children ?? []) {
      if (child.unstitched) {
        continue; // reachable only through paths (fromPoint, validation matches)
      }
      if (view !== 'raw' && child.rawOnly) {
        result.push(...this.children(child, view)); // the view skips it and lifts its children
      } else {
        result.push(child);
      }
    }
    return result;
  }

  private check(method: string, id: string): FakeElement {
    const failure = this.failures.get(`${method}:${id}`) ?? this.failures.get(id);
    if (failure) {
      throw failure;
    }
    const entry = this.byId.get(id);
    if (!entry) {
      throw new RpcError(-32002, `Unknown or expired elementId '${id}'.`);
    }
    return entry.element;
  }

  /**
   * `action.*` (SPEC-PHASE4 §5): resolves the target (elementId, or a selector that must match exactly once), refuses an execution
   * on a read-only policy with `ActionsDisabled`, and answers like the daemon's `ActionResult` (a dry run on a read-only policy has
   * `policy: "actionsDisabled"`).
   */
  private act(method: keyof UixMethodMap, p: Record<string, unknown>): ActionResult {
    let element: FakeElement;
    if (typeof p.elementId === 'string') {
      element = this.check(method, p.elementId);
    } else {
      const found = fakeSelectorValidate(this.selectorTree, { text: String(p.selector) });
      if (found.count !== 1) {
        const reason = found.count === 0 ? 'notFound' : 'ambiguous';
        throw new RpcError(-32011, found.count === 0 ? 'No element matches the selector.' : `The selector matches ${String(found.count)} elements.`, {
          data: { reason, count: found.count, waitedMs: Number(p.timeoutMs ?? 0), unmet: ['unique'], matches: found.matches.slice(0, 5) },
        });
      }
      element = this.element(found.matches[0]?.elementId ?? '');
    }
    const dryRun = p.dryRun === true;
    const enabled = this.actionPolicy.enabled;
    if (!dryRun && !enabled) {
      throw new RpcError(-32009, 'Actions are disabled. Start the daemon with: uix daemon --allow-actions --allow-process <exe> --replace');
    }
    const checks: ActionCheck[] = [
      { name: 'unique', passed: true },
      { name: 'enabled', passed: true },
      ...(method === 'action.type' ? [{ name: 'editable', passed: true }] : []),
    ];
    if (!dryRun) {
      this.executed.push({ method, params: p });
    }
    return {
      executed: !dryRun,
      dryRun,
      target: summary(element),
      mode: p.mode === 'hardware' || method === 'action.sendKeys' ? 'hardware' : 'semantic',
      method: p.mode === 'hardware' && method === 'action.click' ? 'sendInput.click' : (ACTION_METHODS[method] ?? 'none'),
      waitedMs: 0,
      checks,
      ...(dryRun && !enabled ? { policy: 'actionsDisabled' } : {}),
      ...(!dryRun && (method === 'action.type' || method === 'action.focus') ? { verified: true } : {}),
      warnings: [],
    };
  }

  private answer<K extends keyof UixMethodMap>(method: K, params: UixMethodMap[K]['params']): UixMethodMap[K]['result'] {
    const p = params as Record<string, unknown>;
    const id = typeof p.elementId === 'string' ? p.elementId : '';
    const view = typeof p.view === 'string' ? p.view : 'control';
    const failure = this.failures.get(method); // a method-wide failure (e.g. 'selector.validate', 'picker.start')
    if (failure) {
      throw failure;
    }
    let result: unknown;
    switch (method) {
      case 'tree.roots':
        result = { nodes: [summary(this.root)] };
        break;
      case 'tree.children': {
        const all = this.children(this.check(method, id), view);
        const offset = typeof p.offset === 'number' ? p.offset : 0;
        const limit = typeof p.limit === 'number' ? p.limit : 1000;
        result = { nodes: all.slice(offset, offset + limit).map(summary), total: all.length };
        break;
      }
      case 'tree.watch': {
        const rejected = [];
        for (const watchId of (p.remove as string[] | undefined) ?? []) {
          this.watched.delete(watchId);
        }
        for (const watchId of (p.add as string[] | undefined) ?? []) {
          if (this.rejectWatch.has(watchId)) {
            rejected.push({ elementId: watchId, reason: 'limit' as const });
          } else if (this.byId.has(watchId)) {
            this.watched.add(watchId);
          } else {
            rejected.push({ elementId: watchId, reason: 'stale' as const });
          }
        }
        this.watchedView = view;
        result = { watched: this.watched.size, ...(rejected.length === 0 ? {} : { rejected }) };
        break;
      }
      case 'tree.unwatch':
        this.watched.clear();
        result = {};
        break;
      case 'tree.ancestors':
        this.check(method, id);
        result = { nodes: this.path(id, view === 'raw' ? 'raw' : 'control') };
        break;
      case 'element.properties': {
        const element = this.check(method, id);
        result = {
          properties: [
            { name: 'Name', value: element.name ?? '', valueType: 'string' },
            { name: 'AutomationId', value: element.aid ?? '', valueType: 'string' },
          ],
          patterns: ['Invoke'],
        };
        break;
      }
      case 'element.screenshot': {
        this.check(method, id);
        const max = typeof p.maxDimension === 'number' ? p.maxDimension : 80;
        const width = Math.min(80, max);
        const height = Math.max(1, Math.round((width * 40) / 80));
        result = {
          mimeType: 'image/png',
          data: FAKE_PNG_BASE64,
          width,
          height,
          rect: { x: 10, y: 20, width: 80, height: 40 },
          scale: width / 80,
          ...(this.occluded.has(id) ? { occluded: true } : { occluded: false }),
        };
        break;
      }
      case 'highlight.show': {
        const targets = (p.targets ?? []) as { elementId?: string }[];
        for (const target of targets) {
          if (target.elementId) {
            this.check(method, target.elementId);
          }
        }
        result = { highlightId: 'h:1' };
        break;
      }
      case 'selector.parse':
        result = fakeSelectorParse(String(p.text));
        break;
      case 'selector.validate':
        result = fakeSelectorValidate(this.selectorTree, params as UixMethodMap['selector.validate']['params']);
        break;
      case 'selector.generate':
        this.check(method, id);
        result = fakeSelectorGenerate(this.selectorTree, id);
        break;
      case 'selector.model':
        this.check(method, id);
        result = fakeSelectorModel(this.selectorTree, id, typeof p.text === 'string' ? p.text : undefined);
        break;
      case 'selector.anchor': {
        const target = this.check(method, id);
        const anchorId = typeof p.anchorElementId === 'string' ? p.anchorElementId : '';
        const anchor = this.check(method, anchorId);
        const context = typeof p.contextElementId === 'string' ? this.check(method, p.contextElementId) : undefined;
        result = fakeSelectorAnchor(this.selectorTree, target, anchor, context);
        break;
      }
      case 'selector.build':
        result = fakeSelectorBuild((params as UixMethodMap['selector.build']['params']).model);
        break;
      case 'element.fromPoint': {
        const tech = typeof p.tech === 'string' ? p.tech : 'uia';
        const found = this.deepestAt(this.root, Number(p.x), Number(p.y), tech);
        if (!found) {
          throw new RpcError(-32006, `No ${tech} element at ${String(p.x)},${String(p.y)}.`);
        }
        result = { node: summary(found) };
        break;
      }
      case 'picker.start':
      case 'picker.cancel':
        result = {};
        break;
      case 'action.click':
      case 'action.invoke':
      case 'action.focus':
      case 'action.type':
      case 'action.sendKeys':
      case 'action.select':
        result = this.act(method, p);
        break;
      case 'recorder.start':
        if (this.recording !== undefined) {
          throw new RpcError(-32005, 'A recording is already running.');
        }
        this.recording = 'recording';
        this.recordedSteps.length = 0;
        result = {};
        break;
      case 'recorder.pause':
      case 'recorder.resume':
        if (this.recording === undefined) {
          throw new RpcError(-32602, 'This connection has no recording.');
        }
        this.recording = method === 'recorder.pause' ? 'paused' : 'recording';
        result = {};
        break;
      case 'recorder.stop':
        if (this.recording === undefined) {
          throw new RpcError(-32602, 'This connection has no recording.');
        }
        this.recording = undefined;
        result = { steps: [...this.recordedSteps] };
        break;
      case 'code.export': {
        // Deterministic stand-in for Uix.Core/Codegen: one line per step, the language as header.
        const exported = params as UixMethodMap['code.export']['params'];
        const lines = exported.steps.map((s) => `${s.kind} ${s.selector ?? '?'}${s.redacted === true ? ' <secret>' : s.text !== undefined ? ` "${s.text}"` : ''}${s.keys !== undefined ? ` [${s.keys}]` : ''}`);
        result = { code: [`# ${exported.language}`, ...lines].join('\n'), warnings: exported.steps.filter((s) => s.selector === undefined).map((s) => `step ${String(s.id)}: no selector`) };
        break;
      }
      default:
        throw new RpcError(-32601, `fake daemon does not implement ${method}`);
    }
    return result as UixMethodMap[K]['result'];
  }
}

const ACTION_METHODS: Partial<Record<keyof UixMethodMap, string>> = {
  'action.click': 'uia.invoke',
  'action.invoke': 'uia.invoke',
  'action.focus': 'uia.setFocus',
  'action.type': 'uia.setValue',
  'action.sendKeys': 'sendInput.keys',
  'action.select': 'uia.selectionItem',
};

/** Desktop → window → pane(raw only) → 3 buttons, plus a list with many items for paging. */
export function sampleTree(listItems = 3): FakeElement {
  return {
    id: 'e:1',
    role: 'pane',
    name: 'Desktop 1',
    pid: 4,
    children: [
      {
        id: 'e:2',
        role: 'window',
        name: 'Test App',
        aid: 'MainWindow',
        pid: 200,
        children: [
          {
            id: 'e:3',
            role: 'pane',
            rawOnly: true,
            pid: 200,
            children: [
              { id: 'e:10', role: 'button', name: 'OK', aid: 'OkButton', pid: 200 },
              { id: 'e:11', role: 'button', name: 'Cancel', aid: 'CancelButton', pid: 200 },
              { id: 'e:12', role: 'text', name: 'Status: ready', pid: 200 },
            ],
          },
          {
            id: 'e:20',
            role: 'list',
            aid: 'InvoiceList',
            pid: 200,
            children: Array.from({ length: listItems }, (_, i) => ({
              id: `e:${1000 + i}`,
              role: 'listitem',
              name: `Rechnung ${i}`,
              pid: 200,
            })),
          },
        ],
      },
      { id: 'e:5', role: 'window', name: 'Other App', pid: 300 },
    ],
  };
}

/**
 * A form for spatial anchors (S12a/S12b): labels next to and above unnamed edits, an edit with only `labeledby`, two
 * labels with the same name (ambiguous anchor) and an edit without a rectangle.
 *
 *   Vorname:   [e:31        ]
 *   Nachname:  [e:33        ]
 *   Kommentar:
 *   [e:35                   ]
 *              [e:36 (labeledby Benutzername:)]
 *   Hinweis                       Hinweis
 */
export function formTree(): FakeElement {
  const at = (x: number, y: number, width: number, height: number): FakeRect => ({ x, y, width, height });
  return {
    id: 'e:1',
    role: 'pane',
    name: 'Desktop 1',
    pid: 4,
    children: [
      {
        id: 'e:2',
        role: 'window',
        name: 'Form',
        aid: 'FormWindow',
        pid: 200,
        rect: at(0, 0, 600, 400),
        children: [
          { id: 'e:30', role: 'text', name: 'Vorname:', pid: 200, rect: at(10, 10, 80, 20) },
          { id: 'e:31', role: 'edit', pid: 200, rect: at(100, 10, 200, 20) },
          { id: 'e:32', role: 'text', name: 'Nachname:', pid: 200, rect: at(10, 40, 80, 20) },
          { id: 'e:33', role: 'edit', pid: 200, rect: at(100, 40, 200, 20) },
          { id: 'e:34', role: 'text', name: 'Kommentar:', pid: 200, rect: at(10, 80, 80, 20) },
          { id: 'e:35', role: 'edit', pid: 200, rect: at(10, 110, 290, 60) },
          { id: 'e:36', role: 'edit', labeledBy: 'Benutzername:', pid: 200, rect: at(100, 200, 200, 20) },
          { id: 'e:37', role: 'text', name: 'Hinweis', pid: 200, rect: at(10, 300, 80, 20) },
          { id: 'e:38', role: 'text', name: 'Hinweis', pid: 200, rect: at(400, 300, 80, 20) },
          { id: 'e:39', role: 'edit', pid: 200 },
        ],
      },
    ],
  };
}

/**
 * Multi-tech (S18): a browser window (attach point with `alternateTechs: ['cdp', 'msaa']`) with a UIA document and button,
 * the stitched CDP document with a form, and an unstitched MSAA client with a list item. Rectangles make
 * `element.fromPoint { tech }` work.
 *
 *   e:2 window "Browser"            0,0 800x600   alternateTechs cdp, msaa
 *     e:40 document (uia)                 0,100 800x500
 *       e:41 button "Speichern" (uia)     100,200 120x30
 *     e:50 cdp #document (stitched)       0,100 800x500
 *       e:51 cdp form                     0,100 800x500
 *         e:52 cdp button "Speichern"     100,200 120x30   attr.data-testid=save, attr.disabled=""
 *     e:60 msaa client (unstitched)       0,100 800x500
 *       e:61 msaa list-item "Rechnung"    300,300 100x20
 *
 * With `web` (S29b) the window also lists `web` as alternate tech and has an unstitched extension document:
 *     e:70 web document (unstitched)      0,100 800x500
 *       e:72 web button "Speichern"       100,200 120x30   attr.data-testid=save
 */
export function multiTechTree(options: { web?: boolean } = {}): FakeElement {
  const at = (x: number, y: number, width: number, height: number): FakeRect => ({ x, y, width, height });
  const tree: FakeElement = {
    id: 'e:1',
    role: 'pane',
    name: 'Desktop 1',
    pid: 4,
    children: [
      {
        id: 'e:2',
        role: 'window',
        name: 'Browser',
        aid: 'BrowserWindow',
        pid: 700,
        rect: at(0, 0, 800, 600),
        alternateTechs: ['cdp', 'msaa'],
        children: [
          {
            id: 'e:40',
            role: 'document',
            name: 'Page',
            pid: 700,
            rect: at(0, 100, 800, 500),
            children: [{ id: 'e:41', role: 'button', name: 'Speichern', pid: 700, rect: at(100, 200, 120, 30) }],
          },
          {
            id: 'e:50',
            role: '#document',
            tech: 'cdp',
            pid: 700,
            rect: at(0, 100, 800, 500),
            children: [
              {
                id: 'e:51',
                role: 'form',
                tech: 'cdp',
                pid: 700,
                rect: at(0, 100, 800, 500),
                children: [
                  { id: 'e:52', role: 'button', name: 'Speichern', tech: 'cdp', pid: 700, rect: at(100, 200, 120, 30), attrs: { 'data-testid': 'save', disabled: '' } },
                ],
              },
            ],
          },
          {
            id: 'e:60',
            role: 'client',
            tech: 'msaa',
            unstitched: true,
            pid: 700,
            rect: at(0, 100, 800, 500),
            children: [{ id: 'e:61', role: 'list-item', name: 'Rechnung', tech: 'msaa', pid: 700, rect: at(300, 300, 100, 20) }],
          },
        ],
      },
    ],
  };
  if (options.web === true) {
    // S29b: the browser extension sees the same page; CDP stitches the window, so `web` is only an alternate tech (SPEC-PHASE6 §6.2).
    const window = tree.children?.[0];
    if (window !== undefined) {
      window.alternateTechs = ['cdp', 'msaa', 'web'];
      window.children = [
        ...(window.children ?? []),
        {
          id: 'e:70',
          role: 'document',
          tech: 'web',
          unstitched: true,
          pid: 700,
          rect: at(0, 100, 800, 500),
          children: [
            { id: 'e:72', role: 'button', name: 'Speichern', tech: 'web', pid: 700, rect: at(100, 200, 120, 30), attrs: { 'data-testid': 'save' } },
          ],
        },
      ];
    }
  }

  return tree;
}

/** Lets queued microtasks (fake responses) run. */
export async function settle(rounds = 20): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await Promise.resolve();
  }
}
