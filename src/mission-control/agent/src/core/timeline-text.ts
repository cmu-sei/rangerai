// What get_timeline tells the model about an execution: its clock, its events in order with who
// carries each out and whether it happened, what isn't ready before its start, the next one, and
// the latest reports. A fixed, plain
// format, short enough for a small model's window.

import type { AssignmentView, ExecutionTimeline, FeedItem, ReadinessFinding, TimelineEventView } from "./api.ts";

/** How many reports the model is shown, newest first. */
export const FEED_SHOWN = 20;

/** Seconds as 01:12:40, for reading: a fraction of a second is not shown. */
export function clockText(seconds: number): string {
  const s = Math.max(0, Math.floor(seconds));
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${pad(Math.floor(s / 3600))}:${pad(Math.floor(s / 60) % 60)}:${pad(s % 60)}`;
}

/** Seconds as the offset an event stores: 01:12:40, and 00:05:30.5000000 when there is a fraction of a second. */
export function offsetOf(seconds: number): string {
  const ticks = Math.round((seconds - Math.floor(seconds)) * 1e7);
  return ticks > 0 && ticks < 1e7 ? `${clockText(seconds)}.${String(ticks).padStart(7, "0")}` : clockText(seconds);
}

/**
 * A time from the start in seconds, in any form the API takes: 00:40 or 1:05:30 (hours and minutes, then seconds),
 * d.hh:mm:ss, 90m, 1h30m, 45s, with or without a leading T+. A fraction of a second (00:05:30.5000000, as another app
 * may write one) is kept: 330.5. Null when it isn't one.
 */
export function offsetSeconds(offset: string | undefined | null): number | null {
  const text = (offset ?? "").trim().replace(/^T\+/i, "");
  if (!text) return null;
  const clock = /^(?:(\d+)\.)?(\d{1,3}):(\d{2})(?::(\d{2}(?:\.\d{1,7})?))?$/.exec(text);
  if (clock) {
    const [, d, h, m, s] = clock;
    if (Number(m) > 59 || Number(s ?? 0) >= 60) return null;
    return Number(d ?? 0) * 86400 + Number(h) * 3600 + Number(m) * 60 + Number(s ?? 0);
  }
  const units = /^(?:(\d+)h)?\s*(?:(\d+)m)?\s*(?:(\d+)s)?$/i.exec(text);
  if (units && (units[1] || units[2] || units[3])) return Number(units[1] ?? 0) * 3600 + Number(units[2] ?? 0) * 60 + Number(units[3] ?? 0);
  return null;
}

const CLOCK: Record<ExecutionTimeline["clock"]["state"], string> = {
  notStarted: "not started",
  running: "running",
  paused: "paused",
  ended: "ended",
};

const carrier = (by: string) => (by === "excon" ? "exercise control" : by === "ghosts" ? "GHOSTS" : by);

/**
 * Where an assignment stands, when it isn't confirmed. One that needs approval with a reference is something the app
 * drafted; with none, the app is saying it won't carry the event out as things stand, and its "how" says why.
 */
function standing(a: AssignmentView): string {
  if (a.state === "confirmed") return "";
  if (a.state === "proposed") return " (proposed, not confirmed)";
  return a.reference ? ` (drafted something a person must approve in ${carrier(a.by)})` : " (will not carry it out as things stand)";
}

function carriedBy(e: TimelineEventView): string {
  if (!e.assignments.length) return "nobody carries it out yet";
  return e.assignments.map(a => `${carrier(a.by)}${standing(a)}${a.how ? `: ${a.how}` : ""}`).join("; ");
}

/** What stands between the execution and its start, as the API found it: stops first. */
function readinessLines(findings: ReadinessFinding[]): string[] {
  if (!findings.length) return [];
  const stops = findings.filter(f => f.severity === "stop").length;
  const warnings = findings.length - stops;
  const head = stops
    ? `Not ready to start: ${stops} ${stops === 1 ? "stops" : "stop"} Start${warnings ? `, ${warnings} to know about` : ""}. A person settles each, or starts anyway with a reason; you can't.`
    : `Ready to start, with ${warnings} to know about:`;
  return [head, ...findings.map(f =>
    `- ${f.severity === "stop" ? "stops Start" : "to know about"}${f.plannedEventId ? `, ${f.plannedEventId}` : ""} (${f.code}): ${f.message}${f.hint ? ` ${f.hint}` : ""}`)];
}

function eventLine(e: TimelineEventView): string {
  const when = e.offset ? clockText(offsetSeconds(e.offset) ?? 0) : "no time";
  const state = e.happened ? "happened" : "to come";
  const how = [e.channel, e.from ? `from ${e.from}` : "", e.to.length ? `to ${e.to.join(", ")}` : ""].filter(Boolean).join(", ");
  const results = (e.results ?? []).map(r => r.text).filter(Boolean);
  return `- ${e.plannedEventId} [${when}, ${state}${e.addedDuringExecution ? ", added during the execution" : ""}] ${e.title}` +
    `${how ? ` | ${how}` : ""}` +
    `${e.objectiveIds.length ? ` | objectives ${e.objectiveIds.join(", ")}` : ""}` +
    ` | ${carriedBy(e)}` +
    `${results.length ? ` | result: ${results.join("; ")}` : ""}`;
}

function feedLine(f: FeedItem): string {
  const at = f.at ? f.at.slice(11, 19) : "--:--:--";
  const who = f.actor ?? f.app ?? "someone";
  const what = [f.eventTitle, f.text].filter(Boolean).join(": ") || f.kind;
  return `- ${at} UTC ${what} (${f.kind}, by ${who})`;
}

export function formatTimeline(t: ExecutionTimeline): string {
  if (t.unavailable) return `The execution's timeline can't be read now: ${t.unavailable}`;
  const { clock, counts } = t;
  const lines = [
    `Clock: ${CLOCK[clock.state]}, ${clockText(clock.elapsedSeconds)} on the clock${clock.pauses ? `, paused ${clock.pauses} time${clock.pauses === 1 ? "" : "s"}` : ""}.`,
    `Events: ${counts.events}, ${counts.happened ?? 0} happened, ${counts.remaining ?? counts.events - (counts.happened ?? 0)} to come, ${counts.unassigned} with nobody to carry them out.`,
  ];
  lines.push(...readinessLines(t.readiness ?? []));
  if (t.next) lines.push(`Next: ${t.next.plannedEventId} at ${t.next.offset ? clockText(offsetSeconds(t.next.offset) ?? 0) : "no time"}, ${t.next.title}.`);
  const phases = t.phases.filter(p => p.events.length);
  if (!phases.length) lines.push("The timeline has no events.");
  for (const phase of phases) {
    lines.push(phase.name ? `Phase ${phase.name}:` : phases.length > 1 ? "No phase:" : "Events:");
    lines.push(...phase.events.map(eventLine));
  }
  const feed = t.feed.slice(0, FEED_SHOWN);
  lines.push(feed.length ? `Latest reports, newest first${t.feed.length > feed.length ? ` (${feed.length} of ${t.feed.length})` : ""}:` : "Reports: none yet.");
  lines.push(...feed.map(feedLine));
  return lines.join("\n");
}
