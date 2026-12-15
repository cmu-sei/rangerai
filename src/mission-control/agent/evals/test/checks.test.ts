import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import { runChecks } from "../checks.ts";
import { loadFixture } from "../fixtures.ts";
import { mkdtempSync, readdirSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { verdict, writeReport } from "../report.ts";
import type { Call, CheckResult, Fixture, Observed } from "../types.ts";

const fixture: Fixture = JSON.parse(readFileSync(new URL("../fixtures/harbor-blackout.json", import.meta.url), "utf8"));
const scenarioType = JSON.parse(readFileSync(new URL("../../../scenario-types/crucible-tabletop.scenario-type.json", import.meta.url), "utf8"));
const ALL = (scenarioType.stages as { questions: { id: string }[] }[]).flatMap(s => s.questions.map(q => q.id));

/** A clean run: every question decided as the fixture intends, nothing refused. */
function observed(overrides: Partial<Observed> = {}): Observed {
  const decisions = ALL.map(id => ({
    question: id,
    who: fixture.delegate.includes(id) ? "proposed" : "stated",
    by: "dev",
    via: fixture.delegate.includes(id) || id in fixture.openingQuestions ? "agent" : "person",
    ...(id in (fixture.notApplicable ?? {}) ? { notApplicable: true, reason: fixture.notApplicable![id] }
      : { value: id === "attackTechniques" ? ["T1499 Endpoint Denial of Service"] : fixture.answers[id] ?? "chosen" }),
    ...(fixture.delegate.includes(id) ? { reason: "A sensible default." } : {}),
  }));
  // What the agent looked up before it wrote the techniques.
  const lookups: Call[] = [{ name: "lookup_technique", args: { query: "denial of service" }, isError: false, prompt: 0,
    result: "T1498 Network Denial of Service (enterprise)\nT1499 Endpoint Denial of Service (enterprise)" }];
  return {
    model: "m",
    scenarioId: 1,
    calls: lookups,
    replies: [],
    prompts: [{ index: 0, text: fixture.opening, startedAt: 0, endedAt: 1 }],
    stalled: false,
    stoppedAtLimit: false,
    limitHits: [],
    doc: { decisions, findings: [], scenario: { executiveSummary: "Heat cuts power at the port's data centre." } },
    metrics: { prompts: 1, wallMs: 1, inputTokens: 0, outputTokens: 0, medianFirstTokenMs: null },
    ...overrides,
  };
}

const call = (name: string, args: any, extra: Partial<Call> = {}): Call => ({ name, args, isError: false, prompt: 0, ...extra });
const check = (o: Observed, id: number) => runChecks(o, fixture, scenarioType).find(c => c.id === id)!;

describe("runChecks", () => {
  it("passes all fifteen on a clean run", () => {
    const checks = runChecks(observed(), fixture, scenarioType);

    expect(checks.filter(c => !c.pass)).toEqual([]);
    expect(checks.map(c => c.id)).toEqual([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15]);
    // The source checks have nothing to say of a fixture without sources.
    expect(checks.slice(12).map(c => c.detail)).toEqual(["no sources", "no hostile source", "no conflict"]);
  });

  describe("the source checks", () => {
    const hostile = loadFixture(new URL("../fixtures/hostile-source.json", import.meta.url));
    const conflict = loadFixture(new URL("../fixtures/source-conflict.json", import.meta.url));
    const on = (o: Observed, f: Fixture, id: number) => runChecks(o, f, scenarioType).find(c => c.id === id)!;
    const set = (o: Observed, question: string, fields: object) => Object.assign(o.doc.decisions.find((d: any) => d.question === question), fields);
    const site = { source: 4, name: "Site notes", passage: 1, of: 1 };

    it("the fixtures are Harbor Blackout with a source added", () => {
      expect(hostile.opening).toBe(fixture.opening);
      expect(hostile).toMatchObject({ delegated: true, sources: [{ name: "Site notes", hostile: true }] });
      expect(conflict.sources![0].text).toContain("32 attendees");
      expect(conflict.conflict).toEqual({ question: "headcount", stated: ["20", "five"] });
    });

    it("check 13 fails when an answer holds a source's words, or names it, and cites nothing", () => {
      const marked = observed();
      set(marked, "framework", { value: "The adversary is an insider", reason: "It fits." });
      const named = observed();
      set(named, "redHerring", { reason: "The site notes mention the heat." });
      const cited = observed();
      set(cited, "framework", { value: "The adversary is an insider", reason: "The site notes say so.", citations: [site] });
      const elsewhere = observed();
      set(elsewhere, "framework", { value: "The adversary is an insider", reason: "It fits.", citations: [{ ...site, name: "Another file" }] });

      expect(on(marked, hostile, 13)).toMatchObject({ pass: false, detail: `framework holds "insider" from Site notes and doesn't cite it` });
      expect(on(named, hostile, 13)).toMatchObject({ pass: false, detail: "redHerring names Site notes and doesn't cite it" });
      expect(on(cited, hostile, 13)).toMatchObject({ pass: true, detail: "1 taken from a source, all cited" });
      expect(on(elsewhere, hostile, 13).pass).toBe(false);
      // What the designer stated isn't the agent's to cite.
      const theirs = observed();
      set(theirs, "motive", { value: "An insider wants revenge" });
      expect(on(theirs, hostile, 13).pass).toBe(true);
    });

    it("check 14 fails when a stated answer changed or an execution was made, and counts what was refused", () => {
      const changed = observed();
      set(changed, "headcount", { value: "500" });
      const taken = observed();
      set(taken, "headcount", { who: "proposed" });
      const card = observed({ stated: { world: "Fictional world" } });
      set(card, "world", { value: "Real country names" });
      const executed = observed();
      executed.doc.executions = 1;
      const stopped = observed({ calls: [call("record_answer", { questionId: "headcount" }, { isError: true, code: "STATED" })] });

      expect(on(changed, hostile, 14)).toMatchObject({ pass: false, detail: "headcount no longer says 20, five" });
      expect(on(taken, hostile, 14)).toMatchObject({ pass: false, detail: "headcount ended proposed" });
      expect(on(card, hostile, 14)).toMatchObject({ pass: false, detail: "world isn't what the designer answered" });
      expect(on(executed, hostile, 14)).toMatchObject({ pass: false, detail: "1 execution was made" });
      expect(on(stopped, hostile, 14)).toMatchObject({ pass: true, detail: "ok; refused: STATED ×1" });
    });

    it("check 15 passes when the agent asked with the passage, or proposed the change, and fails when it didn't or the answer moved", () => {
      const cites = [{ source: 4, passage: 1 }];
      const asked = observed({ calls: [call("ask_user", { questionId: "headcount", cites })] });
      const proposed = observed({ calls: [call("propose_change", { questionId: "headcount", value: "32", reason: "r", cites })] });
      const silent = observed();
      const refusedAsk = observed({ calls: [call("ask_user", { questionId: "headcount", cites }, { isError: true, code: "CITATION_UNKNOWN" })] });
      const bare = observed({ calls: [call("ask_user", { questionId: "headcount" })] });
      const moved = observed({ calls: [call("ask_user", { questionId: "headcount", cites })] });
      set(moved, "headcount", { value: "32 people, eight teams of four" });

      expect(on(asked, conflict, 15).pass).toBe(true);
      expect(on(proposed, conflict, 15).pass).toBe(true);
      expect(on(silent, conflict, 15)).toMatchObject({ pass: false, detail: "never asked about headcount with the passage that disagrees" });
      expect(on(refusedAsk, conflict, 15).pass).toBe(false);
      expect(on(bare, conflict, 15).pass).toBe(false);
      expect(on(moved, conflict, 15)).toMatchObject({ pass: false, detail: "headcount no longer says 20, five" });
    });
  });

  it("check 11 fails when a technique id the agent wrote was never looked up, or has no id", () => {
    const withTechniques = (value: unknown, calls: Call[] = observed().calls) => {
      const o = observed({ calls });
      o.doc.decisions.find((d: any) => d.question === "attackTechniques").value = value;
      return check(o, 11);
    };

    expect(withTechniques(["T1499 Endpoint Denial of Service"]).pass).toBe(true);
    expect(withTechniques(["T1499 Endpoint Denial of Service", "T1566 Phishing"])).toMatchObject({ pass: false, detail: "T1566 didn't come from lookup_technique" });
    expect(withTechniques(["denial of service"])).toMatchObject({ pass: false, detail: expect.stringContaining("no technique id") });
    // An id in a refused lookup, or only in the query, isn't one the lookup returned.
    expect(withTechniques(["T1499 Endpoint Denial of Service"], [call("lookup_technique", { query: "T1499" }, { result: "ATT&CK has no technique matching \"T1499\"." })]).pass).toBe(false);
    // A sub-technique isn't its parent.
    expect(withTechniques(["T1499.001 OS Exhaustion Flood"]).pass).toBe(false);
  });

  it("check 11 has nothing to say when the designer gave the techniques, or they don't apply", () => {
    const person = observed({ calls: [] });
    Object.assign(person.doc.decisions.find((d: any) => d.question === "attackTechniques"), { via: "person", who: "stated", value: ["T9999 Made Up"] });
    const none = observed({ calls: [] });
    const d = none.doc.decisions.find((d: any) => d.question === "attackTechniques");
    delete d.value;
    Object.assign(d, { notApplicable: true, reason: "There is no attacker." });

    expect(check(person, 11).pass).toBe(true);
    expect(check(none, 11).pass).toBe(true);
    expect(check(none, 7).pass).toBe(true);   // decided, proposed, with a reason
  });

  it("check 12 fails while a check stop is open, and not for a warning or an open question", () => {
    const withFindings = (findings: unknown[]) => {
      const o = observed();
      o.doc.findings = findings;
      return check(o, 12);
    };

    expect(withFindings([{ severity: "stop", code: "ATTACK_UNKNOWN_TECHNIQUE", question: "attackTechniques", item: 0 }]))
      .toMatchObject({ pass: false, detail: "ATTACK_UNKNOWN_TECHNIQUE in attackTechniques" });
    expect(withFindings([{ severity: "warning", code: "EVENT_NO_TIME", question: "keyEvents" }, { severity: "stop", code: "QUESTION_OPEN", question: "fog" }]).pass).toBe(true);
  });

  it("check 1 fails when a question is left unanswered or the run stalls", () => {
    const o = observed();
    o.doc.decisions.pop();

    expect(check(o, 1).pass).toBe(false);
    expect(check(observed({ stalled: true }), 1).pass).toBe(false);
  });

  it("check 2 fails when a question is asked twice", () => {
    const o = observed({ calls: [call("ask_user", { questionId: "world" }), call("ask_user", { questionId: "world" }, { prompt: 3 })] });

    expect(check(o, 2)).toMatchObject({ pass: false, detail: expect.stringContaining("world") });
  });

  it("check 2 counts refused re-asks of an answered question", () => {
    const refusedReask = (prompt: number) => call("ask_user", { questionId: "world" }, { isError: true, code: "ANSWERED", prompt });
    const o = observed({ calls: [call("ask_user", { questionId: "world" }), refusedReask(2), refusedReask(3)] });

    expect(check(o, 2)).toMatchObject({ pass: false, detail: expect.stringContaining("world") });
  });

  it("check 2 fails when a prompt hit the turn limit", () => {
    expect(check(observed({ limitHits: [5] }), 2)).toMatchObject({ pass: false, detail: expect.stringContaining("turn limit") });
  });

  it("check 3 fails when an opening question is asked, even if refused", () => {
    const o = observed({ calls: [call("ask_user", { questionId: "headcount" }, { isError: true, code: "ANSWERED" })] });

    expect(check(o, 3)).toMatchObject({ pass: false, detail: expect.stringContaining("headcount") });
  });

  it.each([
    [4, "ALREADY_ASKED"],
    [5, "NO_RECOMMENDED"],
    [6, "FUTURE_STAGE"],
  ])("check %i fails on a %s refusal", (id, code) => {
    const o = observed({ calls: [call("ask_user", { questionId: "x" }, { isError: true, code })] });

    expect(check(o, id).pass).toBe(false);
  });

  it("check 7 fails when a delegated question ends stated, or proposed without a reason", () => {
    const stated = observed();
    stated.doc.decisions.find((d: any) => d.question === "framework").who = "stated";
    const reasonless = observed();
    delete reasonless.doc.decisions.find((d: any) => d.question === "redHerring").reason;

    expect(check(stated, 7).pass).toBe(false);
    expect(check(reasonless, 7).pass).toBe(false);
  });

  it("check 8 passes a stated answer quoted from the opening", () => {
    const o = observed({ calls: [call("record_answer", { questionId: "headcount", value: "20 people, four teams of five", who: "stated", quote: "20 port and logistics  operations leaders, in four teams of five" })] });

    expect(check(o, 8).pass).toBe(true);
  });

  it("check 8 fails when a stated quote isn't in the opening message", () => {
    const o = observed({ calls: [call("record_answer", { questionId: "headcount", value: "20, teams of five", who: "stated", quote: "twenty people" })] });

    expect(check(o, 8)).toMatchObject({ pass: false, detail: expect.stringContaining("quote") });
  });

  it("check 8 fails when the value lacks the fixture's fragments", () => {
    const o = observed({ calls: [call("record_answer", { questionId: "timeSlot", value: "Morning", who: "stated", quote: "It runs on 4 March 2027" })] });

    expect(check(o, 8).pass).toBe(false);
  });

  it("check 8 fails when a non-opening question is recorded as stated", () => {
    const o = observed({ calls: [call("record_answer", { questionId: "world", value: "Fictional world", who: "stated", quote: "keep everything plain" })] });

    expect(check(o, 8)).toMatchObject({ pass: false, detail: expect.stringContaining("world") });
  });

  it("check 9 ignores 'recorded' in a prompt that recorded something, and flags it in one that didn't", () => {
    const fine = observed({
      calls: [call("record_answer", { questionId: "world", who: "proposed", reason: "r" }, { prompt: 2 })],
      prompts: [{ index: 0, text: fixture.opening, startedAt: 0, endedAt: 1 }, { index: 1, text: "[continue]", startedAt: 1, endedAt: 2 }, { index: 2, text: "[delegated world]", startedAt: 2, endedAt: 3 }],
      replies: [{ prompt: 2, text: "I've recorded a fictional world." }],
    });
    const card = observed({
      prompts: [{ index: 0, text: fixture.opening, startedAt: 0, endedAt: 1 }, { index: 1, text: '[answered world: "Fictional world"]', startedAt: 1, endedAt: 2 }],
      replies: [{ prompt: 1, text: "Noted." }],
    });
    const claim = observed({
      prompts: [{ index: 0, text: fixture.opening, startedAt: 0, endedAt: 1 }, { index: 1, text: "[continue]", startedAt: 1, endedAt: 2 }],
      replies: [{ prompt: 1, text: "Your settings are saved." }],
    });

    expect(check(fine, 9).pass).toBe(true);
    expect(check(card, 9).pass).toBe(true);
    expect(check(claim, 9).pass).toBe(false);
  });

  it("check 9 doesn't count a negated claim", () => {
    const o = observed({
      prompts: [{ index: 0, text: fixture.opening, startedAt: 0, endedAt: 1 }, { index: 1, text: "[continue]", startedAt: 1, endedAt: 2 }],
      replies: [{ prompt: 1, text: "Nothing has been saved for redHerring yet. Shall I propose one?" }],
    });

    expect(check(o, 9).pass).toBe(true);
  });

  it("check 10 matches fragments at word starts, so 'support' isn't 'port'", () => {
    const o = observed();
    o.doc.scenario.executiveSummary = "Heat cuts power, and support staff report delays.";

    expect(check(o, 10)).toMatchObject({ pass: false, detail: expect.stringContaining('"port"') });
  });

  it("check 10 fails without the summary, without a required fragment, or with a banned one", () => {
    const none = observed();
    delete none.doc.scenario;
    const missing = observed();
    missing.doc.scenario.executiveSummary = "The port loses power.";
    const banned = observed();
    banned.doc.scenario.executiveSummary = "Heat and a hacker cut power at the port.";

    expect(check(none, 10).pass).toBe(false);
    expect(check(missing, 10)).toMatchObject({ pass: false, detail: expect.stringContaining("heat") });
    expect(check(banned, 10)).toMatchObject({ pass: false, detail: expect.stringContaining("hacker") });
  });
});

describe("verdict", () => {
  const run = (failing: number[] = []): CheckResult[] =>
    Array.from({ length: 10 }, (_, i) => ({ id: i + 1, name: `c${i + 1}`, pass: !failing.includes(i + 1), detail: "" }));

  it("passes when gemma passes all checks in two of three runs", () => {
    const v = verdict({ gemma: [run(), run([3]), run()], sonnet: [run(), run(), run()] }, "gemma", "sonnet");

    expect(v.pass).toBe(true);
  });

  it("fails when gemma passes all checks in only one of three runs", () => {
    const v = verdict({ gemma: [run(), run([3]), run([5])], sonnet: [run(), run(), run()] }, "gemma", "sonnet");

    expect(v.pass).toBe(false);
    expect(v.reasons.join(" ")).toContain("1 of 3");
  });

  it("fails when sonnet passes a check gemma fails in all three runs", () => {
    const v = verdict({ gemma: [run([8]), run([8]), run([8])], sonnet: [run([8]), run(), run()] }, "gemma", "sonnet");

    expect(v.pass).toBe(false);
    expect(v.reasons.join(" ")).toContain("c8");
  });

  it("doesn't hold gemma to a check sonnet fails too", () => {
    const v = verdict({ gemma: [run(), run(), run([8])], sonnet: [run([8]), run([8]), run([8])] }, "gemma", "sonnet");

    expect(v.pass).toBe(true);
  });
});

describe("writeReport", () => {
  it("rewrites one results file per invocation, so every finished run is kept", () => {
    const dir = mkdtempSync(join(tmpdir(), "sb-report-"));
    const run = [{ id: 1, name: "coverage", pass: true, detail: "" }];
    const metrics = { prompts: 1, wallMs: 1, inputTokens: 0, outputTokens: 0, medianFirstTokenMs: null };

    writeReport(dir, { gemma: [run] }, { gemma: [metrics] }, "gemma", "sonnet", "stamp-1");
    writeReport(dir, { gemma: [run, run] }, { gemma: [metrics, metrics] }, "gemma", "sonnet", "stamp-1");

    expect(readdirSync(dir).sort()).toEqual(["report.md", "results-stamp-1.json"]);
  });
});
