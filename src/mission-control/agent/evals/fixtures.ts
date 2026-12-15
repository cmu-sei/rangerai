// Reads a fixture file. One that `extends` another (a file beside it) has that one's fields unless it gives its own:
// the source cases are the Harbor Blackout designer with something added to the context.

import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import type { Fixture } from "./types.ts";

export function loadFixture(file: string | URL): Fixture {
  const path = typeof file === "string" ? file : fileURLToPath(file);
  const fixture: Fixture = JSON.parse(readFileSync(path, "utf8"));
  if (!fixture.extends) return fixture;
  const { extends: _, ...own } = fixture;
  return { ...loadFixture(join(dirname(path), fixture.extends)), ...own };
}
