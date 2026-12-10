// What get_progress tells the model, in a fixed format: the fake model in evals/fake-model.ts
// reads its `- id [` lines, `Drafts due:` and `Gate: passes. Call`.

import type { Progress } from "./api.ts";

export function formatProgress(p: Progress): string {
  const lines = [`Stage ${p.stage}: ${p.stageTitle}`];
  if (p.delegated)
    lines.push("Delegation: on. The designer handed you every decision: don't ask. Fill all open questions with record_answers " +
      "(each proposed, with a one-sentence reason) and add_event for the events of an events question, write any draft that's due, then advance_stage. Keep going to the end.");

  if (p.sources?.length)
    lines.push(`Sources: ${p.sources.map(s => `${s.name} (${s.characters.toLocaleString("en-US")} characters)`).join(", ")}. ` +
      "Search them with search_sources before you recommend an answer, and name the source in your reason.");

  if (p.open.length) {
    lines.push("Open questions, in order:");
    for (const q of p.open) {
      const type = q.answer === "choice" && q.options ? `choice: ${q.options.join(", ")}`
        : q.answer === "events" ? "events: add each with add_event, one event per call"
        : q.answer === "list" ? "list: one item per line" : q.answer;
      lines.push(`- ${q.id} [${type}]: ${q.text} | why: ${q.why}${q.recommended ? ` | recommended: ${q.recommended}` : ""}`);
    }
  } else {
    lines.push("Open questions: none");
  }

  lines.push(p.answered.length ? `Answered: ${p.answered.map(a => `${a.id} (${a.who} by ${a.by})`).join(", ")}` : "Answered: none");

  if (p.draftsDue.length) {
    lines.push(`Drafts due: ${p.draftsDue.join(", ")}`);
    // A draft may use only what was decided, so it gets the values; other turns stay short.
    lines.push("Decided so far:", ...p.answered.map(a => `  ${a.id}: ${valueText(a.value)}`));
  }

  lines.push(gateLine(p));
  return lines.join("\n");
}

function gateLine(p: Progress): string {
  if (p.gate.passes) return p.lastStage ? "Gate: passes. This is the last stage; the work is done." : "Gate: passes. Call advance_stage.";
  return `Gate: closed. ${p.gate.findings.map(f => f.message).join(" ")}`;
}

/** An answer as one line: a list joined, an event by its time and title. */
function valueText(value: unknown): string {
  const item = (v: unknown): string => {
    if (v && typeof v === "object" && typeof (v as { title?: unknown }).title === "string") {
      const e = v as { title: string; offset?: string };
      return e.offset ? `${e.offset} ${e.title}` : e.title;
    }
    return String(v);
  };
  return Array.isArray(value) ? value.map(item).join("; ") : item(value);
}
