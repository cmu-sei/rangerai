// The dev server's proxy: the API is on the same origin as the UI, under <base>/api, so the session cookie reaches
// it. MISSION_CONTROL_BASE_PATH (e.g. /mission-control) serves the app under a path, as the API's PathBase does;
// the prefix is kept on the way to the API. MISSION_CONTROL_API_URL is where the API runs (default :5280).
const base = (process.env.MISSION_CONTROL_BASE_PATH ?? '').trim().replace(/^\/+|\/+$/g, '');
const prefix = base ? `/${base}` : '';

export default {
  [`${prefix}/api`]: {
    target: process.env.MISSION_CONTROL_API_URL || 'http://localhost:5280',
    secure: false,
    ws: true
  }
};
