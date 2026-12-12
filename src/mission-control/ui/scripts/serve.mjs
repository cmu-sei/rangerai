// npm start. Unset MISSION_CONTROL_BASE_PATH, it's plain `ng serve` with any arguments passed through, as before.
//
// Set (e.g. /mission-control), the app is served under that path, the way the image's APP_BASEHREF serves it: the
// build's <base href> becomes /mission-control/ and the dev server follows it. `ng serve` has no --base-href, so this
// runs the same serve target through Angular's architect with the build's baseHref changed in memory; angular.json
// isn't touched. --port and --host still work:
//   MISSION_CONTROL_BASE_PATH=/mission-control npm start -- --port 4430
import { spawn } from 'node:child_process';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

// The footer's UI build, in development: the commit the working tree is at when the server starts.
await import('./build-info.mjs');

const require = createRequire(import.meta.url);
const ui = join(dirname(fileURLToPath(import.meta.url)), '..');
const base = (process.env.MISSION_CONTROL_BASE_PATH ?? '').trim().replace(/^\/+|\/+$/g, '');
const extra = process.argv.slice(2);

if (!base) {
  const child = spawn(process.execPath, [require.resolve('@angular/cli/bin/ng.js'), 'serve', ...extra], { stdio: 'inherit' });
  for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => child.kill(signal));
  child.on('exit', (code, signal) => (signal ? process.kill(process.pid, signal) : process.exit(code ?? 0)));
} else {
  const overrides = {};
  for (let i = 0; i < extra.length; i++) {
    const [flag, inline] = extra[i].split('=');
    const value = inline ?? extra[++i];
    if (flag === '--port') overrides.port = Number(value);
    else if (flag === '--host') overrides.host = value;
    else throw new Error(`Under MISSION_CONTROL_BASE_PATH, npm start takes only --port and --host, not ${flag}.`);
  }
  const { Architect } = require('@angular-devkit/architect');
  const { WorkspaceNodeModulesArchitectHost } = require('@angular-devkit/architect/node');
  const { logging, workspaces } = require('@angular-devkit/core');
  const { NodeJsSyncHost } = require('@angular-devkit/core/node');

  const { workspace } = await workspaces.readWorkspace(ui, workspaces.createWorkspaceHost(new NodeJsSyncHost()));
  const project = workspace.projects.get('ui');
  project.targets.get('build').options.baseHref = `/${base}/`;
  const logger = new logging.IndentLogger('serve');
  logger.subscribe(entry => (entry.level === 'error' || entry.level === 'fatal' ? console.error : console.log)(entry.message));
  const architect = new Architect(new WorkspaceNodeModulesArchitectHost(workspace, ui));
  const run = await architect.scheduleTarget({ project: 'ui', target: 'serve', configuration: 'development' }, overrides, { logger });
  run.output.subscribe({ next: result => result.success || console.error('The dev server stopped with errors.') });
  for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, async () => (await run.stop(), process.exit(0)));
}
