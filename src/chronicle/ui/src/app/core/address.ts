/**
 * Every address the UI asks for, resolved against <base href>, the only place the app's path lives (see
 * crucible-development's design-specs/dotnet/path-base.md). At the root 'api/me' is '/api/me'; under /chronicle it's
 * '/chronicle/api/me'. Nothing else in the UI writes an address that starts with '/'.
 */

/** A path inside the app (no leading slash needed) as an absolute path under the base: 'api/me' -> '/chronicle/api/me'. */
export function appUrl(path: string, base: string = document.baseURI): string {
  const url = new URL(path.replace(/^\/+/, ''), base);
  return url.pathname + url.search + url.hash;
}

/** An API address: apiUrl('chronicles/x') -> '/chronicle/api/chronicles/x'. */
export function apiUrl(path: string, base: string = document.baseURI): string {
  return appUrl(`api/${path.replace(/^\/+/, '')}`, base);
}

/** A WebSocket address on this origin, under the base: ws:// for http, wss:// for https. */
export function wsUrl(path: string, base: string = document.baseURI): string {
  const url = new URL(path.replace(/^\/+/, ''), base);
  url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
  return url.href;
}

/**
 * Where the browser is, as a path inside the app (what the API's returnUrl takes): under /chronicle,
 * '/chronicle/events/x?audience=excon' -> '/events/x?audience=excon'.
 */
export function inAppPath(base: string = document.baseURI, href: string = location.href): string {
  const root = new URL(base).pathname.replace(/\/?$/, '/');
  const here = new URL(href);
  const path = here.pathname.startsWith(root) ? here.pathname.slice(root.length - 1) : here.pathname;
  return (path || '/') + here.search;
}
