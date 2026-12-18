// The conversation: a Pi agent with the builder's tools, for one scenario. UI-agnostic; the
// browser panel and the evaluation each wrap one of these and react to its events.

import { Agent } from "@earendil-works/pi-agent-core";
import type { AgentEvent, StreamFn } from "@earendil-works/pi-agent-core";
import type { Model } from "@earendil-works/pi-ai";
import { streamSimple } from "@earendil-works/pi-ai/api/openai-completions";
import type { ProposalView } from "./api.ts";
import { createExecutionTools } from "./execution-tools.ts";
import type { EventProposal, ExecutionToolApi } from "./execution-tools.ts";
import { executionPrompt, systemPrompt } from "./prompt.ts";
import { prune } from "./prune.ts";
import { createTools } from "./tools.ts";
import { retryingUnreadable } from "./unreadable.ts";
import type { QuestionCard, ToolApi } from "./tools.ts";

export type SessionEvent =
  | { type: "agent"; event: AgentEvent }
  | { type: "question"; card: QuestionCard }
  | { type: "proposal"; proposal: ProposalView }
  /** During an execution: a new event the assistant proposes. A person adds it through the API, or dismisses it. */
  | { type: "eventProposal"; proposal: EventProposal }
  /** A prompt hit the turn limit: the model kept calling tools without saving, asking or finishing. */
  | { type: "limit"; turns: number };

export interface SessionOptions {
  model: Model<"openai-completions">;
  api: ToolApi & ExecutionToolApi;
  scenarioId: number;
  /**
   * An execution of the scenario: the assistant reads its timeline and what has happened, and proposes events, instead
   * of building the scenario. It gets no tool that changes anything.
   */
  executionId?: number;
  systemPrompt?: string;
  /** Model calls in a row, within one prompt, that save nothing; default 12. Nothing in an interview step needs more. */
  maxTurnsPerPrompt?: number;
  /** Replaces Pi's model call; tests pass the faux provider's. */
  streamFn?: StreamFn;
  /**
   * The person can read the scenario but not change it (a Participant or Deployer): the agent gets only the tools that
   * read, and is told so. The API refuses their changes anyway, the agent's included.
   */
  readOnly?: boolean;
  /**
   * Whether the person may read the scenario's sources: its owners and editors, and Administrators, as the API has it.
   * Without it the agent gets no search_sources: a source is the designers' working material, and the API refuses
   * anyone else its passages. When not given, it is whoever can change the scenario (not readOnly).
   */
  sources?: boolean;
}

/** What the agent is told when the person it works for can't change the scenario. */
export const READ_ONLY_NOTE =
  "The person you work for can read this scenario but not change it: only its owners and editors do. " +
  "Explain the scenario and answer their questions from it. Don't ask interview questions, and don't try to record, propose, draft or advance anything.";

/** What the assistant is told during an execution when the person can follow it but not run it. */
export const EXECUTION_READ_ONLY_NOTE =
  "The person you work for can follow this execution but not run it: only its owners, deployers and range operators do. " +
  "Answer their questions from the timeline and what has happened. Don't propose events.";

/** The tools that save something: a call to one of them is progress, not a loop. */
const SAVES = new Set(["record_answer", "record_answers", "add_event", "add_group", "add_person", "propose_change", "mark_not_applicable", "draft", "advance_stage", "propose_event"]);

export class BuilderSession {
  readonly agent: Agent;
  private readonly listeners = new Set<(event: SessionEvent) => void>();
  private readonly turn = { asked: false };
  private readonly said: string[] = [];
  /** What happened outside the conversation since the last prompt, told with the next one. */
  private readonly notes: string[] = [];
  private turns = 0;

  constructor(options: SessionOptions) {
    const maxTurns = options.maxTurnsPerPrompt ?? 12;
    const building = createTools({
      api: options.api,
      scenarioId: options.scenarioId,
      turn: this.turn,
      said: this.said,
      onQuestion: card => this.emit({ type: "question", card }),
      onProposal: proposal => this.emit({ type: "proposal", proposal }),
    });
    const executing = options.executionId !== undefined;
    // During an execution: its timeline, proposing events, and the scenario's sources; nothing of the interview.
    // The sources are for the scenario's designers: a Participant or a Deployer gets no tool that searches them.
    const sources = options.sources ?? !options.readOnly;
    const all = executing
      ? [
          ...createExecutionTools({
            api: options.api,
            scenarioId: options.scenarioId,
            executionId: options.executionId!,
            onEventProposal: proposal => this.emit({ type: "eventProposal", proposal }),
          }),
          ...building.filter(t => t.name === "search_sources"),
        ]
      : building;
    const allowed = sources ? all : all.filter(t => t.name !== "search_sources");
    const tools = options.readOnly ? allowed.filter(t => !SAVES.has(t.name) && t.name !== "ask_user") : allowed;
    const prompt = options.systemPrompt ?? (executing ? executionPrompt() : systemPrompt());
    this.agent = new Agent({
      initialState: {
        systemPrompt: options.readOnly ? `${prompt}\n\n${executing ? EXECUTION_READ_ONLY_NOTE : READ_ONLY_NOTE}` : prompt,
        model: options.model,
        tools,
        thinkingLevel: "off",
      },
      // The API's pass-through adds the real key; the model server never sees this one.
      getApiKey: () => "unused",
      // One call at a time keeps the transcript in the order the model asked.
      toolExecution: "sequential",
      // The window of the model in use now: the designer may switch models mid-conversation.
      transformContext: async messages => prune(messages, this.agent.state.model.contextWindow),
      finishTurn: turn => {
        // A question shown is the end of the turn: the designer answers next.
        if (turn.toolResults.some(r => r.toolName === "ask_user" && !r.isError)) return { action: "end" };
        // Filling a stage from a source takes many calls; only calls that save nothing count.
        if (turn.toolResults.some(r => SAVES.has(r.toolName) && !r.isError)) this.turns = 0;
        // A model that keeps calling tools without saving, asking or finishing is stopped here, not left to loop.
        else if (++this.turns >= maxTurns) {
          this.emit({ type: "limit", turns: this.turns });
          return { action: "end" };
        }
        return undefined;
      },
      // A tool call the model server couldn't read is asked for again, not left as the end of the turn (unreadable.ts)
      streamFn: retryingUnreadable(options.streamFn ?? ((model, context, opts) => streamSimple(model as Model<"openai-completions">, context, opts))),
    });
    this.agent.subscribe(event => this.emit({ type: "agent", event }));
  }

  subscribe(listener: (event: SessionEvent) => void): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  /**
   * Sends a message and resolves when the agent's turn is over. Refused while a turn is running,
   * before anything is reset, so the running turn's one-question rule still holds.
   */
  async prompt(text: string): Promise<void> {
    if (this.agent.state.isStreaming) throw new Error("The agent is still answering. Wait for it to finish, then try again.");
    this.turn.asked = false;
    this.turns = 0;
    this.said.push(text);
    const notes = this.notes.splice(0);
    await this.agent.prompt(notes.length ? `${notes.join("\n")}\n${text}` : text);
  }

  /**
   * Something the person did outside the conversation, such as adding a proposed event: told to the model with the
   * next message, so noting it costs no model call.
   */
  note(text: string): void {
    this.notes.push(text);
  }

  /** The designer answered a card; the UI has already recorded it. */
  answered(questionId: string, value: unknown): Promise<void> {
    return this.prompt(`[answered ${questionId}: ${JSON.stringify(value)}]`);
  }

  /** The designer said on a card that its question doesn't apply; the UI has already recorded it. */
  notApplicable(questionId: string, reason: string): Promise<void> {
    return this.prompt(`[answered ${questionId}: doesn't apply. ${reason}]`);
  }

  /** The designer pressed "You decide" on a card. */
  delegated(questionId: string): Promise<void> {
    return this.prompt(`[delegated ${questionId}]`);
  }

  abort(): void {
    this.agent.abort();
  }

  private emit(event: SessionEvent): void {
    for (const listener of this.listeners) listener(event);
  }
}
