# Mission Control (experimental)

Mission Control is where a person builds a scenario and executes it. It was called Scenario Builder, and its code
still is: this folder, the `ScenarioBuilder.*` projects, the images, the Keycloak clients and the `scenario-builder`
author name in Chronicle keep that name. People only ever read "Mission Control".

- **Build:** a .NET API owns the question ledger; an Angular workspace and a Pi agent in a side panel walk a designer
  through a scenario type's questions on a local or frontier model. The timeline (the `keyEvents` answer) is a list of
  structured events: a title, a phase, a time from the start, how it arrives, from whom, to whom, what happens, what
  people should do, and the objectives it serves.
- **Release:** publishes the scenario to its own record in Chronicle and records a version. A released scenario is
  ready to execute. The apps that carry out events (GHOSTS for NPC activity) read the record and publish which events
  they will take; a person can give the rest to exercise control.
- **Execute:** each execution gets its own Chronicle record (`{slug}-x{n}`, copied from the scenario's), its own
  GraySpace deployment when the scenario type has a network, and a clock that Mission Control starts, pauses, resumes
  and ends, publishing each as a milestone. Its page shows the timeline as it happens, what has been reported, and an
  assistant that reads the execution and proposes events for a person to add.
- **Pull:** other tools take the scenario JSON from `GET /api/scenarios/{id}` (schema `schema/exercise-document.v0.schema.json`).

- Design: [docs/specs/2026-10-29-scenario-builder-design.md](docs/specs/2026-10-29-scenario-builder-design.md)
- Plan for this first piece: [docs/plans/2026-10-29-first-piece.md](docs/plans/2026-10-29-first-piece.md)
- Building and executing scenarios: [../../plans/2026-12-07-running-scenarios-design.md](../../plans/2026-12-07-running-scenarios-design.md)

| Folder | What |
|---|---|
| `api/` | .NET 10 minimal API: scenario types, ledger, gates, proposals, log, timeline, release, executions and their clocks, pull API, model pass-through |
| `agent/` | TypeScript agent (Pi SDK 1.4): core, browser bundle, evaluation. It builds scenarios, and during an execution reads its timeline and proposes events |
| `ui/` | Angular 22 app: the home page, a scenario's pages, an execution's page, the assistant panels |
| `scenario-types/` | Scenario type files that seed a fresh database; after that, scenario types are made and published in Admin › Scenario Types |
| `schema/` | JSON Schema of what `GET /api/scenarios/{id}` returns |
| `tools/` | LiteLLM config for Sonnet on Bedrock |

### The API, for executions

| Route | What |
|---|---|
| `POST /api/scenarios/{id}/release` | Publish to the scenario's record and record the next version |
| `GET /api/scenarios/{id}/timeline` | The scenario's events by phase, with who carries out each, from its record |
| `GET /api/executions` | Every execution the caller can see, with progress for those that have started |
| `GET`/`POST /api/scenarios/{id}/executions` | A scenario's executions; make one (202 while its network is built, 201 without one) |
| `GET`/`DELETE /api/scenarios/{id}/executions/{executionId}` | One execution, with its network's job, log and hosts; tear its network down |
| `POST …/executions/{executionId}/start`, `pause`, `resume`, `end`, `retry` | Move the clock, published as milestones; retry a halted network |
| `GET …/executions/{executionId}/timeline` | The execution's events with their results, the next event, counts and the feed |
| `POST …/executions/{executionId}/events` | Add an event to this execution only |
| `POST …/executions/{executionId}/events/{plannedEventId}/carried-out` | A person carried the event out by hand |
| `POST …/events/{plannedEventId}/excon`, `POST …/assignments/{assignmentId}/confirm` | Give an event to exercise control, or confirm an app's assignment (on the scenario's routes too) |

The assistant may read executions and timelines but not change them: every route that changes one refuses a call with
`X-Via: agent`.

## Run it

```bash
# API on :5280. Its SQLite file is created at start; delete it to reset everything.
cd api/ScenarioBuilder.Api && dotnet run

# UI on :4310 (proxies /api to :5280). Builds the agent bundle first.
cd ui && npm start
```

Open http://localhost:4310, create a scenario, and press **Start with the agent**, or answer on
the Questions page by hand. Release it from its head, then Execute. Chronicle's API must be running (on :5285 by
default, `Chronicle:Url`) to release and execute; GraySpace only for scenario types with a network.

**Installing packages:** `npm install` can fail with `ENOTDIR` on this devcontainer's mount.
Install in a container-local folder and copy `node_modules` back:

```bash
mkdir -p /tmp/sb-agent && cp agent/package*.json /tmp/sb-agent && (cd /tmp/sb-agent && npm ci) && cp -a /tmp/sb-agent/node_modules agent/
```

## Signing in

Without settings, nobody signs in and everyone is an Administrator; the auth proxy's `X-Forwarded-User` (or `dev`) only
names the user, so a scenario's owner is still whoever created it. `Authorization:Mode` turns on sign-in: `Local`
(Mission Control's own users, with a sign-in form at `/login` and a users page in Admin) or `Keycloak`. Then roles
(Administrator, Content Developer, Range Operator) and each scenario's members (Owner, Editor, Deployer, Participant)
decide who may do what. Everything an operator sets, including how Mission Control signs in to Chronicle, is in
[Signing In](../../docs/authentication.md).

## Models

The API is the only path to a model (`ModelServers` in `api/ScenarioBuilder.Api/appsettings.json`);
keys stay on the server.

- **gemma4:26b** on the Mac's Ollama at `192.168.65.254:11434`. Ollama must give it at least a 32k
  context, or it silently drops the start of the conversation:

  ```bash
  curl http://192.168.65.254:11434/api/pull   -d '{"model":"gemma4:26b"}'
  curl http://192.168.65.254:11434/api/create -d '{"model":"gemma4:26b-32k","from":"gemma4:26b","parameters":{"num_ctx":32768}}'
  # then point the gemma4:26b entry's "Model" at gemma4:26b-32k
  ```

- **sonnet-5.5** through LiteLLM on :4000, with the AWS credentials from the environment:

  ```bash
  export LITELLM_KEY=sk-local-$(openssl rand -hex 8)    # the API reads it too
  docker run -d --name sb-litellm -p 4000:4000 \
    -v "$PWD/tools/litellm.yaml:/app/config.yaml:ro" \
    -e LITELLM_MASTER_KEY="$LITELLM_KEY" -e AWS_ACCESS_KEY_ID -e AWS_SECRET_ACCESS_KEY -e AWS_SESSION_TOKEN -e AWS_REGION \
    ghcr.io/berriai/litellm:main-stable --config /app/config.yaml
  ```

- **fake**: `node agent/evals/fake-model.ts` on :5299, a rule-driven stand-in for plumbing checks.

## Tests

```bash
dotnet test api/ScenarioBuilder.slnx                  # API rules
cd agent && npx tsc --noEmit && npx vitest run         # agent, its building and execution tools, checks, harness
cd ui && npm test && npm run build                     # UI (npm test builds the agent bundle first)
node ui/e2e/smoke.mjs                                  # pages + panel in headless Chromium (API, fake model, ng serve up)
```

## The evaluation

The question this first piece answers: can gemma-4-26b walk a designer through the stage 0–3
questions as well as Sonnet 5.5? A scripted designer answers from `agent/evals/fixtures/harbor-blackout.json`
(a fictional port outage, no adversary), and ten structural checks score each run.

```bash
cd agent && npm run eval -- --models gemma4:26b,sonnet-5.5 --repeat 3
```

It writes `agent/evals/results/report.md`. **Pass:** gemma passes all ten checks in at least two
of three runs, and no check passes on Sonnet while failing on gemma in all three.
