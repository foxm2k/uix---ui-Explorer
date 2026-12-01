import type { NodeSummary, PickerPickedNotification, TreeView } from '../generated/protocol.ts';
import { PickController, type Subscribe } from '../picker/pickController.ts';
import { segmentLabel } from '../selector/display.ts';
import { PropertyLoader } from '../properties/propertyLoader.ts';
import { ScreenshotLoader } from '../screenshot/screenshotLoader.ts';
import { SelectorEditor, shownValidation } from '../selector/selectorEditor.ts';
import { TreeStore } from '../tree/treeStore.ts';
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
  private readonly connection: WorkspaceConnection;
  private readonly listeners = new Set<Listener>();
  private notice: Notice;
  private version = 0;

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

  /**
   * "Pick anchor" for a segment of the selector model (S12b): runs the normal picker, but the picked element becomes a
   * spatial anchor of that segment (`selector.anchor` → model → `selector.build`); Esc, Cancel or a click into the
   * Inspector leave editor and panel unchanged.
   */
  async startAnchorPick(index: number): Promise<void> {
    const segment = this.editor.getState().model?.model.segments[index];
    if (!segment || !this.editor.canPickAnchor(index) || this.pick.isActive) {
      return;
    }
    this.setNotice(undefined);
    await this.pick.start({ segment: index, segmentElementId: segment.elementId, targetLabel: segmentLabel(segment) });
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
    this.editor.onConnected();
    this.changed();
    await this.tree.refresh();
  }

  onDisconnected(): void {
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
    this.setNotice(undefined);
    await this.pick.start();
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
    if (this.properties.elementId !== selected || this.properties.getState().status === 'error') {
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
