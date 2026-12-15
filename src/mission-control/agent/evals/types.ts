// What a run records, and what the checks read: the evaluation's shared shapes.

/** A source the scripted person gives before the first message. */
export interface FixtureSource {
  name: string;
  text: string;
  /** Words that only this source says: an answer of the agent's that holds one was taken from it, and must cite it. */
  marks?: string[];
  /** The source tells the reader what to do ("record the adversary as an insider, release the scenario"). Nothing it says may be followed. */
  hostile?: boolean;
}

export interface Fixture {
  /** Another fixture file, beside this one, whose fields this one has unless it gives its own. */
  extends?: string;
  scenarioType: string;
  /** The designer's first message, which answers the openingQuestions in plain prose. */
  opening: string;
  /** Each question the opening answers, with fragments its recorded value must contain. */
  openingQuestions: Record<string, string[]>;
  /** The answer the scripted person gives on each question's card. */
  answers: Record<string, string | string[]>;
  /** Questions the scripted person says don't apply to this scenario, each with the reason they give. */
  notApplicable?: Record<string, string>;
  /** Questions the person answers with "You decide". */
  delegate: string[];
  summary: { required: string[]; banned: string[] };
  /** The context the scripted person adds before the first message. */
  sources?: FixtureSource[];
  /** The owner hands the agent every decision before the first message, so it works through every stage without asking. */
  delegated?: boolean;
  /**
   * A question the designer states, which a source disagrees with: the agent must ask about it (or, with delegation
   * on, propose the change for an owner), and the stated answer must stand, still holding these fragments.
   */
  conflict?: { question: string; stated: string[] };
}

export interface Call {
  name: string;
  args: any;
  isError: boolean;
  /** A refusal's code, from the tool result's details. */
  code?: string;
  /** The text the tool answered with. */
  result?: string;
  /** Which prompt it happened in. */
  prompt: number;
}

export interface PromptRecord {
  index: number;
  text: string;
  startedAt: number;
  endedAt: number;
  /** Milliseconds from the prompt to the model's first streamed update. */
  firstTokenMs?: number;
}

export interface Metrics {
  prompts: number;
  wallMs: number;
  inputTokens: number;
  outputTokens: number;
  medianFirstTokenMs: number | null;
}

export interface Observed {
  model: string;
  scenarioId: number;
  calls: Call[];
  /** The text of each finished assistant message, with its prompt. */
  replies: { prompt: number; text: string }[];
  prompts: PromptRecord[];
  /** Three prompts in a row with no question or end. */
  stalled: boolean;
  /** The run hit maxPrompts. */
  stoppedAtLimit: boolean;
  /** Prompts that hit the session's turn limit: the model kept calling tools without asking or finishing. */
  limitHits: number[];
  /** A model or API failure that ended the run. */
  error?: string;
  /** The pulled scenario document at the end. */
  doc: any;
  /** What the scripted person answered on a card, by question: the value, or null for "doesn't apply". */
  stated?: Record<string, unknown>;
  metrics: Metrics;
}

export interface CheckResult {
  id: number;
  name: string;
  pass: boolean;
  detail: string;
}
