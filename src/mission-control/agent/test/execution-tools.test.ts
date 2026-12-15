import { beforeEach, describe, expect, it } from "vitest";
import { readFileSync } from "node:fs";
import type { AgentTool } from "@earendil-works/pi-agent-core";
import { ApiError } from "../src/core/api.ts";
import { createExecutionTools } from "../src/core/execution-tools.ts";
import type { EventProposal, ExecutionToolContext } from "../src/core/execution-tools.ts";
import { clockText, formatTimeline, offsetSeconds } from "../src/core/timeline-text.ts";
import { FakeApi } from "./fake-api.ts";

// Chronicle's one copy of how offsets read, which every app that reads them runs.
const conformance: { accepted: { offset: string; seconds: number }[]; refused: string[] } = JSON.parse(
  readFileSync(new URL("../../../chronicle/schema/offsets.conformance.json", import.meta.url), "utf8"));

let api: FakeApi;
let ctx: ExecutionToolContext;
let proposals: EventProposal[];

const run = (name: string, params: Record<string, unknown>) => {
  const tool = createExecutionTools(ctx).find(t => t.name === name) as AgentTool<any>;
  return tool.execute("call-1", params);
};
const text = (r: { content: { type: string; text?: string }[] }) => r.content.map(c => c.text ?? "").join("");
const reporter = {
  title: "A local reporter emails the press office", offset: "1h30m", channel: "Email", from: "Maya Okafor, Harbor Ledger", to: ["Press office"],
  content: "She asks whether customer data was taken.", expectedResponse: "The press office replies within 30 minutes.", objectiveIds: ["o2"],
  reason: "Nobody has had to speak to the public yet.",
};

beforeEach(() => {
  api = new FakeApi();
  proposals = [];
  ctx = { api, scenarioId: 7, executionId: 3, onEventProposal: p => proposals.push(p) };
});

describe("execution tools", () => {
  it("are only get_timeline and propose_event: nothing that adds an event or moves the clock", () => {
    expect(createExecutionTools(ctx).map(t => t.name)).toEqual(["get_timeline", "propose_event"]);
  });
});

describe("get_timeline", () => {
  it("reads the execution's timeline and says the clock, what happened, what's next, who carries each event out and the latest reports", async () => {
    const result = await run("get_timeline", {});

    expect(api.timelineReads).toEqual(["7/3"]);
    expect(result.details.summary).toBe("2 of 4 events done");
    const t = text(result);
    expect(t).toContain("Clock: running, 00:40:00 on the clock.");
    expect(t).toContain("Events: 4, 2 happened, 2 to come, 1 with nobody to carry them out.");
    expect(t).toContain("Next: pe-e3 at 00:50:00, Staff report locked files in chat.");
    expect(t).toContain("- pe-e1 [00:05:00, happened] Phishing email reaches the billing clerk | Email, from Attacker, to Billing staff | objectives obj-o1 | GHOSTS: Send email workflow | result: Delivered to 4 of 4 mailboxes");
    expect(t).toContain("GHOSTS (proposed, not confirmed): Chat message workflow");
    expect(t).toContain("- pe-e4 [01:55:00, to come] Backup server goes offline | Network | nobody carries it out yet");
    expect(t.indexOf("Phase Break-in:")).toBeLessThan(t.indexOf("Phase Spread:"));
    expect(t).toContain("Latest reports, newest first:\n- 09:35:10 UTC Security alert on BILL-02: Delivered to Security team (injectDelivery, by priya)");
  });

  it("says why when Chronicle didn't answer", async () => {
    api.timeline = { ...api.timeline, unavailable: "Chronicle is not reachable.", phases: [], feed: [] };

    const result = await run("get_timeline", {});

    expect(text(result)).toBe("The execution's timeline can't be read now: Chronicle is not reachable.");
  });

  it("passes an API refusal back with its code", async () => {
    api.fail = new ApiError(404, "EXECUTION_UNKNOWN", "Scenario 7 has no execution 3.");

    const result = await run("get_timeline", {});

    expect(result.isError).toBe(true);
    expect(result.details.code).toBe("EXECUTION_UNKNOWN");
  });
});

describe("propose_event", () => {
  it("shows the proposal to the person and adds nothing itself", async () => {
    const result = await run("propose_event", reporter);

    expect(result.isError).toBeFalsy();
    expect(text(result)).toContain("It is not in the execution until they add it.");
    expect(proposals).toEqual([{
      id: "EP-1", executionId: 3, reason: "Nobody has had to speak to the public yet.",
      event: {
        title: "A local reporter emails the press office", offset: "01:30:00", channel: "Email", from: "Maya Okafor, Harbor Ledger",
        to: ["Press office"], content: "She asks whether customer data was taken.", expectedResponse: "The press office replies within 30 minutes.",
        objectiveIds: ["O2"],
      },
    }]);
    // The stand-in API has no call that adds an event: the only calls were reads.
    expect(api.answers.size).toBe(0);
    expect(api.proposals).toHaveLength(0);
  });

  it("numbers its proposals", async () => {
    await run("propose_event", reporter);
    const tools = createExecutionTools(ctx);
    const propose = tools.find(t => t.name === "propose_event")!;
    await propose.execute("a", { title: "One", reason: "r" });
    await propose.execute("b", { title: "Two", reason: "r" });

    expect(proposals.map(p => p.id)).toEqual(["EP-1", "EP-1", "EP-2"]);
  });

  it("needs a title and a reason", async () => {
    expect((await run("propose_event", { ...reporter, title: "  " })).details.code).toBe("TITLE_REQUIRED");
    expect((await run("propose_event", { ...reporter, reason: "" })).details.code).toBe("REASON_REQUIRED");
    expect((await run("propose_event", { ...reporter, title: "x".repeat(301) })).details.code).toBe("TITLE_TOO_LONG");
    expect(proposals).toHaveLength(0);
  });

  it("keeps a fraction of a second in the time it is given", async () => {
    await run("propose_event", { ...reporter, offset: "00:05:30.5" });
    await run("propose_event", { ...reporter, offset: "1h30m" });

    expect(proposals.map(p => p.event.offset)).toEqual(["00:05:30.5000000", "01:30:00"]);
  });

  it("refuses a time it can't read, and says how to write one", async () => {
    const result = await run("propose_event", { ...reporter, offset: "half past" });

    expect(result.details.code).toBe("OFFSET_INVALID");
    expect(text(result)).toContain("01:30");
  });

  it("refuses an objective the scenario doesn't have, and names the ones it has", async () => {
    const result = await run("propose_event", { ...reporter, objectiveIds: ["O9"] });

    expect(result.details.code).toBe("OBJECTIVE_UNKNOWN");
    expect(text(result)).toContain("Its objectives: O1, O2.");
  });

  it("takes the record's objective ids too", async () => {
    await run("propose_event", { ...reporter, objectiveIds: ["obj-o1"] });

    expect(proposals[0].event.objectiveIds).toEqual(["O1"]);
  });

  it("refuses once the execution has ended", async () => {
    api.timeline = { ...api.timeline, clock: { ...api.timeline.clock, state: "ended" } };

    const result = await run("propose_event", reporter);

    expect(result.details.code).toBe("EXECUTION_ENDED");
    expect(proposals).toHaveLength(0);
  });

  it("says when the time has already passed on the clock", async () => {
    const result = await run("propose_event", { ...reporter, offset: "00:10" });

    expect(text(result)).toContain("Its time has passed on the clock (now 00:40:00)");
  });
});

describe("timeline text", () => {
  it("reads every form of time the API takes", () => {
    expect(offsetSeconds("00:40")).toBe(2400);
    expect(offsetSeconds("1:05:30")).toBe(3930);
    expect(offsetSeconds("T+00:10")).toBe(600);
    expect(offsetSeconds("90m")).toBe(5400);
    expect(offsetSeconds("1h30m")).toBe(5400);
    expect(offsetSeconds("1.02:00:00")).toBe(93600);
    expect(offsetSeconds("00:05:30.5000000")).toBe(330.5);   // another app's fraction of a second, kept
    expect(offsetSeconds("00:05:59.9")).toBe(359.9);
    expect(offsetSeconds("00:75")).toBeNull();
    expect(offsetSeconds("soon")).toBeNull();
    expect(clockText(4360)).toBe("01:12:40");
  });

  it("reads every offset of Chronicle's conformance file as exactly its seconds", () => {
    expect(conformance.accepted.length).toBeGreaterThan(0);
    for (const { offset, seconds } of conformance.accepted) expect(offsetSeconds(offset), offset).toBe(seconds);
  });

  it("refuses every offset Chronicle's conformance file refuses, and never reads one as zero", () => {
    expect(conformance.refused.length).toBeGreaterThan(0);
    for (const offset of conformance.refused) {
      // T+5m is refused as an offset in a record. Typed by a person or a model it is five minutes, as the API takes
      // it; never zero, and never a negative one.
      const read = offsetSeconds(offset);
      if (read !== null) {
        expect(offset.startsWith("-"), offset).toBe(false);
        expect(read, offset).toBeGreaterThan(0);
      }
    }
    expect(conformance.refused.filter(o => offsetSeconds(o) !== null)).toEqual(["T+5m"]);
  });

  it("lists what stands between the execution and its start, stops first, with what a person can do", () => {
    const t = api.timeline;
    const out = formatTimeline({
      ...t,
      clock: { ...t.clock, state: "notStarted", elapsedSeconds: 0 },
      readiness: [
        { severity: "stop", code: "ASSIGNMENT_PROPOSED", message: "“Staff report locked files in chat” is proposed, not confirmed.", stage: 0, plannedEventId: "pe-e3", hint: "Open the event and press Confirm: it is one click." },
        { severity: "warning", code: "EVENT_UNCARRIED", message: "Nobody carries out “Backup server goes offline”.", stage: 0, plannedEventId: "pe-e4" },
      ],
    });

    expect(out).toContain("Not ready to start: 1 stops Start, 1 to know about. A person settles each, or starts anyway with a reason; you can't.");
    expect(out).toContain("- stops Start, pe-e3 (ASSIGNMENT_PROPOSED): “Staff report locked files in chat” is proposed, not confirmed. Open the event and press Confirm: it is one click.");
    expect(out).toContain("- to know about, pe-e4 (EVENT_UNCARRIED): Nobody carries out “Backup server goes offline”.");
    expect(out.indexOf("Not ready to start")).toBeLessThan(out.indexOf("Phase Break-in:"));
    // Warnings alone never hold Start, and nothing is said of readiness when there is nothing to say.
    expect(formatTimeline({ ...t, readiness: [{ severity: "warning", code: "EVENT_UNCARRIED", message: "Nobody carries out it.", stage: 0 }] }))
      .toContain("Ready to start, with 1 to know about:");
    expect(formatTimeline({ ...t, readiness: [] })).not.toContain("to start");
  });

  it("says an app that won't carry an event out in the app's own words, and a draft as waiting for approval in the app", () => {
    const t = api.timeline;
    const event = t.phases[0].events[0];
    const withAssignment = (a: Partial<typeof event.assignments[0]>) =>
      formatTimeline({ ...t, phases: [{ name: "Break-in", events: [{ ...event, assignments: [{ id: "as-1", by: "steamfitter", state: "needsApproval", standing: "stated", ...a }] }] }] });

    expect(withAssignment({ how: "Not scheduled: this event has no time. Give it a time.", reference: undefined }))
      .toContain("steamfitter (will not carry it out as things stand): Not scheduled: this event has no time. Give it a time.");
    expect(withAssignment({ how: "Draft workflow", reference: "draft-1" }))
      .toContain("steamfitter (drafted something a person must approve in steamfitter): Draft workflow");
  });

  it("shows at most twenty reports and says how many there are", () => {
    const t = api.timeline;
    const feed = Array.from({ length: 25 }, (_, i) => ({ ...t.feed[0], sequence: i }));

    const out = formatTimeline({ ...t, feed });

    expect(out).toContain("Latest reports, newest first (20 of 25):");
    expect(out.split("\n").filter(l => l.includes("UTC"))).toHaveLength(20);
  });
});
