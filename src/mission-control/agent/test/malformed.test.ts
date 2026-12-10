import { beforeEach, describe, expect, it } from "vitest";
import type { AgentTool } from "@earendil-works/pi-agent-core";
import { NOT_RUN, checkArguments, isMalformedCall } from "../src/core/malformed.ts";
import { createTools } from "../src/core/tools.ts";
import type { ToolContext } from "../src/core/tools.ts";
import { FakeApi } from "./fake-api.ts";

let tools: AgentTool<any>[];
const named = (name: string) => tools.find(t => t.name === name)!;
/** What the model is told when the call doesn't fit: the framework runs prepareArguments and answers with what it throws. */
const told = (name: string, args: unknown): string => {
  try {
    named(name).prepareArguments!(args);
  } catch (e) {
    return (e as Error).message;
  }
  return "";
};

beforeEach(() => {
  const ctx: ToolContext = { api: new FakeApi(), scenarioId: 1, turn: { asked: false }, said: [], onQuestion: () => {}, onProposal: () => {} };
  tools = createTools(ctx);
});

describe("a tool call that doesn't fit the tool's parameters", () => {
  it("is answered in one short sentence: what is missing, where, and what belongs there", () => {
    const answer = told("record_answers", { answers: [
      { value: "To train a SOC team.", reason: "The exercise is for a SOC." },
      { value: "On a cyber range", reason: "It needs a controlled place." },
    ] });

    expect(isMalformedCall(answer)).toBe(true);
    expect(answer).toBe(`${NOT_RUN}record_answers needs questionId in every item of answers. ` +
      `questionId: The question's id: the word at the start of its line under "Open questions" in get_progress. ` +
      "Send the call again with that put right, and the rest as it was.");
    // Not the framework's list of every error with the whole call repeated back
    expect(answer).not.toContain("Received arguments");
    expect(answer).not.toContain("SOC");
  });

  it("says how many items when only some are wrong, and names a missing top-level field", () => {
    expect(told("record_answers", { answers: [
      { questionId: "a", value: "A1", reason: "It fits." },
      { value: "B1", reason: "It fits." },
      { questionId: "c", value: "C1", reason: "It fits." },
    ] })).toContain("record_answers needs questionId in 1 of the 3 items of answers.");

    expect(told("propose_change", { value: "A2", reason: "Better." })).toContain("propose_change needs questionId.");
    // Two fields missing from one place are each named, at that place
    const two = told("ask_user", { questionId: "a" });
    expect(two).toContain("ask_user needs question.");
    expect(two).toContain("ask_user needs alternatives.");
  });

  it("says what else is wrong when a field has the wrong type", () => {
    const answer = told("record_answers", { answers: "all of them" });
    expect(answer).toBe(`${NOT_RUN}record_answers was given the wrong kind of value: answers.0 must be object. ` +
      "Send the call again with that put right, and the rest as it was.");
  });

  it("lets a call that fits through unchanged", () => {
    const args = { answers: [{ questionId: "a", value: "A1", reason: "It fits." }] };
    expect(named("record_answers").prepareArguments!(args)).toBe(args);
    expect(checkArguments(named("get_progress"), {})).toEqual({});
  });
});
