# Execution readiness: design

**Date:** 2026-12-10, revised 2026-12-15 · **Status:** built · **Folder:** `src/mission-control/`

Before an execution's clock starts, Mission Control reports every event that won't happen as its timeline says, and
holds Start while one of them stops. This is requirement V2. It describes what was built; where the first proposal
differed, section 7 says what was dropped and why.

## 1. Why

A scenario reaches Chronicle as it is built. Execute makes an execution with its own record. The apps read the
execution's record (GHOSTS reads no scenario record, since 2026-12-18) and publish there which events they will carry
out, as `assignment` items: `confirmed`, `proposed` (matched from the event's wording, for a person to confirm) or
`needsApproval`. A person gives the rest to exercise control, on the scenario's timeline or the execution's, and
starts the execution's clock. GHOSTS carries its decisions from one execution of a scenario to the next, so an
unchanged event isn't confirmed again for each.

The execution's timeline already marked each event that isn't ready: "Nobody yet", an amber mark, a Confirm button.
Nothing gathered those events in one place before Start, and nothing held Start while they were open. An execution
could start with an event that nobody would carry out, and nobody would know until the event didn't happen.

## 2. Decisions

| # | Topic | Decision |
|---|---|---|
| 1 | What readiness reads | Only what apps and people have published in the execution's record: assignments and results. Mission Control does not model how any app schedules. |
| 2 | An app that won't carry an event out | Says so itself: an assignment with `state: needsApproval`, no `reference`, and a `how` that is a plain sentence for a person. Mission Control shows that sentence. A `needsApproval` with a `reference` is something the app drafted, which a person approves in that app. This holds for any app; Mission Control names none. |
| 3 | When it is checked | From the moment the execution exists until its clock starts. The findings change as apps decide. |
| 4 | What a stop does | Start is refused with `NOT_READY` (409, with the findings) while a stop is open. The person can start anyway with a reason. The reason, and how many events weren't ready, are kept in the record as an observation that only exercise control reads; the start milestone, which participants read, says only that the execution started. A warning refuses nothing. |
| 5 | Who may start anyway | Anyone who may start the clock. The assistant can't start at all. |
| 6 | An event nobody carries out | A warning, not a stop: a tabletop, where people do everything by hand, starts normally. |
| 7 | Timing | Not checked. GHOSTS carries an event out at the whole minute at or before its offset, and delivery in a distributed system isn't exact. |
| 8 | Who is given readiness | Those who may start the clock: an Owner or Deployer of the scenario, a Range Operator, an Administrator. Anyone else's `readiness` is empty: to a Participant it could only say how much they can't see. |
| 9 | What an app is called | Its name in `Apps` in the API's settings (`ghosts` is GHOSTS), as the pages call it; an app the settings don't list keeps the name it published as. No app is named in code. |

## 3. The checks

Each finding is the gate's `Finding` (severity, code, message), with the event it is about (`plannedEventId`,
`eventTitle`) and a `hint`: what a person can do. `Domain/ExecutionReadiness.cs` makes them.

| Code | When | Severity |
|---|---|---|
| `ASSIGNMENT_PROPOSED` | An assignment of the event is proposed, and none is confirmed. The hint says that confirming is one click on the timeline. | stop |
| `ASSIGNMENT_NEEDS_APPROVAL` | An assignment needs approval and has a reference: the app drafted something a person must approve in that app. The hint names the app. | stop |
| `ASSIGNMENT_NOT_SCHEDULED` | An assignment needs approval and has no reference: the app will not carry the event out as things stand. The message carries the app's `how`. | stop |
| `EVENT_UNCARRIED` | The event has no assignment: no app has taken it and it isn't given to exercise control. | warning |
| `EVENT_NO_TIME` | The event has no offset, nothing is confirmed for it, and no assignment says how it will be carried out (none has a `how`). | warning |
| `EVENTS_NOT_SHOWN` | Findings on events, or with assignments, that the reader may not see (a Deployer reads as exercise control, and some events are for designers only). They are counted, not named. Its severity is the worst among them. An assignment that says no visibility of its own has its event's, so an event the reader sees is never counted here for that. | stop or warning |

**How assignments combine.** An event is ready when it has happened already, or when any assignment of it is confirmed:
an app's, or exercise control's. Otherwise it is reported once, by its open assignment nearest to ready: proposed (a
person confirms it here), then needing approval in its app, then not scheduled. Giving an event to exercise control
therefore settles any of the three. `EVENT_NO_TIME` is reported beside that one finding.

## 4. Start

`POST …/executions/{executionId}/start` takes an optional `{ "anyway": "reason" }`.

- While a stop is open and no reason is given, it answers 409 `NOT_READY` with the stops in `findings`. The clock
  doesn't move and nothing is published.
- With a reason, it starts. The start milestone (`ms-start`, visibility `participant`) carries no note of it. After
  it, an `observation` (`ob-start-anyway`, visibility `excon`, `by` the person, `about` the milestone) says how many
  events were not ready, whoever may see them, and the reason: "Started anyway: 2 events were not ready. Reason: …".
  A Participant's feed, and Chronicle's participant view, show "Started" and nothing more. A start that published the
  milestone and then failed is asked again, and writes each of the two once.
- A blank reason is refused: 400 `REASON_REQUIRED`.
- With no stop open, a reason is ignored: the execution starts and the record says nothing of "anyway".
- Warnings never refuse Start. Pause, resume and end don't ask.
- The gate reads the whole record, whoever asks. What the caller may not see is counted in `EVENTS_NOT_SHOWN`.

## 5. Where it shows

- **The timeline's answer.** `GET …/executions/{executionId}/timeline` gains `readiness`, the findings, stops first,
  each group in the timeline's order. It is empty once the clock has started, and for anyone who may not start it
  (decision 8).
- **The execution's page.** "Before you start" lists them above the strip with Start. Each finding opens its event,
  which has Confirm and "Give it to exercise control". More than five warnings start folded. While a stop is open,
  Start reads "Start anyway…" and opens a dialog that lists the stops and asks for the reason. The list goes away once
  the clock has started.
- **The wording for `needsApproval`.** With a reference: the app drafted something, and a person approves it in the
  app. With none: the app will not carry the event out as things stand, in the app's own words, marked "Not scheduled"
  in amber. The timeline tables, the event's drawer, the strip's counts, the Execute dialog and the help all make this
  distinction.
- **The assistant.** Its `get_timeline` lists the findings before the start, and it says what stops Start when asked.
  It still changes nothing.

## 6. Tests

1. **Each check** has an execution that fails it and one that passes, named by its code (`ExecutionReadinessTests.cs`).
2. **Combining:** an event given to exercise control is ready; a confirmed assignment beside a proposed one is ready.
3. **Start:** a stop refuses it with `NOT_READY`; a warning doesn't; starting anyway keeps the reason for exercise
   control and tells participants only that it started (the two feeds, and Chronicle's own rule for its participant
   view); a blank reason is refused; the assistant can't start.
4. **Audience:** a Deployer is told that an event they can't see isn't ready, and not which; a Participant and an
   Editor are given no readiness; an assignment with no visibility has its event's.
5. **Names:** a message calls an app by its name in `Apps`, and one the settings don't list as it published.
6. **End to end:** a scenario whose events are all confirmed or given to exercise control starts with no stops.
7. **UI:** the list, the dialog, and the wording for an assignment with and without a reference.

## 7. What the first proposal had that this doesn't

- **A `scheduling` item** in which each app publishes how it schedules, and the assumption of "offset only, whole
  minutes" for an app that publishes none. Dropped: Mission Control doesn't model an app's scheduling. An app that
  won't carry an event out on the clock says so in its assignment (decision 2). GHOSTS does this for an event with no
  time, and for one whose time is before the start or can't be read.
- **`OFFSET_FINER_THAN_APP`.** Dropped with it (decision 7).
- **`EVENT_UNCARRIED` and `EVENT_NO_TIME` as stops.** They are warnings (decision 6).
- **`DECISIONS_PENDING`**, a warning for an event added or changed after the latest entry of an app that carries out
  other events. Built, then removed: it fired and stayed after an event was retimed, or one was added that no app
  takes, because an app rightly publishes nothing for those. The record can't tell an app that hasn't read an event
  from one that read it and has nothing to say.
- **Chronicle's offset contract and conformance file, and the changes in GHOSTS.** Done elsewhere; not part of this
  piece.
