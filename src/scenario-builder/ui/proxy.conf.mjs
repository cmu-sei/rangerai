// The dev server's proxy: the API is on the same origin as the UI, under <base>/api, so the session cookie reaches
// it. SCENARIO_BUILDER_BASE_PATH (e.g. /scenario-builder) serves the app under a path, as the API's PathBase does;
// the prefix is kept on the way to the API. SCENARIO_BUILDER_API_URL is where the API runs (default :5280).
const base = (process.env.SCENARIO_BUILDER_BASE_PATH ?? '').trim().replace(/^\/+|\/+$/g, '');
const prefix = base ? `/${base}` : '';

export default {
  [`${prefix}/api`]: {
    target: process.env.SCENARIO_BUILDER_API_URL || 'http://localhost:5280',
    secure: false,
    ws: true
  }
};
