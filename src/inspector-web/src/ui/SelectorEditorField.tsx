import { EditorState } from '@codemirror/state';
import { EditorView } from '@codemirror/view';
import { useEffect, useRef } from 'react';
import { bindSelectorEditor } from '../selector/editorExtensions.ts';
import type { SelectorEditor } from '../selector/selectorEditor.ts';

/**
 * The CodeMirror 6 view of the selector text; all logic lives in `SelectorEditor` and `bindSelectorEditor`.
 *
 * The view is mounted in a shadow root: CodeMirror (style-mod) injects its styles into a document as `<style>` elements,
 * which the production CSP (`style-src 'self'`) blocks; in a shadow root it uses constructed, adopted style sheets, which
 * the CSP allows. The look therefore comes from `selectorTheme`, not from the page CSS.
 */
export function SelectorEditorField({ editor }: { editor: SelectorEditor }) {
  const host = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const element = host.current;
    if (!element) {
      return undefined;
    }
    const shadow = element.shadowRoot ?? element.attachShadow({ mode: 'open' });
    const parent = document.createElement('div');
    shadow.replaceChildren(parent);
    const binding = bindSelectorEditor(editor);
    const view = new EditorView({
      parent,
      root: shadow,
      state: EditorState.create({ doc: editor.getState().text, extensions: binding.extensions }),
    });
    const detach = binding.attach(view);
    return () => {
      detach();
      view.destroy();
      parent.remove();
    };
  }, [editor]);

  return <div className="selector-editor" ref={host} />;
}
