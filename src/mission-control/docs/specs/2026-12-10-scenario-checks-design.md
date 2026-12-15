# Scenario checks: design

**Date:** 2026-12-10, revised 2026-12-15 · **Status:** built · **Folder:** `src/mission-control/`

This is the design of Mission Control's structural checks, as built. Decision 12 of the
[Mission Control design](2026-10-29-mission-control-design.md) describes them, and item 2 of its section 16 asks for
checks on audience, spoilers and timing. The first piece built the gate checks only. This piece adds checks that read
the answers against each other and against MITRE ATT&CK. A stop from a check keeps the scenario from being executed.

The proposal this design came from made a failed check stop a release. Since then a scenario is written to Chronicle
as it is built, and the one gate is Execute. Section 4 says what that changed.

The rules come from the scenario validator that GHOSTS used to have (GHOSTS `229a3882^`,
`src/Ghosts.Api/Infrastructure/ScenarioDocuments/`). That validator read GHOSTS's scenario document, schema 1.2.0.
This design aims its rules at Mission Control's exercise document, schema v0, and drops the rules for fields v0 doesn't
have.

## 1. Why

An agent can answer every question of a scenario type in minutes, and with delegation on it does so without asking.
Someone still has to be sure that the result holds together. Without checks, that someone is the designer, reading
every technique id, objective reference and time by hand. That review costs about as much as answering the questions,
so the agent saves little. Checks take the mechanical part. The designer judges the rest: whether the scenario carries
out the intent.

Before this piece Mission Control checked each answer on its own (`Ledger.ValidateValue`), and the gate checked that
every question was answered and every draft written (`Ledger.Progress`). Nothing checked what the answers mean, or the
answers against each other. For example:

1. `T9999 Made Up` passed as an ATT&CK technique and went to Chronicle as an `attackTechnique` fact.
2. An event could serve objective O9 in a scenario whose objectives are O1 to O3.
3. An event could be at 05:00 in a four-hour exercise.
4. A banned term could appear in an inject that participants read.
5. A placeholder counted as an answer. The gate counted "Not specified" as an answer to Rules of Engagement, and the
   document carried it as the scenario's rules.

The gate made placeholders likely. Every question must be answered before a stage closes, including a question that
doesn't apply to this scenario. With delegation on, the agent had to write something, and "none", "n/a" or "not
specified" is what a model writes. On Fortress on 2026-12-11, the Network Segments answer was "None (no network
segments)", and the deploy built a segment named `none-no-network-segments`. RangerAI `2166922` fixed the network case
in the drafter. Section 6 covers the rest: a placeholder in any answer is reported, and a question that doesn't apply
is recorded as that.

Technique ids recalled by a model are unreliable. In GHOSTS's authoring runs, even a technique search returned
revoked ids: T0855 and T0856, and T1192 "Spearphishing Link". Because the search marked them as revoked, the agent
and the designer chose other ids.

Checks are code and use no model. The same scenario gets the same findings on any machine, including an air-gapped
range with only a local model. The checks suit the agent too: each finding names the answer and the item, so the agent
can fix the mechanical findings itself and leave the designer only what needs judgment.

## 2. Decisions

| # | Topic | Decision |
|---|---|---|
| 1 | Where checks run | In `Ledger.Progress`, after the gate's own findings, through one entry point: `ScenarioChecks.Run(ScenarioType, Scenario, IReadOnlyList<Decision>, Enclave?)`. Check findings appear in `Gate.Findings`: in the gate panel, under each answer, in `get_progress` and in the document's `findings`. They cover every answer given so far, in any stage. |
| 2 | How a check finds its answer | By the question's document path, such as `/scenario/attackTechniques`, not by question id. A check then works for every scenario type, including types made in Admin › Scenario Types. A scenario type without the path skips the check. |
| 3 | Severity | Stop or warning. Each check has a default. A scenario type can set a check to `stop`, `warning` or `off` in an optional `checks` block in its file, so it may lower a stop to a warning or turn a check off. A code the checks don't have fails when the file is read. Per-project settings come later. |
| 4 | What a stop blocks | Execute. Making an execution is refused with `CHECKS_STOPPED` while a finding with severity `stop` is open whose code isn't `QUESTION_OPEN` or `DRAFT_MISSING` (`Finding.StopsExecute`). A warning blocks nothing. Pull and export are never blocked and carry their open findings. |
| 5 | What holds a stage | Only `QUESTION_OPEN` and `DRAFT_MISSING` (`Finding.HoldsStage`). `Gate.Passes` means the open stage can close. A stop or warning from a check is shown at every stage and never keeps one from closing, so building is never blocked. |
| 6 | ATT&CK data | A JSON index of techniques, built by a script from MITRE's `attack-stix-data` repository, enterprise, ICS and mobile, and committed with the source commit it was built from. |
| 7 | The agent's lookup | A read-only `lookup_technique` tool. The system prompt has the rule: take every technique id from the lookup. |
| 8 | Finding shape | `Finding` has the question id, the item's index and a hint. The hint says what to do, such as the declared objective ids when an event names an unknown one. |
| 9 | Placeholder answers | The drafter reads a placeholder as no answer. Check 13 reports each placeholder as a warning, in every answer. Check 13 and the drafter share one function, `EnclaveDrafter.SaysNone`, so they always agree on what a placeholder is. The agent may not record one (`PLACEHOLDER`). |
| 10 | A question that doesn't apply | A person or the agent records that a question doesn't apply to this scenario, with a reason. The gate counts it answered, the document and Chronicle carry nothing for it, and the checks have nothing to report. Section 6. |
| 11 | Checks with a deploy | Deploy everything returns the findings about the network answers (`/network/*`) beside the notes of what `Repair` changed. They add no refusal: `EnclaveChecker` and GraySpace's validation already refuse what GraySpace can't build. |
| 12 | A bad id is never a fact | `ChronicleRecordBuilder` writes no `attackTechnique` fact for an item whose id ATT&CK doesn't have or has revoked. The scenario is written to Chronicle as it is built, so the finding says why the fact is missing. |

## 3. The checks

Each check reads answers by path (decision 2). A question recorded as not applying has nothing to check.

"What participants read" means every text, list and events answer and every draft whose visibility is `participant`,
and the content of any event that is sent to someone (it has a channel or recipients), whoever may see the timeline.
An inject is read by whoever it is sent to, even when the timeline itself is exercise control's. The vocabulary
answers are left out: they are about words, not written in them.

| # | Code | Reads | Fails when | Default |
|---|---|---|---|---|
| 1 | `ATTACK_UNKNOWN_TECHNIQUE` | `/scenario/attackTechniques` | An id anywhere in an item, such as `T1566` or `T1003.001` (so also `Spearphishing (T9999)` and `T1566, T9999`), isn't in the index. The hint names what the lookup finds for the item's words. | stop |
| 2 | `ATTACK_REVOKED_TECHNIQUE` | `/scenario/attackTechniques` | MITRE has revoked the id. The hint names the technique of the same name that is still in use. | stop |
| 3 | `ATTACK_DEPRECATED_TECHNIQUE` | `/scenario/attackTechniques` | MITRE has deprecated the id. | warning |
| 4 | `ATTACK_NO_ID` | `/scenario/attackTechniques` | An item has no technique id at all, such as `phishing`. The hint suggests the lookup. | warning |
| 5 | `REF_UNKNOWN_OBJECTIVE` | `/scenario/keyEvents`, `/objectives` | An event's `objectiveIds` names an objective the scenario doesn't have. The hint lists the ones it has. | stop |
| 6 | `OBJECTIVE_UNSERVED` | `/scenario/keyEvents`, `/objectives` | No event serves an objective. | warning |
| 7 | `TIME_OUTSIDE_DURATION` | `/scenario/keyEvents`, `/engagement/timeSlot` | An event's offset is after the exercise ends. | stop |
| 8 | `TIME_NO_DURATION` | `/engagement/timeSlot` | The answer gives no length that the check can read, so check 7 can't run. | warning |
| 9 | `EVENT_NO_TIME` | `/scenario/keyEvents` | An event has no offset. An execution needs one to know when the event happens. | warning |
| 10 | `REF_UNKNOWN_PARTY` | `/scenario/keyEvents`, `/names/organizations`, `/network/personas`, team answers | An event's `from` or `to` names no organization, persona or team that the scenario declares. | warning |
| 11 | `HOST_NOT_IN_ENCLAVE` | `/network/hosts`, the enclave | A host listed in the answer is missing from the enclave, or the reverse. | warning |
| 12 | `VOCAB_BANNED_TERM` | `/vocabulary/banned`, what participants read | A banned term appears, as whole words, in what participants read. | stop |
| 13 | `GROUND_TRUTH_LEAK` | `/groundTruth`, what participants read | The text of a ground-truth item that isn't participant-visible appears in what participants read. | warning |
| 14 | `ANSWER_IS_PLACEHOLDER` | every answer | A text answer, list item or event title is a placeholder, such as "None (no network segments)", "N/A" or "TBD". For a network answer the hint says what the drafter does with it: the small office. | warning |
| 15 | `CITATION_SOURCE_REMOVED` | every answer's citations | The answer cites a source that has since been removed from the scenario. The citation stays on the answer, marked removed, and nobody can open the passage. Recording the answer again clears it. From the [citations design](2026-12-10-citations-design.md). | warning |

How each check reads what it needs:

- **The length of the exercise (7, 8).** `ScenarioChecks.Duration` reads the `timeSlot` prose where it is plain: "Four
  hours", "4h", "90 minutes", "1h30m", "two days", "09:00 to 13:00", "9 am to 1 pm". One span of the clock is the
  length, whatever else is said ("09:00 to 13:00, one 15-minute break"). Lengths given one after another are added
  ("Four hours, then a one-hour review" is five hours), so an event in the review is inside: the check never stops an
  event that could be in time. Anything with more than one reading ("three two-hour sessions", "45 minutes to 1 hour")
  gives `TIME_NO_DURATION`, and no event is stopped for its time.
- **Parties (10).** The declared names are the organizations (the text before a colon), the named people of
  `/network/personas`, and the words of the team answers under `/engagement/` (`participants`, `unit`, `blueTeams`,
  `redTeam`, `players`, `defenders`, `learner`, `agents`, `controlCell`). Exercise control, the facilitators, the
  participants and "all" are always known. The check runs once the organizations and personas questions the scenario
  type has are answered, since an event's sender may be one still to come.
- **Hosts (11).** The answer's lines are read as the drafter reads them (`WorldParser.Hosts`). A host matches by the
  hostname the drafter gives it or by its own name, compared as GraySpace names them, so `IT Server` in the answer
  matches `it-server` in the enclave. A host the enclave puts on the internet comes from the Services answer and isn't
  counted. The check runs only when the scenario has an enclave with hosts and the answer names at least one.
- **Ground truth (13).** An exact match, ignoring case and runs of white space. An item shorter than eight characters
  isn't looked for.
- **Placeholders (14).** `EnclaveDrafter.SaysNone`: a placeholder word, then nothing more, or only what such an answer
  goes on to say: the thing there is none of, "needed", "yet", "for this scenario", or anything after punctuation.
  "None", "None (no network segments)", "N/A", "TBD", "Not specified" and "No network segments" are placeholders.
  "None of the hosts are patched" and "No live malware" are answers, and the drafter keeps such a line.

Checks 1 to 3 and 5 to 8 carry over from the GHOSTS validator (`ATTACK_*`, `REF_UNKNOWN_OBJECTIVE`,
`TIME_OUTSIDE_DURATION`, `TIME_NO_DURATION`). Checks 12 and 13 are the vocabulary and spoiler checks that section 4
of the Mission Control design lists. Check 8 follows the GHOSTS validator's `TERRAIN_UNSTRUCTURED`: a check that can't
read what it needs says so, and never passes silently. Check 9 comes from the execution readiness design. Check 14
comes from the first deployment on Fortress.

`EnclaveChecker`, GraySpace's validator and these checks divide the work. `EnclaveChecker` and GraySpace check that
GraySpace can build the enclave: names, images, roles, addresses. These checks look at what the answers say, which no
build check can see.

The GHOSTS validator's other rules don't apply, because the exercise document has no field for them: triggers and
flags (`REF_UNSET_FLAG`, `FLAG_NEVER_READ`), n8n workflows (`REF_UNKNOWN_WORKFLOW`), NPC pools (`REF_UNKNOWN_POOL`)
and a reference list (`REF_UNKNOWN_REFERENCE`). Each comes back if the document gains its field.

The gate already covers most of what the GHOSTS completeness report checked. A scenario type that asks for rules of
engagement can't pass its gate without an answer. Check 6 covers the part the gate can't see: an objective that
nothing in the timeline exercises.

## 4. What a stop blocks

The proposal gave Release a preview and made a stop refuse it. Release and Publish are gone: a scenario is written to
Chronicle as it is built, and Execute is the one gate. So:

- A stage closes when its questions are answered and its drafts written. `Gate.Passes` says so, as before. A check's
  finding never holds a stage (decision 5).
- Making an execution is refused with `CHECKS_STOPPED` while a check stop is open (decision 4). That route reads
  `Ledger.Progress(...).Gate.Findings` and asks `Finding.StopsExecute()`.
- Because the record is written while the scenario is still being built, the one thing a stop used to keep out of
  Chronicle is kept out where the record is built (decision 12).
- A document or export is marked as a draft while a stop is open. A warning doesn't make it one.

The release preview of the proposal, with `VERSION_CHANGED` and `NOTHING_CHANGED`, isn't built.

## 5. The ATT&CK index and lookup

- **The index:** `api/MissionControl.Api/Data/attack-index.json`, built by `tools/build-attack-index.mjs` from
  `mitre-attack/attack-stix-data` and built into the API as a resource. Each technique has its id, its name, its
  domains, and whether it is revoked or deprecated. The file records the source commit and the build date. The
  committed index was built on 2026-12-15 from commit `a8db2f52` (2026-11-05): 1,158 techniques, 197 of them revoked
  and 26 deprecated, in 92 KB. The script fetches all three bundles at the one commit it records.
- **The lookup:** `GET /api/attack/techniques?q=`. An exact id comes first, then ids that start with the query, then
  the technique named so, then names that contain the query, then names that have every word of it. Within each,
  techniques still in use come before withdrawn ones. Revoked and deprecated techniques are returned with their flags,
  never hidden, so the caller learns why an id is wrong. The answer names the commit the index was built from.
- **The agent's tool:** `lookup_technique`, which calls the lookup. The tool only reads, so the agent may use it in
  any stage, and a read-only session has it too.

## 6. Placeholders, and a question that doesn't apply

- **Recording it.** `PUT /api/scenarios/{id}/decisions/{questionId}` with `{ "notApplicable": true, "reason": "…" }`
  and no value. A reason is required. The decision is stored with no value (JSON null), so the ledger needs no new
  column. A proposal can be that a stated answer's question doesn't apply (`notApplicable` on
  `POST …/proposals`).
- **What it means.** The gate counts the question answered. The document has nothing at the question's path; its
  `decisions` entry has `notApplicable: true` and the reason, and no `value`. Chronicle, the enclave drafter and the
  timeline get nothing for it. The Markdown export says "Doesn't apply". The checks skip it.
- **The ledger.** A row shows "Doesn't apply" with the reason. A row's editor and the agent's question card each have
  a Doesn't apply button that asks for the reason.
- **The agent.** The `mark_not_applicable` tool records it, as the agent's proposal or, with the designer's own words
  as the quote, as stated. For an answer the designer stated it makes a proposal. The API refuses a placeholder from
  the agent (`400 PLACEHOLDER`), in an answer or a proposal, and the refusal says to use `mark_not_applicable`. A
  person may still write one, and check 14 reports it. The system prompt has the rule.

## 7. Findings

`Finding` is `Finding(Severity, Code, Message, Stage, QuestionId, Item, Hint)`. `Item` is the index of the list item or
event, from 0, or null. Severity is `stop` or `warning`. The gate's own findings keep their codes, and `QUESTION_OPEN`
has its question id. In the pull document a finding has `question`, `item` and `hint` when it has them.

The agent reads findings through `get_progress`, which lists what the checks found with the answer, the item, whether
the answer is stated or proposed, and the hint. It fixes a finding in an answer it proposed by recording the answer
again, and a finding in a stated answer through `propose_change`. At the last stage `get_progress` says when a stop
still keeps the scenario from being executed. The designer sees each finding under its answer on the Questions page
and in the gate panel.

## 8. Tests

1. **Each check** has a test named by its code (`ScenarioChecksTests`): a scenario with no finding at all, and the
   same scenario with the one thing wrong. A test fails when a code has no test.
2. **The gate:** a stop from a check is in the findings at every stage and the stage still closes (`GateTests`).
3. **A scenario type's settings:** a type lowers a stop to a warning and turns a check off;
   an unknown code fails when the file is read.
4. **The lookup:** ranking, flags and the source commit (`AttackIndexTests`), and that an unknown or revoked id is
   never built as a fact.
5. **Placeholders:** the drafter's test and the check's test read one list of placeholder lines, so they can't drift
   apart; a second list holds sentences that only open with a placeholder word.
6. **Doesn't apply:** `NotApplicableTests`, for a person, the agent and a proposal, and the document's schema.
7. **A deploy:** "TBD" for Hosts deploys the small office, and the answer carries the `ANSWER_IS_PLACEHOLDER` warnings
   (`GraySpaceTests`).
8. **The agent:** `lookup_technique`, `mark_not_applicable` and the findings in `get_progress` (`agent/test`).
9. **The evaluation:** two more checks on a run of the Harbor Blackout fixture, where the techniques are now the
   agent's to decide: every technique id it wrote came from a `lookup_technique` result (11), and no check stop is
   open at the end (12).

## 9. Later

1. Per-project severity settings (decision 12 of the Mission Control design).
2. More checks that read citations (check 15 is the first): a quote the answer no longer reflects, an answer whose every source is gone.
3. Model-judged checks that raise flags a person clears.
4. A refresh schedule for the ATT&CK index.
5. A structured duration question, if reading the time slot's prose proves too loose.
6. A declared list of the parties to events, so check 10 could be a stop.
7. Key-term matching for check 13, beyond the exact text.
8. The network findings with a new execution, as a deploy has them.
