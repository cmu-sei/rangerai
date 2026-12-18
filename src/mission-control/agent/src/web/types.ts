// The browser bundle's public types. build.mjs copies this file out as dist/web/agent.d.ts, so
// it imports nothing; index.ts checks at compile time that the core's types still fit it.

export interface ModelInfo {
  id: string;
  contextWindow: number;
}

export interface QuestionCard {
  questionId: string;
  question: string;
  recommended?: { answer: string; why: string };
  alternatives: string[];
  answer: "text" | "choice" | "list" | "events" | "people";
  options?: string[];
  /**
   * The card is about an answer the designer already stated, which a source disagrees with: what they stated, and the
   * passages that say otherwise. They keep their answer or change it; the assistant does neither.
   */
  conflict?: { stated: unknown; passages: { source: number; name: string; passage: number; page?: number; heading?: string; quote?: string }[] };
}

/** A passage an answer or a proposal cites, as the API keeps it. */
export interface Citation {
  source: number;
  name: string;
  passage: number;
  of: number;
  offset?: number;
  page?: number;
  heading?: string;
  quote?: string;
  removed?: boolean;
}

export interface ProposalView {
  id: number;
  questionId: string;
  before: unknown;
  after: unknown;
  reason: string;
  proposedBy: string;
  status: "pending" | "applied" | "discarded";
  /** The passages the proposed value came from. */
  citations?: Citation[];
}

/** An event the assistant proposes for an execution, in the shape POST .../executions/{executionId}/events takes. */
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

/** A new event the assistant proposes during an execution. A person adds it, as themselves, or dismisses it. */
export interface EventProposal {
  /** EP-1, EP-2… in this conversation. */
  id: string;
  executionId: number;
  event: ProposedEvent;
  reason: string;
}

export interface WebAgentOptions {
  /**
   * The builder's root address, under its path if it has one (http://host/mission-control); /api is added. Model calls
   * go through its /api/model pass-through. Absent, it's the page's own base (document.baseURI).
   */
  apiUrl?: string;
  scenarioId: number;
  /**
   * One of the scenario's executions: the assistant reads its timeline and what has happened, and proposes events,
   * instead of walking through the scenario's questions. It never adds an event itself.
   */
  executionId?: number;
  /** A model id from the API's list; the first one when absent or unknown. */
  model?: string;
  /** The person can read the scenario (or follow the execution) but not change it: the agent only reads, and says so. */
  readOnly?: boolean;
  /**
   * Whether the person may read the scenario's sources (an Owner, an Editor or an Administrator): without it the agent
   * can't search them. When not given, it is whoever isn't readOnly.
   */
  sources?: boolean;
}

export type WebAgentEvent =
  /** The text of one assistant message so far; `final` once it is complete. */
  | { type: "text"; id: string; text: string; final: boolean }
  /** A tool ran. `error` is its refusal or failure, said to the model as is. */
  | { type: "tool"; name: string; summary: string; error?: string }
  | { type: "question"; card: QuestionCard }
  | { type: "proposal"; proposal: ProposalView }
  /** During an execution: an event the assistant proposes. Nothing is added until a person adds it. */
  | { type: "eventProposal"; proposal: EventProposal }
  | { type: "busy"; busy: boolean }
  /**
   * The model call failed (the server is down, the model is unknown, the context is too long, the reply went quiet),
   * or the reply ended with nothing to show for it: it was empty, or cut off at the model's output limit.
   */
  | { type: "error"; message: string };

export interface WebAgent {
  readonly models: ModelInfo[];
  readonly model: ModelInfo;
  setModel(id: string): void;
  /** What the designer typed. Resolves when the agent's turn is over. */
  send(text: string): Promise<void>;
  /** The designer answered a card, which the page has already recorded. */
  answered(questionId: string, value: unknown): Promise<void>;
  /** The designer said on a card that its question doesn't apply, which the page has already recorded with the reason. */
  notApplicable(questionId: string, reason: string): Promise<void>;
  delegated(questionId: string): Promise<void>;
  /** Tells the assistant, with the next message, something the person did outside the conversation; it costs no model call. */
  note(text: string): void;
  abort(): void;
  subscribe(listener: (event: WebAgentEvent) => void): () => void;
}

export type CreateWebAgent = (options: WebAgentOptions) => Promise<WebAgent>;
