# Chronicle: Sign-in Modes, Roles and Who Reads What

2026-11-30. **Draft for review.** It implements Crucible's shared
[authentication spec](https://github.com/cmu-sei/crucible-development/blob/main/design-specs/dotnet/authentication.md)
(`design-specs/dotnet/authentication.md` in crucible-development). Read that first. This document covers what
changes in Chronicle.

## What Chronicle Has Now

Chronicle has a Keycloak login, `Services/Login.cs`. It is on when `Authorization:Authority` is set; with it on,
every controller needs a session or a token with the `chronicle` audience. There's nothing beyond being signed in.

Two consequences:

- **Readers pick their own audience.** Any reader can pass `?audience=designer` and see the ground truth. This
  applies to entries, the stream, live and the UI's audience switch.
- **Authors are whatever the request says.** An entry's `author` is taken from the request body and never compared
  with the caller.

## Modes

`Authorization:Mode` is `None`, `Local` or `Keycloak`.

- With `Mode` unset, Chronicle does what it does now: `Keycloak` if `Authority` is set, `None` otherwise.
- `Enabled` stays as an alias.
- In `None` mode the caller is an administrator: open, as now.
- `Local` mode adds Chronicle's first user store. Per the shared spec, it's a users table in the SQLite store with a
  sign-in form.

## Memberships on Records

Each record has members: `Designer`, `Excon` or `Participant`, from the visibility ladder in the
[schema design](2026-11-10-chronicle-schema-design.md#who-sees-what).

- **Creating a record makes the creator its `Designer`.** When an app publishes a record for someone, the app names
  that person.
- **Owners of a record are its Designers.** They manage its members.
- **A reader's membership is the highest audience they may read.**
  - `?audience=` can lower the audience but not raise it. Asking for more than the membership allows gets a 403
    `AUDIENCE_NOT_ALLOWED`.
  - With no `?audience=`, the reader gets their own rung, which today defaults to participant.
  - `?viewers=` stays as it is: it narrows what a participant sees to what those viewers know.

App-wide roles give a rung on every record:

| Role | Rung on every record | Also |
|---|---|---|
| Administrator | Designer | |
| Range Operator | Excon | |
| Content Developer | | Creates records |
| Integration | Designer | Publishes entries |

## Endpoints

| Endpoint | Needs |
|---|---|
| `GET api/version`, `api/apps`, `/health`, `GET api/auth/login`, `api/schema/**` | Nothing (`api/schema` becomes open as well: it is the published schema) |
| `GET api/chronicles` | Signed in. The list shows only records where the caller has a rung. |
| `POST api/chronicles`, `POST api/chronicles/validate` | Content Developer or Integration |
| `GET api/chronicles/{id}`, `{id}/findings`, `{id}/entries/**`, `{id}/live`, `{id}/context`, `GET {id}/activity` | A rung on the record. What's returned is cut to that rung. |
| `POST {id}/entries` | Designer, or Excon for as-run and lessons entries. See below for Integration callers. |
| `POST {id}/activity` | Excon or higher |
| `PUT {id}/archive`, members | Designer |
| `{id}/subscribers/**` | Designer (subscribers are simulated readers that designers set up) |

**Authorship is the caller's.**

- For a person, the server sets the entry's `author.actor` to the caller's username, and `author.via` to `person`.
- An agent acting in the person's session (`X-Via: agent`) keeps `via: agent`.
- Only Integration callers may name an author: an app writing on someone's behalf passes the person through, and
  Chronicle records which app sent the entry.

## UI

The UI already has `MeService`, the 401 sign-in redirect and the profile menu. What's new:

- **The sign-in form** for `Local` mode.
- **The audience switch.** It offers only the rungs the reader holds. A participant sees no switch.
- **A members panel** on each event, for Designers.
- **A users page** for administrators in `Local` mode.

`/api/me` gains `mode`, `roles` and `permissions`. Each record's response gains the reader's rung, so that the UI can
show the right controls.

## Data

Memberships live in the SQLite store next to the records: `memberships(chronicleId, username, rung)`. The users
table holds `Local` mode's users. Existing records get no members, so after upgrading only administrators and
Integration callers see them until a Designer is added. The store can grant one user `Designer` on every existing
record when it first starts: `Authorization:BackfillDesigner`, unset by default.

## Tests

`LoginTests` covers each mode and its startup failures. New tests cover the following:

- Audience is capped by rung, on every read: entries, the stream, live and context.
- Asking for a higher audience is refused.
- The author is taken from the caller.
- An Integration caller can still name an author.
- The record list is filtered.
- `Local` mode: sign-in, lockout and a disabled user.

## Decisions to Make

1. **Should existing records belong to someone after upgrading** (`BackfillDesigner`), or start hidden until a
   Designer is added?
2. **Can Excon readers write as-run entries**, as above? Or is writing entries for Designers and apps only?
