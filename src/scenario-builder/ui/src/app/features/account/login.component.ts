import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { TopBarComponent } from '../../shared/components/top-bar/top-bar.component';
import { MeService } from '../../core/services/me.service';
import { returnPath, signInUrl } from '../../core/services/sign-in.interceptor';
import { apiUrl, appUrl } from '../../core/services/address';

/** The location, as a seam for tests: signing in reloads the app on the page the person asked for. */
export const reload = { to: (url: string) => location.assign(url) };

/**
 * /login — Local mode's sign-in form. A username and password for the API's session cookie, then back to returnUrl with
 * the app loaded afresh. In the other modes there's nothing to fill in: Keycloak has its own page, and None no sign-in.
 */
@Component({
  selector: 'app-login',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TopBarComponent],
  template: `
    <app-top-bar />
    <section class="card">
      <h1>Sign in</h1>
      <p class="sub">to Scenario Builder</p>
      <form (submit)="$event.preventDefault(); submit()">
        <label>Username
          <input class="sb-field" name="username" autocomplete="username" required [value]="username()"
            (input)="username.set($any($event.target).value)" />
        </label>
        <label>Password
          <input class="sb-field" name="password" type="password" autocomplete="current-password" required [value]="password()"
            (input)="password.set($any($event.target).value)" />
        </label>
        @if (error(); as error) {
          <p class="error" role="alert">{{ error }}</p>
        }
        <div class="actions">
          <button class="sb-button primary" type="submit" [disabled]="busy() || !username().trim() || !password()">
            {{ busy() ? 'Signing in…' : 'Sign in' }}
          </button>
        </div>
      </form>
    </section>`,
  styleUrl: './account.scss'
})
export class LoginComponent implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly me = inject(MeService).me;

  readonly returnUrl = input<string | undefined>();
  protected readonly username = signal('');
  protected readonly password = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  ngOnInit(): void {
    const me = this.me();
    const target = returnPath(this.returnUrl());
    if (me?.mode === 'Keycloak') reload.to(signInUrl(target));
    else if (me?.mode === 'None' || (me?.mode === 'Local' && me.signedIn)) void this.router.navigateByUrl(target);
  }

  protected async submit(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    try {
      await firstValueFrom(this.http.post(apiUrl('auth/login'), { username: this.username().trim(), password: this.password() }));
      reload.to(appUrl(returnPath(this.returnUrl())));
    } catch (error: unknown) {
      this.password.set('');
      this.error.set(
        error instanceof HttpErrorResponse && error.status === 401
          ? "That username and password didn't sign you in. After too many tries, wait a while before trying again."
          : 'Scenario Builder couldn’t sign you in just now. Try again in a moment.'
      );
    } finally {
      this.busy.set(false);
    }
  }
}
