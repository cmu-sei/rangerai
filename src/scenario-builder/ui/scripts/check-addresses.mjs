// Fails the build when an address in the UI's or the agent's source starts with /api, /assets or /hubs. Those would
// skip <base href>, and the app would break under a path (/scenario-builder/). Addresses go through
// src/app/core/services/address.ts instead. See design-specs/dotnet/path-base.md.

import { readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';

const ui = join(dirname(fileURLToPath(import.meta.url)), '..');
const roots = [join(ui, 'src'), join(ui, '..', 'agent', 'src')];
const skip = /(\.spec|\.test)\.ts$|[\\/]address\.ts$/;
// A string or template literal, or an HTML attribute value, that begins with one of the paths.
const absolute = /(['"`])\/(api|assets|hubs)(\/|\1|\?|\$)/;

function* files(dir) {
  for (const name of readdirSync(dir)) {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) yield* files(path);
    else if (/\.(ts|html)$/.test(name) && !skip.test(path)) yield path;
  }
}

/** The source with comments blanked out, so that docs naming /api/... don't count. */
function code(text, html) {
  return html
    ? text.replace(/<!--[\s\S]*?-->/g, m => m.replace(/[^\n]/g, ' '))
    : text.replace(/\/\*[\s\S]*?\*\/|(^|[^:'"`\\])\/\/[^\n]*/g, m => m.replace(/[^\n]/g, ' '));
}

const found = [];
for (const root of roots)
  for (const file of files(root))
    code(readFileSync(file, 'utf8'), file.endsWith('.html')).split('\n').forEach((line, i) => {
      if (absolute.test(line)) found.push(`${relative(ui, file)}:${i + 1}: ${line.trim()}`);
    });

if (found.length) {
  console.error(`These addresses start with /, so they'd miss the app's path. Use apiUrl()/appUrl() from address.ts:\n  ${found.join('\n  ')}`);
  process.exit(1);
}
