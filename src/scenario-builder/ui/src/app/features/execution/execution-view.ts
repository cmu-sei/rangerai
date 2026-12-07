// What the execution page works out from the execution's timeline: each event's result as the table shows it, where
// the "now" line goes, and the feed's times on the execution's clock. Pure, so the specs check them directly.
import { ClockView, FeedItem, TimelineEventView } from '../../core/models/execution.model';
import { carrierName, clockText, offsetSeconds } from '../../shared/execution/execution-labels';

export type Tone = '' | 'ok' | 'info' | 'warn' | 'bad' | 'agent';

/** The table's Result cell: a status and a line under it. */
export interface EventResult {
  label: string;
  tone: Tone;
  detail: string;
}

/** The objective as the scenario names it: the record's obj-o1 is the scenario's O1. */
export function objectiveLabel(id: string): string {
  return /^obj-/i.test(id) ? id.slice(4).toUpperCase() : id;
}

/** How the event is carried out, in a few words: the confirmed assignment's how, or who. */
export function howText(event: TimelineEventView): string {
  const a = event.assignments.find(x => x.state === 'confirmed') ?? event.assignments[0];
  if (!a) {
    return 'Nobody has taken this event';
  }
  return a.how ?? (a.by === 'excon' ? 'Delivered by a person' : carrierName(a.by));
}

/**
 * What the Result column says of an event: done (with what was reported), up next, due now, needs someone, or waiting.
 * <paramref name="elapsed"/> is the time on the clock; null before it starts.
 */
export function resultOf(event: TimelineEventView, nextId: string | null, elapsed: number | null): EventResult {
  if (event.happened) {
    const said = (event.results ?? []).map(r => r.text).filter((t): t is string => !!t);
    return { label: 'Done', tone: 'ok', detail: said.length ? said.join('; ') : 'Reported in the record' };
  }
  const at = offsetSeconds(event.offset);
  const due = elapsed !== null && at !== null && at <= elapsed;
  if (!event.assignments.length) {
    return { label: due ? 'Due, needs someone' : 'Needs someone', tone: 'warn', detail: 'Nobody carries it out; do it by hand' };
  }
  if (event.assignments.every(a => a.state !== 'confirmed')) {
    return { label: 'Not confirmed', tone: 'agent', detail: howText(event) };
  }
  if (due) {
    return { label: 'Due now', tone: 'warn', detail: howText(event) };
  }
  if (event.id === nextId) {
    return { label: 'Up next', tone: 'info', detail: howText(event) };
  }
  return { label: 'Waiting', tone: '', detail: howText(event) };
}

/**
 * Where the "now" line goes among the events in the order shown: before the first event due after the time on the
 * clock (events with no time come last). -1 when the clock hasn't started or has ended; the length when every event is
 * due already.
 */
export function nowIndex(events: TimelineEventView[], clock: ClockView, elapsed: number): number {
  if (clock.state === 'notStarted' || clock.state === 'ended') {
    return -1;
  }
  const at = events.findIndex(e => {
    const s = offsetSeconds(e.offset);
    return s === null || s > elapsed;
  });
  return at < 0 ? events.length : at;
}

const MILESTONE = /^ms-(start|pause|resume|end)\b/;

/**
 * The time on the execution's clock at <paramref name="at"/>, from the milestones in its feed: what ran from the start,
 * pauses excluded. Null before the start, or when the feed has no start.
 */
export function clockAt(at: string | undefined, feed: FeedItem[]): number | null {
  if (!at) {
    return null;
  }
  const t = Date.parse(at);
  const moves = feed
    .filter(f => f.kind === 'milestone' && f.at && MILESTONE.test(f.itemId))
    .map(f => ({ type: MILESTONE.exec(f.itemId)![1], at: Date.parse(f.at!) }))
    .sort((a, b) => a.at - b.at);
  const start = moves.find(m => m.type === 'start');
  if (!start || t < start.at) {
    return null;
  }
  let total = 0;
  let since: number | null = null;
  for (const m of moves) {
    if (m.at > t) {
      break;
    }
    if (m.type === 'start' || m.type === 'resume') {
      since ??= m.at;
    } else if (since !== null) {
      total += m.at - since;
      since = null;
    }
  }
  if (since !== null) {
    total += t - since;
  }
  return total / 1000;
}

/**
 * A feed entry's time: on the clock when it can say, otherwise the time of day. The API says it from every clock move
 * in the record; the feed's own milestones are the fallback, and can't say once a long feed no longer holds the start.
 */
export function feedTime(item: FeedItem, feed: FeedItem[]): string {
  const on = item.clockSeconds ?? clockAt(item.at, feed);
  if (on !== null) {
    return clockText(on);
  }
  return item.at ? new Date(item.at).toTimeString().slice(0, 8) : '';
}

const MILESTONE_TITLE: Record<string, string> = {
  start: 'Execution started',
  pause: 'Execution paused',
  resume: 'Execution resumed',
  end: 'Execution ended'
};

/** What the entry is about, in bold: the event's title, or the clock's move. */
export function feedTitle(item: FeedItem): string {
  const m = MILESTONE.exec(item.itemId);
  if (item.kind === 'milestone' && m) {
    return MILESTONE_TITLE[m[1]];
  }
  return item.eventTitle ?? KIND[item.kind] ?? item.kind;
}

/** What it says, after the title. A milestone's own words are its title; only a note follows. */
export function feedText(item: FeedItem): string {
  if (item.kind === 'milestone') {
    const note = /^[A-Z][a-z]+: (.+)$/.exec(item.text ?? '');
    return [item.actor ? `by ${item.actor}` : '', note ? note[1] : ''].filter(Boolean).join(': ');
  }
  return item.text ?? '';
}

const KIND: Record<string, string> = {
  injectDelivery: 'Delivered',
  influenceActivity: 'Activity',
  cyberActivity: 'Cyber activity',
  observation: 'Observed',
  deployment: 'Network'
};

/** Who reported it: a person in Mission Control, Mission Control itself, or the app, with the event it is about. */
export function feedSource(item: FeedItem): string {
  const who = item.app === 'scenario-builder' || !item.app
    ? (item.actor && item.via === 'person' && item.kind !== 'milestone' ? `Recorded by ${item.actor}` : 'Mission Control')
    : carrierName(item.app);
  return item.plannedEventId ? `${who} · event ${item.plannedEventId}` : who;
}
