// Mission Control's API (the Mission Control API) as the agent and the evaluation call it. The agent's client always sends
// X-Via: agent: the API's authority rules hang on it, and the model can't set headers.

export type Who = "stated" | "proposed";
export type Via = "person" | "agent";
export type AnswerType = "text" | "choice" | "list" | "events" | "people";

export interface QuestionView {
  id: string;
  stage: number;
  text: string;
  why: string;
  recommended?: string;
  answer: AnswerType;
  options?: string[];
}

export interface AnsweredView {
  id: string;
  stage: number;
  value: unknown;
  who: Who;
  by: string;
  via: Via;
  reason?: string;
  time: string;
  /** The question was recorded as not applying to this scenario: there is no value, and the reason says why. */
  notApplicable?: boolean;
  /** The passages of the scenario's sources the answer came from. Given to the scenario's designers only. */
  citations?: Citation[];
}

/** What cites a passage: the source's id and the passage's number in it, as search_sources shows them, and optionally the words quoted. */
export interface Cite {
  source: number;
  passage: number;
  quote?: string;
}

/** A citation as the API keeps it on an answer or a proposal. */
export interface Citation extends Cite {
  /** The source's name. */
  name: string;
  /** How many passages the source has. */
  of: number;
  /** Where the passage starts in the source's text. */
  offset?: number;
  /** The PDF page the quoted words (or the passage) are on. */
  page?: number;
  /** The DOCX heading they are under. */
  heading?: string;
  /** The source has been removed since: the passage can't be opened. */
  removed?: boolean;
}

export interface Finding {
  severity: "stop" | "warning";
  code: string;
  message: string;
  /** The stage it is about. */
  stage?: number;
  /** The answer it is about. */
  questionId?: string;
  /** The place of the list item or event in that answer, from 0. */
  item?: number;
  /** What to do about it. */
  hint?: string;
}

/** An open question or a missing draft, which keeps its stage from closing. Every other finding comes from a scenario check. */
export const holdsStage = (f: Finding) => f.code === "QUESTION_OPEN" || f.code === "DRAFT_MISSING";

/** `passes` says whether the open stage can close. A stop among the checks' findings keeps the scenario from being executed, not the stage from closing. */
export interface Gate {
  passes: boolean;
  findings: Finding[];
}

/** A MITRE ATT&CK technique, from the index built into the API. */
export interface AttackTechnique {
  id: string;
  name: string;
  domains: string[];
  revoked?: boolean;
  deprecated?: boolean;
}

export interface Progress {
  scenarioTypeId: string;
  /** The scenario type version the scenario was made on, which it runs on. */
  scenarioTypeVersion: string;
  stage: number;
  stageTitle: string;
  lastStage: boolean;
  gate: Gate;
  open: QuestionView[];
  answered: AnsweredView[];
  draftsDue: string[];
  /** The owner handed every remaining decision to the agent. */
  delegated?: boolean;
  /** The context the designer gave: pasted text, fetched pages, documents. */
  sources?: SourceSummary[];
}

export interface SourceSummary {
  id: number;
  name: string;
  kind: "text" | "url" | "file";
  characters: number;
}

export interface PassageView {
  source: { id: number; name: string };
  passage: number;
  of: number;
  text: string;
  /** Where the passage starts in the source's text. */
  offset?: number;
  /** The PDF page it starts on. */
  page?: number;
  /** The DOCX heading it is under. */
  heading?: string;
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

export interface DecisionBody {
  value?: unknown;
  who?: Who;
  reason?: string;
  quote?: string;
  /** The question doesn't apply to this scenario: no value, and a reason. */
  notApplicable?: boolean;
  /** The passages a proposed answer came from. The API refuses one that isn't there, and a stated answer that cites. */
  cites?: Cite[];
}

export interface ProposalBody {
  questionId: string;
  value?: unknown;
  reason: string;
  /** The proposal is that the question doesn't apply. */
  notApplicable?: boolean;
  /** The passages the proposed value came from. */
  cites?: Cite[];
}

/** Where an execution's clock is. Paused time doesn't count. */
export interface ClockView {
  state: "notStarted" | "running" | "paused" | "ended";
  startedAt?: string;
  endedAt?: string;
  /** The time on the clock when the API answered, in seconds. */
  elapsedSeconds: number;
  runningSince?: string;
  pauses: number;
}

export interface AssignmentView {
  id: string;
  /** ghosts, excon, or another app. */
  by: string;
  how?: string;
  reference?: string;
  state: "proposed" | "confirmed" | "needsApproval";
  standing: string;
}

export interface ResultView {
  id: string;
  kind: string;
  at?: string;
  text?: string;
  by?: string;
}

/** One event of an execution's timeline, from its Chronicle record. */
export interface TimelineEventView {
  number: number;
  id: string;
  plannedEventId: string;
  title: string;
  phase?: string;
  /** hh:mm:ss from the start. */
  offset?: string;
  channel?: string;
  from?: string;
  to: string[];
  content?: string;
  expectedResponse?: string;
  objectiveIds: string[];
  visibility: string;
  assignments: AssignmentView[];
  addedDuringExecution?: boolean;
  happened?: boolean;
  happenedAt?: string;
  results?: ResultView[];
  dueAt?: string;
}

/** One thing reported in the execution's record: a milestone, a result, an observation. */
export interface FeedItem {
  sequence: number;
  at?: string;
  kind: string;
  op: string;
  itemId: string;
  plannedEventId?: string;
  eventTitle?: string;
  text?: string;
  app?: string;
  actor?: string;
  via?: string;
  visibility: string;
}

/** Something between an execution and its start. A stop refuses Start unless a person gives a reason; a warning refuses nothing. */
export interface ReadinessFinding {
  severity: string;
  code: string;
  message: string;
  stage: number;
  /** The event it is about; none for events the reader can't see. */
  plannedEventId?: string;
  eventTitle?: string;
  /** What a person can do about it. */
  hint?: string;
}

/** GET /api/scenarios/{id}/executions/{executionId}/timeline */
export interface ExecutionTimeline {
  executionId: number;
  chronicleId?: string;
  clock: ClockView;
  unavailable?: string;
  phases: { name?: string | null; events: TimelineEventView[] }[];
  next?: TimelineEventView;
  counts: { events: number; assigned: number; unassigned: number; proposed: number; needsApproval: number; happened?: number; remaining?: number };
  /** Newest first. */
  feed: FeedItem[];
  /** What stands between the execution and its start, stops first; empty once the clock has started. */
  readiness?: ReadinessFinding[];
}

/** A refusal or failure, with the API's code and its message, which is written as an instruction. */
export class ApiError extends Error {
  readonly status: number;
  readonly code: string;

  constructor(status: number, code: string, message: string) {
    super(message);
    this.name = "ApiError";
    this.status = status;
    this.code = code;
  }
}

export interface BuilderApiOptions {
  /** "agent" sends X-Via: agent. The person's calls send nothing. */
  via?: Via;
  /** Sent as X-Forwarded-User, as an auth proxy would. */
  user?: string;
  fetch?: typeof fetch;
}

export class BuilderApi {
  private readonly base: string;
  private readonly headers: Record<string, string>;
  private readonly fetchFn: typeof fetch;

  constructor(baseUrl: string, options: BuilderApiOptions = {}) {
    this.base = baseUrl.replace(/\/+$/, "");
    this.headers = {
      "content-type": "application/json",
      ...(options.via === "agent" ? { "x-via": "agent" } : {}),
      ...(options.user ? { "x-forwarded-user": options.user } : {}),
    };
    // Called unbound, a browser's fetch throws "Illegal invocation".
    this.fetchFn = options.fetch ?? ((input, init) => fetch(input, init));
  }

  progress(scenarioId: number): Promise<Progress> {
    return this.call("GET", `/scenarios/${scenarioId}/progress`);
  }

  scenarioType(scenarioTypeId: string, version: string): Promise<any> {
    return this.call("GET", `/scenario-types/${encodeURIComponent(scenarioTypeId)}?version=${encodeURIComponent(version)}`);
  }

  putDecision(scenarioId: number, questionId: string, body: DecisionBody): Promise<AnsweredView> {
    return this.call("PUT", `/scenarios/${scenarioId}/decisions/${encodeURIComponent(questionId)}`, body);
  }

  propose(scenarioId: number, body: ProposalBody): Promise<ProposalView> {
    return this.call("POST", `/scenarios/${scenarioId}/proposals`, body);
  }

  proposals(scenarioId: number, status?: ProposalView["status"]): Promise<ProposalView[]> {
    return this.call("GET", `/scenarios/${scenarioId}/proposals${status ? `?status=${status}` : ""}`);
  }

  searchSources(scenarioId: number, query: string): Promise<PassageView[]> {
    return this.call("GET", `/scenarios/${scenarioId}/sources/search?q=${encodeURIComponent(query)}`);
  }

  /** ATT&CK techniques by id or name, best match first; revoked and deprecated ones come back flagged. Read only. */
  async lookupTechniques(query: string): Promise<AttackTechnique[]> {
    return (await this.call<{ techniques: AttackTechnique[] }>("GET", `/attack/techniques?q=${encodeURIComponent(query)}`)).techniques;
  }

  async putDraft(scenarioId: number, field: string, text: string): Promise<void> {
    await this.call("PUT", `/scenarios/${scenarioId}/drafts/${encodeURIComponent(field)}`, { text });
  }

  advance(scenarioId: number): Promise<{ stage: number }> {
    return this.call("POST", `/scenarios/${scenarioId}/advance`);
  }

  apply(scenarioId: number, proposalId: number): Promise<ProposalView> {
    return this.call("POST", `/scenarios/${scenarioId}/proposals/${proposalId}/apply`);
  }

  discard(scenarioId: number, proposalId: number): Promise<ProposalView> {
    return this.call("POST", `/scenarios/${scenarioId}/proposals/${proposalId}/discard`);
  }

  createScenario(name: string, scenarioTypeId: string): Promise<{ id: number }> {
    return this.call("POST", "/scenarios", { name, scenarioTypeId });
  }

  /** Adds pasted text to the scenario's sources. A person's call: the API refuses the agent. */
  addTextSource(scenarioId: number, name: string, text: string): Promise<{ id: number; name: string }> {
    return this.call("POST", `/scenarios/${scenarioId}/sources/text`, { name, text });
  }

  /** Hands every remaining decision to the agent, or takes them back. The owner's call, as a person. */
  setDelegation(scenarioId: number, on: boolean): Promise<{ delegated: boolean }> {
    return this.call("PUT", `/scenarios/${scenarioId}/delegation`, { on });
  }

  pull(scenarioId: number): Promise<Record<string, any>> {
    return this.call("GET", `/scenarios/${scenarioId}`);
  }

  /** An execution's timeline as its record has it now: the clock, each event and whether it happened, and the feed. Read only. */
  executionTimeline(scenarioId: number, executionId: number): Promise<ExecutionTimeline> {
    return this.call("GET", `/scenarios/${scenarioId}/executions/${executionId}/timeline`);
  }

  private async call<T>(method: string, path: string, body?: unknown): Promise<T> {
    let response: Response;
    try {
      response = await this.fetchFn(`${this.base}/api${path}`, {
        method,
        headers: this.headers,
        body: body === undefined ? undefined : JSON.stringify(body),
      });
    } catch (e) {
      throw new ApiError(0, "UNREACHABLE", `Can't reach Mission Control's API at ${this.base}: ${(e as Error).message}`);
    }
    const text = await response.text();
    let data: any;
    try {
      data = text ? JSON.parse(text) : undefined;
    } catch {
      data = undefined;
    }
    if (!response.ok)
      throw new ApiError(response.status, data?.code ?? `HTTP_${response.status}`, data?.message ?? `The API answered HTTP ${response.status}.`);
    return data as T;
  }
}
