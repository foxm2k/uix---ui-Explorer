import { diagnosticCount, forEachDiagnostic, setDiagnostics } from '@codemirror/lint';
import { EditorState } from '@codemirror/state';
import { EditorView, keymap, type ViewUpdate } from '@codemirror/view';
import { describe, expect, it, vi } from 'vitest';
import { externalChange, replaceDocument, selectorDecorations, selectorEditorExtensions, toEditorDiagnostics } from './editorExtensions.ts';

function classes(text: string): [string, string][] {
  const result: [string, string][] = [];
  const iter = selectorDecorations(text).iter();
  while (iter.value) {
    result.push([String((iter.value.spec as { class?: unknown }).class), text.slice(iter.from, iter.to)]);
    iter.next();
  }
  return result;
}

describe('selector editor extensions (CodeMirror 6)', () => {
  it('marks the selector tokens with their classes', () => {
    expect(classes('uia::window >> button[aid="Ok" i]:nth(1)')).toEqual([
      ['cm-sel-tech', 'uia'],
      ['cm-sel-techSeparator', '::'],
      ['cm-sel-role', 'window'],
      ['cm-sel-combinator', '>>'],
      ['cm-sel-role', 'button'],
      ['cm-sel-bracket', '['],
      ['cm-sel-key', 'aid'],
      ['cm-sel-operator', '='],
      ['cm-sel-string', '"Ok"'],
      ['cm-sel-flag', 'i'],
      ['cm-sel-bracket', ']'],
      ['cm-sel-pseudo', ':nth'],
      ['cm-sel-paren', '('],
      ['cm-sel-number', '1'],
      ['cm-sel-paren', ')'],
    ]);
  });

  it('binds Ctrl+Enter (Mod-Enter) to validate, ahead of the default keymap', () => {
    const onValidate = vi.fn();
    const state = EditorState.create({ extensions: selectorEditorExtensions({ onChange: vi.fn(), onValidate }) });
    const bindings = state.facet(keymap).flat();
    const first = bindings.find((b) => b.key === 'Mod-Enter');
    expect(first?.run?.(Object.create(EditorView.prototype) as EditorView)).toBe(true);
    expect(onValidate).toHaveBeenCalledTimes(1);
    // The default keymap also has Mod-Enter (insert blank line); ours comes first (Prec.highest).
    expect(bindings.filter((b) => b.key === 'Mod-Enter').length).toBeGreaterThanOrEqual(2);
  });

  it('reports user edits but not text the controller pushed in', () => {
    const onChange = vi.fn();
    const extensions = selectorEditorExtensions({ onChange, onValidate: vi.fn() });
    let state = EditorState.create({ doc: 'window', extensions });
    const listeners = state.facet(EditorView.updateListener);
    const notify = (tr: ReturnType<EditorState['update']>): void => {
      state = tr.state;
      for (const listener of listeners) {
        listener({ docChanged: tr.docChanged, transactions: [tr], state: tr.state } as unknown as ViewUpdate);
      }
    };

    notify(state.update({ changes: { from: 6, insert: ' > button' } }));
    expect(onChange).toHaveBeenLastCalledWith('window > button');

    const spec = replaceDocument(state, 'window >> list');
    expect(spec).toBeDefined();
    notify(state.update(spec ?? {}));
    expect(state.doc.toString()).toBe('window >> list');
    expect(onChange).toHaveBeenCalledTimes(1); // the external change is not echoed back

    expect(replaceDocument(state, 'window >> list')).toBeUndefined();
    const tr = state.update({ changes: { from: 0, insert: 'x' }, annotations: externalChange.of(true) });
    expect(tr.annotation(externalChange)).toBe(true);
  });

  it('turns daemon diagnostics into clamped editor markers', () => {
    const diagnostics = toEditorDiagnostics(
      [
        { severity: 'error', code: 'SyntaxError', message: "Expected ']'.", start: 17, end: 17 },
        { severity: 'warning', code: 'UnknownRole', message: 'Unknown role.', start: 0, end: 6 },
        { severity: 'error', code: 'SelectorTooLong', message: 'too long', start: 0, end: 9999 },
      ],
      17,
    );
    expect(diagnostics).toEqual([
      { from: 17, to: 17, severity: 'error', message: "Expected ']'.", source: 'SyntaxError' },
      { from: 0, to: 6, severity: 'warning', message: 'Unknown role.', source: 'UnknownRole' },
      { from: 0, to: 17, severity: 'error', message: 'too long', source: 'SelectorTooLong' },
    ]);

    let state = EditorState.create({ doc: 'window >> button[' });
    state = state.update(setDiagnostics(state, diagnostics.slice(0, 2))).state;
    const shown: [number, number, string][] = [];
    forEachDiagnostic(state, (d, from, to) => shown.push([from, to, d.severity]));
    expect(shown).toEqual([
      [0, 6, 'warning'],
      [17, 17, 'error'], // a point marker (missing ']' at the end)
    ]);
    expect(diagnosticCount(state)).toBe(2);
  });
});
