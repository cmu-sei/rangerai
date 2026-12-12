// Writes public/build.json: the commit this working tree is at, which the footer shows as the UI's build, as the
// image's build.json does (the Dockerfile writes that one from its COMMIT argument, over this). Run by npm start and
// before a build. Where there is no git to ask (inside the image's build), there is no file.
import { execFileSync } from 'node:child_process';
import { rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const ui = join(dirname(fileURLToPath(import.meta.url)), '..');
const file = join(ui, 'public', 'build.json');
try {
  const commit = execFileSync('git', ['rev-parse', '--short=7', 'HEAD'], { cwd: ui, encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] }).trim();
  if (!/^[0-9a-f]{7,}$/.test(commit)) throw new Error('not a commit');
  writeFileSync(file, `${JSON.stringify({ commit: commit.slice(0, 7) })}\n`);
} catch {
  rmSync(file, { force: true });
}
