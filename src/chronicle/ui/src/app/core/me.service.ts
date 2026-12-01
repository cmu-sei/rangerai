import { Injectable, inject, signal } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { apiUrl } from './address';

/** How people sign in, as the API's Authorization:Mode says. */
export type AuthMode = 'None' | 'Local' | 'Keycloak';

/** Who is signed in. User is null without a login configured. */
export interface Me {
  user: string | null;
  /** Signed in (with Keycloak or a Local user), so there's a session to sign out of. */
  signedIn: boolean;
  /** None, Local or Keycloak. An older API leaves it out. */
  mode?: AuthMode;
  /** The person's Crucible roles: Administrator, Content Developer, Range Operator, Integration. */
  roles?: string[];
  /** What they may do. Empty for now. */
  permissions?: string[];
}

/** The header the API puts on a 401 for want of a session: Local or Keycloak. */
export const AUTH_MODE_HEADER = 'X-Auth-Mode';

/** Who is at the keyboard, read once before the app renders. Null if the API can't say. */
@Injectable({ providedIn: 'root' })
export class MeService {
  private readonly http = inject(HttpClient);
  readonly me = signal<Me | null>(null);

  /**
   * Run by the app initializer, so nothing renders until it's known who is signed in. Without a Keycloak session the
   * sign-in interceptor is already on its way to Keycloak, so this never settles and the page never shows. Without a
   * Local session the app starts signed out, and the sign-in guard shows the sign-in form. Any other failure lets the
   * app start, and its pages say what's wrong.
   */
  load(): Promise<void> {
    return firstValueFrom(this.http.get<Me>(apiUrl('me'))).then(
      me => this.me.set(me),
      (error: unknown) => {
        if (error instanceof HttpErrorResponse && error.status === 401) {
          if (error.headers.get(AUTH_MODE_HEADER) !== 'Local') return new Promise<void>(() => {});
          this.me.set({ user: null, signedIn: false, mode: 'Local', roles: [], permissions: [] });
          return undefined;
        }
        this.me.set(null);
        return undefined;
      }
    );
  }
}
