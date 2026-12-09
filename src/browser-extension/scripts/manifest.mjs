// Manifest of the production and the test build (SPEC-PHASE6 §4.3, §5.1); shared by build.mjs and the contract tests.
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const projectDir = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const keys = JSON.parse(readFileSync(join(projectDir, 'static', 'keys.json'), 'utf8'));
const pkg = JSON.parse(readFileSync(join(projectDir, 'package.json'), 'utf8'));

/** Extension id of a public key: SHA-256 of the DER bytes, first 32 hex digits mapped 0-f → a-p. */
export function extensionId(publicKeyBase64) {
  const hex = createHash('sha256').update(Buffer.from(publicKeyBase64, 'base64')).digest('hex').slice(0, 32);
  return [...hex].map((h) => String.fromCharCode(97 + parseInt(h, 16))).join('');
}

const testOrigins = ['http://localhost/*', 'http://127.0.0.1/*', 'http://[::1]/*'];

export function manifest(variant) {
  const key = keys[variant];
  if (extensionId(key.key) !== key.id) {
    throw new Error(`static/keys.json: the ${variant} key does not give the id ${key.id}`);
  }

  return {
    manifest_version: 3,
    name: variant === 'test' ? 'Uix Bridge (test build)' : 'Uix Bridge',
    description: 'Lets the local Uix daemon read web pages for UI automation (driver web::). Talks only to the Uix native host.',
    // Chromium wants a purely numeric version; the full SemVer (e.g. 1.0.0-rc.1) goes into version_name (SPEC §2.1).
    version: pkg.version.split(/[-+]/)[0],
    ...(pkg.version.split(/[-+]/)[0] !== pkg.version ? { version_name: pkg.version } : {}),
    minimum_chrome_version: '120',
    key: key.key,
    background: { service_worker: 'background.js', type: 'module' },
    permissions: ['nativeMessaging', 'scripting', 'tabs', 'webNavigation', 'storage', 'alarms'],
    optional_host_permissions: ['<all_urls>'],
    ...(variant === 'test' ? { host_permissions: testOrigins } : {}),
    action: { default_popup: 'popup.html', default_title: 'Uix Bridge' },
    content_security_policy: { extension_pages: "script-src 'self'; object-src 'none'; base-uri 'none'" },
  };
}

