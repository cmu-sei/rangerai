# Move Chronicle and Mission Control to Postgres

Status: not started. Written 2026-12-10 to pick up later.

## Why

Both apps keep their data in a SQLite file on a kept volume. On Fortress, GHOSTS already uses the
managed Postgres. Moving these two there puts their data under the same backups and removes the
database from the pods' volumes.

It is not needed for Fortress to work: SQLite on a kept volume is fine for one copy of each app.

## Size

Code work, not configuration: neither app has a Postgres path today. Roughly 3 to 5 days for both.
These are estimates from reading the code, not from trying it.

## Decide first

1. **Postgres only, or keep SQLite for local development?** Postgres only is simpler code, but local
   runs then need a Postgres (the Aspire AppHost can supply one). Keeping both means two providers to
   maintain and test.
2. **Existing data:** copy it across once, or start empty on Fortress?
3. **One database per app, or one shared database with a schema each?**

## Mission Control (about 1 to 2 days)

Already on EF Core, so it goes first.

- Swap `UseSqlite` for `UseNpgsql` in `api/MissionControl.Api/Program.cs:26` (connection string
  `ConnectionStrings:Builder`), and the package `Microsoft.EntityFrameworkCore.Sqlite` for
  `Npgsql.EntityFrameworkCore.PostgreSQL`.
- The schema is made by `EnsureCreated` plus hand-written SQLite DDL run at startup
  (`Infrastructure/Memberships.cs`, `Runs.cs`, `Columns.cs`). Replace these with EF migrations, or
  write Postgres versions of the raw statements. Migrations are the better end state:
  `BuilderDb.cs` says "there are no migrations yet".
- `Infrastructure/LocalUsers.cs` (about 400 lines) bypasses EF and uses `SqliteConnection` directly.
  Port it to Npgsql or move it onto the DbContext.
- Times are written as UTC and read back as UTC because SQLite keeps no time zone (`BuilderDb.cs`).
  On Postgres use `timestamptz` and drop the conversion.
- SQLite-only SQL to replace: `GLOB`, `COLLATE NOCASE` (usernames), `AUTOINCREMENT`.
- About a dozen test files run against SQLite. Point them at a Postgres test database
  (Testcontainers), or keep them on SQLite if both providers stay.
- Check what else is on `/data`: GraySpace's address and token once connected, and the keys that
  sign sessions. The volume stays for the keys.

## Chronicle (about 2 to 3 days)

No EF: four stores use raw `Microsoft.Data.Sqlite`, about 1,000 lines and 50 SQL statements.

- `Chronicle.Api/Services/ChronicleStore.cs`, `MembershipStore.cs`, `SubscriberStore.cs`,
  `LocalUsers.cs`. Each opens its own connection from `ConnectionStrings:Chronicle`
  (`Program.cs:20-38`).
- Port each to Npgsql: connection type, parameter syntax, the `CREATE TABLE IF NOT EXISTS` DDL, and
  SQLite-only bits (`COLLATE NOCASE` on usernames, `ON CONFLICT` forms, `GLOB`).
- `ChronicleStore` keeps its locks and live subscribers in memory. Chronicle stays one copy either
  way: Postgres does not make it safe to run several without more work. Out of scope here.
- Tests: same choice as Mission Control.

## Deployment

- Charts (`helm-charts/charts/chronicle`, `mission-control`): a connection string setting per app
  from a Secret, as GHOSTS has `ConnectionStrings__DefaultConnection`. `api.storage` stays for the
  session keys, and can shrink.
- Fortress values (`crucible-development/out/chronicle.values.yaml`, `mission-control.values.yaml`):
  add the connection strings (vault), and a database and user for each app on the Postgres server.
- Aspire AppHost: give both apps a Postgres if SQLite is dropped locally.
- Docs: `docs/chronicle.md`, `docs/containers.md`, `docs/development.md` and both chart READMEs
  mention SQLite.

## Order

1. Decide the three questions above.
2. Mission Control: provider swap, migrations, `LocalUsers`, tests.
3. Chronicle: the four stores, tests.
4. Charts, Fortress values, AppHost, docs.
5. Copy the data across, if it is being kept.
