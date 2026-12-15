import { describe, expect, it } from "vitest";
import { fauxAssistantMessage, fauxToolCall } from "@earendil-works/pi-ai";
import { createWebAgent } from "../src/web/index.ts";
import type { WebAgentEvent } from "../src/web/index.ts";
import { FakeApi } from "./fake-api.ts";
import { fauxModel } from "./faux.ts";

const MODELS = [{ id: "fake", contextWindow: 32768 }, { id: "other", contextWindow: 8192 }];

async function agent(model?: string) {
  const { faux, stream } = fauxModel();
  const web = await createWebAgent({ apiUrl: "http://builder/", scenarioId: 1, model, streamFn: stream, api: new FakeApi(), models: MODELS } as any);
  const events: WebAgentEvent[] = [];
  web.subscribe(e => events.push(e));
  return { faux, web, events };
}

describe("createWebAgent", () => {
  it("maps a reply that asks a question to busy, tool, question and idle events", async () => {
    const { faux, web, events } = await agent();
    faux.setResponses([
      fauxAssistantMessage([fauxToolCall("ask_user", {
        questionId: "a", question: "What is A?", recommended: { answer: "A1", why: "It fits." }, alternatives: ["A2"],
      })], { stopReason: "toolUse" }),
    ]);

    await web.send("Start.");

    expect(events.map(e => e.type)).toEqual(expect.arrayContaining(["busy", "tool", "question"]));
    expect(events[0]).toEqual({ type: "busy", busy: true });
    expect(events.at(-1)).toEqual({ type: "busy", busy: false });
    expect(events.find(e => e.type === "question")).toMatchObject({ card: { questionId: "a", answer: "text" } });
    expect(events.find(e => e.type === "tool")).toMatchObject({ name: "ask_user", summary: "asked a" });
  });

  it("streams text and marks the message final", async () => {
    const { faux, web, events } = await agent();
    faux.setResponses([fauxAssistantMessage("Hello there.")]);

    await web.send("Hi.");

    const texts = events.filter(e => e.type === "text") as Extract<WebAgentEvent, { type: "text" }>[];
    expect(texts.at(-1)).toMatchObject({ text: "Hello there.", final: true });
    expect(new Set(texts.map(t => t.id)).size).toBe(1);
  });

  it("reports a refused tool call with its error", async () => {
    const { faux, web, events } = await agent();
    faux.setResponses([
      fauxAssistantMessage([fauxToolCall("ask_user", { questionId: "c", question: "C?", alternatives: [] })], { stopReason: "toolUse" }),
      fauxAssistantMessage("Sorry."),
    ]);

    await web.send("Go.");

    expect(events.find(e => e.type === "tool")).toMatchObject({ name: "ask_user", summary: "FUTURE_STAGE", error: expect.stringContaining("stage 1") });
  });

  it("shows one plain line, not the validation errors, for a call the model got wrong", async () => {
    const { faux, web, events } = await agent();
    faux.setResponses([
      fauxAssistantMessage([fauxToolCall("record_answers", { answers: [{ value: "A1", reason: "It fits." }] })], { stopReason: "toolUse" }),
      fauxAssistantMessage("Sorry."),
    ]);

    await web.send("You decide.");

    const tool = events.find(e => e.type === "tool") as Extract<WebAgentEvent, { type: "tool" }>;
    expect(tool).toEqual({ type: "tool", name: "record_answers", summary: "incomplete",
      error: "The assistant left something out of this step. It was told what was missing, so it can try again." });
  });

  it("tells the designer when a reply hits the turn limit", async () => {
    const { faux, web, events } = await agent();
    faux.setResponses(Array.from({ length: 12 }, () => fauxAssistantMessage([fauxToolCall("get_progress", {})], { stopReason: "toolUse" })));

    await web.send("Go.");

    expect(events.find(e => e.type === "error")).toMatchObject({ message: expect.stringContaining("12 model calls") });
  });

  it("shows a line for an empty reply, and the next message works", async () => {
    const { faux, web, events } = await agent();
    faux.setResponses([fauxAssistantMessage([]), fauxAssistantMessage("Here I am.")]);

    await web.send("Go.");

    expect(events.filter(e => e.type === "error")).toEqual([{ type: "error", message: "The model sent an empty reply. Send your message again." }]);
    expect(events.some(e => e.type === "text")).toBe(false);
    expect(events.at(-1)).toEqual({ type: "busy", busy: false });

    await web.send("Go.");

    expect(events.filter(e => e.type === "error")).toHaveLength(1);
    expect(events.filter(e => e.type === "text").at(-1)).toMatchObject({ text: "Here I am.", final: true });
  });

  it("shows a line for a reply cut off at the output limit, after what it said, and the next message works", async () => {
    const { faux, web, events } = await agent();
    faux.setResponses([fauxAssistantMessage("The summary begins", { stopReason: "length" }), fauxAssistantMessage("Shorter this time.")]);

    await web.send("Draft it all.");

    const shown = events.filter(e => e.type === "text" || e.type === "error");
    expect(shown.at(-2)).toMatchObject({ type: "text", text: "The summary begins", final: true });
    expect(shown.at(-1)).toEqual({
      type: "error", message: "The model reached its output limit before it finished. Send your message again, or ask for less at once.",
    });
    expect(events.at(-1)).toEqual({ type: "busy", busy: false });

    await web.send("Just the first paragraph.");

    expect(events.filter(e => e.type === "error")).toHaveLength(1);
    expect(events.filter(e => e.type === "text").at(-1)).toMatchObject({ text: "Shorter this time.", final: true });
  });

  it("shows no such line for a reply that only calls a tool, or one with text", async () => {
    const { faux, web, events } = await agent();
    faux.setResponses([
      fauxAssistantMessage([fauxToolCall("get_progress", {})], { stopReason: "toolUse" }),
      fauxAssistantMessage("Done."),
    ]);

    await web.send("Go.");

    expect(events.some(e => e.type === "error")).toBe(false);
  });

  it("picks the asked-for model, or the first, and can switch", async () => {
    expect((await agent("other")).web.model.id).toBe("other");
    const { web } = await agent("missing");
    expect(web.model.id).toBe("fake");

    web.setModel("other");

    expect(web.model.id).toBe("other");
    expect(web.models.map(m => m.id)).toEqual(["fake", "other"]);
  });

  it("during an execution, passes a proposed event on and notes what the person did", async () => {
    const { faux, stream } = fauxModel();
    const api = new FakeApi();
    const web = await createWebAgent({ apiUrl: "http://builder/", scenarioId: 7, executionId: 3, streamFn: stream, api, models: MODELS } as any);
    const events: WebAgentEvent[] = [];
    web.subscribe(e => events.push(e));
    let seen = "";
    faux.setResponses([
      fauxAssistantMessage([fauxToolCall("propose_event", { title: "Reporter calls", reason: "The press office is idle." })], { stopReason: "toolUse" }),
      fauxAssistantMessage("Proposed."),
      (context: any) => {
        seen = JSON.stringify(context.messages.at(-1).content);
        return fauxAssistantMessage("Thanks.");
      },
    ]);

    await web.send("Give the press office something.");
    web.note("[added EP-1 as pe-reporter-calls]");
    await web.send("And now?");

    expect(events.find(e => e.type === "eventProposal")).toEqual({
      type: "eventProposal", proposal: { id: "EP-1", executionId: 3, event: { title: "Reporter calls" }, reason: "The press office is idle." },
    });
    expect(events.find(e => e.type === "tool")).toMatchObject({ name: "propose_event", summary: "proposed EP-1" });
    expect(seen).toContain("[added EP-1 as pe-reporter-calls]");
  });
});
