/**
 * Every address the UI asks for, resolved against <base href>. That is where the app's path lives (/ at build time;
 * the image's entrypoint rewrites it from APP_BASEHREF), so the same build works at / and under /scenario-builder/.
 * Nothing else in the app writes an address that starts with /. See design-specs/dotnet/path-base.md.
 */

/** A path inside the app as an address on this site: 'api/me' is '/scenario-builder/api/me' under /scenario-builder/. */
export function appUrl(path: string, base: string = document.baseURI): string {
  const url = new URL(path.replace(/^\/+/, ''), base);
  return url.pathname + url.search + url.hash;
}

/** The API's address for a path under /api: apiUrl('me') is '/scenario-builder/api/me'. apiUrl('') ends in 'api/'. */
export function apiUrl(path: string, base: string = document.baseURI): string {
  return appUrl(`api/${path.replace(/^\/+/, '')}`, base);
}

/** A WebSocket address under the app: http becomes ws, https wss. */
export function wsUrl(path: string, base: string = document.baseURI): string {
  const url = new URL(path.replace(/^\/+/, ''), base);
  url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
  return url.href;
}

/** The app's root as a full address, without a trailing slash: 'http://host/scenario-builder'. The agent adds /api to it. */
export function appRoot(base: string = document.baseURI): string {
  return new URL('.', base).href.replace(/\/+$/, '');
}

/** Where the person is, as a path inside the app (the base taken off): '/scenario-builder/scenarios/3' is '/scenarios/3'. */
export function inAppPath(href: string = location.href, base: string = document.baseURI): string {
  const url = new URL(href);
  const root = new URL('.', base).pathname;
  const path = url.pathname.startsWith(root) ? url.pathname.slice(root.length - 1) : url.pathname;
  return (path || '/') + url.search;
}
