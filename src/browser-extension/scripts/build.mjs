// Builds the extension (SPEC-PHASE6 §5.4): service worker as one ES module, content script as one IIFE (it is injected with
// scripting.executeScript({ files })), popup as an ES module, plus manifest.json and the static files.
// Usage: node scripts/build.mjs prod|test [prod|test]. Output: <repo>/artifacts/browser-extension/<variant>/.
//   prod: pinned production key, optional host permissions only, Native Messaging transport, no WebSocket code at all.
//   test: test key (other id), host permissions for the WebTestServer origins, a WebSocket transport to a loopback test bridge
//         whose port the test writes into test-bridge.json next to the manifest (SPEC-PHASE6 §13).
import { build } from 'vite';
import { cpSync, mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { manifest } from './manifest.mjs';

const projectDir = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const repoRoot = resolve(projectDir, '..', '..');
async function buildVariant(variant) {
  const outDir = join(repoRoot, 'artifacts', 'browser-extension', variant);
  rmSync(outDir, { recursive: true, force: true });
  mkdirSync(outDir, { recursive: true });
  const entries = [
    { entry: 'src/background/main.ts', file: 'background.js', format: 'es' },
    { entry: 'src/content/main.ts', file: 'content.js', format: 'iife' },
    { entry: 'src/popup/main.ts', file: 'popup.js', format: 'es' },
  ];
  for (const { entry, file, format } of entries) {
    await build({
      configFile: false,
      root: projectDir,
      logLevel: 'warn',
      define: { __UIX_TEST__: JSON.stringify(variant === 'test') },
      build: {
        outDir,
        emptyOutDir: false,
        minify: false,
        sourcemap: false,
        target: 'es2023',
        modulePreload: false,
        lib: { entry: join(projectDir, entry), formats: [format], name: 'uix', fileName: () => file },
      },
    });
  }

  cpSync(join(projectDir, 'static', 'popup.html'), join(outDir, 'popup.html'));
  writeFileSync(join(outDir, 'manifest.json'), JSON.stringify(manifest(variant), null, 2) + '\n');
  console.log(`built ${variant} -> ${outDir}`);
}

const variants = process.argv.slice(2);
if (variants.length === 0 || variants.some((v) => v !== 'prod' && v !== 'test')) {
  console.error('usage: node scripts/build.mjs prod|test [prod|test]');
  process.exit(2);
}

for (const variant of variants) {
  await buildVariant(variant);
}
