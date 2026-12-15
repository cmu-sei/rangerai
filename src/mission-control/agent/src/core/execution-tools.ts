// The assistant's tools during an execution. It reads the execution's timeline and what has
// happened, and proposes new events. It can't add one: there is no tool for it, and the API it is
// given has no call that writes. A person applies a proposal on the execution page, as themselves.

import { Type } from "@earendil-works/pi-ai";
import type { AgentTool, AgentToolResult } from "@earendil-works/pi-agent-core";
import { ApiError } from "./api.ts";
import { checkArguments } from "./malformed.ts";
import type { BuilderApi, ExecutionTimeline } from "./api.ts";
import { formatTimeline, offsetOf, offsetSeconds, clockText } from "./timeline-text.ts";
import type { ToolDetails } from "./tools.ts";

/** What the execution tools need from the API: reading only. */
export type ExecutionToolApi = Pick<BuilderApi, "executionTimeline" | "pull">;

/** An event as the assistant proposes it, in the shape POST .../executions/{executionId}/events takes. */
export interface ProposedEvent {
  title: string;
  phase?: string;
  /** From the start of the execution, hh:mm:ss. */
  offset?: string;
  channel?: string;
  from?: string;
  to?: string[];
  content?: string;
  expectedResponse?: string;
  objectiveIds?: string[];
  visibility?: "participant" | "excon" | "designer";
}

/** A new event the assistant proposes for the execution. A person adds it, or dismisses it. */
export interface EventProposal {
  /** EP-1, EP-2… in this conversation. */
  id: string;
  executionId: number;
  event: ProposedEvent;
  reason: string;
}

export interface ExecutionToolContext {
  api: ExecutionToolApi;
  scenarioId: number;
  executionId: number;
  onEventProposal(proposal: EventProposal): void;
}

type Result = AgentToolResult<ToolDetails>;

const ok = (text: string, summary: string): Result => ({ content: [{ type: "text", text }], details: { summary } });

const refuse = (code: string, text: string): Result =>
  ({ content: [{ type: "text", text }], details: { summary: code, code }, isError: true });

function tool(def: Omit<AgentTool<any, ToolDetails>, "execute"> & { execute: (params: any) => Promise<Result> }): AgentTool<any, ToolDetails> {
  return {
    ...def,
    // A call that doesn't fit the parameters gets one short sentence back, not the framework's list (malformed.ts)
    prepareArguments: args => checkArguments(def, args),
    execute: async (_id, params) => {
      try {
        return await def.execute(params);
      } catch (e) {
        if (e instanceof ApiError) return refuse(e.code, e.message);
        throw e;
      }
    },
  };
}

const VISIBILITIES = ["participant", "excon", "designer"] as const;

/** The scenario's objectives (O1…), read once; none when the pull fails, and then any id passes to the API, which checks it. */
async function objectivesOf(api: ExecutionToolApi, scenarioId: number): Promise<string[] | null> {
  try {
    const doc = await api.pull(scenarioId);
    const list = Array.isArray(doc["objectives"]) ? (doc["objectives"] as { id?: unknown }[]) : [];
    return list.map(o => o.id).filter((id): id is string => typeof id === "string");
  } catch {
    return null;
  }
}

/** O1, o1 or obj-o1 is the objective O1. */
const sameObjective = (given: string, id: string) => {
  const g = given.trim().toLowerCase().replace(/^obj-/, "");
  return g === id.toLowerCase();
};

const trimmed = (s: string | undefined) => (s?.trim() ? s.trim() : undefined);

export function createExecutionTools(ctx: ExecutionToolContext): AgentTool<any, ToolDetails>[] {
  let proposals = 0;
  let objectives: Promise<string[] | null> | undefined;

  const getTimeline = tool({
    name: "get_timeline",
    label: "Timeline",
    description: "Returns the execution's clock, each event in order with when it is due, who carries it out and whether it has happened, the next event, and the latest reports, newest first. Before the clock starts it also lists what isn't ready: what stops Start and what to know about.",
    parameters: Type.Object({}),
    execute: async () => {
      const t = await ctx.api.executionTimeline(ctx.scenarioId, ctx.executionId);
      return ok(formatTimeline(t), summaryOf(t));
    },
  });

  const proposeEvent = tool({
    name: "propose_event",
    label: "Propose event",
    description: "Proposes a new event for this execution. A person reviews it and adds it, or dismisses it; nothing is added until they do. Give at least a title and a one-sentence reason.",
    parameters: Type.Object({
      title: Type.String({ description: "What happens, in a short sentence" }),
      offset: Type.Optional(Type.String({ description: "When, from the start of the execution: 01:30 or 1h30m" })),
      phase: Type.Optional(Type.String({ description: "An existing phase's name, from get_timeline" })),
      channel: Type.Optional(Type.String({ description: "How it arrives: Email, Chat, Phone, Social, File, Report, Network…" })),
      from: Type.Optional(Type.String()),
      to: Type.Optional(Type.Array(Type.String())),
      content: Type.Optional(Type.String({ description: "What happens, or what the message says" })),
      expectedResponse: Type.Optional(Type.String({ description: "What people should do about it" })),
      objectiveIds: Type.Optional(Type.Array(Type.String(), { description: "The scenario's objective ids, such as O1" })),
      visibility: Type.Optional(Type.Union(VISIBILITIES.map(v => Type.Literal(v)), { description: "Who may see it; excon when left out" })),
      reason: Type.String({ description: "Why this event, in one sentence" }),
    }),
    execute: async (params: ProposedEvent & { reason: string }) => {
      const title = params.title?.trim() ?? "";
      if (!title) return refuse("TITLE_REQUIRED", "An event needs a title: what happens, in a short sentence.");
      if (title.length > 300) return refuse("TITLE_TOO_LONG", "Keep the title under 300 characters; put the detail in content.");
      if (!params.reason?.trim()) return refuse("REASON_REQUIRED", "Say why this event, in one sentence.");
      if (params.visibility && !VISIBILITIES.includes(params.visibility))
        return refuse("VISIBILITY_INVALID", `visibility is one of ${VISIBILITIES.join(", ")}.`);
      const at = params.offset?.trim() ? offsetSeconds(params.offset) : null;
      if (params.offset?.trim() && at === null)
        return refuse("OFFSET_INVALID", `'${params.offset}' isn't a time from the start. Write it as 01:30 (hours and minutes) or 1h30m.`);

      const t = await ctx.api.executionTimeline(ctx.scenarioId, ctx.executionId);
      if (t.clock.state === "ended") return refuse("EXECUTION_ENDED", "This execution has ended, so it takes no new events. Its record is for the review now.");

      const given = (params.objectiveIds ?? []).map(o => o.trim()).filter(Boolean);
      const known = given.length ? await (objectives ??= objectivesOf(ctx.api, ctx.scenarioId)) : null;
      if (known) {
        const unknown = given.filter(o => !known.some(id => sameObjective(o, id)));
        if (unknown.length)
          return refuse("OBJECTIVE_UNKNOWN", `The scenario has no objective ${unknown.join(", ")}. Its objectives: ${known.join(", ") || "none"}.`);
      }

      const event: ProposedEvent = { title };
      if (trimmed(params.phase)) event.phase = trimmed(params.phase);
      if (at !== null) event.offset = offsetOf(at);
      for (const key of ["channel", "from", "content", "expectedResponse"] as const) if (trimmed(params[key])) event[key] = trimmed(params[key]);
      const to = (params.to ?? []).map(x => x.trim()).filter(Boolean);
      if (to.length) event.to = to;
      if (given.length) event.objectiveIds = given.map(o => known?.find(id => sameObjective(o, id)) ?? o);
      if (params.visibility) event.visibility = params.visibility;

      const proposal: EventProposal = { id: `EP-${++proposals}`, executionId: ctx.executionId, event, reason: params.reason.trim() };
      ctx.onEventProposal(proposal);
      const passed = at !== null && at < t.clock.elapsedSeconds && t.clock.state !== "notStarted"
        ? ` Its time has passed on the clock (now ${clockText(t.clock.elapsedSeconds)}), so it would be due as soon as it is added.`
        : "";
      return ok(`Proposal ${proposal.id} is shown to the person, who adds it or dismisses it. It is not in the execution until they add it.${passed}`,
        `proposed ${proposal.id}`);
    },
  });

  return [getTimeline, proposeEvent];
}

function summaryOf(t: ExecutionTimeline): string {
  if (t.unavailable) return "timeline unavailable";
  const events = t.counts.events;
  return `${t.counts.happened ?? 0} of ${events} event${events === 1 ? "" : "s"} done`;
}
