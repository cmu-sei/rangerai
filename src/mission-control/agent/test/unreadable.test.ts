import { describe, expect, it } from "vitest";
import { fauxAssistantMessage, fauxToolCall } from "@earendil-works/pi-ai";
import { ATTEMPTS, UNREADABLE_NOTICE } from "../src/core/unreadable.ts";
import { createWebAgent } from "../src/web/index.ts";
import type { WebAgentEvent } from "../src/web/index.ts";
import { FakeApi } from "./fake-api.ts";
import { fauxModel } from "./faux.ts";

// What Ollama answers when the model's arguments aren't JSON
const REFUSED = `invalid arguments in call to tool "record_answers": invalid character 'q' looking for beginning of object key string repair failed to produce valid JSON arguments`;
const refused = () => fauxAssistantMessage("", { stopReason: "error", errorMessage: REFUSED });

async function agent() {
  const { faux, stream } = fauxModel();
  const web = await createWebAgent({ apiUrl: "http://builder/", scenarioId: 1, streamFn: stream, api: new FakeApi(), models: [{ id: "fake", contextWindow: 32768 }] } as any);
  const events: WebAgentEvent[] = [];
  web.subscribe(e => events.push(e));
  return { faux, web, events };
}

describe("a tool call the model server couldn't read", () => {
  it("is asked for again, with the model told what went wrong, and the person sees no error", async () => {
    const { faux, web, events } = await agent();
    let retried: any;
    faux.setResponses([
      refused(),
      (context: any) => {
        retried = context.messages.at(-1);
        return fauxAssistantMessage([fauxToolCall("get_progress", {})], { stopReason: "toolUse" });
      },
      fauxAssistantMessage("Done."),
    ]);

    await web.send("You decide everything.");

    expect(retried.role).toBe("user");
    expect(JSON.stringify(retried.content)).toContain("Your last record_answers call was not run: its arguments were not valid JSON.");
    expect(events.filter(e => e.type === "error")).toEqual([]);
    expect(events.find(e => e.type === "tool")).toMatchObject({ name: "get_progress" });
    expect(events.at(-2)).toMatchObject({ type: "text", text: "Done.", final: true });
    expect(faux.getPendingResponseCount()).toBe(0);
  });

  it("stops after the last attempt with one plain line, not the server's parser error", async () => {
    const { faux, web, events } = await agent();
    faux.setResponses([...Array.from({ length: ATTEMPTS }, refused), fauxAssistantMessage("This reply must never be asked for.")]);

    await web.send("You decide everything.");

    expect(events.filter(e => e.type === "error")).toEqual([{ type: "error", message: UNREADABLE_NOTICE }]);
    expect(faux.getPendingResponseCount()).toBe(1);
  });

  it("leaves any other model error alone", async () => {
    const { faux, web, events } = await agent();
    faux.setResponses([fauxAssistantMessage("", { stopReason: "error", errorMessage: "model not found" }), fauxAssistantMessage("Never.")]);

    await web.send("Hello.");

    expect(events.filter(e => e.type === "error")).toEqual([{ type: "error", message: "model not found" }]);
    expect(faux.getPendingResponseCount()).toBe(1);
  });
});
