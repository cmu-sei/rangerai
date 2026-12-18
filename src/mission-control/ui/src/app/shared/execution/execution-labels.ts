import { AnswerValue, EventKind, ScenarioType, ScenarioTypeQuestion, TimelineEvent } from '../../core/models/builder.model';
import { AssignmentView, ExecutionStatus, ExecutionView, PhaseView, TimelineEventView } from '../../core/models/execution.model';

/** Who carries out an event, as people read it: GHOSTS, Exercise control, or the app's own name. */
export function carrierName(by: string, long = false): string {
  switch (by) {
    case 'ghosts': return long ? 'GHOSTS simulated users' : 'GHOSTS';
    case 'excon': return 'Exercise control';
    case '': return 'Nobody yet';
    default: return by.charAt(0).toUpperCase() + by.slice(1);
  }
}

/**
 * The app says it will not carry the event out as things stand: an assignment that needs approval with nothing drafted
 * to approve (no reference). Its "how" is the app's own sentence saying why. With a reference, the app drafted something
 * a person approves in that app.
 */
export function wontCarryOut(a: Pick<AssignmentView, 'state' | 'reference'>): boolean {
  return a.state === 'needsApproval' && !a.reference;
}

/** An execution's status in a word or two. */
export const EXECUTION_STATUS: Record<ExecutionStatus, { label: string; tone: '' | 'ok' | 'info' | 'warn' | 'bad' }> = {
  deploying: { label: 'Building its network', tone: 'info' },
  failed: { label: 'Network failed', tone: 'bad' },
  ready: { label: 'Ready to start', tone: 'info' },
  running: { label: 'Running', tone: 'ok' },
  paused: { label: 'Paused', tone: 'warn' },
  ended: { label: 'Finished', tone: '' },
  removed: { label: 'Removed', tone: '' }
};

/** Running or paused: the clock has started and not ended. */
export function isUnderway(e: ExecutionView): boolean {
  return e.status === 'running' || e.status === 'paused';
}

/** Ended, or torn down before it ended. */
export function isFinished(e: ExecutionView): boolean {
  return e.status === 'ended' || e.status === 'removed';
}

/** Seconds on a clock, as 01:12:40. */
export function clockText(seconds: number): string {
  const s = Math.max(0, Math.floor(seconds));
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${pad(Math.floor(s / 3600))}:${pad(Math.floor(s / 60) % 60)}:${pad(s % 60)}`;
}

/**
 * The time on an execution's clock at <paramref name="now"/>: what the API said when it was read at <paramref name="readAt"/>,
 * plus what has run since, while the clock runs.
 */
export function elapsedAt(e: ExecutionView, readAt: number, now: number): number {
  const { clock } = e;
  return clock.state === 'running' ? clock.elapsedSeconds + Math.max(0, (now - readAt) / 1000) : clock.elapsedSeconds;
}

/**
 * An offset as the timeline shows it: 00:05 for five minutes, 01:05:30 with seconds, 1d 02:00 past a day. A fraction of
 * a second, which another app may write (00:05:30.5000000), is read and not shown: this is for showing, and what is
 * stored keeps it.
 */
export function offsetText(offset: string | undefined | null): string {
  if (!offset) {
    return '';
  }
  const m = /^(?:(\d+)\.)?(\d{1,2}):(\d{2})(?::(\d{2})(?:\.\d{1,7})?)?$/.exec(offset.trim());
  if (!m) {
    return offset;
  }
  const [, days, h, min, sec] = m;
  const time = `${h.padStart(2, '0')}:${min}${sec && sec !== '00' ? ':' + sec : ''}`;
  return days && days !== '0' ? `${days}d ${time}` : time;
}

/**
 * An offset in seconds, in any form the API takes it: 00:40 or 1:05:30 (hours and minutes, and seconds), d.hh:mm:ss or
 * 1d 02:00 (as offsetText shows days), 90m, 1h30m, 45s, with or without a leading T+. A fraction of a second is kept
 * (00:05:30.5000000 is 330.5). Null when it isn't one.
 */
export function offsetSeconds(offset: string | undefined | null): number | null {
  const text = (offset ?? '').trim().replace(/^T\+/i, '');
  if (!text) {
    return null;
  }
  const clock = /^(?:(\d+)(?:\.|\s*d\s+))?(\d{1,3}):(\d{2})(?::(\d{2}(?:\.\d{1,7})?))?$/i.exec(text);
  if (clock) {
    const [, d, h, m, s] = clock;
    return Number(d ?? 0) * 86400 + Number(h) * 3600 + Number(m) * 60 + Number(s ?? 0);
  }
  const units = /^(?:(\d+)h)?\s*(?:(\d+)m)?\s*(?:(\d+)s)?$/i.exec(text);
  if (units && (units[1] || units[2] || units[3])) {
    return Number(units[1] ?? 0) * 3600 + Number(units[2] ?? 0) * 60 + Number(units[3] ?? 0);
  }
  return null;
}

/** The scenario type's kind of event, as the scenario's head names it. */
export function kindLabel(kind: EventKind | undefined): string {
  switch (kind ?? 'exercise') {
    case 'training': return 'Training';
    case 'experiment': return 'Experiment';
    default: return 'Exercise';
  }
}

/** The question whose answer is the timeline: the events question, or keyEvents on a scenario type from before events. */
export function eventsQuestion(scenarioType: ScenarioType | null): { question: ScenarioTypeQuestion; stage: number } | null {
  if (!scenarioType) {
    return null;
  }
  for (const stage of scenarioType.stages) {
    const question = stage.questions.find(q => q.answer === 'events');
    if (question) {
      return { question, stage: stage.number };
    }
  }
  for (const stage of scenarioType.stages) {
    const question = stage.questions.find(q => q.id === 'keyEvents');
    if (question) {
      return { question, stage: stage.number };
    }
  }
  return null;
}

/** An answer as one line of text: a list joined, an event by its title. */
export function answerText(value: unknown): string {
  if (value === null || value === undefined) {
    return '—';
  }
  if (Array.isArray(value)) {
    return value.map(itemText).join('; ');
  }
  const people = peopleRows(value);
  if (people) {
    return people.join('; ') || '—';
  }
  return itemText(value);
}

/** A people answer as a line for each group, with how many, then each named person; null when the answer isn't one. */
function peopleRows(value: unknown): string[] | null {
  const people = value as { groups?: { name: string; count: number }[]; named?: { name: string }[] };
  return value !== null && typeof value === 'object' && (Array.isArray(people.groups) || Array.isArray(people.named))
    ? [...(people.groups ?? []).map(g => `${g.count} × ${g.name}`), ...(people.named ?? []).map(n => n.name)]
    : null;
}

/** An answer as the pages that list answers show it: a people answer as a line for each group and person, any other as it is. */
export function peopleLines(value: AnswerValue | undefined): AnswerValue | undefined {
  return (value !== undefined && peopleRows(value)) || value;
}

/** One item of an answer: a string, or an event's title. */
export function itemText(item: unknown): string {
  if (typeof item === 'string') {
    return item;
  }
  if (item && typeof item === 'object') {
    const o = item as { title?: unknown; text?: unknown };
    if (typeof o.title === 'string') return o.title;
    if (typeof o.text === 'string') return o.text;
    return JSON.stringify(item);
  }
  return String(item);
}

/** A stored events answer as events, whatever its form: a plain string is an event with only a title. */
export function eventsOf(value: AnswerValue | undefined): TimelineEvent[] {
  const list = Array.isArray(value) ? value : value ? [value] : [];
  return list
    .map(item => typeof item === 'string' ? { title: item } : { ...(item as TimelineEvent), title: itemText(item) })
    .filter(e => e.title.trim().length > 0);
}

/** "10 events in 3 phases", or "No events yet". */
export function timelineSummary(phases: PhaseView[]): string {
  const events = phases.reduce((n, p) => n + p.events.length, 0);
  if (!events) {
    return 'No events yet';
  }
  const named = phases.filter(p => p.name).length;
  const what = `${events} event${events === 1 ? '' : 's'}`;
  return named ? `${what} in ${named} phase${named === 1 ? '' : 's'}` : what;
}

/** Who carries out the timeline's events: each app or role, how many events it has, and how many nobody has. */
export function carriers(events: TimelineEventView[]): { by: string; count: number }[] {
  const counts = new Map<string, number>();
  let nobody = 0;
  for (const e of events) {
    if (!e.assignments.length) {
      nobody++;
    }
    for (const by of new Set(e.assignments.map(a => a.by))) {
      counts.set(by, (counts.get(by) ?? 0) + 1);
    }
  }
  const list = [...counts].map(([by, count]) => ({ by, count })).sort((a, b) => b.count - a.count || a.by.localeCompare(b.by));
  return nobody ? [...list, { by: '', count: nobody }] : list;
}
