# Container Images

Chronicle and Mission Control each ship as two images: an API and a UI. GitHub Actions builds them and publishes
them to Docker Hub, and to GHCR under the same names and tags (`ghcr.io/cmu-sei/rangerai/<name>`, for example
`ghcr.io/cmu-sei/rangerai/chronicle-api`).

| Image | What it is | Port | Health check |
|---|---|---|---|
| `cmusei/chronicle-api` | Chronicle's API | 8080 | `/health` |
| `cmusei/chronicle-ui` | Chronicle's web pages | 8080 | `/` |
| `cmusei/mission-control-api` | Mission Control's API | 8080 | `/api/version` |
| `cmusei/mission-control-ui` | Mission Control's web pages, with its agent | 8080 | `/` |

## Which tag do I pull?

| Tag | Where it comes from | Use it for |
|---|---|---|
| `1.2.3` | The GitHub release `v1.2.3` | Deployments. It doesn't change after the release. |
| The version in the code, for example `0.1.0` | The newest commit on `master`, under the version in the API's `.csproj` | Pinning a version between releases. It follows `master` until the version in the code changes. |
| `1.2` and `1` | The newest release in that line | Following fixes without choosing each version |
| `master` | The newest commit on `master` | Trying what's coming. It changes all the time. |

There is no `latest` tag, so that nobody runs an unknown version by accident.

The images are built for both `linux/amd64` and `linux/arm64`. Docker picks the right one for the machine that
pulls it.

## How the builds run

There is one workflow for each image, in `.github/workflows`: `missioncontrol-api.yml`, `missioncontrol-ui.yml`,
`chronicle-api.yml` and `chronicle-ui.yml`. Each uses Crucible's
shared [docker-build workflow](https://github.com/cmu-sei/Crucible-Github-Actions), like the other Crucible apps.

| Event | What happens |
|---|---|
| A pull request to `master` that changes the image's source | The image is built and started once to check that it comes up. Nothing is published. |
| A push to `master` that changes the image's source | The same check, then the image is published as `master` and as the version in the code. |
| A published release | The images are built with the release's version and published as `1.2.3`, `1.2` and `1`. |

Mission Control's API image is rebuilt when Chronicle's shared libraries change, because it includes them.

**What the repository needs.**

- Two Actions secrets, `DOCKERHUB_USERNAME` and `DOCKERHUB_PASSWORD`: a Docker Hub account that can push to the
  `cmusei` namespace, and its password or an access token with read and write rights. Without them, pull requests
  still build, but publishing fails.

## Running them

Each API keeps everything it stores in `/data`: its SQLite database, and the keys that sign people's sessions.
**Mount a volume there.** Without one, every restart loses the records or scenarios, and signs everyone out.

**The UI and its API must share one address.** The browser keeps the sign-in cookie for one origin, and each UI
calls `api/` under its own address. So whatever is in front (an ingress, a reverse proxy) sends `/api` to the API and
everything else to the UI:

```text
https://chronicle.example.org/api/...   ->  chronicle-api:8080
https://chronicle.example.org/...       ->  chronicle-ui:8080
```

The proxy must also pass WebSockets through on `/api`, because Chronicle's live view and stream use them. The APIs
trust the proxy's `X-Forwarded-*` headers (`ASPNETCORE_FORWARDEDHEADERS_ENABLED` is set in the image), so the
Keycloak sign-in builds its return address with the public `https://` address.

**Example: Kubernetes ingress for Chronicle.**

```yaml
apiVersion: networking.k8s.io/v1
kind: Ingress
metadata:
  name: chronicle
spec:
  rules:
    - host: chronicle.example.org
      http:
        paths:
          - path: /api
            pathType: Prefix
            backend:
              service: { name: chronicle-api, port: { number: 8080 } }
          - path: /
            pathType: Prefix
            backend:
              service: { name: chronicle-ui, port: { number: 8080 } }
```

**Example: environment for Mission Control's API,** with Keycloak, publishing to Chronicle:

```bash
Authorization__Mode=Keycloak
Authorization__Authority=https://keycloak.example.org/realms/crucible
Chronicle__Url=http://chronicle-api:8080
Chronicle__UiUrl=https://chronicle.example.org
Chronicle__Token__ClientId=mission-control.service
Chronicle__Token__ClientSecret=<the client's secret>
```

Sign-in settings for every mode are on [Signing In](authentication.md).

## Running under a path

Usually each app gets its own host name: `https://chronicle.example.org/`. It can instead share one host with other
apps, each under its own path: `https://range.example.org/chronicle/` and `https://range.example.org/mission-control/`.
The same images do both; nothing is rebuilt.

Think of the path as the app's street address on a shared street. Three things need to know it:

| Who | Setting | Example | What it does |
|---|---|---|---|
| The API | `PathBase` | `/chronicle` | The API answers under `/chronicle/api/...`, puts its sign-in cookie on `/chronicle` only, and sends people back to `/chronicle/...` after signing in or out. |
| The UI image | `APP_BASEHREF` | `/chronicle` | When the container starts, the page is rewritten to load everything from `/chronicle/`, and the files are served there. |
| The ingress | its paths | `/chronicle/api`, `/chronicle` | Sends `/chronicle/api/...` to the API and the rest of `/chronicle/...` to the UI. |

Rules of thumb:

- **Use the same path for an app's UI and its API.** The UI is at `/chronicle/`, its API at `/chronicle/api/`.
- **Write it any way:** `chronicle`, `/chronicle` and `/chronicle/` all mean the same. Leave both settings empty for
  an app at the root of its own host.
- **The ingress keeps the prefix.** It passes `/chronicle/api/me` to the API as `/chronicle/api/me`, not as
  `/api/me`. Don't use a rewrite or "strip prefix" rule. This is how Crucible's Helm charts route the other apps.
- **Addresses in settings include the path.** The app switcher's entries (`Apps:0:Url`, `Apps:1:Url`, ...) and
  Mission Control's link to Chronicle (`Chronicle:UiUrl`) are written in settings, so write them with the path:
  `https://range.example.org/chronicle`. Mission Control's `Chronicle:Url` (how its API reaches Chronicle's API)
  includes the path too: `http://chronicle-api:8080/chronicle`.
- **Keycloak's redirect URIs include the path:** `https://range.example.org/chronicle/api/auth/callback`. See
  [Signing In](authentication.md#keycloak-checklist).

**Example: Kubernetes ingress for both apps on one host.**

```yaml
apiVersion: networking.k8s.io/v1
kind: Ingress
metadata:
  name: ranger
spec:
  rules:
    - host: range.example.org
      http:
        paths:
          - path: /chronicle/api
            pathType: Prefix
            backend:
              service: { name: chronicle-api, port: { number: 8080 } }
          - path: /chronicle
            pathType: Prefix
            backend:
              service: { name: chronicle-ui, port: { number: 8080 } }
          - path: /mission-control/api
            pathType: Prefix
            backend:
              service: { name: mission-control-api, port: { number: 8080 } }
          - path: /mission-control
            pathType: Prefix
            backend:
              service: { name: mission-control-ui, port: { number: 8080 } }
```

And the settings that go with it:

```bash
# chronicle-api
PathBase=/chronicle
Apps__0__Id=chronicle
Apps__0__Name=Chronicle
Apps__0__Url=https://range.example.org/chronicle
Apps__1__Id=mission-control
Apps__1__Name=Mission Control
Apps__1__Url=https://range.example.org/mission-control

# chronicle-ui
APP_BASEHREF=/chronicle

# mission-control-api
PathBase=/mission-control
Chronicle__Url=http://chronicle-api:8080/chronicle
Chronicle__UiUrl=https://range.example.org/chronicle
# (and the same Apps__* list as Chronicle's)

# mission-control-ui
APP_BASEHREF=/mission-control
```

The health checks stay where they are: the API also answers at its root (`/health`, `/api/version`), so probes
don't need the path.

**Trying it on your machine.** Each UI's dev server takes a path too: start the API with `PathBase=/chronicle`, then
`CHRONICLE_BASE_PATH=/chronicle npm start` in `src/chronicle/ui` and open `http://localhost:4320/chronicle/`. For
Mission Control it's `MISSION_CONTROL_BASE_PATH=/mission-control`. If the API isn't on its usual port, set
`CHRONICLE_API_URL` or `MISSION_CONTROL_API_URL` to where it is.

## Settings the images set for you

| Setting | Value | Why |
|---|---|---|
| `ASPNETCORE_HTTP_PORTS` | `8080` | The port the API listens on |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` | Trust the proxy's `X-Forwarded-Proto` and `X-Forwarded-Host` |
| `PathBase` (API) and `APP_BASEHREF` (UI) | empty | The app's path when it shares a host; see [Running under a path](#running-under-a-path) |
| `ConnectionStrings__Chronicle` or `ConnectionStrings__Builder` | `Data Source=/data/<app>.db` | The database on the volume |
| `DataProtection__KeysPath` | `/data/keys` | Session keys on the volume, so sign-ins survive a restart |

Each one can be overridden like any other setting. If you run more than one copy of an API, give them a shared
`/data`. Several copies of a SQLite database don't stay in step, so in practice run one copy of each API.

## Building one yourself

Every image builds from the repository root:

```bash
docker build -f src/chronicle/Chronicle.Api/Dockerfile -t chronicle-api .
docker build -f src/chronicle/ui/Dockerfile -t chronicle-ui .
docker build -f src/mission-control/api/MissionControl.Api/Dockerfile -t mission-control-api .
docker build -f src/mission-control/ui/Dockerfile -t mission-control-ui .
```
