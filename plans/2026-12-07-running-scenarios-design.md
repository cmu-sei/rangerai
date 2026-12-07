# Mission Control: Building and Executing Scenarios

2026-12-07, revised after review. Agreed direction; this is the plan being built. It spans the Ranger repo
(Scenario Builder, Chronicle) and GHOSTS. GraySpace is not changed.

Mockups: [`mockups/`](mockups/). `mission-control-home.html` is the home page, `mission-control-scenario.html`
a scenario, `mission-control-execution.html` an execution. `mission-control-home-v2.html` is a rejected
full-width home page, kept for comparison.

## The Goal

Scenario Builder becomes **Mission Control**. A person builds a scenario there and executes it there. Each
execution deploys its network through GraySpace, and GHOSTS picks the execution up from Chronicle and carries
out the events that are NPC activity, using n8n workflows. When no workflow fits an event, GHOSTS drafts one
and a person approves it.

## Words

- **Scenario:** the plan for a training, an exercise or an experiment.
- **Execution:** one run of a scenario. A scenario can be executed many times. Two executions are separate
  events and share nothing but the scenario they came from.
- **Timeline:** the scenario's ordered events (an exercise planner's MSEL). An **event** is one row of it.
- **Phase:** a named group of consecutive events.

In the UI, avoid "release", "claim", "inject" and "run" as nouns. Say "ready to execute", "carried out by",
"event" and "execution".

## Principles

1. **Mission Control writes the opening of a scenario**, in world terms: who does what, to whom, when. It knows
   nothing about GHOSTS, workflows or machines, and works standalone, for example for a tabletop.
2. **Chronicle holds the evolving record, in a standard format.** Every app adds detail over time and reads the
   others' detail from the record. Chronicle stays a separate app with its own UI.
3. **Each app carries out the events that are its own.** GHOSTS cares only about NPCs. Other events belong to
   other apps, or to people.
4. **The app that carries out an event decides how**, and publishes its decision and the result.
5. **Call an app directly when a user is waiting on the answer; use Chronicle when other apps need to know
   something happened.** Mission Control posts straight to GraySpace when an execution is created, so the person
   sees the network being built.

## Decisions

| Question | Decision |
|---|---|
| Name | Scenario Builder becomes Mission Control in everything a person reads: UI, docs, messages. Code identifiers stay (folders, namespaces, `sb-` classes, Keycloak client ids, the `scenario-builder` author name in Chronicle, image names). |
| Records | Chronicle keeps a record for each scenario and a separate record for each execution. Nothing an execution writes touches the scenario's record or another execution's. |
| Chronicle | Its API and record schema change as needed. Its UI and general behaviour stay. |
| GraySpace | A direct post from Mission Control when an execution is created, as runs do today. The result is recorded in the execution's record. |
| Who controls an execution | Mission Control: it starts, pauses, resumes and ends, and publishes those as milestones. GHOSTS follows them. |
| GHOSTS scenario builder | Deleted. Scenarios already in GHOSTS stay runnable as they are. |
| A missing workflow | GHOSTS drafts one with a model; a person approves it before it can run. |
| Events during an execution | A person can add one in Mission Control. The assistant can propose one; a person applies it. |
| Git | A `feature/mission-control` branch in each repo, local commits, nothing pushed. |

## The Contract Between the Apps

Both sides build against this section. An implementer who needs to depart from it says so in their report.

### Chronicle spec, version 0.4

1. **A record has a role.** `ChronicleRecord.role` is `scenario` (the default) or `execution`. An execution's
   `seededFrom` is its scenario record's id. The record list (`GET /api/chronicles`) returns both fields.
2. **Creating an execution record.** `POST /api/chronicles/{scenarioId}/executions` with `{ id, name }` creates a
   new record with `role: execution` and `seededFrom: scenarioId`. It copies the scenario record's World and
   Intent items, and its As Built `assignment` items, as they stand at that moment, keeping their ids and their
   original authors. It needs the same right as creating a record. Later changes to the scenario record don't
   reach the execution record.
3. **A stream of records.** `GET /api/chronicles/stream` is server-sent events: a `chronicle` event (the list's
   summary shape) for each record the reader may see, then `ready`, then one for each new record, with a
   heartbeat. `Chronicle.Client` gets a method for it.
4. **A phase on a planned event.** `PlannedEvent.phase` is an optional string, the phase's name. Events with the
   same phase are grouped; phases are ordered by their earliest event.
5. **Assignments.** A new As Built kind, `assignment`: an app's statement that it will carry out a planned event.

   | Field | What |
   |---|---|
   | `id` | By convention `as-{by}-{plannedEventId}` |
   | `of` | The planned event's id (required; must exist) |
   | `by` | The app or role that will carry it out, for example `ghosts` or `excon` (required) |
   | `how` | One plain sentence a person can read, for example "Send email workflow" |
   | `reference` | The app's own handle, for example a workflow ref (optional) |
   | `state` | `proposed` (matched by a model, wants a person's confirmation), `confirmed`, or `needsApproval` (the app drafted something new that a person must approve) |

   An event with no assignment has nobody to carry it out. More than one app may assign itself to an event.
6. **Milestones** are the existing As Run `milestone` (start, pause, resume, end), published by Mission Control
   into the execution's record.
7. **Results** are the existing As Run kinds, each with `plannedEventId`: `injectDelivery`, `influenceActivity`,
   `cyberActivity`, and `observation` for what an NPC or a person did.
8. **Events added during an execution** are ordinary `add` entries of a `plannedEvent` in the execution
   record's Intent.

### What Mission Control publishes

- **Scenario record** (id: the scenario's slug, as today): World and Intent on every publish. Each timeline
  event is a `plannedEvent` with `title`, `phase`, `offset`, `objectiveIds`, `expectedResponse`, and an `inject`
  (`channel`, `from`, `to`, `content`) when those are filled in. An event that only has a title still publishes.
- **Execution record** (id: `{scenarioSlug}-x{n}` or similar, unique): created through the endpoint above when
  an execution is created. Then the GraySpace deployment and its hosts (As Built, as the relay writes today, but
  into the execution record), the milestones, any event added during the execution, and `injectDelivery` for an
  event a person carried out by hand.
- **Assignments by people:** "give it to exercise control" publishes an `assignment` with `by: excon`,
  `state: confirmed`. Confirming an app's proposed assignment revises its `state` to `confirmed`.

### What GHOSTS does

- It follows the stream of records.
- **For a scenario record:** it reads the planned events, decides which are NPC activity, matches each to a
  workflow or an NPC action, and publishes an `assignment` for each (`by: ghosts`). It does this again when a
  planned event is added or changed.
- **For an execution record:** it creates a GHOSTS execution from the record's planned events, personas and
  pools; follows the milestones (start, pause, resume, end); carries out its assigned events on the clock;
  publishes the result of each; and picks up planned events added during the execution.
- It never calls Mission Control, and Mission Control never calls GHOSTS.

## Mission Control (the Scenario Builder app)

### Timeline events become structured

Today the `keyEvents` answer is a list of strings. It becomes a list of events: `id`, `title`, `phase`, `offset`
(from the start of an execution), `channel`, `from`, `to`, `content`, `expectedResponse`, `objectiveIds`. A
plain string is still accepted and means an event with only a title, so existing scenarios keep working. The
question in every scenario type, the validation, the pull document and its schema, the Chronicle builder, the
export templates and the assistant's tools all follow. Event ids are stable: reordering doesn't change them.

### A scenario is ready when it is released

`Release` publishes the scenario to Chronicle and records a version number and a time on the scenario. A
scenario with a released version is "Ready to execute"; one without is "Building". Editing after a release
leaves the released version in place until the next release.

### Executions

An execution is today's run, grown. It keeps the GraySpace lifecycle and gains:

- its own Chronicle record, created with the execution;
- the scenario version it was made from;
- a clock: not started, running, paused, ended, with pause time excluded;
- start, pause, resume and end, each published as a milestone;
- a timeline view: each event's time, who carries it out, and whether it has happened, read from the execution's
  record;
- adding an event, and carrying an event out by hand;
- a feed of what the apps and people have reported.

A scenario whose type has no network executes without GraySpace. With a network, the clock can start once the
network is live.

### The assistant during an execution

On the execution page the assistant can read the timeline and what has happened, and propose a new event. A
person applies it, which adds it to the execution's record. The assistant never adds an event itself.

## GHOSTS

- **Chronicle link.** A background service with its own small client for Chronicle's HTTP API (GHOSTS' image
  build can't reference a project in another repo, and `Chronicle.Client` isn't published as a package).
  Settings: `Chronicle:Url`, `Chronicle:ApiKey`.
- **Executions from a record.** An execution still belongs to a GHOSTS scenario row, because permissions,
  duration and NPC seating all hang off it. GHOSTS keeps one thin scenario row per Chronicle scenario and builds
  the execution's timeline items straight from the planned events.
- **A workflow catalog.** Each n8n workflow gets a description beside its file: what it handles (channel,
  action), the inputs it takes, and what it does in plain words.
- **Event details reach the workflow.** The webhook is sent the event's sender, targets, channel, content and
  planned event id, so a few generic workflows (send an email, post a chat message, post to social media, drop
  a file) cover most events.
- **Matching in two passes.** First the event's structured fields against the catalog, which gives a
  `confirmed` assignment. Then, for events that are only prose, a model proposes a match, which gives a
  `proposed` one.
- **Drafting a workflow.** When nothing fits, a model drafts a workflow and its catalog entry. It is stored as a
  draft, the assignment is `needsApproval`, and nothing is imported into n8n until a person approves it in
  GHOSTS.
- **The scenario builder is deleted:** its API, UI, prompts and tests. What executions depend on stays.
- **The UI:** executions show where they came from and how each event maps; the workflows page shows the catalog
  and the drafts waiting for approval.

## Look and Feel

Taken from the mockups, which follow Glaze and Scenario Builder's own colours and fonts.

- **The home page is a centred sheet, 1000px at most** (`mission-control-home.html`):
  - a "How it works" box with four steps (Build, Get ready, Execute, Review), each with a small looping line
    drawing. It can be hidden, and the Guide button brings it back. With reduced motion asked for, the drawings
    show their finished state and don't move;
  - "Running now": a card for each running execution with its clock, events done, the next event and who
    carries out the events;
  - "Scenarios": name, kind, status (Building, Ready to execute), how many executions, and one button for the
    next step (Keep building, Execute);
  - "Executions": name, its scenario, status, when it started, its clock, events done, and Open or Review;
  - "Execute" opens a dialog that asks for the execution's name and shows what is ready and what isn't.
- **Every other page is wide** (1400px at most), like Chronicle and GHOSTS.
- **A scenario page** (`mission-control-scenario.html`): a small label, the title, a summary, a row of facts,
  then tabs. The Timeline tab is a table grouped by phase: number, time, the event's title with its id and
  objective tags, how it arrives, from, to, who carries it out, and how. Choosing an event opens a drawer on the
  right with its details and the actions for who carries it out. The existing pages (Context, Questions,
  Summary, Decision Log, Topology, Finish, Members) stay; Timeline and Executions are added.
- **An execution page** (`mission-control-execution.html`): a strip with the status, the clock, counts and the
  next event, with Add event, Pause and End; the same timeline table with a result column and a red "now" line
  between what has happened and what is coming; a feed on the right.
- **Colour:** cobalt for what a person can act on, violet only for what the assistant proposed or drafted, and
  green, amber and red only for status.

## Tests

Every piece lands with tests, and each repo's whole suite passes before the work is called done.

- Chronicle: the role, the execution endpoint (what is copied, what isn't), the stream, phases and assignments
  in validation and the schema, the client.
- Mission Control API: structured events and plain strings side by side, the Chronicle items they become,
  release, the execution lifecycle and clock, milestones, the per-execution record, events added during an
  execution, with the fake Chronicle and GraySpace servers the tests already use.
- Mission Control UI: the home page lists and dialog, the timeline table and drawer, the execution page.
- GHOSTS: an execution created from a record, milestones followed, results published, the webhook payload, the
  catalog, both matching passes, a drafted workflow that can't run until approved, and the permission rule for
  every new endpoint.

## Left for Later

- Folding Chronicle's UI into Mission Control.
- Renaming code identifiers.
- After-action review in Mission Control.
- A wildcard message bus for Chronicle in place of server-sent events.
- Publishing `Chronicle.Client` as a package, so GHOSTS can drop its own client.
