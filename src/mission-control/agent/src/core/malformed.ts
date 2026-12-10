// A tool call the model got wrong (a field left out, the wrong type). The framework's own answer lists every error
// and repeats the whole call back; a small model does better with one short sentence that says what to put where,
// and the person watching should not see any of it.

import { validateToolArguments } from "@earendil-works/pi-ai";

/** How the answer to a malformed call starts; the page shows its own line for these instead of the text. */
export const NOT_RUN = "Not run: ";

/** What the person sees for a malformed call. */
export const MALFORMED_NOTICE = "The assistant left something out of this step. It was told what was missing, so it can try again.";

export const isMalformedCall = (text: string): boolean => text.startsWith(NOT_RUN);

interface Schema {
  description?: string;
  properties?: Record<string, Schema>;
  items?: Schema;
}

/**
 * A tool's prepareArguments: the arguments unchanged when they fit the tool's parameters, otherwise an error whose
 * message is the short answer for the model. The framework validates again afterwards, which then passes.
 */
export function checkArguments(tool: { name: string; parameters: unknown }, args: unknown): unknown {
  try {
    validateToolArguments(tool as never, { type: "toolCall", id: "check", name: tool.name, arguments: args } as never);
  } catch (e) {
    throw new Error(explain(tool.name, tool.parameters as Schema, args, e instanceof Error ? e.message : String(e)));
  }
  return args;
}

/** The framework's "  - path: message" lines as one sentence: what is missing and from where, then anything else wrong. */
function explain(name: string, schema: Schema, args: unknown, message: string): string {
  const missing = new Map<string, { field: string; within: string[]; count: number }>();
  const other: string[] = [];
  for (const line of message.split("\n")) {
    const found = /^\s+- ([^:]*): (.*)$/.exec(line);
    if (!found) continue;
    const required = /must have required propert(?:y|ies) (.+)$/.exec(found[2]);
    if (!required) {
      other.push(`${found[1] || "the arguments"} ${found[2]}`);
      continue;
    }
    const fields = required[1].split(",").map(f => f.trim());
    // The path ends with the first missing field: answers.0.questionId for questionId (and any others) missing from answers.0
    const path = found[1].split(".").filter(Boolean);
    if (path.at(-1) === fields[0]) path.pop();
    // answers.0 and answers.1 are the same place: the items of answers
    const within = path.filter(segment => !/^\d+$/.test(segment));
    for (const field of fields) {
      const key = [...within, field].join(".");
      const entry = missing.get(key) ?? { field, within, count: 0 };
      entry.count++;
      missing.set(key, entry);
    }
  }
  if (!missing.size && !other.length) return `${NOT_RUN}${name}'s arguments were not valid. Read the tool's parameters and send the call again.`;

  const parts: string[] = [];
  for (const { field, within, count } of missing.values()) {
    const list = within.length ? at(args, within) : undefined;
    const where = !within.length ? ""
      : Array.isArray(list) ? ` in ${count >= list.length ? "every item" : `${count} of the ${list.length} items`} of ${within.join(".")}`
      : ` in ${within.join(".")}`;
    const what = describe(schema, [...within, field]);
    parts.push(`${name} needs ${field}${where}.${what ? ` ${field}: ${what}.` : ""}`);
  }
  if (other.length) parts.push(`${parts.length ? "Also wrong" : `${name} was given the wrong kind of value`}: ${other.join("; ")}.`);
  return `${NOT_RUN}${parts.join(" ")} Send the call again with that put right, and the rest as it was.`;
}

/** The value at a path of property names, stepping into the first item of a list on the way. */
function at(value: unknown, path: string[]): unknown {
  let here = value;
  for (const segment of path) {
    if (Array.isArray(here)) here = here[0];
    if (!here || typeof here !== "object") return undefined;
    here = (here as Record<string, unknown>)[segment];
  }
  return here;
}

/** A field's description in the tool's parameters, without its closing full stop. */
function describe(schema: Schema, path: string[]): string | undefined {
  let here: Schema | undefined = schema;
  for (const segment of path) {
    if (here?.items) here = here.items;
    here = here?.properties?.[segment];
  }
  return here?.description?.replace(/\.$/, "");
}
