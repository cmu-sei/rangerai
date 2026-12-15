// Mission Control's executions and timelines, as the API serializes them. Null fields are left out of its JSON.
import { ChronicleStatus } from './builder.model';
import { RunState } from './grayspace.model';

/** Where an execution's clock is. Paused time doesn't count. */
export type ClockState = 'notStarted' | 'running' | 'paused' | 'ended';

export interface ClockView {
  state: ClockState;
  startedAt?: string;
  endedAt?: string;
  /** The time on the clock when the API answered, pauses excluded. */
  elapsedSeconds: number;
  /** When it last started or resumed, while it runs, so a page can keep counting. */
  runningSince?: string;
  pauses: number;
}

/** An execution's own GraySpace deployment. */
export interface NetworkView {
  deployment: string;
  url?: string;
  enclave: string;
  enclaveVersion?: string;
  prefix: string;
  coreVersion: string;
  coreScope: string;
  state: RunState;
  jobId?: string;
  problem?: string;
  halted: boolean;
  teardownBy?: string;
  teardownRequested?: string;
  removed?: string;
}

/**
 * deploying (its network is being built), failed (the network halted before it was live), ready (to start), running,
 * paused, ended, or removed (torn down before it ended).
 */
export type ExecutionStatus = 'deploying' | 'failed' | 'ready' | 'running' | 'paused' | 'ended' | 'removed';

export interface ExecutionProgress {
  events: number;
  happened: number;
  next?: { plannedEventId: string; title: string; offset?: string; dueAt?: string };
  /** Who carries out the execution's events: ghosts, excon… */
  carriedOutBy: string[];
}

/** One execution of a scenario: its own Chronicle record, the scenario's version it was made from, its clock and its network. */
export interface ExecutionView {
  id: number;
  scenarioId: number;
  scenarioSlug: string;
  scenarioName: string;
  name: string;
  /** Absent for runs made before executions had their own record. */
  chronicleId?: string;
  chronicleUrl?: string;
  scenarioVersion?: number;
  status: ExecutionStatus;
  clock: ClockView;
  /** Null for a scenario type with no network. */
  network?: NetworkView | null;
  createdBy: string;
  created: string;
  updated: string;
  /** GET /api/executions only, for those whose clock has started. */
  progress?: ExecutionProgress;
}

export type AssignmentState = 'proposed' | 'confirmed' | 'needsApproval';

/** An app's or a role's statement in the record that it will carry out an event. */
export interface AssignmentView {
  id: string;
  /** ghosts, excon, or another app. */
  by: string;
  how?: string;
  /** The app's own handle for what it will use. With needsApproval: what it drafted; none means it won't carry the event out as things stand. */
  reference?: string;
  state: AssignmentState;
  standing: string;
}

export interface ResultView {
  id: string;
  kind: string;
  at?: string;
  text?: string;
  by?: string;
}

/** One event of a timeline with who carries it out. A scenario's say whether the record has it yet; an execution's whether it happened. */
export interface TimelineEventView {
  /** Runs across every phase, from 1. */
  number: number;
  /** The answer's id (E1) on a scenario's timeline; the planned event's on an execution's. */
  id: string;
  plannedEventId: string;
  title: string;
  phase?: string;
  /** hh:mm:ss from the start of an execution. */
  offset?: string;
  channel?: string;
  from?: string;
  to: string[];
  content?: string;
  expectedResponse?: string;
  objectiveIds: string[];
  visibility: string;
  assignments: AssignmentView[];
  /** Scenario only: the scenario's record has the event, so apps can take it. */
  inRecord?: boolean;
  addedDuringExecution?: boolean;
  happened?: boolean;
  happenedAt?: string;
  results?: ResultView[];
  dueAt?: string;
}

/** A phase and its events. The events with no phase are one group, with no name. */
export interface PhaseView {
  name?: string | null;
  events: TimelineEventView[];
}

export interface TimelineCounts {
  events: number;
  assigned: number;
  unassigned: number;
  proposed: number;
  needsApproval: number;
  happened?: number;
  remaining?: number;
}

/** GET /api/scenarios/{id}/timeline */
export interface ScenarioTimeline {
  scenarioId: number;
  chronicleId: string;
  /** The scenario has a record in Chronicle. */
  published: boolean;
  /** Why the assignments are missing, when Chronicle didn't answer. */
  unavailable?: string;
  phases: PhaseView[];
  counts: TimelineCounts;
}

/** Something a check found. A stop refuses an execution, unless it is an open question or a missing draft. */
export interface ExecutionFinding {
  severity: string;
  code: string;
  message: string;
  stage: number;
}

/**
 * Something between an execution and its start: an event that won't happen as its timeline says. A stop holds Start
 * until it is settled or the person gives a reason to start anyway; a warning holds nothing.
 */
export interface ReadinessFinding extends ExecutionFinding {
  /** The event it is about; none when it counts events the reader can't see. */
  plannedEventId?: string;
  eventTitle?: string;
  /** What a person can do about it. */
  hint?: string;
}

/** One answer or draft that changed since the previous execution was made. */
export interface ExecutionChange {
  target: string;
  label: string;
  type: 'answer' | 'draft' | 'update';
  before?: unknown;
  after?: unknown;
  by: string;
  via: string;
  time: string;
}

/** GET /api/scenarios/{id}/executions/preview: what an execution made now would be made from. */
export interface ExecutionPreview {
  /**
   * Which scenario this describes. It is sent back with the execution as it came, and means nothing here: the API
   * refuses the execution if anything it is made from changed after it.
   */
  basedOn: string;
  status: 'building' | 'ready';
  /** The version the execution would carry. */
  version: number;
  canExecute: boolean;
  /** Checks that refuse the execution. */
  stops: ExecutionFinding[];
  /** What the scenario still lacks in every stage, the ones not open yet too: open questions and missing drafts. They don't refuse it. */
  lacks: ExecutionFinding[];
  /** The same, counted by stage: only the stages that lack something. */
  lacksByStage?: { stage: number; title: string; questions: number; drafts: number }[];
  warnings: ExecutionFinding[];
  previous?: { id: number; name: string; scenarioVersion?: number; created: string } | null;
  changes: ExecutionChange[];
  networkChanged: boolean;
  chronicle: ChronicleStatus;
}

/** What Chronicle holds as an assignment, as giving an event to exercise control or confirming one answers. */
export interface AssignmentItem {
  kind: 'assignment';
  id: string;
  of: string;
  by: string;
  how?: string;
  state: AssignmentState;
  visibility?: string;
}

/** One thing reported in an execution's record: a milestone, a result, an observation. */
export interface FeedItem {
  sequence: number;
  at?: string;
  /** The As Run kind: milestone, injectDelivery, influenceActivity, cyberActivity, observation… */
  kind: string;
  op: string;
  itemId: string;
  plannedEventId?: string;
  eventTitle?: string;
  text?: string;
  /** The app that wrote it: mission-control (Mission Control), ghosts, grayspace… */
  app?: string;
  /** The person, when a person did it. */
  actor?: string;
  via?: string;
  visibility: string;
  /** The time on the execution's clock when it happened, in seconds, pauses left out; none before the start. */
  clockSeconds?: number;
}

/** GET /api/scenarios/{id}/executions/{executionId}/timeline */
export interface ExecutionTimeline {
  executionId: number;
  chronicleId?: string;
  clock: ClockView;
  /** Why the record couldn't be read: Chronicle didn't answer, or the execution is from before records. */
  unavailable?: string;
  phases: PhaseView[];
  next?: TimelineEventView;
  counts: TimelineCounts;
  /** The record's As Run, newest first, at most 200. */
  feed: FeedItem[];
  /** What stands between the execution and its start, stops first. Empty once the clock has started. */
  readiness?: ReadinessFinding[];
}

/** POST .../executions/{executionId}/events: an event added during the execution, and who may see it. */
export interface AddedEvent {
  title: string;
  phase?: string;
  offset?: string;
  channel?: string;
  from?: string;
  to?: string[];
  content?: string;
  expectedResponse?: string;
  objectiveIds?: string[];
  visibility?: 'participant' | 'excon' | 'designer';
}

/** POST .../events/{plannedEventId}/carried-out: what Chronicle now holds of an event a person carried out by hand. */
export interface DeliveryItem {
  kind: 'injectDelivery';
  id: string;
  at: string;
  plannedEventId: string;
  to?: string[];
  note?: string;
  visibility: string;
}
