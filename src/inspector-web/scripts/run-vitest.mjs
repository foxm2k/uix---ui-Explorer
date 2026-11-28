// Runs Vitest with a normalised working directory. On Windows, a lower-case drive letter in the working directory
// (some terminals and tools start processes in "c:\…") makes Vitest load its runner twice and fail every suite with
// "Vitest failed to find the runner". Usage: node scripts/run-vitest.mjs [vitest args…]
import { spawn } from 'node:child_process';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const upperDrive = (path) => (/^[a-z]:/.test(path) ? path.charAt(0).toUpperCase() + path.slice(1) : path);
const projectDir = upperDrive(resolve(dirname(fileURLToPath(import.meta.url)), '..'));
const vitest = join(projectDir, 'node_modules', 'vitest', 'vitest.mjs');

const child = spawn(process.execPath, [vitest, ...process.argv.slice(2)], { cwd: projectDir, stdio: 'inherit' });
child.on('exit', (code, signal) => {
  process.exit(code ?? (signal ? 1 : 0));
});
