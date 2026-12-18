// An in-memory stand-in for the builder API, over a small scenario type: stage 0 asks `a` (text,
// recommended "A1") and `b` (choice x/y), stage 1 asks `c` (a list). It keeps the API's
// one authority rule the tools depend on: the agent can't overwrite a stated answer.

import { ApiError } from "../src/core/api.ts";
import type { AnsweredView, AttackTechnique, Citation, Cite, DecisionBody, ExecutionTimeline, Finding, PassageView, Progress, ProposalBody, ProposalView, QuestionView, TimelineEventView } from "../src/core/api.ts";
import type { ToolApi } from "../src/core/tools.ts";

const QUESTIONS: QuestionView[] = [
  { id: "a", stage: 0, text: "What is A?", why: "w", recommended: "A1", answer: "text" },
  { id: "b", stage: 0, text: "Pick one", why: "w", answer: "choice", options: ["x", "y"] },
  { id: "c", stage: 1, text: "List some", why: "w", answer: "list" },
  { id: "e", stage: 1, text: "What happens, and when?", why: "w", answer: "events" },
  { id: "p", stage: 1, text: "Who is on the network?", why: "w", answer: "people" },
];

export const SMALL_KIND = {
  id: "small",
  version: "0.0.1",
  name: "Small",
  stages: [
    { number: 0, title: "First", gate: {}, questions: QUESTIONS.filter(q => q.stage === 0) },
    { number: 1, title: "Second", gate: {}, questions: QUESTIONS.filter(q => q.stage === 1) },
  ],
  drafts: [],
};

const event = (id: string, title: string, extra: Partial<TimelineEventView> = {}): TimelineEventView => ({
  number: 1, id, plannedEventId: id, title, to: [], objectiveIds: [], visibility: "excon", assignments: [], ...extra,
});

/** An execution 40 minutes in: two events done, the third next, the fourth with nobody to carry it out. */
export function sampleTimeline(): ExecutionTimeline {
  const phish = event("pe-e1", "Phishing email reaches the billing clerk", {
    number: 1, phase: "Break-in", offset: "00:05:00", channel: "Email", from: "Attacker", to: ["Billing staff"], objectiveIds: ["obj-o1"],
    assignments: [{ id: "as-ghosts-pe-e1", by: "ghosts", how: "Send email workflow", state: "confirmed", standing: "stated" }],
    happened: true, happenedAt: "2026-12-07T09:05:01Z", results: [{ id: "r1", kind: "injectDelivery", text: "Delivered to 4 of 4 mailboxes" }],
  });
  const alert = event("pe-e2", "Security alert on BILL-02", {
    number: 2, phase: "Break-in", offset: "00:35:00", channel: "Report", from: "Exercise control", to: ["Security team"],
    assignments: [{ id: "as-excon-pe-e2", by: "excon", state: "confirmed", standing: "stated" }],
    happened: true, results: [{ id: "delivery-pe-e2", kind: "injectDelivery", text: "Delivered to Security team" }],
  });
  const chat = event("pe-e3", "Staff report locked files in chat", {
    number: 3, phase: "Spread", offset: "00:50:00", channel: "Chat",
    assignments: [{ id: "as-ghosts-pe-e3", by: "ghosts", how: "Chat message workflow", state: "proposed", standing: "proposed" }],
    happened: false, dueAt: "2026-12-07T09:50:00Z",
  });
  const backup = event("pe-e4", "Backup server goes offline", { number: 4, phase: "Spread", offset: "01:55:00", channel: "Network", happened: false });
  return {
    executionId: 3, chronicleId: "harbor-x3",
    clock: { state: "running", startedAt: "2026-12-07T09:00:00Z", elapsedSeconds: 2400, runningSince: "2026-12-07T09:00:00Z", pauses: 0 },
    phases: [{ name: "Break-in", events: [phish, alert] }, { name: "Spread", events: [chat, backup] }],
    next: chat,
    counts: { events: 4, assigned: 3, unassigned: 1, proposed: 1, needsApproval: 0, happened: 2, remaining: 2 },
    feed: [
      { sequence: 9, at: "2026-12-07T09:35:10Z", kind: "injectDelivery", op: "add", itemId: "delivery-pe-e2", plannedEventId: "pe-e2",
        eventTitle: "Security alert on BILL-02", text: "Delivered to Security team", app: "mission-control", actor: "priya", via: "person", visibility: "excon" },
      { sequence: 7, at: "2026-12-07T09:05:01Z", kind: "injectDelivery", op: "add", itemId: "r1", plannedEventId: "pe-e1",
        eventTitle: "Phishing email reaches the billing clerk", text: "Delivered to 4 of 4 mailboxes", app: "ghosts", via: "app", visibility: "excon" },
      { sequence: 5, at: "2026-12-07T09:00:00Z", kind: "milestone", op: "add", itemId: "ms-start", text: "Started", app: "mission-control", actor: "jordan", via: "person", visibility: "participant" },
    ],
  };
}

/** A corner of ATT&CK: a technique, its sub-technique, and the revoked id that sub-technique replaced. */
export const TECHNIQUES: AttackTechnique[] = [
  { id: "T1566", name: "Phishing", domains: ["enterprise"] },
  { id: "T1566.002", name: "Spearphishing Link", domains: ["enterprise"] },
  { id: "T1192", name: "Spearphishing Link", domains: ["enterprise"], revoked: true },
  { id: "T1026", name: "Multiband Communication", domains: ["enterprise"], deprecated: true },
];

export class FakeApi implements ToolApi {
  stage = 0;
  delegated = false;
  readonly answers = new Map<string, AnsweredView>();
  readonly made: ProposalView[] = [];
  readonly drafts = new Map<string, string>();
  /** The context sources; a search returns the sources that contain any of the query's longer words. */
  readonly sources: { id: number; name: string; text: string; page?: number }[] = [];
  /** The next call throws this, once. */
  fail?: ApiError;
  /** The execution's timeline, as GET .../executions/{executionId}/timeline answers. */
  timeline: ExecutionTimeline = sampleTimeline();
  /** Each timeline read, as scenarioId/executionId. */
  readonly timelineReads: string[] = [];
  /** What the scenario checks found, shown after the gate's own findings. */
  findings: Finding[] = [];
  /** Each technique lookup's query. */
  readonly lookups: string[] = [];
  /** The scenario's objectives in its pull document. */
  objectives = [{ id: "O1", text: "Detect and triage" }, { id: "O2", text: "Contain the spread" }];

  private check(): void {
    const fail = this.fail;
    this.fail = undefined;
    if (fail) throw fail;
  }

  /** The next scenario type fetch throws this, once. */
  failScenarioType?: ApiError;

  /** Each scenario type fetch, as id@version. */
  scenarioTypeFetches: string[] = [];

  async scenarioType(id: string, version: string): Promise<any> {
    this.check();
    this.scenarioTypeFetches.push(`${id}@${version}`);
    const fail = this.failScenarioType;
    this.failScenarioType = undefined;
    if (fail) throw fail;
    return SMALL_KIND;
  }

  async progress(_scenarioId: number): Promise<Progress> {
    this.check();
    const open = QUESTIONS.filter(q => q.stage === this.stage && !this.answers.has(q.id));
    return {
      scenarioTypeId: "small",
      scenarioTypeVersion: "0.2.0",
      stage: this.stage,
      stageTitle: SMALL_KIND.stages[this.stage].title,
      lastStage: this.stage === 1,
      gate: {
        passes: open.length === 0,
        findings: [
          ...open.map((q): Finding => ({ severity: "stop", code: "QUESTION_OPEN", message: `'${q.id}' is not answered.`, stage: this.stage, questionId: q.id })),
          ...this.findings,
        ],
      },
      open,
      answered: [...this.answers.values()],
      draftsDue: [],
      delegated: this.delegated,
      sources: this.sources.map(s => ({ id: s.id, name: s.name, kind: "text" as const, characters: s.text.length })),
    };
  }

  /** Each decision the tools put, as they sent it. */
  readonly puts: { questionId: string; body: DecisionBody }[] = [];

  async putDecision(_scenarioId: number, questionId: string, body: DecisionBody): Promise<AnsweredView> {
    this.check();
    this.puts.push({ questionId, body });
    if (this.answers.get(questionId)?.who === "stated")
      throw new ApiError(409, "STATED", `'${questionId}' was stated by dev. Use propose_change to suggest a different value.`);
    if (body.cites?.length && body.who === "stated")
      throw new ApiError(400, "CITATION_ON_STATED", `'${questionId}' can't be recorded as stated with cites: a stated answer is the designer's own words. An answer taken from a source is proposed.`);
    // As the API does for the agent: a placeholder is no answer.
    if (!body.notApplicable && [body.value].flat().some(v => typeof v === "string" && /^(none|n\/a|tbd|not specified)$/i.test(v.trim())))
      throw new ApiError(400, "PLACEHOLDER", `That is a placeholder, not an answer to '${questionId}'. If the question doesn't apply to this scenario, call mark_not_applicable with the reason. Otherwise give the real answer.`);
    const citations = this.cited(body.cites);
    const answer: AnsweredView = {
      id: questionId, stage: 0, value: body.notApplicable ? null : body.value, who: body.who ?? "proposed", by: "dev", via: "agent", reason: body.reason,
      time: "2026-10-29T12:00:00Z", ...(body.notApplicable ? { notApplicable: true } : {}), ...(citations.length ? { citations } : {}),
    };
    this.answers.set(questionId, answer);
    return answer;
  }

  /** As the API does: a citation names a passage that is there, and a quote that is in it. Each source here is one passage. */
  private cited(cites: Cite[] = []): Citation[] {
    return cites.map(c => {
      const source = this.sources.find(s => s.id === c.source);
      if (!source || c.passage !== 1)
        throw new ApiError(400, "CITATION_UNKNOWN", `There is no passage ${c.passage} of source ${c.source} on this scenario. Cite a passage search_sources returned, by its source id and passage number.`);
      // As the API does: the quote is compared as the fence showed the passage, and kept as the passage has it.
      const quote = c.quote ? kept(source.text, c.quote) : undefined;
      if (c.quote && !quote)
        throw new ApiError(400, "CITATION_QUOTE_NOT_FOUND", `The quote “${c.quote}” isn't in passage 1 of source ${source.id} (“${source.name}”). Copy the words exactly as the passage has them, or leave the quote out.`);
      return { ...c, ...(quote ? { quote } : {}), name: source.name, of: 1, offset: 0, ...(source.page ? { page: source.page } : {}) };
    });
  }

  async propose(_scenarioId: number, body: ProposalBody): Promise<ProposalView> {
    this.check();
    const citations = this.cited(body.cites);
    const proposal: ProposalView = {
      id: this.made.length + 1, questionId: body.questionId, before: this.answers.get(body.questionId)?.value ?? null,
      after: body.notApplicable ? null : body.value, reason: body.reason, proposedBy: "dev", status: "pending", ...(citations.length ? { citations } : {}),
    };
    this.made.push(proposal);
    return proposal;
  }

  async proposals(_scenarioId: number, status?: ProposalView["status"]): Promise<ProposalView[]> {
    this.check();
    return this.made.filter(p => !status || p.status === status);
  }

  async searchSources(_scenarioId: number, query: string): Promise<PassageView[]> {
    this.check();
    const words = query.toLowerCase().split(/[^a-z0-9]+/).filter(w => w.length >= 4);
    return this.sources
      .filter(s => words.some(w => s.text.toLowerCase().includes(w)))
      .map(s => ({ source: { id: s.id, name: s.name }, passage: 1, of: 1, text: s.text, offset: 0, ...(s.page ? { page: s.page } : {}) }));
  }

  /** As the API ranks them: the id itself, ids that start with the query, then names that contain it; those still in use first. */
  async lookupTechniques(query: string): Promise<AttackTechnique[]> {
    this.check();
    this.lookups.push(query);
    const q = query.trim().toLowerCase();
    const rank = (t: AttackTechnique) => t.id.toLowerCase() === q ? 0 : t.id.toLowerCase().startsWith(q) ? 1 : t.name.toLowerCase().includes(q) ? 2 : -1;
    return TECHNIQUES.filter(t => rank(t) >= 0)
      .sort((a, b) => rank(a) - rank(b) || Number(!!(a.revoked || a.deprecated)) - Number(!!(b.revoked || b.deprecated)) || a.id.localeCompare(b.id));
  }

  async putDraft(_scenarioId: number, field: string, text: string): Promise<void> {
    this.check();
    this.drafts.set(field, text);
  }

  async executionTimeline(scenarioId: number, executionId: number): Promise<ExecutionTimeline> {
    this.check();
    this.timelineReads.push(`${scenarioId}/${executionId}`);
    return this.timeline;
  }

  async pull(_scenarioId: number): Promise<Record<string, any>> {
    this.check();
    return { schemaVersion: "0.7.0", objectives: this.objectives };
  }

  async advance(_scenarioId: number): Promise<{ stage: number }> {
    this.check();
    this.stage++;
    return { stage: this.stage };
  }
}

/** The words of <text> that <quote> names, read as the API reads a quote: escapes undone, invisible characters passed over, any whitespace one space. */
function kept(text: string, quote: string): string | undefined {
  const invisible = "[\\u200b-\\u200f\\u00ad\\u2060\\ufeff]*";
  for (const candidate of [quote.replace(/&(amp|lt|gt|quot);/g, (_, e: string) => ({ amp: "&", lt: "<", gt: ">", quot: '"' })[e]!), quote]) {
    const pattern = candidate.trim().split(/\s+/).map(w => [...w].map(c => c.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")).join(invisible)).join("\\s+");
    const found = text.match(new RegExp(pattern));
    if (found) return found[0].replace(/\s+/g, " ");
  }
  return undefined;
}
