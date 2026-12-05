import type { ActionPolicyInfo, DriverStatus, NodeSummary, PickerPickedNotification, TreeView } from '../generated/protocol.ts';
import { ActionSandbox, type ActionTarget, type TargetSource } from '../actions/actionSandbox.ts';
import { isRpcError } from '../rpc/errors.ts';
import { PickController, type Subscribe } from '../picker/pickController.ts';
import { HOST_TECH, segmentLabel } from '../selector/display.ts';
import { PropertyLoader } from '../properties/propertyLoader.ts';
import { ScreenshotLoader } from '../screenshot/screenshotLoader.ts';
import { SelectorEditor, shownValidation } from '../selector/selectorEditor.ts';
import { LiveRefresh } from '../tree/liveRefresh.ts';
import { RecorderStore } from '../recorder/recorderStore.ts';
import { TreeStore, type TreeNode } from '../tree/treeStore.ts';
import { driverStatusesOf } from './drivers.ts';
import { describeElementError, nodeLabel, type ElementError, type UixRequest } from './requests.ts';

export type Notice = { level: 'info' | 'error'; text: string; hint?: string | undefined } | undefined;

/** What the workspace needs from the connection (implemented by `ConnectionManager`). */
export interface WorkspaceConnection {
  request: UixRequest;
  onNotification: Subscribe;
  hostProcessIds: () => readonly number[];
  activateHost: () => void;
  /** Capabilities of the connected daemon (`system.hello`); absent = none of the optional features (tests). */
  capabilities?: () => readonly string[];
  /**
   * Drivers of the connected daemon with their state (`system.hello.driverStatus`, SPEC-PHASE3 §9); a daemon before
   * Phase 3 only lists the ready ones in `drivers`. Absent = only UIA (tests).
   */
  drivers?: () => { ready: readonly string[]; status: readonly DriverStatus[] | undefined };
  /** `system.hello.actionPolicy` (SPEC-PHASE4 §7); absent = read-only (tests, daemons before Phase 4). */
  actionPolicy?: () => ActionPolicyInfo | undefined;
}

type Listener = () => void;

/**
 * Ties the inspector panes together: tree selection loads properties, a pick reveals its path in the tree, selects
 * the element and loads its selector into the editor and the attribute panel, the Highlight button marks the selected
 * element, validation matches can be shown in the tree. Lives as long as the page;
 * `onConnected`/`onDisconnected` follow the connection (elementIds of an earlier daemon are meaningless).
 */
export class Workspace {
  readonly tree: TreeStore;
  readonly properties: PropertyLoader;
  /** Screenshot preview of the selection (S10); only used when the daemon reports the `screenshot` capability. */
  readonly screenshot: ScreenshotLoader;
  readonly pick: PickController;
  readonly editor: SelectorEditor;
  /** "Test action" (S23); only shown when the daemon reports the `actions` capability. */
  readonly actions: ActionSandbox;
  /** "Live refresh" of the tree (S24); only active when the daemon reports the `treeWatch` capability. */
  readonly live: LiveRefresh;
  /** "Recorder" (S27); only shown when the daemon reports the `recorder` capability. Locks pick and Execute while it records. */
  readonly recorder: RecorderStore;
  private readonly connection: WorkspaceConnection;
  private readonly listeners = new Set<Listener>();
  private notice: Notice;
  private version = 0;
  /** Preferred driver of the next pick (`picker.start { tech }`); `undefined` = the daemon's default choice ("Auto"). */
  private pickTechChoice: string | undefined;
  /** "Inspect with …" in progress (tech). */
  private inspectingTech: string | undefined;

  constructor(connection: WorkspaceConnection) {
    this.connection = connection;
    this.tree = new TreeStore(connection.request);
    this.properties = new PropertyLoader(connection.request);
    this.screenshot = new ScreenshotLoader(connection.request);
    this.editor = new SelectorEditor(connection.request);
    this.pick = new PickController({
      request: connection.request,
      onNotification: connection.onNotification,
      hostProcessIds: connection.hostProcessIds,
      onPicked: (pick) => {
        void this.applyPick(pick);
      },
      onAnchorPicked: (pick, purpose) => {
        // The target stays: no tree reveal, no properties; only the segment gets the anchor (S12b).
        void this.editor.addAnchor(purpose.segment, purpose.segmentElementId, pick.node.elementId, nodeLabel(pick.node));
      },
      onFinished: () => {
        connection.activateHost();
      },
    });
    this.actions = new ActionSandbox({
      request: connection.request,
      policy: () => connection.actionPolicy?.(),
      isPicking: () => this.pick.isActive,
      isRecording: () => this.recorder.isActive,
      target: (source) => this.actionTarget(source),
    });
    this.recorder = new RecorderStore({
      request: connection.request,
      onNotification: connection.onNotification,
      supported: () => this.recorderSupported,
      isPicking: () => this.pick.isActive,
      isActing: () => this.actions.running,
      openInEditor: (selector) => {
        this.editor.setText(selector);
        void this.editor.validate();
      },
    });
    this.live = new LiveRefresh({
      request: connection.request,
      onNotification: connection.onNotification,
      tree: this.tree,
      supported: () => this.treeWatchSupported,
      picking: this.pick,
      onSelectionRemoved: ({ removed, selectedId }) => {
        // The selection stays on the nearest ancestor; the details say what happened instead of showing the ancestor.
        this.properties.markRemoved(nodeLabel(removed), selectedId);
        this.screenshot.clear();
      },
    });
  }

  subscribe = (listener: Listener): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  getVersion = (): number => this.version;

  get currentNotice(): Notice {
    return this.notice;
  }

  /** The daemon can capture screenshots (`element.screenshot`, capability `screenshot`). */
  get screenshotSupported(): boolean {
    return this.connection.capabilities?.().includes('screenshot') ?? false;
  }

  /** The daemon understands the fuzzy operator `~=` (capability `fuzzy`, S11); the attribute panel offers it only then. */
  get fuzzySupported(): boolean {
    return this.connection.capabilities?.().includes('fuzzy') ?? false;
  }

  /** The daemon evaluates spatial anchors and offers `selector.anchor` (capability `spatial`, S12a); the panel shows anchors then. */
  get spatialSupported(): boolean {
    return this.connection.capabilities?.().includes('spatial') ?? false;
  }

  /** The daemon speaks multi-tech selectors and driver choices (capability `multitech`, SPEC-PHASE3 §2). */
  get multitechSupported(): boolean {
    return this.connection.capabilities?.().includes('multitech') ?? false;
  }

  /** The daemon knows the `action.*` methods (capability `actions`, SPEC-PHASE4 §2); Dry run works then, Execute needs the policy. */
  get actionsSupported(): boolean {
    return this.connection.capabilities?.().includes('actions') ?? false;
  }

  /** The daemon reports changes of watched elements (`tree.watch`, capability `treeWatch`, S24). */
  get treeWatchSupported(): boolean {
    return this.connection.capabilities?.().includes('treeWatch') ?? false;
  }

  /** The daemon records user input as steps and exports code (`recorder.*`, `code.export`, capability `recorder`, S27). */
  get recorderSupported(): boolean {
    return this.connection.capabilities?.().includes('recorder') ?? false;
  }

  /** The daemon's action policy (`system.hello.actionPolicy`); `undefined` or `enabled: false` = read-only. */
  get actionPolicy(): ActionPolicyInfo | undefined {
    return this.connection.actionPolicy?.();
  }

  /** Target of a test action: the selector in the editor, or the element selected in the tree. */
  actionTarget(source: TargetSource): ActionTarget | undefined {
    if (source === 'selector') {
      const text = this.editor.getState().text.trim();
      return text === '' ? undefined : { selector: text, label: text };
    }
    const node = this.tree.selectedNode;
    return node ? { elementId: node.summary.elementId, label: nodeLabel(node.summary) } : undefined;
  }

  /**
   * Every configured driver with its state: `driverStatus` of `system.hello`, or – from a daemon that does not send it –
   * the ready drivers of `drivers`.
   */
  get driverStatuses(): readonly DriverStatus[] {
    const drivers = this.connection.drivers?.();
    if (!drivers) {
      return [{ tech: HOST_TECH, state: 'ready' }];
    }
    return driverStatusesOf({ drivers: [...drivers.ready], ...(drivers.status === undefined ? {} : { driverStatus: [...drivers.status] }) });
  }

  /** Ready drivers (the picker's choice offers these; others are shown disabled with their reason). */
  get readyTechs(): readonly string[] {
    return this.driverStatuses.filter((d) => d.state === 'ready').map((d) => d.tech);
  }

  get pickTech(): string | undefined {
    return this.pickTechChoice;
  }

  /** Picker driver choice: `undefined` = Auto (UIA, or the driver that owns the window, e.g. Java). */
  setPickTech(tech: string | undefined): void {
    if (tech !== this.pickTechChoice) {
      this.pickTechChoice = tech;
      this.changed();
    }
  }

  get inspecting(): string | undefined {
    return this.inspectingTech;
  }

  /**
   * Drivers that can inspect `node` instead of its own driver ("Inspect with …", SPEC-PHASE3 §11): the `alternateTechs` the
   * daemon reports at a window that other drivers claim, inherited by the UIA elements inside it (the hit test at the
   * element's centre finds that driver's element there). Only ready drivers, never the node's own tech. OCR (S25) never claims a
   * window: it is offered for every UIA element below the desktop that has a rectangle on screen (recognition runs only on click).
   */
  inspectTechs(node: TreeNode | undefined): readonly string[] {
    if (!node || !this.multitechSupported) {
      return [];
    }
    const own = node.summary.tech;
    const ready = new Set(this.readyTechs);
    const result: string[] = [];
    for (let current: TreeNode | undefined = node; current; current = current.parentId === undefined ? undefined : this.tree.node(current.parentId)) {
      if (current.summary.tech !== own) {
        break; // only within the node's own technology (a foreign subtree has its own entry point)
      }
      for (const tech of current.summary.alternateTechs ?? []) {
        if (tech !== own && ready.has(tech) && !result.includes(tech)) {
          result.push(tech);
        }
      }
    }
    const rect = node.summary.rect;
    if (own === 'uia' && ready.has('ocr') && node.parentId !== undefined && rect && rect.width > 0 && rect.height > 0 && !result.includes('ocr')) {
      result.push('ocr');
    }
    return result;
  }

  /**
   * "Inspect with …": the element of `tech` at the centre of the selected element (`element.fromPoint { tech }`, strict) is
   * revealed in the tree (an `msaa` element appears under its window, SPEC-PHASE3 §3.2), selected, and gets its selector –
   * like a pick with that driver, without the picker.
   */
  async inspectWith(tech: string): Promise<void> {
    const node = this.tree.selectedNode;
    if (!node || this.inspectingTech !== undefined) {
      return;
    }
    const source = nodeLabel(node.summary);
    const rect = node.summary.rect;
    if (!rect || rect.width <= 0 || rect.height <= 0) {
      this.setNotice({ level: 'error', text: `${source} has no rectangle on screen, so there is no point to inspect with ${tech}.`, hint: 'Scroll it into view or pick the element with that driver.' });
      return;
    }
    this.inspectingTech = tech;
    this.setNotice(undefined);
    const sourceId = node.summary.elementId;
    const sourceWindow = this.topLevelOf(node);
    // A late answer must not override what the user selected meanwhile (fromPoint can take seconds with a slow app).
    const superseded = (): boolean => this.tree.selectedId !== sourceId;
    try {
      const x = rect.x + Math.floor(rect.width / 2);
      const y = rect.y + Math.floor(rect.height / 2);
      const found = (await this.connection.request('element.fromPoint', { x, y, tech })).node;
      if (superseded()) {
        return;
      }
      const target = { elementId: found.elementId, label: nodeLabel(found) };
      const path = (await this.connection.request('tree.ancestors', { elementId: found.elementId, view: this.tree.view })).nodes;
      if (superseded()) {
        return;
      }
      // The hit test takes whatever window is at the point (e.g. the Inspector itself, if it covers the element).
      if (sourceWindow !== undefined && path[1]?.elementId !== sourceWindow) {
        this.setNotice({
          level: 'error',
          text: `The ${tech} element at the centre of ${source} belongs to another window (${nodeLabel(path[1] ?? found)}).`,
          hint: 'The window must be visible there: bring it to the front (move the Inspector aside) and try again.',
        });
        return;
      }
      const result = await this.tree.reveal(path);
      void this.editor.generate(target, { replace: true });
      this.syncProperties();
      this.setNotice({
        level: 'info',
        text: result.complete
          ? `Inspecting ${target.label} (the ${tech} element at the centre of ${source}).`
          : `Inspecting ${target.label}; it is not in the ${this.tree.view} view of the tree (the closest ancestor is selected).`,
      });
    } catch (error) {
      if (isRpcError(error, 'NotFound')) {
        this.setNotice({
          level: 'error',
          text: `No ${tech} element at the centre of ${source}.`,
          hint: `The window must be visible there. Try “Pick” with ${tech} as driver and point at the element.`,
        });
      } else if (isRpcError(error, 'UnsupportedTech')) {
        this.setNotice({ level: 'error', text: `Inspect with ${tech} failed: ${error.message}`, hint: 'See the driver status at the bottom of the window.' });
      } else {
        this.showError(`Inspect with ${tech} failed`, describeElementError(error));
      }
    } finally {
      this.inspectingTech = undefined;
      this.changed();
    }
  }

  /** Element id of the top-level window (child of a root) that contains `node`; `undefined` for a root itself. */
  private topLevelOf(node: TreeNode): string | undefined {
    let current = node;
    for (;;) {
      if (current.parentId === undefined) {
        return undefined; // a root
      }
      const parent = this.tree.node(current.parentId);
      if (parent?.parentId === undefined) {
        return current.summary.elementId;
      }
      current = parent;
    }
  }

  /**
   * "Pick anchor" for a segment of the selector model (S12b): runs the normal picker, but the picked element becomes a
   * spatial anchor of that segment (`selector.anchor` → model → `selector.build`); Esc, Cancel or a click into the
   * Inspector leave editor and panel unchanged.
   */
  async startAnchorPick(index: number): Promise<void> {
    const segment = this.editor.getState().model?.model.segments[index];
    if (!segment || !this.editor.canPickAnchor(index) || this.pick.isActive || this.recorder.isActive) {
      return;
    }
    this.setNotice(undefined);
    // An anchor has the tech of its segment (SPEC-PHASE3 §4.5): prefer that driver while hovering.
    const tech = segment.tech === HOST_TECH ? undefined : segment.tech;
    await this.pick.start({ segment: index, segmentElementId: segment.elementId, targetLabel: segmentLabel(segment) }, tech);
  }

  /**
   * "Refresh" of the preview: captures the shown element again (the screen may have changed). Right after a pick the
   * preview already shows the picked element while the tree is still revealing it, so the preview's element wins.
   */
  refreshScreenshot(): void {
    const target = this.screenshot.elementId ?? this.tree.selectedId;
    if (target !== undefined && this.screenshotSupported) {
      void this.screenshot.load(target);
    }
  }

  async onConnected(): Promise<void> {
    this.notice = undefined;
    this.properties.clear();
    this.screenshot.clear();
    this.actions.reset();
    this.recorder.onConnected();
    this.editor.onConnected();
    this.live.onConnected();
    this.changed();
    await this.tree.refresh();
  }

  onDisconnected(): void {
    this.live.onDisconnected();
    this.recorder.onDisconnected();
    this.pick.reset();
    this.properties.clear();
    this.screenshot.clear();
    this.tree.clear();
    this.editor.clearElements();
    this.changed();
  }

  /** Tree selection (click or keyboard). The property panel always follows the selection. */
  select(elementId: string | undefined): void {
    this.tree.select(elementId);
    this.syncProperties();
  }

  /**
   * View switch (control/raw/content). If the selected element is not part of the reloaded tree, it is looked up in
   * the new view (`tree.ancestors`) and revealed again; the property panel follows the selection.
   */
  async setView(view: TreeView): Promise<void> {
    const selected = this.tree.selectedId;
    await this.tree.setView(view);
    if (selected !== undefined && this.tree.view === view) {
      if (this.tree.selectedId === selected) {
        this.tree.select(selected, true);
      } else {
        try {
          const path = (await this.connection.request('tree.ancestors', { elementId: selected, view })).nodes;
          await this.tree.reveal(path);
        } catch {
          // Not part of this view (or gone): nothing selected.
        }
      }
    }
    this.syncProperties();
  }

  /** Toolbar Refresh: reloads the tree (keeping expansion) and the properties of the selection. */
  async refresh(): Promise<void> {
    this.setNotice(undefined);
    await this.tree.refresh();
    const selected = this.tree.selectedId;
    if (selected === undefined) {
      this.properties.clear();
      this.screenshot.clear();
    } else {
      void this.properties.load(selected);
      if (this.screenshotSupported) {
        void this.screenshot.load(selected);
      }
    }
  }

  /** Pick button: a new pick replaces any older notice, so the status line shows the pick's own outcome. */
  async startPick(): Promise<void> {
    if (this.recorder.isActive) {
      this.setNotice({ level: 'info', text: 'Pick is locked while a recording runs.', hint: 'Stop the recording first.' });
      return;
    }
    this.setNotice(undefined);
    // A choice whose driver is not ready (any more, e.g. after a reconnect) falls back to Auto.
    const tech = this.multitechSupported && this.pickTechChoice !== undefined && this.readyTechs.includes(this.pickTechChoice) ? this.pickTechChoice : undefined;
    await this.pick.start(undefined, tech);
  }

  /** Highlights the selected element on screen (F2) with the daemon's default colour and duration. */
  async highlightSelected(): Promise<void> {
    const node = this.tree.selectedNode;
    if (!node) {
      return;
    }
    try {
      await this.connection.request('highlight.show', { targets: [{ elementId: node.summary.elementId }] });
      this.setNotice({ level: 'info', text: `Highlighted ${nodeLabel(node.summary)}.` });
    } catch (error) {
      this.showError('Highlight failed', describeElementError(error));
    }
  }

  /** "Generate selector" for the element selected in the tree: fills the editor and the attribute panel (F5). */
  async generateForSelection(): Promise<void> {
    const node = this.tree.selectedNode;
    if (!node) {
      return;
    }
    await this.editor.generate({ elementId: node.summary.elementId, label: nodeLabel(node.summary) });
  }

  /** A validation match (or any element): expand its path in the tree, select it, load its properties. */
  async revealElement(elementId: string): Promise<void> {
    try {
      const path = (await this.connection.request('tree.ancestors', { elementId, view: this.tree.view })).nodes;
      const result = await this.tree.reveal(path);
      this.syncProperties();
      const node = path.at(-1);
      this.setNotice(
        result.complete || !node
          ? undefined
          : { level: 'info', text: `${nodeLabel(node)} is not in the ${this.tree.view} view of the tree (the closest ancestor is selected).` },
      );
    } catch (error) {
      this.showError('The element could not be located in the tree', describeElementError(error));
    }
  }

  /** Highlights one element (e.g. a validation match). */
  async highlightElement(elementId: string, label: string): Promise<void> {
    try {
      await this.connection.request('highlight.show', { targets: [{ elementId }] });
      this.setNotice({ level: 'info', text: `Highlighted ${label}.` });
    } catch (error) {
      this.showError('Highlight failed', describeElementError(error));
    }
  }

  /** Highlights all matches of the shown validation again (at most 50, the editor's `maxResults`). */
  async highlightMatches(): Promise<void> {
    const matches = shownValidation(this.editor.getState())?.result.matches ?? [];
    if (matches.length === 0) {
      return;
    }
    try {
      await this.connection.request('highlight.show', { targets: matches.slice(0, 50).map((m) => ({ elementId: m.elementId })) });
      this.setNotice({ level: 'info', text: `Highlighted ${String(Math.min(matches.length, 50))} match${matches.length === 1 ? '' : 'es'}.` });
    } catch (error) {
      this.showError('Highlight failed', describeElementError(error));
    }
  }

  dismissNotice(): void {
    this.setNotice(undefined);
  }

  /**
   * After `picker.picked`: the generated selector goes into the editor and the attribute panel (exactly the generated
   * state, AK7); the path is expanded, the element selected and scrolled to, its properties loaded.
   */
  async applyPick(pick: PickerPickedNotification): Promise<void> {
    const node = pick.node;
    const target = { elementId: node.elementId, label: nodeLabel(node) };
    if (pick.selector !== undefined && pick.model !== undefined) {
      this.editor.load(target, { text: pick.selector, unique: pick.unique ?? false, alternatives: [], model: pick.model });
      this.setNotice(undefined);
    } else {
      // Nothing of the previous element may stay in editor and panel; the generator gets its full budget once more.
      this.setNotice({
        level: 'info',
        text: `Picked ${nodeLabel(node)}; the selector could not be generated in time, generating it again ("Generate selector" retries).`,
      });
      void this.editor.generate(target, { replace: true });
    }
    void this.properties.load(node.elementId);
    if (this.screenshotSupported) {
      void this.screenshot.load(node.elementId);
    }

    let path: readonly NodeSummary[] = pick.ancestors;
    if (this.tree.view !== 'control' || path.length === 0) {
      // picker.picked carries the Control-View path; other views (or a missing path) need their own.
      try {
        path = (await this.connection.request('tree.ancestors', { elementId: node.elementId, view: this.tree.view })).nodes;
      } catch (error) {
        this.showError('The picked element could not be located in the tree', describeElementError(error));
        return;
      }
    }
    const result = await this.tree.reveal(path);
    // The user may have clicked elsewhere meanwhile, or only an ancestor could be selected: show what is selected.
    this.syncProperties();
    if (!result.complete) {
      this.setNotice({
        level: 'info',
        text: `Picked ${nodeLabel(node)}, but it is not in the ${this.tree.view} view of the tree (the closest ancestor is selected).`,
      });
    }
  }

  /**
   * Loads the properties (and the screenshot preview) of the selection unless they are already shown (an error is
   * retried).
   */
  private syncProperties(): void {
    const selected = this.tree.selectedId;
    if (selected === undefined) {
      this.properties.clear();
      this.screenshot.clear();
      return;
    }
    const shown = this.properties.getState().status;
    if (this.properties.elementId !== selected || shown === 'error' || shown === 'removed') {
      void this.properties.load(selected);
    }
    if (!this.screenshotSupported) {
      this.screenshot.clear();
    } else if (this.screenshot.elementId !== selected || this.screenshot.getState().status === 'error') {
      void this.screenshot.load(selected);
    }
  }

  private showError(text: string, error: ElementError): void {
    this.setNotice({ level: 'error', text: `${text}: ${error.message}`, hint: error.hint });
  }

  private setNotice(notice: Notice): void {
    this.notice = notice;
    this.changed();
  }

  private changed(): void {
    this.version++;
    for (const listener of [...this.listeners]) {
      listener();
    }
  }
}
