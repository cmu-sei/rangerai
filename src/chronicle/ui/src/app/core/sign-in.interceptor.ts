import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { InjectionToken, inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { tap } from 'rxjs';
import { apiUrl, inAppPath } from './address';
import { AUTH_MODE_HEADER, MeService } from './me.service';

/** Where the browser goes to sign in with Keycloak, coming back to returnUrl (a path inside the app). */
export function signInUrl(returnUrl = inAppPath()): string {
  return apiUrl(`auth/login?returnUrl=${encodeURIComponent(returnUrl)}`);
}

/** The sign-in form's path, in Local mode. */
export const LOGIN_PATH = '/login';

/** A path on this site to go back to after signing in, or the list: never another site, and never the form itself. */
export function returnPath(returnUrl: string | null | undefined): string {
  if (!returnUrl || !returnUrl.startsWith('/') || returnUrl.startsWith('//') || returnUrl.startsWith('/\\')) return '/';
  return returnUrl === LOGIN_PATH || returnUrl.startsWith(`${LOGIN_PATH}?`) || returnUrl.startsWith(`${LOGIN_PATH}/`) ? '/' : returnUrl;
}

/**
 * Sends the person to sign in: Keycloak's page (leaving the app, once, however many calls fail on the way), or in Local
 * mode the app's own form, coming back to the page they were on.
 */
export const SIGN_IN = new InjectionToken<(mode?: string | null) => void>('SIGN_IN', {
  providedIn: 'root',
  factory: () => {
    const router = inject(Router);
    let leaving = false;
    return (mode?: string | null) => {
      if (mode === 'Local') {
        // Before the first navigation, the sign-in guard sends the person to the form; on it already, stay put.
        if (!router.navigated || router.url.split('?')[0] === LOGIN_PATH) return;
        void router.navigate([LOGIN_PATH], { queryParams: { returnUrl: router.url } });
        return;
      }
      if (leaving) return;
      leaving = true;
      location.assign(signInUrl());
    };
  }
});

/**
 * The API answers 401 when there's no session (or it ran out): send the person to sign in and back to the page they were
 * on. A refused sign-in or password change (under /api/auth/) is the form's to show, not a reason to leave.
 */
export const signInInterceptor: HttpInterceptorFn = (req, next) => {
  const signIn = inject(SIGN_IN);
  const me = inject(MeService);
  return next(req).pipe(
    tap({
      error: (error: unknown) => {
        if (error instanceof HttpErrorResponse && error.status === 401 && req.url.startsWith(apiUrl('')) && !req.url.startsWith(apiUrl('auth/')))
          signIn(error.headers.get(AUTH_MODE_HEADER) ?? me.me()?.mode);
      }
    })
  );
};

/** In Local mode, a signed-out person sees the sign-in form first, then the page they asked for. */
export const signedInGuard: CanActivateFn = (_route, state) => {
  const me = inject(MeService).me();
  return me?.mode === 'Local' && !me.signedIn
    ? inject(Router).createUrlTree([LOGIN_PATH], { queryParams: { returnUrl: state.url } })
    : true;
};

/** A page for those with <permission>, as /api/me lists them; anyone else goes to the list. The API decides regardless. */
export function permittedGuard(permission: string): CanActivateFn {
  return () => (inject(MeService).me()?.permissions ?? []).includes(permission) || inject(Router).createUrlTree(['/']);
}
