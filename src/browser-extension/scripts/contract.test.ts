import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';
import { extensionId, manifest } from './manifest.mjs';

/**
 * Invariant 24 and SPEC-PHASE6 §4.3/§5.1/§8.2 over the sources and the generated manifests (the C# contract test checks the built
 * bundles as well).
 */
const root = join(import.meta.dirname, '..', 'src');

function sources(dir: string): { path: string; text: string }[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) {
      return name === 'generated' ? [] : sources(path);
    }

    return name.endsWith('.ts') && !name.endsWith('.test.ts') ? [{ path, text: readFileSync(path, 'utf8') }] : [];
  });
}

const forbidden: [RegExp, string][] = [
  [/\beval\s*\(/, 'eval'],
  [/new\s+Function\b/, 'new Function'],
  [/chrome\.debugger\b/, 'chrome.debugger'],
  [/tabs\.(create|update|reload|remove|duplicate|discard|goBack|goForward)\b/, 'tab changes'],
  [/windows\.(create|remove|update)\b/, 'window changes'],
  [/chrome\.(history|downloads|cookies|management|webRequest|debugger|clipboard)\b/, 'forbidden API'],
  [/onMessageExternal|onConnectExternal|externally_connectable/, 'external messaging'],
  [/\bsetTimeout\s*\(\s*['"`]/, 'string timer'],
  [/\bfunc\s*:/, 'executeScript with func'],
];

describe('extension sources', () => {
  const all = sources(root);

  it('use no forbidden API and run no code from strings', () => {
    expect(all.length).toBeGreaterThan(5);
    for (const { path, text } of all) {
      for (const [pattern, what] of forbidden) {
        expect(pattern.test(text), `${what} in ${path}`).toBe(false);
      }
    }
  });

  it('inject only the bundled content script', () => {
    const calls = all.flatMap(({ text }) => [...text.matchAll(/executeScript\(([^;]*)\)/g)].map((m) => m[1]));
    expect(calls).toHaveLength(1);
    expect(calls[0]).toContain("files: ['content.js']");
  });

  it('touch form values in the content script only in fieldValue.ts, which never hands one out (invariant 19)', () => {
    const content = all.filter((s) => s.path.includes(join('src', 'content')));
    for (const { path, text } of content.filter((s) => !s.path.endsWith('fieldValue.ts'))) {
      expect(/\.value\b/.test(text), `.value in ${path}`).toBe(false);
      expect(/\.(innerText|selectionStart|selectionEnd|selectedIndex|selectedOptions)\b/.test(text), `form state in ${path}`).toBe(false);
      // Reading `.checked` is form state; writing the snapshot DTO field (`entry.checked = true`, S29b, from `:checked`) is not.
      expect(/\.checked\b(?!\s*=[^=])/.test(text), `.checked read in ${path}`).toBe(false);
    }

    const values = content.find((s) => s.path.endsWith('fieldValue.ts'));
    expect(values).toBeDefined();
    const text = values?.text ?? '';
    // Every read of a value goes through readText, which checks the field first (S29a review: appending once read the length and
    // value of an allowed password field), and none of its exports returns a string (a value would leave the module).
    const readText = /function readText\(element: Element\): string \| undefined \{\s*if \(isSensitive\(element\)\) \{\s*return undefined;\s*\}([\s\S]*?)\n\}/.exec(text);
    expect(readText, 'readText starts with the isSensitive check').not.toBeNull();
    const outside = text.replace(readText?.[0] ?? '', '');
    expect(/\.value\b/.test(outside), '.value outside readText').toBe(false);
    expect(/\.textContent(?!\s*=[^=])/.test(outside), 'textContent read outside readText').toBe(false);
    expect(/export function \w+\([^)]*\)\s*:\s*string\b/.test(text)).toBe(false);
    expect(/export (const|let|var)\b/.test(text)).toBe(false);
    expect(/\.(innerText|selectionStart|selectionEnd|checked|selectedIndex|selectedOptions)\b/.test(text)).toBe(false);
  });

  it('send actions only after the daemon allowed them and the frames were checked (S29a)', () => {
    const rpc = all.find((s) => s.path.endsWith(join('background', 'rpc.ts')))?.text ?? '';
    expect(rpc).toContain('state.daemonHello?.actions !== true');
    const actions = all.find((s) => s.path.endsWith(join('background', 'actions.ts')))?.text ?? '';
    expect(actions).toContain('await approvedFrames(api, target)');
    // Uix never navigates, reloads, submits or opens anything itself.
    for (const { path, text } of all) {
      expect(/\blocation\.(assign|replace|reload)\b|\.submit\(\)|\.requestSubmit\(|window\.open\(|history\.(back|forward|go|pushState|replaceState)\b/.test(text), path).toBe(false);
    }
  });

  it('keep the WebSocket transport out of everything but the test transport', () => {
    for (const { path, text } of all) {
      if (!path.endsWith('testTransport.ts')) {
        expect(text.includes('WebSocket'), path).toBe(false);
      }
    }
  });
});

describe('manifests', () => {
  it('pin the production id and keep host access optional', () => {
    const prod = manifest('prod');
    expect(extensionId(prod.key)).toBe('ojlnpanoofjepfhkkehjgkmfeggbnkbn');
    expect(prod.permissions).toEqual(['nativeMessaging', 'scripting', 'tabs', 'webNavigation', 'storage', 'alarms']);
    expect(prod.optional_host_permissions).toEqual(['<all_urls>']);
    expect('host_permissions' in prod).toBe(false);
    expect('externally_connectable' in prod).toBe(false);
    expect('web_accessible_resources' in prod).toBe(false);
    expect('content_scripts' in prod).toBe(false);
  });

  it('give the test build another id and only the test server origins', () => {
    const test = manifest('test');
    expect(extensionId(test.key)).toBe('oghhnhgoaaclmmgmafifmfmkagplabhl');
    expect(test.host_permissions).toEqual(['http://localhost/*', 'http://127.0.0.1/*', 'http://[::1]/*']);
    expect(test.permissions).toEqual(manifest('prod').permissions);
  });
});
