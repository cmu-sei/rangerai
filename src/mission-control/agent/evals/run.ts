// The evaluation: each model in turn, a run at a time (never in parallel on one machine), the
// fifteen checks on each run, then the report and the verdict.
//
//   node evals/run.ts --api http://localhost:5280,http://localhost:5281 --models gemma4:26b,us.anthropic.claude-sonnet-5-5 --repeat 3
//   node evals/run.ts --models fake --repeat 1          # plumbing, with node evals/fake-model.ts up
//
// An API offers one model (its Model setting), so comparing two takes two APIs: --api lists them in
// the order of --models. With one --api, every model is asked of it.
//
// The source cases are fixtures of their own, on the same checks (13 to 15 are about sources):
//   node evals/run.ts --fixture evals/fixtures/hostile-source.json     # delegation on, and a source that gives orders
//   node evals/run.ts --fixture evals/fixtures/source-conflict.json    # a source that disagrees with the designer
//
// Options: --fixture <file>, --out <dir>, --local <model>, --frontier <model> (default: the
// first and second of --models), --max-prompts <n>.

import { parseArgs } from "node:util";
import { listModels } from "../src/core/model.ts";
import { runChecks } from "./checks.ts";
import { loadFixture } from "./fixtures.ts";
import { runOnce } from "./harness.ts";
import { writeReport } from "./report.ts";
import type { Results } from "./report.ts";
import type { Fixture, Metrics } from "./types.ts";

const { values } = parseArgs({
  options: {
    api: { type: "string", default: "http://localhost:5280" },
    models: { type: "string", default: "gemma4:26b,us.anthropic.claude-sonnet-5-5" },
    repeat: { type: "string", default: "3" },
    fixture: { type: "string", default: "evals/fixtures/harbor-blackout.json" },
    out: { type: "string", default: "evals/results" },
    local: { type: "string" },
    frontier: { type: "string" },
    "max-prompts": { type: "string", default: "150" },
  },
});

const apis = values.api!.split(",").map(s => s.trim().replace(/\/+$/, "")).filter(Boolean);
const api = apis[0];
const fixture: Fixture = loadFixture(values.fixture!);
const scenarioType = await (await fetch(`${api}/api/scenario-types/${fixture.scenarioType}`)).json();
const names = values.models!.split(",").map(s => s.trim()).filter(Boolean);
const local = values.local ?? names[0];
const frontier = values.frontier ?? names[1] ?? names[0];
const repeat = Number(values.repeat);

const results: Results = {};
const metrics: Record<string, Metrics[]> = {};
const stamp = new Date().toISOString().replace(/[:.]/g, "-");
if (apis.length > 1 && apis.length !== names.length) throw new Error(`--api names ${apis.length} APIs for ${names.length} models; give one, or one for each model.`);
for (const [i, name] of names.entries()) {
  const modelApi = apis[i] ?? api;
  const offered = await listModels(modelApi);
  const model = offered.find(m => m.id === name);
  if (!model) throw new Error(`${modelApi} offers no model '${name}'. It offers: ${offered.map(m => m.id).join(", ")}.`);
  results[name] = [];
  metrics[name] = [];
  for (let run = 1; run <= repeat; run++) {
    const tag = `[${name} run ${run}/${repeat}]`;
    const o = await runOnce({
      apiUrl: modelApi,
      model,
      fixture,
      maxPrompts: Number(values["max-prompts"]),
      onPrompt: p => console.error(`${tag} prompt ${p.index + 1} ${((p.endedAt - p.startedAt) / 1000).toFixed(1)} s: ${p.text.slice(0, 70)}`),
    });
    const checks = runChecks(o, fixture, scenarioType);
    results[name].push(checks);
    metrics[name].push(o.metrics);
    const failed = checks.filter(c => !c.pass);
    console.log(`${tag} scenario ${o.scenarioId}: ${checks.length - failed.length}/${checks.length} checks, ${o.metrics.prompts} prompts, ` +
      `${(o.metrics.wallMs / 1000).toFixed(0)} s${failed.length ? ` — failed: ${failed.map(c => `${c.id} ${c.name} (${c.detail})`).join("; ")}` : ""}`);
    // After every run, so stopping a long evaluation keeps what finished.
    writeReport(values.out!, results, metrics, local, frontier, stamp);
  }
}

const report = writeReport(values.out!, results, metrics, local, frontier, stamp);
console.log(`\n${report.verdict.pass ? "PASS" : "FAIL"}${report.verdict.reasons.length ? `: ${report.verdict.reasons.join("; ")}` : ""}`);
console.log(`Report: ${report.md}\nDetails: ${report.json}`);
