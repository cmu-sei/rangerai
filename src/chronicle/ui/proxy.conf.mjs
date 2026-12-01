// The dev server's proxy: <base>/api (WebSockets included) goes to the API, with the prefix kept, as the ingress does.
// CHRONICLE_BASE_PATH (e.g. /chronicle) runs the app under a path, with the API's PathBase set to the same;
// CHRONICLE_API_URL is where the API listens (default http://localhost:5285).
const base = (process.env.CHRONICLE_BASE_PATH ?? '').trim().replace(/^\/+|\/+$/g, '');

export default {
  [`${base ? `/${base}` : ''}/api`]: {
    target: process.env.CHRONICLE_API_URL || 'http://localhost:5285',
    secure: false,
    ws: true
  }
};
