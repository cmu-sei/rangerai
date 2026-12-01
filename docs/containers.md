# Container Images

Chronicle and Scenario Builder each ship as two images: an API and a UI. GitHub Actions builds them and publishes
them to Docker Hub.

| Image | What it is | Port | Health check |
|---|---|---|---|
| `dustinupdyke/chronicle-api` | Chronicle's API | 8080 | `/health` |
| `dustinupdyke/chronicle-ui` | Chronicle's web pages | 8080 | `/` |
| `dustinupdyke/scenario-builder-api` | Scenario Builder's API | 8080 | `/api/version` |
| `dustinupdyke/scenario-builder-ui` | Scenario Builder's web pages, with its agent | 8080 | `/` |

## Which tag do I pull?

| Tag | Where it comes from | Use it for |
|---|---|---|
| `1.2.3` | The GitHub release `v1.2.3` | Deployments. It never changes. |
| `1.2` and `1` | The newest release in that line | Following fixes without choosing each version |
| `master` | The newest commit on `master` | Trying what's coming. It changes all the time. |

There is no `latest` tag, so that nobody runs an unknown version by accident.

The images are built for both `linux/amd64` and `linux/arm64`. Docker picks the right one for the machine that
pulls it.

## How the builds run

The workflows are `.github/workflows/chronicle.yml` and `.github/workflows/scenario-builder.yml`. Both use Crucible's
shared [docker-build workflow](https://github.com/cmu-sei/Crucible-Github-Actions), like the other Crucible apps.

| Event | What happens |
|---|---|
| A pull request that changes the app | The images are built and started once to check that they come up. Nothing is published. |
| A push to `master` that changes the app | The same check, then the images are published as `master`. |
| A published release | The images are built with the release's version and published as `1.2.3`, `1.2` and `1`. |

Scenario Builder's images are rebuilt when Chronicle's shared libraries change, because Scenario Builder includes
them.

**What the repository needs.**

- Two Actions secrets, `DOCKERHUB_USERNAME` and `DOCKERHUB_TOKEN`: a Docker Hub account, and an access token for it
  with read and write rights. Without them, pull requests still build, but publishing fails.
- The images go to that account's namespace, `dustinupdyke` by default. To publish somewhere else, set the repository
  variable `DOCKERHUB_NAMESPACE`, for example to `cmusei`.

## Running them

Each API keeps everything it stores in `/data`: its SQLite database, and the keys that sign people's sessions.
**Mount a volume there.** Without one, every restart loses the records or scenarios, and signs everyone out.

**The UI and its API must share one address.** The browser keeps the sign-in cookie for one origin, and each UI
calls `/api` on its own origin. So whatever is in front (an ingress, a reverse proxy) sends `/api` to the API and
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

**Example: environment for Scenario Builder's API,** with Keycloak, publishing to Chronicle:

```bash
Authorization__Mode=Keycloak
Authorization__Authority=https://keycloak.example.org/realms/crucible
Chronicle__Url=http://chronicle-api:8080
Chronicle__UiUrl=https://chronicle.example.org
Chronicle__Token__ClientId=scenario-builder.service
Chronicle__Token__ClientSecret=<the client's secret>
```

Sign-in settings for every mode are on [Signing In](authentication.md).

## Settings the images set for you

| Setting | Value | Why |
|---|---|---|
| `ASPNETCORE_HTTP_PORTS` | `8080` | The port the API listens on |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `true` | Trust the proxy's `X-Forwarded-Proto` and `X-Forwarded-Host` |
| `ConnectionStrings__Chronicle` or `ConnectionStrings__Builder` | `Data Source=/data/<app>.db` | The database on the volume |
| `DataProtection__KeysPath` | `/data/keys` | Session keys on the volume, so sign-ins survive a restart |

Each one can be overridden like any other setting. If you run more than one copy of an API, give them a shared
`/data`. Several copies of a SQLite database don't stay in step, so in practice run one copy of each API.

## Building one yourself

Every image builds from the repository root:

```bash
docker build -f src/chronicle/Chronicle.Api/Dockerfile -t chronicle-api .
docker build -f src/chronicle/ui/Dockerfile -t chronicle-ui .
docker build -f src/scenario-builder/api/ScenarioBuilder.Api/Dockerfile -t scenario-builder-api .
docker build -f src/scenario-builder/ui/Dockerfile -t scenario-builder-ui .
```
