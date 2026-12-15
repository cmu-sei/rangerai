# Mission Control: Sign-in Modes, Roles and Scenario Members

2026-11-30. **Draft for review.** It implements Crucible's shared
[authentication spec](https://github.com/cmu-sei/crucible-development/blob/main/design-specs/dotnet/authentication.md)
(`design-specs/dotnet/authentication.md` in crucible-development). Read that first. This document covers what
changes in Mission Control.

## What Mission Control Has Now

- **Keycloak login.** `Infrastructure/Login.cs` is the same as Chronicle's.
- **Without it,** the caller is whoever `X-Forwarded-User` names, or `dev` (`Endpoints/Caller.cs`). That header is
  trusted from anyone.
- **Admins** are a config list of usernames (`Admins`, default `dev`). They manage template libraries, scenario
  types, plugins and GraySpace.
- **Owners** may rename, archive, delegate, and apply proposals and scenario-type updates. (Publishing to Chronicle
  was an Owner's too, until Mission Control began writing the record by itself.)
- **Everything else is open to anyone signed in:** every scenario in the list, decisions, drafts, sources, outputs,
  the model proxy, and deploying and destroying enclave instances.

The agent rules built on `X-Via: agent` are not a security boundary and don't change. The agent acts in its person's
session, with that person's permissions, and keeps its extra refusals: it can't deploy, can't remove sources and
can't apply its own proposals.

## Modes

`Authorization:Mode` is `None`, `Local` or `Keycloak`. With `Mode` unset, Mission Control does what it does now:
`Keycloak` if `Authority` is set, `None` otherwise.

- **`None`:** everyone is an administrator. `X-Forwarded-User` only names the user, so a scenario's owner is still
  whoever created it, but anyone may act as admin. That's a change: today, a username that isn't in `Admins` is
  refused admin pages.
  - `Admins` is removed. Administrator is now a role (realm role or local role).
  - Tests that relied on a non-admin header user move to `Local` mode, through `ApiFactory`.
- **`Local`:** users table and sign-in form, per the shared spec.
- **`Keycloak`:** as now, with realm roles read from the token. The `Admins__0=admin` that crucible-development sets
  becomes the `admin` user's `Administrator` realm role.

## Scenario Members

Scenarios get members: `Owner`, `Editor`, `Deployer` or `Participant`.

- `Scenario.Owner` becomes the first `Owner` membership on first start. The column stays, for display.
- Creating a scenario makes the creator its `Owner`.

| Endpoint group | Needs |
|---|---|
| `GET api/version`, `api/apps`, `GET api/auth/login` | Nothing |
| Library and scenario-type admin, plugin connect and disconnect, GraySpace connection and base actions | Administrator (was: `Admins`) |
| `POST api/scenarios` | Content Developer |
| `GET api/scenarios` | Signed in. The list shows the caller's scenarios; Administrators and Range Operators see every scenario. |
| Read a scenario: decisions, drafts, outputs, sources, enclaves | Any member; Range Operator. Since 2026-12 a Participant reads what participants read, the sources are the designers', and the enclave is not a Participant's |
| Decisions, drafts, advance, sources (add and upload), outputs, proposals (apply and discard), model proxy | Owner, Editor |
| Remove a source | Owner, Editor (and still never the agent) |
| Rename, archive, delegation, scenario-type update apply, members | Owner |
| Publish to Chronicle | Nobody: since 2026-12, Mission Control writes the record by itself |
| Enclave create and destroy instance (deploy) | Owner, Deployer; Range Operator (and still never the agent) |

Who may approve proposals is an open question: today only the Owner may. Under this design Editors may too. See
below.

## Chronicle

Mission Control still calls Chronicle as itself, with the `mission-control.service` client in `Keycloak` mode or
an API key in `Local` mode (`Chronicle:Token:ApiKey`, new). That service account gets the `Integration` realm role.

When Mission Control writes a scenario's record, it names the scenario's Owners as the record's `Designer` members. It also names its
Deployers as `Excon` and its Participants as `Participant`. Each person then sees their own rung in Chronicle
without anyone setting it up twice.

## UI

The UI already has `MeService`, the 401 sign-in redirect and the profile menu. What's new:

- **Signing in and admin pages.**
  - A sign-in form for `Local` mode.
  - A users page for administrators in `Local` mode.
  - The admin routes get a guard. The API already refuses non-admins.
- **Scenarios.**
  - A members panel on each scenario, for Owners.
  - The scenario list shows each scenario's membership.
- **What `me` carries.**
  - `Me` gains `mode`, `roles` and `permissions`. Each scenario's view gains the caller's membership.
  - The controls the UI hides today by `admin` and by `me.user === owner` use these instead.

## Data

The new tables are `memberships(scenarioId, username, role)` and, in `Local` mode, `users`.

`Program.cs` calls `EnsureCreated`, which leaves an existing SQLite file alone. So the new tables are created by an
idempotent `CREATE TABLE IF NOT EXISTS` step right after `EnsureCreated`, and so is the backfill from
`Scenario.Owner`.

## Tests

`LoginTests` covers each mode and its startup failures. `AdminTests`, `PluginTests` and `GraySpaceTests` check the
Administrator role instead of `Admins`. New tests cover the following:

- Each membership's endpoint group, with one allowed member and one refused member.
- Range Operator deploying a scenario it isn't a member of.
- The list filter.
- The Owner backfill.
- A write of the scenario's record carrying members to Chronicle.
- `Local` mode: sign-in, lockout and a disabled user.

## Decisions to Make

1. **Should Editors apply and discard the agent's proposals**, or only Owners, as now?
2. **Should a Content Developer see every scenario in the list** (read-only), or only their own, as above?
