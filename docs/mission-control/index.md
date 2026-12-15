# Mission Control

???+ info "Experimental"
    Mission Control is under active development, and its screens and data change often. It was called Mission Control, and its code still is: the folder `src/mission-control`, its images, its Keycloak clients and its author name in Chronicle keep that name. The design documents are in [`src/mission-control/docs`](https://github.com/cmu-sei/rangerai/tree/master/src/mission-control/docs), and the plan for building and executing scenarios is [`plans/2026-12-07-running-scenarios-design.md`](https://github.com/cmu-sei/rangerai/blob/master/plans/2026-12-07-running-scenarios-design.md).

Mission Control is where a person builds a scenario and executes it. It walks someone who isn't an engineer through the questions that lead to a very good scenario, with an AI assistant beside them, and it works on a local model. Once the scenario is ready, each **execution** runs it on a clock: Mission Control starts, pauses and ends it, and the apps that carry out its events follow along through Chronicle.

## Words

| Word | Meaning |
|---|---|
| **Scenario** | The plan for a training, an exercise or an experiment. |
| **Execution** | A scenario carried out once. A scenario can be executed many times; two executions share nothing but the scenario they came from. |
| **Timeline** | The scenario's events in order (an exercise planner's MSEL). An **event** is one row of it. |
| **Phase** | A named group of consecutive events. |
| **Ready to execute** | A scenario whose last stage passes: no open questions, no drafts to write, no check that stops it. Until then it is **Building**. It is a label; a scenario can be executed either way. |
| **Carried out by** | The app or the people who will make an event happen: GHOSTS, exercise control, or another app. |

## The Home Page

The home page is a short sheet with four parts:

- **How it works:** Build, Get ready, Execute and Review, each with a small drawing. Hide it; the Guide brings it back.
- **Running now:** a card for each running execution, with its clock, the events done, the next event and who carries the events out.
- **Scenarios:** each one's kind, status (Building or Ready to execute), its executions, and one button for the next step: Keep building, or Execute.
- **Executions:** every execution, its scenario, status, start, clock and events done, with Open, or Review once it has finished.

**Execute** opens a dialog that names the execution and shows what it would be made from: anything a check stops, what the scenario still lacks, the version it will be, the network, who carries out the events, any event nobody carries out yet, and what changed since the last execution.

## Building a Scenario

A scenario's pages sit under its head, which shows its kind, its status, its version, its owners, its network, its timeline, its executions and whether Chronicle has it as it stands, with **Execute** for those who may make an execution.

| Idea | Meaning |
|---|---|
| **Scenario type** | A kind of scenario, such as a Crucible tabletop or a small unit team exercise. It defines the stages, questions, gates, checks and outputs. Admins manage scenario types in **Admin › Scenario Types**, and a model can draft one from a few sentences. |
| **Stage** | A group of questions, answered before the next group opens. |
| **Gate** | What must be true before the next stage opens, for example "the owner approved the executive summary". |
| **Ledger** | The record of every question: open, answered or delegated, with who decided each answer, when and why. |
| **Stated vs. proposed** | A stated answer came from a person. A proposed answer came from the assistant, after "you decide" or by inference, and is shown as such. |
| **Proposal** | A suggested change to a stated answer, shown as a card. The scenario's owner applies or discards it. |

The model chooses the wording and the order of the questions, but nothing counts as answered until a tool records it. Changing anything a person stated takes a proposal.

Each scenario has these pages:

- **Context**: source documents and background for the scenario.
- **Questions**: every question by stage, with the assistant alongside.
- **Timeline**: the events, grouped by phase. Each has a time from the start, how it arrives, from whom, to whom, what happens, what people should do, and the objectives it serves. The table shows who carries out each event; choose one to see it in a drawer, give it to exercise control, or confirm an app's proposed way of doing it. Events keep their ids when they are reordered.
- **Summary**: the scenario as it stands.
- **Decision Log**: every answer and edit, with who made it and why. Under it, **Model Use**: how many model calls the scenario took, the tokens each model's provider counted, and how the calls ended.
- **Topology** (for scenario types with a network): the network and hosts, and where to deploy them.
- **Finish**: the scenario JSON, documents rendered from templates, and "send to" buttons.
- **Members**: who may change, deploy or read the scenario.
- **Executions**: the scenario's executions, with their status, clock and events done.

### The Scenario in Chronicle

From the moment a scenario is made, Mission Control writes it to its own record in Chronicle, and again after every change: answers, drafts, the timeline, the network, the name and the members. Nobody presses anything. The head and the Finish page say **In Chronicle, up to date**, with a link to the record, or **Waiting for Chronicle** when Chronicle hasn't taken the latest change. If Chronicle is down, building carries on and the record catches up when it is back. If Chronicle answers and will not take the record, they say **Refused by Chronicle** with Chronicle's reason, and Mission Control tries again every few minutes, and at once when the scenario changes. An event taken off the timeline leaves the record, with whoever was to carry it out.

Once the scenario is in Chronicle, the apps that carry out events read it and say which events they will take. GHOSTS, for example, matches NPC events to its workflows. A match made from an event's wording is *proposed* (violet) until a person confirms it, and a workflow GHOSTS drafted *needs approval* in GHOSTS before it can run. An event nobody takes waits for a person; **Give it to exercise control** says the exercise control team will deliver it.

## Executing a Scenario

**Execute** makes an execution of the scenario as it stands. It is the one gate:

- The scenario's record in Chronicle is brought up to date first. If Chronicle fails, no execution is made.
- A **check that stops** (for example an event after the exercise ends) refuses the execution until it is put right. Open questions and missing drafts don't: the dialog reports them as what the scenario still lacks, stage by stage, the stages that aren't open yet too.
- The dialog lists what changed since the last execution, answer by answer, or, before the first execution, everything recorded since the scenario was created. What was recorded through the assistant is marked, and a long list folds. If anything an execution is made from changes while the dialog is open (an answer the assistant records, a draft, the network, the name), the execution isn't made and the dialog shows the scenario again.
- Mission Control numbers the scenario's **versions** itself. An execution carries the version it was made from; the number goes up when the scenario changed since the execution before.

Each execution gets:

- **its own record in Chronicle**, `{scenario}-x{n}`, copied from the scenario's: its world, its intent and who carries out each event. What happens in it never reaches the scenario or another execution;
- **its own network**, when the scenario type has one: Mission Control asks GraySpace for a deployment of its own, with its own core and an instance of the enclave, and follows it as it is built. A scenario type without a network, such as a tabletop, executes without GraySpace;
- **a clock**: not started, running, paused or ended. Paused time doesn't count. The clock can start once the network is live.

The execution's page shows:

- **The strip:** its status, the clock (ticking while it runs), how many events are done, waiting and in need of someone, the next event, and **Add event**, **Start**, **Pause** or **Resume**, and **End execution**. Each move of the clock is published to the record as a milestone, and the apps follow it.
- **The network,** while GraySpace builds it: its state, job, hosts and log, with **Retry** for a step that stopped and **Tear down** before the clock starts or once the execution has ended.
- **The timeline as it happens:** the scenario's table with a **Result** for each event (done, with what was reported; up next; due now; waiting; needs someone) and a red **now** line between what is due and what is coming. Choose an event to see what happened. **Do it now** records an event a person carried out by hand.
- **What is happening:** everything the apps and people report in the record, newest first, on the execution's clock.

**Add event** adds an event to this execution only: the scenario doesn't change.

### The Assistant During an Execution

On an execution's page, **Ask the assistant** starts an assistant that reads the execution's timeline and what has happened. Ask it what is coming, or for an event to fill a gap. It **proposes** an event as a violet card; a person adds it to the execution (as it is, or after editing it) or dismisses it. The assistant has no way to add an event itself, and someone who can't run the execution gets an assistant that only reads.

## Output

A scenario is one document, the **full scenario JSON**, described by [`schema/exercise-document.v0.schema.json`](https://github.com/cmu-sei/rangerai/blob/master/src/mission-control/schema/exercise-document.v0.schema.json). Other tools pull it from `GET /api/scenarios/{id}`. It carries the scenario's status (`building` or `ready`), its version, its number of executions and where its Chronicle record stands. Everything else is rendered from it:

- **Documents people read** (read-ins, facilitator packs, designer reviews) come from **template libraries**: HTML or Markdown with Liquid placeholders, managed in **Admin › Libraries**. Each template declares its audience, and Mission Control removes everything that audience may not see before filling it in.
- **Send to** buttons for Blueprint, CITE, Gallery, Player, Steamfitter and GHOSTS are in place but answer "not connected yet". GHOSTS doesn't need one: it follows the records in Chronicle.

Documents can be made at any stage. While a scenario has open findings, each document carries a draft banner.

## Topology and Deploy

A scenario type with a network has a Topology page. **Deploy to GraySpace** connects to a GraySpace, shows what it offers (its core, attachment points, images and roles), and builds and deploys the scenario's sites, segments and hosts, to try them out. Executions are made from the scenario's head, and each one builds its own GraySpace deployment, so one execution's events can't reach another's; tearing an execution's network down destroys its core and instance and removes the deployment. An Updraft screen shows a read-only preview of what Updraft offers, but isn't connected yet. Crucible is a stub. This is where [Range Automation](../range-automation.md) begins.

## Models

The API is the only path to the model, so keys stay on the server. Mission Control uses one model, set under `Model` in the API's `appsettings.json`. `Method` says how it is reached:

- **`bedrock`**: a frontier model on AWS Bedrock, such as Sonnet, called directly with two AWS keys (or the API's own AWS identity).
- **`local`**: a model on an Ollama server you run. gemma4:26b is the target local model. Give it at least a 32k context, or it silently drops the start of the conversation.

A rule-driven stand-in, `fake`, takes the local model's place for plumbing checks.

Settings under `Model`:

| Setting | Default | What |
|---|---|---|
| `TimeoutMinutes` | 30 | How long the model may take to answer a call at all. |
| `FirstChunkSeconds` | 600 | How long an answer may take to begin, while the model reads the prompt and thinks, before it is ended with an error the assistant shows. Never longer than `TimeoutMinutes`. `Local:FirstChunkSeconds` and `Bedrock:FirstChunkSeconds` set a model's own. |
| `IdleSeconds` | 120 | How long an answer that has begun may send nothing before it is ended the same way. `Local:IdleSeconds` and `Bedrock:IdleSeconds` set a model's own. |
| `Retries` | 2 | How many more times a call is made when the model is busy or unreachable, before any of its answer has been shown. A call that timed out is not made again. |
| `RetryDelayMilliseconds` | 1000 | The wait before the first retry; each later one waits twice as long. |
| `Bedrock:MaxTokens` | 16000 | Bedrock's output limit. Too low, and a long draft stops early; the assistant then says the reply reached its output limit. |
| `Bedrock:PromptCaching` | true | Caches the system prompt and the tools, so every turn after the first costs less. A model that refuses it is called without it, and asked again later. |
| `Bedrock:ServiceUrl` | none | An endpoint other than the region's own, such as a VPC endpoint. |

A large local model that takes more than ten minutes to begin an answer needs a higher `Local:FirstChunkSeconds`; one that pauses for more than two minutes mid-answer needs a higher `Local:IdleSeconds`.

For a local model, the output limit, prompt caching and the effort level are set in the model server's own configuration (Ollama or LiteLLM), not in Mission Control.

Every model call is recorded: the scenario, the model, the input, output and cache tokens as the provider counted them, and how the call ended. Nothing of what was said is kept. A scenario's **Log** page shows its model use to anyone who can read the scenario, and **Admin › Model Use** shows the totals across scenarios to Administrators.

Whether gemma-4-26b can guide a designer as well as a frontier model is measured, not assumed: an evaluation runs a scripted designer against both models and scores each run on structural checks.

## Run It

To set up sign-in (none, Mission Control's own users, or Keycloak), and how it signs in to Chronicle, see [Signing In](../authentication.md).

See [Local Development](../development.md), or the [Mission Control README](https://github.com/cmu-sei/rangerai/blob/master/src/mission-control/README.md) for running the API, UI and tests by hand.
