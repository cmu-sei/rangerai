// Fails the build when the UI asks for an address that starts with '/api', '/assets' or '/hubs'. Such an address
// ignores <base href>, so it breaks when the app runs under a path (design-specs/dotnet/path-base.md in
// crucible-development). Every request goes through src/app/core/address.ts instead.
//
// Checks string and template literals in src/**/*.ts and attribute values in src/**/*.html, leaving out specs,
// comments and the helper itself.

import { readdirSync, readFileSync, statSync } from 'node:fs';
import { dirname, join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const allowed = new Set(['src/app/core/address.ts']);
const literal = /(['"`])\/(api|assets|hubs)\b/;

function* files(dir) {
  for (const name of readdirSync(dir)) {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) yield* files(path);
    else if (/\.(ts|html)$/.test(name) && !/\.spec\.ts$/.test(name)) yield path;
  }
}

/** The file with its comments blanked out, line numbers kept. */
function withoutComments(text, html) {
  const blank = match => match.replace(/[^\n]/g, ' ');
  if (html) return text.replace(/<!--[\s\S]*?-->/g, blank);
  return text.replace(/\/\*[\s\S]*?\*\//g, blank).replace(/(^|[^:'"`])\/\/[^\n]*/g, (m, lead) => lead + blank(m.slice(lead.length)));
}

const problems = [];
for (const file of files(join(root, 'src'))) {
  const name = relative(root, file).split('\\').join('/');
  if (allowed.has(name)) continue;
  withoutComments(readFileSync(file, 'utf8'), file.endsWith('.html')).split('\n').forEach((line, i) => {
    if (literal.test(line)) problems.push(`${name}:${i + 1}: ${line.trim()}`);
  });
}

if (problems.length) {
  console.error(`These addresses start with /api, /assets or /hubs, so they'd miss the app's path. Use apiUrl(), appUrl() or wsUrl() from src/app/core/address.ts:\n  ${problems.join('\n  ')}`);
  process.exit(1);
}
