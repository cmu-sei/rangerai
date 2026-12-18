// Mission Control's API shapes (the mission-control API), as it serializes them (camelCase, enums as strings).
// agent/src/core/api.ts mirrors the same ones for the agent.

/** events: a timeline, a list of TimelineEvent (a plain string still means an event with only a title). */
export type AnswerType = 'text' | 'choice' | 'list' | 'events' | 'people';
export type Who = 'stated' | 'proposed';
export type Via = 'person' | 'agent';
export type AnswerValue = string | string[] | (string | TimelineEvent)[] | PeopleAnswer;

/** Many simulated users described once, with how many. Whatever plays them makes up its members for each execution. */
export interface PersonGroup {
  id?: string;
  name: string;
  count: number;
  role?: string;
  organization?: string;
  description?: string;
}

/** A simulated user the story needs by name. group is the id (or, before it is stored, the name) of the group they are one of. */
export interface NamedPerson {
  id?: string;
  name: string;
  role?: string;
  organization?: string;
  description?: string;
  group?: string;
}

/**
 * The people answer: a scenario's simulated users. unstructured is what an older scenario said of its groups in a
 * sentence, kept until someone makes groups of it.
 */
export interface PeopleAnswer {
  groups: PersonGroup[];
  named: NamedPerson[];
  unstructured?: string;
}

/**
 * One event of a scenario's timeline, as the events answer stores it. Only the title is required. The id is stable: an
 * event sent without one keeps the id of the earlier event with the same title, or gets the next number. The offset is
 * from the start of an execution, stored as hh:mm:ss (the API also takes 00:40, 90m, 1h30m, T+00:10).
 */
export interface TimelineEvent {
  id?: string;
  title: string;
  phase?: string;
  offset?: string;
  channel?: string;
  from?: string;
  to?: string[];
  content?: string;
  expectedResponse?: string;
  /** The scenario's objective ids, such as O1. */
  objectiveIds?: string[];
}

export interface ScenarioTypeSummary {
  id: string;
  version: string;
  name: string;
  /** The kind of event its scenarios are, as Chronicle records it; none means exercise. */
  kind?: EventKind;
}

export interface ScenarioTypeQuestion {
  id: string;
  /** A short name for lists, such as "Time slot". */
  label?: string;
  text: string;
  why: string;
  recommended?: string;
  answer: AnswerType;
  options?: string[];
  path: string;
  idPrefix?: string;
  visibility?: string;
  default?: string;
}

export interface ScenarioTypeStage {
  number: number;
  title: string;
  questions: ScenarioTypeQuestion[];
  /** What the stage settles; the model drafts its questions from it. */
  purpose?: string;
}

export interface ScenarioType extends ScenarioTypeSummary {
  stages: ScenarioTypeStage[];
  drafts: { field: string; dueAfterStage: number; path: string; visibility?: string }[];
  /** Its scenarios have a Topology page, where the range is built and deployed. */
  topology?: boolean;
  /** What kind of exercise it is. */
  description?: string;
  /** How this scenario type takes the scenario checks, by a check's code: a check it doesn't name keeps its own severity. */
  checks?: Record<string, 'stop' | 'warning' | 'off'>;
}

/** Chronicle's kinds of event. An experiment is one where every participant is a machine. */
export type EventKind = 'training' | 'exercise' | 'experiment';

/**
 * What updating a scenario to the latest version of its scenario type would do. From and to are the same when it's
 * already on the latest. Only the owner can apply it.
 */
export interface ScenarioTypeUpdatePlan {
  from: string;
  to: string;
  carried: { id: string; label: string; fromStage: number; toStage: number }[];
  dropped: { id: string; label: string; why: string }[];
  added: { id: string; label: string; stage: number }[];
  draftsDropped: string[];
  stageFrom: number;
  stageTo: number;
  owner: string;
}

/** A scenario type in Admin: its latest published version, if any, and how many scenarios are on it. */
export interface ScenarioTypeAdminSummary {
  id: string;
  name: string;
  latestVersion?: string;
  draftChanged: boolean;
  scenarios: number;
  retired: boolean;
}

export interface ScenarioTypeVersionView {
  version: string;
  publishedBy: string;
  published: string;
  scenarios: number;
}

/** A scenario type's draft, which admins edit, and what's published of it. */
export interface ScenarioTypeDetail {
  id: string;
  scenarioType: ScenarioType;
  basedOn?: string;
  retired: boolean;
  latestVersion?: string;
  draftChanged: boolean;
  scenarios: number;
  versions: ScenarioTypeVersionView[];
}

export interface ScenarioSummary {
  id: number;
  slug: string;
  name: string;
  scenarioTypeId: string;
  scenarioTypeVersion: string;
  owner: string;
  stage: number;
  created: string;
  updated: string;
  /** Hidden from the list unless Show archived is on. */
  archived: boolean;
  /** The caller's membership of the scenario; absent when they have none (an Administrator or Range Operator sees it anyway). */
  yourRole?: MembershipRole | null;
  /** building while it has open questions, drafts or stops; ready (to execute) once its last gate passes. An older API leaves it out, which means building. */
  status?: ScenarioStatus;
  /** The version its last execution was made from; absent before the first. */
  version?: number;
  /** Where its Chronicle record stands. */
  chronicle?: ChronicleStatus;
  /** How many executions it has had. */
  executions?: number;
}

export type ScenarioStatus = 'building' | 'ready';

/**
 * Where a scenario's Chronicle record stands. Mission Control writes the record by itself: synced when it holds the
 * scenario as it is, waiting while a change is on its way or Chronicle couldn't be reached (error says why), refused
 * when Chronicle answered and would not take the record (error is its reason; waiting won't mend it), off when this
 * Mission Control only writes it as an execution is made. note is what a write that succeeded could not do (the
 * record's name couldn't be updated because Chronicle is older, say).
 */
export interface ChronicleStatus {
  state: 'synced' | 'waiting' | 'refused' | 'off';
  chronicleId: string;
  url: string;
  synced?: string;
  error?: string;
  note?: string;
}

/** A person's role on one scenario. */
export type MembershipRole = 'Owner' | 'Editor' | 'Deployer' | 'Participant';

export const MEMBERSHIP_ROLES: MembershipRole[] = ['Owner', 'Editor', 'Deployer', 'Participant'];

/** One member of a scenario. */
export interface Member {
  username: string;
  role: MembershipRole;
}

/** What /api/me's permissions name: what the person may do across the app. */
export type Permission = 'Administer' | 'CreateScenarios' | 'SeeAllScenarios' | 'DeployAny' | 'ManageUsers';

/** A Local mode user, as the users page shows them. */
export interface LocalUser {
  username: string;
  displayName?: string | null;
  roles: string[];
  disabled: boolean;
  lockedOut: boolean;
  createdAt: string;
  lastSignInAt?: string | null;
}

/** Crucible's app-wide roles. */
export const APP_ROLES = ['Administrator', 'Content Developer', 'Range Operator', 'Integration'];

export type SourceKind = 'text' | 'url' | 'file';

/** Context the person gave for a scenario: pasted text, a fetched page, or a document's text. */
export interface SourceView {
  id: number;
  kind: SourceKind;
  name: string;
  /** The URL or the file's name; none for pasted text. */
  origin?: string;
  characters: number;
  addedBy: string;
  added: string;
  /** How many pages a PDF source has; none for a source without pages. */
  pages?: number;
}

/**
 * A passage an answer or a proposal cites: the source's id and name, the passage's number among the source's passages,
 * where it starts in the source's text, the PDF page or DOCX heading the quoted words are on, and the quote. The API
 * gives citations to the scenario's owners and editors only.
 */
export interface Citation {
  source: number;
  name: string;
  passage: number;
  of: number;
  offset?: number;
  page?: number;
  heading?: string;
  quote?: string;
  /** The source has been removed since: the passage can't be opened. */
  removed?: boolean;
}

/** One passage of a source, as opening a citation reads it. */
export interface PassageView {
  source: { id: number; name: string };
  passage: number;
  of: number;
  text: string;
  offset: number;
  page?: number;
  heading?: string;
}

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
  value: AnswerValue;
  who: Who;
  by: string;
  via: Via;
  reason?: string;
  time: string;
  /** Someone recorded that the question doesn't apply to this scenario: there is no value, and the reason says why. */
  notApplicable?: boolean;
  /** The passages of the scenario's sources the answer came from; absent when it cites none. */
  citations?: Citation[];
}

export interface Finding {
  severity: 'stop' | 'warning';
  code: string;
  message: string;
  /** The stage it is about. */
  stage: number;
  /** The answer it is about. */
  questionId?: string | null;
  /** The place of the list item or event in that answer, from 0. */
  item?: number | null;
  /** What to do about it. */
  hint?: string | null;
}

/** An open question or a missing draft, which keeps its stage from closing. Every other finding comes from a scenario check. */
export const holdsStage = (f: Finding) => f.code === 'QUESTION_OPEN' || f.code === 'DRAFT_MISSING';

/** What the scenario checks found: a stop keeps the scenario from being executed, a warning stops nothing. Neither holds a stage. */
export const checkFindings = (gate: Gate | undefined | null) => (gate?.findings ?? []).filter(f => !holdsStage(f));

/** `passes` says whether the open stage can close; the findings also hold what the checks found in every answer so far. */
export interface Gate {
  passes: boolean;
  findings: Finding[];
}

export interface Progress {
  scenarioTypeId: string;
  /** The caller's membership of the scenario, if any. */
  yourRole?: MembershipRole | null;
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
  delegated: boolean;
}

export interface ProposalView {
  id: number;
  questionId: string;
  before: unknown;
  after: unknown;
  reason: string;
  proposedBy: string;
  status: 'pending' | 'applied' | 'discarded';
  /** The passages the proposed value came from. */
  citations?: Citation[];
}

export interface LogEntry {
  time: string;
  type: 'answer' | 'draft' | 'proposal' | 'delegation' | 'update';
  target: string;
  before?: unknown;
  after?: unknown;
  by: string;
  via: Via;
  reason?: string;
}

/** One model's calls and the tokens its provider counted. `input` is everything the model read; the cache counts are parts of it. */
export interface ModelUseByModel {
  model: string;
  calls: number;
  input: number;
  output: number;
  cacheRead: number;
  cacheWrite: number;
  /** Calls the provider sent no counts for, so the totals are short by those. */
  missing: number;
}

/** What the model was used for, added up: for one scenario, or (in Admin) for all of them. */
export interface ModelUse {
  calls: number;
  /** Times a call was made again because the model was busy or unreachable. */
  retries: number;
  byModel: ModelUseByModel[];
  /** How calls ended: the model's finish_reason, or error, timeout, cancelled or none. */
  stopReasons: { reason: string; calls: number }[];
}

export interface ApiError {
  code: string;
  message: string;
}

export type Audience = 'participants' | 'facilitators' | 'designers';
export type TemplateFormat = 'html' | 'markdown';

/** A document a scenario can be made into: one template of a published library version. */
export interface DocumentView {
  library: string;
  libraryName: string;
  version: number;
  template: string;
  name: string;
  audience: Audience;
  format: TemplateFormat;
}

/** How people sign in, as the API's Authorization:Mode says. */
export type AuthMode = 'None' | 'Local' | 'Keycloak';

export interface Me {
  user: string;
  admin: boolean;
  /** Signed in (with Keycloak or a Local user), so there's a session to sign out of. */
  signedIn?: boolean;
  /** None, Local or Keycloak. An older API leaves it out. */
  mode?: AuthMode;
  /** The person's Crucible roles: Administrator, Content Developer, Range Operator, Integration. */
  roles?: string[];
  /** What they may do. Empty for now. */
  permissions?: string[];
}

export interface ApiVersion {
  version: string;
  /** The commit the API's image was built from; absent on a development build. */
  commit?: string | null;
}

/** One document's Liquid source in a library. */
export interface TemplateSpec {
  id: string;
  name: string;
  audience: Audience;
  format: TemplateFormat;
  body: string;
}

export interface LibrarySummary {
  id: number;
  slug: string;
  name: string;
  scenarioTypes: string[];
  latestVersion?: number;
  draftChanged: boolean;
}

export interface VersionView {
  number: number;
  publishedBy: string;
  published: string;
}

export interface LibraryDetail extends LibrarySummary {
  description?: string;
  templates: TemplateSpec[];
  versions: VersionView[];
}

/** What the library page saves: the whole draft. */
export interface LibraryDraft {
  name: string;
  description?: string;
  scenarioTypes: string[];
  templates: TemplateSpec[];
}

export interface PreviewRequest {
  scenarioId: number;
  libraryId: number;
  name: string;
  audience: Audience;
  format: TemplateFormat;
  body: string;
}

/** An app a scenario can be sent to. Send waits until an admin connects it by its API's address. */
export interface PluginView {
  id: string;
  name: string;
  description: string;
  connected: boolean;
  url?: string;
  connectedBy?: string;
  since?: string;
}
