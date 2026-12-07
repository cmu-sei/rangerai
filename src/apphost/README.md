# RangerAI.AppHost

The [Aspire](https://aspire.dev) AppHost for local development. Press **F5** in VS Code
("Aspire: RangerAI (all services)") or run `aspire run` from the repo root to start everything,
then watch logs and status in the Aspire dashboard (http://localhost:15180).

| Resource | URL | What |
|---|---|---|
| `chronicle-api` | http://localhost:5285 | Chronicle API: publish and subscribe to Chronicles (Swagger at `/swagger`) |
| `chronicle-ui` | http://localhost:4320 | Chronicle Angular UI: lists events and opens each one (proxies `/api` to :5285) |
| `scenario-builder-api` | http://localhost:5280 | Mission Control .NET API |
| `scenario-builder-ui` | http://localhost:4310 | Mission Control Angular UI (proxies `/api` to :5280) |
| `scenario-builder-fake-model` | http://localhost:5299 | Stand-in model server (the API's `fake` model) |

The UIs expect `node_modules` already installed in `chronicle/ui`, `scenario-builder/ui` and `scenario-builder/agent`
(see the Mission Control README, `src/scenario-builder/README.md`). Ollama and LiteLLM are still started separately.

## Adding a project

- **.NET:** `builder.AddDotnetProject("name", "../path/To/Your.csproj")` in `AppHost.cs`, by path; no
  `<ProjectReference>` is needed. For a launch profile, add `options => options.LaunchProfileName = "http"`.
- **Node/npm:** `builder.AddJavaScriptApp("name", "../path", "script")` or `AddNodeApp(...)`.
- **Python:** add the `Aspire.Hosting.Python` package and use `AddPythonApp` / `AddUvicornApp`.

Keep the `Aspire.Hosting.*` package versions in step with the Aspire CLI version in
`.devcontainer/scripts/postcreate.sh`: since Aspire 17 the AppHost takes its dashboard and DCP from the installed CLI.
