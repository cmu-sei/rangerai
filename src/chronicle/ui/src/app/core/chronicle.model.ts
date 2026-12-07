export type EventKind = 'training' | 'exercise' | 'experiment';
export type Audience = 'participant' | 'excon' | 'designer';
export type PartKey = 'world' | 'intent' | 'asBuilt' | 'asRun' | 'lessons';
/** A scenario's record, or the record of one execution of a scenario. */
export type ChronicleRole = 'scenario' | 'execution';

/** Mission Control's scenario type an event was designed from. */
export interface ScenarioTypeRef {
  id: string;
  version?: string;
}

/** What `GET /api/chronicles` returns for each event. */
export interface ChronicleSummary {
  id: string;
  name: string;
  kind: EventKind;
  /** Absent from an older API: a scenario. */
  role?: ChronicleRole;
  /** For an execution, its scenario's id. */
  seededFrom?: string[];
  scenarioType?: ScenarioTypeRef;
  created: string;
  entries: number;
  /** Hidden from the list unless archived ones are shown; still read and published to as before. */
  archived: boolean;
  /** The reader's rung on it: the highest audience they may read. Designers archive and manage members. */
  yourRung?: Audience;
}

/** A member of an event, and the highest audience they read it as. */
export interface Member {
  username: string;
  rung: Audience;
}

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
export const ROLES = ['Administrator', 'Content Developer', 'Range Operator', 'Integration'] as const;

/** One item in a part. Each kind has its own fields; the list only needs a few common ones. */
export interface Item {
  kind: string;
  id: string;
  visibility: Audience;
  standing?: 'stated' | 'proposed';
  [field: string]: unknown;
}

export interface Entry {
  id: string;
  sequence: number;
  recordedAt: string;
  part: PartKey;
  kind: string;
  op: string;
  itemId: string;
  item?: Item;
  reason?: string;
  author: Author;
}

/** Who made an entry: the app, the person or agent behind it, and how. */
export interface Author {
  app: string;
  actor?: string;
  via: 'person' | 'agent' | 'app' | string;
}

/** What a subscription hears: it opened, it dropped (the browser retries), or an entry arrived. */
export type StreamEvent = { type: 'open' } | { type: 'error' } | { type: 'entry'; entry: Entry };

/** What `GET /api/chronicles/{id}` returns: one event, as an audience sees it. */
export interface ChronicleRecord {
  schemaVersion: string;
  id: string;
  name: string;
  kind: EventKind;
  role?: ChronicleRole;
  scenarioType?: ScenarioTypeRef;
  description?: string;
  created: string;
  seededFrom?: string[];
  world: Item[];
  intent: Item[];
  asBuilt: Item[];
  asRun: Item[];
  lessons: Item[];
  history: Entry[];
}

/** The five parts, in the order an event fills them. */
export const PARTS: { key: PartKey; label: string; stage: string }[] = [
  { key: 'world', label: 'World', stage: 'Imagine' },
  { key: 'intent', label: 'Intent', stage: 'Imagine' },
  { key: 'asBuilt', label: 'As Built', stage: 'Build' },
  { key: 'asRun', label: 'As Run', stage: 'Run' },
  { key: 'lessons', label: 'Lessons', stage: 'Remember' }
];
