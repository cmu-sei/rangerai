# Deploy to GraySpace: Wiring the Page

2026-11-06. Approved in chat the same day. Replaces the read-only GraySpace stub (decision 2 in
[the mission control design](2026-10-29-mission-control-design.md)).

## What It Does

The Topology page's **Deploy to GraySpace** screen connects to one deployment of a GraySpace (Terrain API 1.7.0, or a later build; see below), shows what that
GraySpace offers, lets a person build the scenario's enclave, and deploys it.

- **Connection.** An admin gives GraySpace's address and its `GRAYSPACE_API_TOKEN`. One GraySpace runs several
  deployments, each a base and its enclaves, so the address is a deployment's base URL
  (`http://grayspace.local:8080/deployments/abc`); given the server's address alone, the API takes its default
  deployment. The API saves them only once GraySpace answers `GET /deployments/{id}` with that token, which it does
  with or without a deployed base. What the server offers (images, roles, jobs, capacity) is read from
  `GET /capabilities`, asked for a shipped version when no base is deployed. The token never
  leaves the API. Everyone else sees where it is connected, by whom and since when.
- **Live offers, read-only:** the base and its health; attachment points (from the map's routers when GraySpace has no
  `/attachment-points`); images; roles, with the variables each needs;
  DNS and CAs; the base's links. Each part GraySpace fails to give shows its error in its own section.
- **Deploy everything,** at the top: whatever is missing, in order, each with its default. The base if none is deployed
  (the deployed or first shipped version, at tier1, the smaller base; checked first), the enclave as drafted or, if the
  draft is empty, one NAT site with one segment and one host on the smallest container image, then an instance of it,
  followed to the end. It stops where something fails and says where; pressed again, it carries on.
- **The base, by an admin:** pick a shipped version and a scope, check it (GraySpace's preflight; Deploy waits for a
  check with no errors), deploy, configure again, or destroy it. Destroy never takes live instances with it: GraySpace
  refuses and names them. Everyone sees the latest base job (stage, state and log, every 2 s while it runs), whoever
  started it, read from GraySpace's job list; an admin cancels or retries it.
- **The enclave, built on the page:** new (named from the scenario) or reused from GraySpace; sites with an attach point,
  NAT or routed, and segments; hosts with segment or internet, image, count, size, roles, a public address and the
  simulated-users label `ghosts.pool`; and the variables the chosen roles need. It saves as a draft as it is edited.
- **Deploy:** validate (findings with where and a suggested fix), save to GraySpace (a new version), plan, create an
  instance (prefix and version), follow its job (stage, state and log, every 2 s while it runs; cancel, retry), destroy.
  Plan and create without a version first save the current draft, so they never run a stale one.

Out of scope, so shown but disabled: adding or deleting images; DNS records and certificates; network conditions;
actions on a running instance.

## How It Works

- **Tables** (a fresh database; EnsureCreated adds no tables to an existing one): `GraySpaceConnections`, one row; and
  `Enclaves`, one per scenario, holding the draft spec as JSON, the last saved version, the last instance and the last
  job this page started.
- **Routes:** `GET/PUT/DELETE /api/grayspace` (PUT and DELETE are admin-only), `GET /api/grayspace/offers`, and under
  `/api/scenarios/{id}/enclave`: `GET`, `PUT`, `POST reuse`, `POST validate`, `POST save`, `POST plan`,
  `POST/GET/DELETE instance`, `POST job/{cancel|retry}`. GraySpace's JSON passes through as it wrote it.
- **Who:** any person working on the scenario; the agent is refused (403) on every route.
- **Errors:** not connected 409 `NOT_CONNECTED`; unreachable 502 `GRAYSPACE_UNREACHABLE`; token refused 502
  `GRAYSPACE_TOKEN_REJECTED`; GraySpace failing 502 `GRAYSPACE_FAILED`; any other refusal keeps GraySpace's status as
  `GRAYSPACE_REFUSED`, with its `detail` (findings included) beside the message.

## Verification

API tests against a fake GraySpace; UI specs for the page; a live run against GHOSTS's GraySpace simulator
(`/stubs/grayspace`, token `dev-token`). The simulator doesn't serve attachment points, a single enclave, plan or cancel,
so those are covered by the API tests only.

## GraySpace After 1.7.0

2026-11-16. GraySpace retired base clients: anything attached to the core, apart from its DNS and CA servers, is an
enclave. The deprecated slice names went with them, so the API now uses only the enclave ones:

- `/enclaves/{slug}` (put, validate, plan, reuse) and `GET /enclaves`, not `/slices`. Offers name the list `enclaves`.
- `POST /instances` sends `enclave`, not `slice`; an instance's or job's `enclave` is read first, `slice` second.
- Specs are `kind: Enclave`; the page shows `enclave_features` and `enclave_pool`.
- `/attachment-points` may be gone: the API falls back to the routers on `GET /map` (ISP, ASN, location, coordinates).
  The drafter attaches a site or internet host by its point's ISP and location, not its router.
- Images list `features`. The drafter puts a user's workstation, desktop or laptop on GraySpace's desktop image (an LXC
  image with the `desktop` feature, such as `grayspace-desktop`) when it takes the same roles as the LXC image, so a
  GHOSTS workstation keeps `ghosts-client`. The page marks desktop images in the image picker.

None of this was checked against the new build's OpenAPI document: its routes need a token. The routes and spec fields
come from the GraySpace web app's code and the 1.7.0 document, where the enclave names were already the current ones.

## GraySpace 1.26: The Base Is the Core

2026-11-23. Contract 1.26 calls the base the core. Its routes are at `/core`, with `/base` kept as a deprecated alias
until 2.0, and responses name it `core` beside each `base` field. The builder now uses the core names:

- Core calls (`GET /core`, `/core/versions`, `/core/preflight`, `POST /core/deploy`, `/core/configure`, `DELETE /core`)
  go to `/core` first. A 404 there asks again at `/base`, so a GraySpace before 1.26 still works. A refusal that
  isn't a 404, such as a 409 while instances are live, isn't asked again. Runs do the same in their own deployments,
  and a run's draft gives the core as `core` and as `base`, the same, as the contract allows.
- Offers send the core as `base` too, and a `core` problem as a `base` one, so a page from before this change still
  finds the core while the API and UI containers are upgraded one after the other.
- Offers carry GraySpace's capabilities with `core`, `core_jobs` and `core_jobs_unavailable_reason`, filled from the
  base names when an older GraySpace wrote only those. Offers name the deployed core `core`, not `base`, and its
  problem is under `core`.
- The page says core: the Core section, Deploy/Configure/Destroy core, the server summary and Deploy everything.
- Values keep their names, as they do in GraySpace until 2.0: core jobs are still `target=base` with kinds such as
  `deploy_base`, and the `base` enclave can't be reused. The builder's own routes are still `/api/grayspace/base/*`.

This was checked against the 1.26.0 OpenAPI document in the GraySpace repository (`openapi/grayspace-v1.json`).

## Runs: A Deployment per Exercise

2026-12-01. Every scenario used to deploy into the one deployment an admin connects, so one exercise's injects could
reach another's, and tearing down left the core behind. Now each **run** of a scenario gets a GraySpace deployment of
its own. GraySpace needed no change: its control plane already creates and removes deployments.

- **The connected deployment is the workbench.** Offers, drafting, validate, save, plan and the Deploy section's trial
  instance stay on it. A run never deploys there.
- **Starting a run** (`POST /api/scenarios/{id}/runs`, a Deployer) saves the draft to the connected deployment, which
  checks it and gives it a version, and records the run with that spec. Its core is the connected deployment's version
  and scope, or the first shipped version at tier1 when none is deployed; the request can name another. Its instance
  takes the enclave's own prefix: nothing else shares the deployment.
- **The run steps** (`RunSteps`, run by the `RunReconciler` background service every `Runs:PollSeconds`, 5 by default,
  and at once when an endpoint wakes it) move each run on, one GraySpace call at a time, so a restart or a GraySpace that
  stops answering only pauses it, and a teardown finishes with nobody on the page:
  1. *Creating*: `POST /api/v1/deployments` at the server's root, with an ID of `r` and three letters or digits and
     the description `Mission Control run {id}`. The ID is recorded first; a taken ID (409) is tried again with
     another, unless the deployment has the run's description, when the create's answer was lost.
  2. *Preparing*: while the new worker starts, GraySpace answers 503, kept as the run's problem. Then
     `PUT /enclaves/{slug}` (enclaves are stored per deployment), `PUT /draft` with the core (as `core` and `base`) and one instance, and
     `POST /deploy`. A rollout already there is the run's own, picked up rather than started again.
  3. *Deploying*: the rollout job, to *Live*.
  4. *Tearing down* (`DELETE /api/scenarios/{id}/runs/{runId}`): a rollout still going is cancelled. While the core is
     deployed or instances are live, `DELETE /core?destroy_instances=true` (`/base` before 1.26; a draft can't remove a core: its null core
     keeps the deployed one), and its last job, the core's, is followed.
  5. *Removing*: `DELETE /api/v1/deployments/{id}`, refused while anything is deployed (then back to 4); 404 is gone
     already. *Removed* keeps the row as the run's record.
- **Failures:** a GraySpace answer that may change is the run's `problem`, tried again. A failed or cancelled rollout,
  or a failed destroy, **halts** the run: `POST .../retry` retries the rollout from the stage it failed at, or starts the
  destroy again; a teardown carries on from a halted run too.
- **The connection** can't be disconnected, or moved to another server, while any run has a deployment on it
  (409 `RUNS_ON_GRAYSPACE`): the steps couldn't tear them down.
- **Table:** `runs`, made at startup in a file from before it, as `memberships` is.
- **Page:** the Runs section of Deploy to GraySpace lists the runs (removed ones on request), starts one with a name and
  a core, polls every 3 s while one moves, opens one for its deployment's address (what GHOSTS takes as its GraySpace
  address), job, hosts and log, and retries or tears it down.

Not yet: As Built relays to Chronicle only for the connected deployment's instance, not a run's; and a run has no
Player view (`player` in the draft).

## A Deployment per Scenario

2026-12-11. Connecting with the server's address used to take GraySpace's default deployment, and was refused when the
server had none. Every scenario then shared that one deployment, so a second scenario met the first one's core and
instances. Now the connection is to the server (`https://host/grayspace`), and nothing is made by connecting:

- **Each scenario has a deployment of its own,** named after the scenario, with the ID `s` and three letters or digits
  and the description `Mission Control scenario {id}`. It is made the first time the scenario asks GraySpace anything
  (opening Deploy to GraySpace does), recorded as the scenario's `GraySpaceDeployment`, and made again if GraySpace no
  longer has it. Offers, drafting, validate, save, plan, the core steps and the trial instance all run there. A new
  deployment's worker is waited for, up to 30 s.
- **Which scenario** a call is for comes from its route (`/api/scenarios/{id}/…`) or, for `/api/grayspace/offers` and
  `/api/grayspace/base/*`, from `?scenario=`. Without one: 400 `SCENARIO_REQUIRED` (offers say so part by part).
- **An execution still has another deployment,** of its own, as before, named after the execution.
- **The connection is only ever the server.** A deployment in the address (`.../deployments/abc`) is dropped at
  connect, and one saved from before is cut back to its server on the next GraySpace call, with no reconnect. Only
  `GraySpace:SharedDeployment=true` (off by default; the API tests and a single simulated deployment use it) lets the
  address name one deployment for every scenario.
- Moving to another server forgets the scenarios' deployments: they were on the old one.

A scenario's deployment has no core until someone deploys one there, so the routes that describe "the deployed core"
are pointed at the one an execution would deploy (the first shipped version, at tier1) while none is deployed:
`GET /capabilities` and `GET /attachment-points` take `?version=&scope=`, and `POST /enclaves/{slug}/validate` takes
`?core=&scope=`. Without them GraySpace answers 409 for the first two, and checks the enclave against no core at all.

With no core deployed, offers are what that version would offer: `capabilities` and `server` alike (its images, roles,
DNS, CAs and ISPs, with no `core` named), its attachment points, and its map from `GET /core/preview?version=&scope=`.
The page's Sites, Hosts, Role Settings, DNS and Certificates and Network Conditions sections fill from them. A core
GraySpace can't match to a shipped version (409, as while one is being deployed) is asked about again by name.

**Draft from scenario always drafts.** A scenario with no Network Segments or Hosts answered gets a small office: one
NAT site with a `lan` segment, a domain controller, a file server and two workstations. `NOTHING_TO_DRAFT` is gone.

**Deploy everything is one GraySpace rollout** (`POST /api/scenarios/{id}/enclave/deploy`, a Deployer). The page used
to run the steps itself (deploy the core, wait, then create the instance), so leaving the page while the core deployed
left a core with no instance. Now the API drafts an empty enclave from the scenario, saves it to GraySpace, writes the
scenario deployment's draft (`PUT /draft`: the core if none is deployed, one instance with the enclave's prefix, and the
Player view) and deploys it (`POST /deploy`). GraySpace carries the rollout through with nobody on the page; its job
and the instance it will build are recorded, and the page follows them whenever it is open. 409 `DEPLOY_BUSY` while a
core job or a rollout is running there; nothing to change answers 200 with a note.

**Nobody fixes an enclave by hand to deploy it.** Before an enclave goes to GraySpace (Deploy everything, Save,
Validate, and an execution), `EnclaveDrafter.Names` makes every site, segment and host name one GraySpace takes
(lowercase letters, digits and hyphens: "IT Network" is `it-network`), with what refers to them following. Deploy
everything and an execution also run `EnclaveDrafter.Repair`: a host whose roles can't run on its image, by the
role's `os_families` and `image_types`, moves to one they can (a domain controller to a VM). Deploy everything then has
GraySpace validate the enclave and stops with 422 `ENCLAVE_INVALID` and the findings, before anything is built, when
GraySpace still can't build it. The drafter itself now keeps servers off the desktop image and respects `image_types`.

**Player view.** A scenario has one unless the box at the top of the page (Create a Player view, ticked by default;
`GET/PUT /api/scenarios/{id}/enclave/player`) is cleared. A deployment Mission Control makes for it, the scenario's or
an execution's, is made with GraySpace's Player option (`options.player`), and its draft carries a view named after
the scenario or execution with one team, Participants, that sees every site and host of the enclave instance
(`assign: enclave:<prefix>`) and none of the core's. A GraySpace that refuses the option (no Crucible connection) still
deploys the network, with no view; Deploy everything says why.

**Router password.** A core's preflight fails unless its deployment has a `router_password` (the root password of the
core's containers) or the GraySpace site sets `TF_VAR_router_password`. An admin gives one with the address and token
(`routerPassword` on `PUT /api/grayspace`, 5 characters or more, no control characters). It is saved with the token,
never sent back (the status says only whether one is saved), and goes with every `POST /api/v1/deployments`: each
scenario's and each execution's. Left out on a reconnect to the same server, the saved one is kept. A deployment made
before a change keeps the password it was made with.

Checked against contract 1.35.0 (`openapi/grayspace-v1.json`): every route, query and body Mission Control sends is in
it, and 1.27 to 1.35 only added to what it uses.

Not yet: nothing removes a scenario's deployment (scenarios aren't deleted either); remove it in GraySpace.
