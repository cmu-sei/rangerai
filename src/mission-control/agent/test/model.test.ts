import { describe, expect, it } from "vitest";
import { builderModel } from "../src/core/model.ts";
import { createWebAgent } from "../src/web/index.ts";
import type { WebAgentEvent } from "../src/web/index.ts";
import { FakeApi } from "./fake-api.ts";

const chunk = (delta: Record<string, unknown>, finish: string | null) =>
  `data: ${JSON.stringify({ id: "c", object: "chat.completion.chunk", created: 0, model: "fake", choices: [{ index: 0, delta, finish_reason: finish }] })}\n\n`;

/** The API's pass-through, answering each model call with the next server-sent body; keeps what it was sent. */
function passThrough(...bodies: string[]) {
  const sent: { url: string; headers: Headers; body: any }[] = [];
  const original = globalThis.fetch;
  globalThis.fetch = (async (input: any, init?: any) => {
    const request = new Request(input, init);
    sent.push({ url: request.url, headers: request.headers, body: await request.json() });
    return new Response(bodies[Math.min(sent.length, bodies.length) - 1], { status: 200, headers: { "content-type": "text/event-stream" } });
  }) as typeof fetch;
  return { sent, restore: () => (globalThis.fetch = original) };
}

/** The web agent on Pi's real model client, so what goes over the wire is what the API will see. */
async function agent(scenarioId: number) {
  const web = await createWebAgent({ apiUrl: "http://builder/", scenarioId, api: new FakeApi(), models: [{ id: "fake", contextWindow: 32768 }] } as any);
  const events: WebAgentEvent[] = [];
  web.subscribe(e => events.push(e));
  return { web, events };
}

describe("the model client", () => {
  it("names the scenario only when there is one", () => {
    expect(builderModel("http://builder/", { id: "m", contextWindow: 1 }, 7).headers).toEqual({ "x-scenario": "7" });
    expect(builderModel("http://builder/", { id: "m", contextWindow: 1 }).headers).toBeUndefined();
  });

  it("sends each call through the pass-through with its scenario, asking for usage in the stream", async () => {
    const api = passThrough(chunk({ role: "assistant", content: "Hello." }, null) + chunk({}, "stop") + "data: [DONE]\n\n");
    try {
      const { web, events } = await agent(7);

      await web.send("Hi.");

      expect(api.sent).toHaveLength(1);
      expect(api.sent[0].url).toBe("http://builder/api/model/chat/completions");
      expect(api.sent[0].headers.get("x-scenario")).toBe("7");
      expect(api.sent[0].body).toMatchObject({ model: "fake", stream: true, stream_options: { include_usage: true } });
      expect(events.filter(e => e.type === "text").at(-1)).toMatchObject({ text: "Hello.", final: true });
    } finally {
      api.restore();
    }
  });

  it("shows the error the pass-through ends a stalled reply with, and the next message works", async () => {
    const stalled = "The model server at http://ollama:11434 sent nothing for 120 seconds, so the reply was ended.";
    const api = passThrough(
      chunk({ role: "assistant", content: "Let me" }, null) + `data: ${JSON.stringify({ error: { message: stalled } })}\n\ndata: [DONE]\n\n`,
      chunk({ role: "assistant", content: "Here." }, null) + chunk({}, "stop") + "data: [DONE]\n\n",
    );
    try {
      const { web, events } = await agent(7);

      await web.send("Hi.");

      const errors = events.filter(e => e.type === "error") as Extract<WebAgentEvent, { type: "error" }>[];
      expect(errors).toHaveLength(1);
      expect(errors[0].message).toContain(stalled);
      expect(events.at(-1)).toEqual({ type: "busy", busy: false });

      await web.send("Again.");

      expect(events.filter(e => e.type === "text").at(-1)).toMatchObject({ text: "Here.", final: true });
    } finally {
      api.restore();
    }
  });
});
