# Local Development

The repository includes a devcontainer and an [Aspire](https://aspire.dev) AppHost that starts every service together.

## Start Everything

1. Open the repository in its devcontainer.
2. Install `node_modules` in `src/chronicle/ui` and Mission Control's in `src/mission-control/ui` and `src/mission-control/agent`. On the devcontainer's mount, `npm install` can fail with `ENOTDIR`; the [Mission Control README](https://github.com/cmu-sei/rangerai/blob/master/src/mission-control/README.md) shows the workaround.
3. Press **F5** in VS Code ("Aspire: RangerAI (all services)"), or run `aspire run` from the repository root.
4. Watch logs and status in the Aspire dashboard at <http://localhost:15180>.

| Service | URL | What |
|---|---|---|
| `chronicle-api` | <http://localhost:5285> | Chronicle API: publish and subscribe to Chronicles (Swagger at `/swagger`) |
| `chronicle-ui` | <http://localhost:4320> | Chronicle Angular UI: lists events and opens each one (proxies `/api` to :5285) |
| `mission-control-api` | <http://localhost:5280> | Mission Control .NET API |
| `mission-control-ui` | <http://localhost:4310> | Mission Control Angular UI (proxies `/api` to :5280) |

Ollama and the stand-in `fake` model server (:5299) are started separately; AWS Bedrock needs only credentials. See [Mission Control › Models](mission-control/index.md#models).

## Tests

```bash
dotnet test src/RangerAI.slnx
```

The Chronicle tests also check that the generated JSON Schemas and the sample in `src/chronicle` are current. After
changing a Chronicle type, regenerate them with `CHRONICLE_UPDATE=1 dotnet test src/chronicle/Chronicle.Tests` and
review the diff.

## Adding a Project

New parts are added to the AppHost in `src/apphost`. See its [README](https://github.com/cmu-sei/rangerai/blob/master/src/apphost/README.md) for .NET, Node and Python projects.

## These Docs

The site is built with [Material for MkDocs](https://squidfunk.github.io/mkdocs-material/). Run `mkdocs serve` from the repository root to preview it at <http://localhost:8000>. See [contributing.md](https://github.com/cmu-sei/rangerai/blob/master/contributing.md).
