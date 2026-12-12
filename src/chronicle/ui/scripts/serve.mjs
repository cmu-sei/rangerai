// npm start: ng serve, and under CHRONICLE_BASE_PATH when it's set (e.g. /chronicle serves the app at
// http://localhost:4320/chronicle/, as the ingress would). Extra arguments pass through: npm start -- --port 4420.
//
// ng serve has no --base-href, so under a path this writes index.html with that <base href> to
// .angular/base-path/index.html, which the base-path configuration in angular.json builds from.
import { spawn } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

// The footer's UI build, in development: the commit the working tree is at when the server starts.
await import('./build-info.mjs');

const ui = join(dirname(fileURLToPath(import.meta.url)), '..');
const base = (process.env.CHRONICLE_BASE_PATH ?? '').trim().replace(/^\/+|\/+$/g, '');
const args = ['serve'];
if (base) {
  const index = readFileSync(join(ui, 'src', 'index.html'), 'utf8').replace(/<base href="[^"]*">/, `<base href="/${base}/">`);
  const dir = join(ui, '.angular', 'base-path');
  mkdirSync(dir, { recursive: true });
  writeFileSync(join(dir, 'index.html'), index);
  args.push('--configuration', 'base-path', '--serve-path', `/${base}/`);
}
args.push(...process.argv.slice(2));

const ng = createRequire(import.meta.url).resolve('@angular/cli/bin/ng.js');
const child = spawn(process.execPath, [ng, ...args], { cwd: ui, stdio: 'inherit' });
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => child.kill(signal));
child.on('exit', (code, signal) => process.exit(signal ? 1 : (code ?? 0)));
