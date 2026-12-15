# ![](assets/ranger-face.png) Meet Ranger

???+ info "Ranger is being reorganized"
    The earlier Ranger stack (a chat API with workflows, MCP and RAG, shipped as a Docker stack or an appliance) is being retired. Ranger is now built from the parts below. These docs describe the new layout and grow as each part lands.

Ranger is AI infrastructure that helps with automation and orchestration for cyber range training, exercise, and experimentation. Use it to design an event, build and run it, and learn from it, on local or frontier models. It works on closed and air-gapped ranges.

## The Problem

An exercise today lives in pieces: a scenario document, a network build, injects in a spreadsheet, activity in logs, and lessons in someone's notes. A good scenario takes an engineer and days of back-and-forth. Once it's written, every tool that builds or runs the event has to be told the same things again.

AI makes this worse when it works from scraps. A model asked cold invents things: a news story that contradicts the ground truth, a simulated bank clerk who doesn't know which bank they work for, an after-action summary that can't tell the plan from what actually happened.

## The Parts

| Part | Status | What it does |
|---|---|---|
| [Chronicle](chronicle.md) | Draft | One record for the whole event. Apps publish what they add and subscribe to what they need. |
| [Mission Control](mission-control/index.md) | Experimental | Where a person builds a scenario, with an AI assistant, and executes it: runs each execution on a clock, and follows what happens. |
| [Range Automation](range-automation.md) | Next | Builds, runs and adapts the range from the Chronicle. |

To deploy Chronicle or Mission Control with sign-in (none, their own users, or Keycloak), see [Signing In](authentication.md). The images to deploy, and how to run them, are on [Container Images](containers.md).

They fit together like this:

1. **Mission Control** asks the designer the questions that lead to a good scenario and records every answer, along with who gave it and why. Its timeline says who does what, to whom, and when.
2. As the scenario is built, Mission Control writes it to its own record in **Chronicle** by itself: its world and its intent, with each timeline event as a planned event. The apps that carry out events read it and say which ones they will take (GHOSTS takes the NPC activity); a person gives the rest to exercise control.
3. **Executing** it makes a separate record for that execution, copied from the scenario's. Mission Control asks **GraySpace** directly for the execution's network, so the person sees it being built, and records the result in the execution's record. Then it starts the clock, and publishes start, pause, resume and end as milestones.
4. **GHOSTS** and other apps follow the records as they appear, carry out their events on the clock, and publish what happened. Mission Control shows it as it happens. People can add an event, or carry one out by hand.
5. When the execution ends, its record *is* the event, ready for the review and to seed the next one.

## How the Apps Connect

| From | To | How | When |
|---|---|---|---|
| Mission Control | Chronicle | `Chronicle.Client`: the scenario's record, from when the scenario is made and after every change; a new execution record (`POST /api/chronicles/{scenarioId}/executions`) for each execution; milestones, events added and events carried out by hand | By itself as a scenario changes; when a person executes, moves the clock or adds an event |
| Mission Control | GraySpace | A direct call: one deployment of its own for each execution with a network | A person is waiting to see the network built |
| GHOSTS | Chronicle | It follows `GET /api/chronicles/stream` and each record's entries; it publishes assignments and results | Always: it never calls Mission Control, and Mission Control never calls it |
| Any app | Chronicle | Publish what it adds, subscribe to what it needs | Whenever other apps need to know something happened |

The rule: call an app directly when a person is waiting on the answer; use Chronicle when other apps need to know.

## Works With

???+ tip "Crucible and GHOSTS"
    ![Crucible Logo](assets/crucible-icon-c-alpha.svg)
    Ranger works alongside the SEI's **Crucible Framework**, a modular system for creating and managing virtual environments for training and exercises ([source](https://github.com/cmu-sei/crucible), [docs](https://cmu-sei.github.io/crucible/)), and **GHOSTS**, which simulates the people on the range ([source](https://github.com/cmu-sei/GHOSTS/)).

## Principles

- **Local models first.** Every part is built and tested to work on an open-weight model such as gemma-4-26b served by Ollama. A frontier model is used where one is available.
- **People decide.** The AI drafts and proposes. Nothing a person stated changes without their approval, and every change records who made it.
- **The right eyes only.** Ground truth stays with exercise control, and visibility travels with the data, for AI models as well as people.
