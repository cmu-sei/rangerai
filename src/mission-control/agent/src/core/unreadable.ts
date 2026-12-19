// A tool call whose arguments the model server couldn't read as JSON (a small model drops a quote or a brace in a long
// call). The server refuses the whole model call, so no tool ever sees it and the turn would end with the server's
// error. Here the call is made again instead, with the model told what went wrong; only when it keeps failing does
// the error reach the person.

import { createAssistantMessageEventStream } from "@earendil-works/pi-ai";
import type { StreamFn } from "@earendil-works/pi-agent-core";

/** How many times one model call is made before its error is passed on. */
export const ATTEMPTS = 3;

/** Ollama: `invalid arguments in call to tool "x": … repair failed to produce valid JSON arguments`. */
const UNREADABLE = /invalid arguments in call to tool|valid JSON arguments/i;

export const isUnreadableCall = (message: string | undefined): boolean => !!message && UNREADABLE.test(message);

/** What the person sees when every attempt failed. */
export const UNREADABLE_NOTICE =
  `The model wrote a step the model server couldn't read, ${ATTEMPTS} times in a row, so nothing was saved from it. Send a message to carry on, or pick another model.`;

/** What the model is told before it tries again. */
export function retryNote(message: string): string {
  const name = /call to tool "([^"]+)"/.exec(message)?.[1];
  return `[Your last ${name ? `${name} call` : "tool call"} was not run: its arguments were not valid JSON. ` +
    "Send it again as valid JSON: every key and string in double quotes, quotes inside a string written as \\\", and every brace and bracket closed. " +
    "Keep it flat: no list inside an item of a list. In record_answers every value is text, a list's items one per line; an event goes in its own add_event call, a group in its own add_group call and a named person in add_person.]";
}

/** A streamFn that makes the call again, up to ATTEMPTS times, when the server couldn't read a tool call's arguments. */
export function retryingUnreadable(inner: StreamFn): StreamFn {
  return (model, context, options) => {
    const out = createAssistantMessageEventStream();
    void (async () => {
      let started = false;
      let note: string | undefined;
      for (let attempt = 1; ; attempt++) {
        const messages = note ? [...context.messages, { role: "user" as const, content: note, timestamp: Date.now() }] : context.messages;
        const stream = await inner(model, { ...context, messages }, options);
        let failed: string | undefined;
        for await (const event of stream) {
          if (event.type === "error" && attempt < ATTEMPTS && !options?.signal?.aborted && isUnreadableCall(event.error.errorMessage)) {
            failed = event.error.errorMessage!;
            break;
          }
          // The agent adds a message at each start: a second attempt carries on in the first one's.
          if (event.type === "start") {
            if (started) continue;
            started = true;
          }
          out.push(event);
        }
        if (failed === undefined) break;
        note = retryNote(failed);
      }
      out.end();
    })().catch(e => {
      // The inner call threw instead of answering with an error event: nothing more to forward
      out.end({
        role: "assistant", content: [], api: model.api, provider: model.provider, model: model.id,
        usage: { input: 0, output: 0, cacheRead: 0, cacheWrite: 0, totalTokens: 0, cost: { input: 0, output: 0, cacheRead: 0, cacheWrite: 0, total: 0 } },
        stopReason: "error", errorMessage: e instanceof Error ? e.message : String(e), timestamp: Date.now(),
      } as never);
    });
    return out;
  };
}
