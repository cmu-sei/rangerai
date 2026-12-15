# Signing In

This page is for whoever deploys **Chronicle** and **Mission Control**. It says how people and other apps sign in,
what to set, and what to do when it goes wrong. You don't need to know the code.

Both apps work the same way, so one page covers both. Where they differ, the page says so.

## Which Mode Do I Want?

Each app has one setting, `Authorization:Mode`, with three choices. The app reads it when it starts.

**None.** Nobody signs in. Everyone who can reach the app is an administrator and can use all of it. Scenario
Builder names people from the `X-Forwarded-User` header that an auth proxy (a gateway that signs people in before they
reach the app) adds, so each author's scenarios stay theirs, or calls everyone `dev`. The name doesn't limit anything.
Pick it for one developer on a laptop, or when a proxy in front already decides who gets in. It is **not** a security
boundary: anyone can send that header. The profile menu says "Sign-in is off".

**Local.** The app keeps its own list of users and passwords, and shows its own sign-in form. Pick it where there is
no Keycloak: an air-gapped range, a demo box, a quick trial. The first administrator comes from settings.

**Keycloak.** People sign in on Keycloak's page (Keycloak is the sign-in server the other Crucible apps use), then
come back signed in. Pick it wherever the rest of Crucible runs, so people use one account everywhere.

| You have… | Pick |
|---|---|
| Just yourself, on your own machine | `None` |
| An auth proxy that already controls who gets in | `None` |
| No Keycloak, but people who need their own accounts | `Local` |
| The Crucible stack with Keycloak | `Keycloak` |

The two apps don't have to match. Chronicle can be `Local` while Mission Control is `Keycloak`, for example.
Mission Control then signs in to Chronicle as itself, in whatever way Chronicle's mode needs. See
[Mission Control to Chronicle](#mission-control-to-chronicle).

**If you set nothing,** the apps behave as they always have: `Keycloak` when `Authorization:Authority` is set, and
`None` when it isn't. The older `Authorization:Enabled` setting still works: `false` means `None` and `true` means
`Keycloak`. When `Mode` is set, it wins over both.

Apps and tools that can't use a sign-in page (Pandora, n8n, an MCP tool, a script) use an **API key** in `Local`
and `Keycloak` modes. See [API keys](#api-keys).

## Setting It Up

Settings go in each app's `appsettings.json`, or in environment variables. An environment variable is the same name
with each `:` written as `__` (two underscores), which is how Docker, Kubernetes and Aspire pass them. A list item
gets its number: `Authorization:ApiKeys:0:Name` is `Authorization__ApiKeys__0__Name`.

The examples use these addresses. Use your own.

| | UI (what people open) | API |
|---|---|---|
| Chronicle | `https://chronicle.example.org` | the same origin, under `/api` |
| Mission Control | `https://mission-control.example.org` | the same origin, under `/api` |
| Keycloak realm | `https://keycloak.example.org/realms/crucible` | |

### None

Nothing is needed; this is what you get with no `Authorization` settings. To say so out loud:

```json
{ "Authorization": { "Mode": "None" } }
```

```bash
Authorization__Mode=None
```

### Local

The smallest working setup, the same for both apps:

```json
{
  "Authorization": {
    "Mode": "Local",
    "Local": { "AdminPassword": "change-me-to-something-long" }
  }
}
```

```bash
Authorization__Mode=Local
Authorization__Local__AdminPassword=change-me-to-something-long
```

When the app starts with no users yet, it creates the administrator `admin` with that password. Sign in at the app's
address; the form appears on its own. Then change the password from the profile menu (your name, top right).

After that first start, `AdminPassword` is not read again. Changing it later does **not** reset anyone's password.
You may remove it from your settings once the admin exists.

Optional settings:

```json
{
  "Authorization": {
    "Mode": "Local",
    "Local": {
      "AdminUsername": "admin",
      "AdminPassword": "change-me-to-something-long",
      "MaxFailedSignIns": 5,
      "LockoutMinutes": 15,
      "MinPasswordLength": 8
    },
    "SessionHours": 8
  }
}
```

```bash
Authorization__Local__AdminUsername=admin
Authorization__Local__MaxFailedSignIns=5
Authorization__Local__LockoutMinutes=15
Authorization__Local__MinPasswordLength=8
Authorization__SessionHours=8
```

Users are kept in the app's own SQLite database file, in a `users` table: Chronicle's `chronicle.db`, Scenario
Builder's `mission-control.db`. Back that file up and you back up the users. Passwords are stored only as salted
hashes.

**Managing users.** An Administrator manages users on the users page: in Chronicle, **Users** in the profile menu
(`/users`); in Mission Control, **Admin › Users**. There they add a user, give roles, disable or enable an account,
and set a new password (which also unlocks a locked-out user). There's no self-registration. The app won't disable,
demote or remove the last enabled Administrator, so somebody can always manage users.

Each person changes their own password from the profile menu, under **Change password**. Changing a password, or an
administrator resetting it, signs that user out everywhere else. So does disabling them, or taking a role away.

**Getting back in.** If every administrator is locked out or has lost their password, set these two settings and
restart:

```json
{ "Authorization": { "Local": { "RecoverAdmin": true, "AdminPassword": "a-new-long-password" } } }
```

```bash
Authorization__Local__RecoverAdmin=true
Authorization__Local__AdminPassword=a-new-long-password
```

At startup the app gives `AdminUsername` (default `admin`) that password, enables and unlocks the account, makes it an
Administrator, and signs out its old sessions. It creates the account if it was removed. The log says it did so.
**Then remove `RecoverAdmin` and restart**: while it's on, every restart resets that password again.

### Keycloak

**Chronicle**, smallest working setup:

```json
{
  "Authorization": {
    "Mode": "Keycloak",
    "Authority": "https://keycloak.example.org/realms/crucible"
  }
}
```

```bash
Authorization__Mode=Keycloak
Authorization__Authority=https://keycloak.example.org/realms/crucible
```

**Mission Control**, the same:

```json
{
  "Authorization": {
    "Mode": "Keycloak",
    "Authority": "https://keycloak.example.org/realms/crucible"
  }
}
```

```bash
Authorization__Mode=Keycloak
Authorization__Authority=https://keycloak.example.org/realms/crucible
```

The client names default to the ones in the [checklist](#keycloak-checklist). Set them only if yours differ:

```json
{
  "Authorization": {
    "ClientId": "chronicle.ui",
    "SwaggerClientId": "chronicle.api",
    "Audience": "chronicle",
    "UserClaim": "preferred_username",
    "RolesClaimPath": "realm_access.roles",
    "RequireHttpsMetadata": true,
    "SessionHours": 8
  }
}
```

```bash
Authorization__ClientId=chronicle.ui
Authorization__SwaggerClientId=chronicle.api
Authorization__Audience=chronicle
Authorization__UserClaim=preferred_username
Authorization__RolesClaimPath=realm_access.roles
Authorization__RequireHttpsMetadata=true
Authorization__SessionHours=8
```

For Mission Control, the defaults are `mission-control.ui`, `mission-control.api` and `mission-control`.

`RequireHttpsMetadata` is `true` by default and should stay so. Set it to `false` only for a development Keycloak
on plain `http`.

### API Keys

An API key is a long secret string that an app or tool sends instead of signing in. Each key has a name (who is
calling) and roles (what it may do). It works in `Local` and `Keycloak` modes; `None` doesn't need one.

```json
{
  "Authorization": {
    "ApiKeys": [
      { "Name": "pandora", "Key": "a-long-random-string-0123456789", "Roles": [ "Integration" ] },
      { "Name": "mcp-tool", "Key": "another-long-random-string-9876", "Roles": [ "Content Developer" ] }
    ]
  }
}
```

```bash
Authorization__ApiKeys__0__Name=pandora
Authorization__ApiKeys__0__Key=a-long-random-string-0123456789
Authorization__ApiKeys__0__Roles__0=Integration
Authorization__ApiKeys__1__Name=mcp-tool
Authorization__ApiKeys__1__Key=another-long-random-string-9876
Authorization__ApiKeys__1__Roles__0=Content Developer
```

The caller sends the key in a header: `Authorization: Bearer a-long-random-string-0123456789`.

- Make keys at least 16 characters; 32 random characters is better (`openssl rand -hex 24` makes one).
- Give each app its own key, so you can take one away without breaking the others.
- Keep keys out of source control. Put them in a secret (a Kubernetes Secret, an `.env` file that isn't committed).
- In `Keycloak` mode, a bearer value shaped like a Keycloak token (three dot-separated parts) is checked as a Keycloak
  token; anything else is checked as an API key. Neither ever falls back to letting the call in.

## What Happens If You Get It Wrong

The apps refuse to start rather than run open by mistake. The message in the log says what to fix.

| Message | Why | Fix |
|---|---|---|
| `Authorization:Mode is 'Open'. Set it to None, Local or Keycloak.` | `Mode` has a value the app doesn't know (here, `Open`). | Use `None`, `Local` or `Keycloak`. Case doesn't matter. |
| `Authorization:Mode is Keycloak (or Authorization:Enabled is true) but Authorization:Authority isn't set. Set it to the Keycloak realm, e.g. https://localhost:8443/realms/crucible, or set Authorization:Mode to None or Local.` | Keycloak mode needs to know which Keycloak. | Set `Authorization:Authority` to your realm's address. |
| `Authorization:Mode is Local and there are no users yet, but Authorization:Local:AdminPassword isn't set. Set it (and Authorization:Local:AdminUsername, default admin) to create the first administrator.` | Nobody could sign in. | Set `Authorization:Local:AdminPassword` for the first start. |
| `Authorization:ApiKeys:0:Name isn't set. Every API key names the app or tool that uses it.` | A key has no name. | Give it a `Name`. |
| `Authorization:ApiKeys:0:Key must be at least 16 characters, and not a JWT.` | The key is too short to be safe, or looks like a Keycloak token. | Make a longer random key. |
| `Authorization:ApiKeys:0:Roles has 'Superuser'. Roles are Administrator, Content Developer, Range Operator, Integration.` | A role name isn't one of the four. | Use one of the four [roles](#roles-and-members). Case doesn't matter. |
| `Two Authorization:ApiKeys share a key. Give each app or tool its own.` | The same key is listed twice. | Make each key different. |

The `0` in a message is the key's place in the list, counting from zero.

When Keycloak is down, or a token can't be checked, calls get `401` (not signed in). The apps never fall back to
letting people in.

## Keycloak Checklist

Set these up in your realm. The Crucible development realm already has them.

**For Chronicle:**

- [ ] Client `chronicle.ui`: public (no secret), Standard flow on, PKCE method `S256`.
  - Valid redirect URI: `https://chronicle.example.org/api/auth/callback`
  - Valid post logout redirect URI: `https://chronicle.example.org/*`
- [ ] Client `chronicle.api`, for Swagger (the API's test page at `/swagger`): public, PKCE, redirect URI
  `https://<chronicle-api-address>/swagger/oauth2-redirect.html`.
- [ ] Client scope `chronicle` with an **Audience** mapper that adds `chronicle`, as a default scope of both clients and
  of any app that calls Chronicle (such as `mission-control.service`). It tells Chronicle that a token is meant for it.

**For Mission Control:**

- [ ] Client `mission-control.ui`: public, Standard flow on, PKCE `S256`.
  - Valid redirect URI: `https://mission-control.example.org/api/auth/callback`
  - Valid post logout redirect URI: `https://mission-control.example.org/*`
- [ ] Client `mission-control.api`, for Swagger: public, PKCE, redirect URI
  `https://<mission-control-api-address>/swagger/oauth2-redirect.html`.
- [ ] Client scope `mission-control` with an Audience mapper that adds `mission-control`, as a default scope of both
  clients.
- [ ] Client `mission-control.service`: confidential (has a secret), **Service accounts** on, Standard flow off, with
  the `chronicle` client scope. Mission Control uses it to call Chronicle as itself. Give its service account the
  `Integration` realm role.

**Roles:**

- [ ] Realm roles `Administrator`, `Content Developer`, `Range Operator` and `Integration`, assigned to users (and
  groups) as you want. The apps read them from the token's `realm_access.roles`, which Keycloak's built-in `roles`
  scope adds. Other realm roles, such as `default-roles-crucible`, are ignored.

**Under a path.** When an app shares a host under a path (see
[Running under a path](containers.md#running-under-a-path)), the path goes in every address above: the redirect URI
is `https://range.example.org/chronicle/api/auth/callback`, the post logout redirect URI
`https://range.example.org/chronicle/*`, and Swagger's `https://range.example.org/chronicle/swagger/oauth2-redirect.html`.
The same for `/mission-control`. Development's `http://localhost:<port>/*` already covers any path.

**One address per app.** People open the UI, and the UI reaches its API under `/api` on the **same origin** (same
scheme, host and port), through your ingress. That is because the sign-in is a cookie, and the browser only sends it
to the site that set it.

## Mission Control to Chronicle

Mission Control publishes scenarios to Chronicle. It does so as itself, not as the person, so it needs Chronicle's
permission. What to set depends on **Chronicle's** mode; Mission Control's own mode doesn't matter here.

| Chronicle's mode | Set in Mission Control | Set in Chronicle |
|---|---|---|
| `None` | Nothing | Nothing |
| `Local` | `Chronicle:Token:ApiKey` | A matching entry in `Authorization:ApiKeys` with the `Integration` role |
| `Keycloak` | `Chronicle:Token:ClientId` and `ClientSecret` (or `Chronicle:Token:ApiKey`, as for Local) | Nothing more (or the matching API key) |

**Chronicle in Local mode.** In Mission Control:

```json
{ "Chronicle": { "Url": "https://chronicle.example.org", "Token": { "ApiKey": "sb-to-chronicle-0123456789abcdef" } } }
```

```bash
Chronicle__Url=https://chronicle.example.org
Chronicle__Token__ApiKey=sb-to-chronicle-0123456789abcdef
```

And in Chronicle, the same key:

```json
{
  "Authorization": {
    "ApiKeys": [ { "Name": "mission-control", "Key": "sb-to-chronicle-0123456789abcdef", "Roles": [ "Integration" ] } ]
  }
}
```

```bash
Authorization__ApiKeys__0__Name=mission-control
Authorization__ApiKeys__0__Key=sb-to-chronicle-0123456789abcdef
Authorization__ApiKeys__0__Roles__0=Integration
```

**Chronicle in Keycloak mode.** In Mission Control:

```json
{
  "Chronicle": {
    "Url": "https://chronicle.example.org",
    "Token": {
      "ClientId": "mission-control.service",
      "ClientSecret": "the-client-secret-from-keycloak",
      "TokenUrl": "https://keycloak.example.org/realms/crucible/protocol/openid-connect/token"
    }
  }
}
```

```bash
Chronicle__Url=https://chronicle.example.org
Chronicle__Token__ClientId=mission-control.service
Chronicle__Token__ClientSecret=the-client-secret-from-keycloak
Chronicle__Token__TokenUrl=https://keycloak.example.org/realms/crucible/protocol/openid-connect/token
```

`TokenUrl` may be left out when Mission Control's own `Authorization:Authority` is the same realm. When `ApiKey` is
set, it is used, and `ClientId` is ignored.

## Roles and Members

Two things decide what someone may do: their **roles**, which apply across the whole app, and their **memberships**,
which apply to one scenario or one Chronicle record.

**Roles.** There are four. A person can have none, one or several. In `Keycloak` mode they come from Keycloak's realm
roles; in `Local` mode an Administrator sets them on the users page; an API key has the roles listed with it. In `None`
mode everyone is an Administrator. The profile menu (your name, top right) shows your roles.

**Members.** A membership gives one person one role on one scenario or record. Whoever creates a scenario or record
becomes its first member with the top membership (Owner, or Designer in Chronicle). People can be added by username
before they ever sign in. Someone with no app-wide role can still sign in, and sees only what they're a member of.

### In Mission Control

| Membership | Can |
|---|---|
| Owner | Everything on the scenario: edit, deploy, rename, archive, delegate, manage members |
| Editor | Answer questions, write drafts, add and remove sources, apply or discard the agent's proposals, edit the enclave |
| Deployer | See the scenario, and deploy or tear down its range |
| Participant | Reads what participants read: the answers, drafts and documents for participants, and nothing for exercise control or the designers |

A scenario always keeps at least one Owner. An Owner manages members on the scenario's **Members** page.

| Role | Can | Can't |
|---|---|---|
| Administrator | Everything: Admin pages (template libraries, scenario types, plugins, GraySpace), every scenario, users (Local mode) | Nothing is held back |
| Content Developer | Create scenarios, and use the model; work on scenarios they're a member of | See or change other people's scenarios; use the Admin pages |
| Range Operator | See every scenario, and deploy or tear down any of them | Edit a scenario they aren't an Owner or Editor of; use the Admin pages |
| Integration | Calls from other apps, as their membership allows | Use the Admin pages |

When Mission Control writes a scenario to Chronicle, which it does by itself, its Owners become the record's Designers, its Deployers its Excon members,
and its Participants its Participant members. Editors aren't carried over, because Designer would show them the
ground truth.

The agent acts with its person's rights, but never deploys, removes sources, applies or discards proposals, makes or
runs an execution, or manages members or users.

### In Chronicle

A record's memberships follow who may see what, from most to least:

| Membership | Reads | Writes |
|---|---|---|
| Designer | Everything, including the ground truth | All parts; archive; members; simulated readers (subscribers) |
| Excon (exercise control) | Up to what exercise control sees | As-run entries, lessons, and activity |
| Participant | What participants see | Nothing |

A reader always sees the record at their own level. They may ask to see it as a lower level (`?audience=participant`),
but not a higher one: that gets `403 AUDIENCE_NOT_ALLOWED`. The record list shows only records the reader has a level
on. A record always keeps at least one Designer.

| Role | Level on every record | Also |
|---|---|---|
| Administrator | Designer | Users (Local mode) |
| Range Operator | Excon | |
| Content Developer | none, beyond their own records | Creates records |
| Integration | Designer | Creates records, publishes entries, and names the person an entry is by |

Entries say who wrote them. For a person, Chronicle fills that in from who is signed in; only an Integration caller
may name someone else, and Chronicle records which app sent it.

**Records from before memberships** have no members, so only Administrators, Range Operators and apps see them. To give
one person Designer on all of them, set `Authorization:BackfillDesigner` to their username and restart; it only adds
that person to records with no members.

## Settings Reference

Each app reads its own copy of these. "Both" means both apps have the setting.

| Setting | Environment variable | Default | What it does | Modes |
|---|---|---|---|---|
| `PathBase` | `PathBase` | empty | The app's path when it shares a host, e.g. `/chronicle`; see [Running under a path](containers.md#running-under-a-path). | All |
| `Authorization:Mode` | `Authorization__Mode` | unset: `Keycloak` if `Authority` is set, else `None` | `None`, `Local` or `Keycloak`. | All |
| `Authorization:Enabled` | `Authorization__Enabled` | unset | Older switch: `false` = `None`, `true` = `Keycloak`. `Mode` wins over it. | All |
| `Authorization:Authority` | `Authorization__Authority` | unset | Keycloak realm address. | Keycloak |
| `Authorization:ClientId` | `Authorization__ClientId` | `chronicle.ui` / `mission-control.ui` | Keycloak client the browser signs in with. | Keycloak |
| `Authorization:SwaggerClientId` | `Authorization__SwaggerClientId` | `chronicle.api` / `mission-control.api` | Keycloak client Swagger signs in with. | Keycloak |
| `Authorization:Audience` | `Authorization__Audience` | `chronicle` / `mission-control` | Audience a bearer token must carry. | Keycloak |
| `Authorization:AuthorizationUrl` | `Authorization__AuthorizationUrl` | under `Authority` | Keycloak's sign-in endpoint, for Swagger. | Keycloak |
| `Authorization:TokenUrl` | `Authorization__TokenUrl` | under `Authority` | Keycloak's token endpoint, for Swagger. | Keycloak |
| `Authorization:RequireHttpsMetadata` | `Authorization__RequireHttpsMetadata` | `true` | Insist on `https` to Keycloak. | Keycloak |
| `Authorization:UserClaim` | `Authorization__UserClaim` | `preferred_username` | Token claim that names the user. | Keycloak |
| `Authorization:RolesClaimPath` | `Authorization__RolesClaimPath` | `realm_access.roles` | Where in the token the roles are. | Keycloak |
| `Authorization:SessionHours` | `Authorization__SessionHours` | `8` | How long a sign-in lasts while idle. | Local, Keycloak |
| `Authorization:ApiKeys:N:Name` | `Authorization__ApiKeys__N__Name` | none | Who a key belongs to. | Local, Keycloak |
| `Authorization:ApiKeys:N:Key` | `Authorization__ApiKeys__N__Key` | none | The secret, 16 characters or more. | Local, Keycloak |
| `Authorization:ApiKeys:N:Roles:M` | `Authorization__ApiKeys__N__Roles__M` | none | The key's roles. | Local, Keycloak |
| `Authorization:Local:AdminUsername` | `Authorization__Local__AdminUsername` | `admin` | First administrator's username. | Local |
| `Authorization:Local:AdminPassword` | `Authorization__Local__AdminPassword` | none | First administrator's password; read only while there are no users. | Local |
| `Authorization:Local:MaxFailedSignIns` | `Authorization__Local__MaxFailedSignIns` | `5` | Wrong passwords in a row before a lockout. | Local |
| `Authorization:Local:LockoutMinutes` | `Authorization__Local__LockoutMinutes` | `15` | How long a lockout lasts. | Local |
| `Authorization:Local:MinPasswordLength` | `Authorization__Local__MinPasswordLength` | `8` | Shortest new password allowed. | Local |
| `Authorization:BackfillDesigner` (Chronicle) | `Authorization__BackfillDesigner` | unset | At startup, make this user Designer of every record that has no members. | All |
| `Authorization:DefaultUser` (Chronicle) | `Authorization__DefaultUser` | `admin` | The name given to callers in `None` mode without `X-Forwarded-User` (Mission Control uses `dev`). | None |
| `Authorization:Local:RecoverAdmin` | `Authorization__Local__RecoverAdmin` | `false` | At startup, give `AdminUsername` the `AdminPassword` again, enabled, unlocked and an Administrator. Remove after use. | Local |
| `Chronicle:Token:ApiKey` (Mission Control) | `Chronicle__Token__ApiKey` | unset | Chronicle API key Mission Control sends. Wins over `ClientId`. | Any (Chronicle `Local` or `Keycloak`) |
| `Chronicle:Token:ClientId` (Mission Control) | `Chronicle__Token__ClientId` | unset | Keycloak service account for calling Chronicle. | Any (Chronicle `Keycloak`) |
| `Chronicle:Token:ClientSecret` (Mission Control) | `Chronicle__Token__ClientSecret` | unset | That client's secret. | Any (Chronicle `Keycloak`) |
| `Chronicle:Token:TokenUrl` (Mission Control) | `Chronicle__Token__TokenUrl` | under Mission Control's `Authority` | Keycloak token endpoint for that client. | Any (Chronicle `Keycloak`) |

## Troubleshooting

**The page keeps going to Keycloak and back (a redirect loop).** The sign-in worked, but the browser didn't keep or
send the cookie. Usually the UI and the API are on different origins. Serve both under one address.

**Keycloak says "Invalid parameter: redirect_uri".** The app asked Keycloak to send the person back to an address the
client doesn't list. Behind an `https` ingress, the app may think it's on `http`: set
`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` on the API so it trusts the ingress's `X-Forwarded-Proto` header. Then
check that the client's redirect URI is exactly `https://<ui-address>/api/auth/callback`, with the app's path in it if
it has one.

**Signed in, but every call says 401.** The cookie isn't sent to the API. The UI and the API must share an origin;
see the [checklist](#keycloak-checklist). Opening the API's own address (say, port 5285) in the browser is a
different origin from the UI's.

**`403 CROSS_SITE`.** A change (a save, a sign-in) came from another site's page. The apps refuse those to stop other
sites acting in your name. Make the change from the app's own pages. If it comes from your own tool, have it send an
API key in the `Authorization` header instead of a cookie.

**A user is locked out after too many wrong passwords.** Wait 15 minutes (or `LockoutMinutes`); restarting doesn't
clear it. Or have an Administrator set them a new password on the users page, which unlocks them at once.

**An administrator is locked out, or nobody knows the admin password.** Use `RecoverAdmin`, as in
[Getting back in](#local). Changing `AdminPassword` alone does nothing once users exist. Other users and their roles
are kept.

**Mission Control can't write to Chronicle** (a scenario says "Waiting for Chronicle", or Execute is refused). Check Chronicle's mode, then the
[matching row](#mission-control-to-chronicle):

- `401` from Chronicle: the key or token isn't accepted. For Local, the two `Key` values must match exactly. For
  Keycloak, the `mission-control.service` token must carry the `chronicle` audience (add the `chronicle` client scope).
- `Keycloak refused Mission Control's sign-in to Chronicle as mission-control.service`: the client ID or secret is
  wrong, or the client's service account is off.
- `Set Chronicle:Token:TokenUrl, or Authorization:Authority, for Mission Control to sign in to Chronicle.`: set
  `Chronicle:Token:TokenUrl`.

**Signing in answers `503 KEYCLOAK_UNAVAILABLE`.** The app can't reach Keycloak at `Authorization:Authority`. Check
the address, and that the API's network (not only your browser's) can reach it and trusts its certificate.

**`404` for a scenario or record that exists.** The person isn't a member of it and has no role that sees everything,
so the app answers as if it weren't there. Add them as a member, or give them a role.

**`403 NOT_AN_EDITOR`, `NOT_OWNER`, `NOT_A_DEPLOYER`, `NOT_ADMIN`, `PART_NOT_ALLOWED` or `AUDIENCE_NOT_ALLOWED`.** The
person can see the scenario or record, but their membership or roles don't allow this. Give them a higher membership
(for example Editor instead of Participant) or the role they need.

**The profile menu says "Sign-in is off".** The app is in `None` mode. Set `Authorization:Mode` if you meant otherwise.
