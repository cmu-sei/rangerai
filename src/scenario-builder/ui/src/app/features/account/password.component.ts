import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { TopBarComponent } from '../../shared/components/top-bar/top-bar.component';
import { MeService } from '../../core/services/me.service';
import { apiUrl } from '../../core/services/address';

/** /password — a Local mode user changes their own password. */
@Component({
  selector: 'app-password',
  standalone: true,
  imports: [RouterLink, TopBarComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-top-bar />
    <section class="card">
      <h1>Change password</h1>
      @if (local()) {
        <p class="sub">for {{ user() }}</p>
        <form (submit)="$event.preventDefault(); submit()">
          <label>Current password
            <input class="sb-field" name="current" type="password" autocomplete="current-password" [value]="current()"
              (input)="current.set($any($event.target).value)" />
          </label>
          <label>New password
            <input class="sb-field" name="next" type="password" autocomplete="new-password" [value]="next()"
              (input)="next.set($any($event.target).value)" />
          </label>
          <label>New password again
            <input class="sb-field" name="again" type="password" autocomplete="new-password" [value]="again()"
              (input)="again.set($any($event.target).value)" />
          </label>
          @if (error(); as error) {
            <p class="error" role="alert">{{ error }}</p>
          }
          @if (done()) {
            <p class="done" role="status">Your password is changed.</p>
          }
          <div class="actions">
            <button class="sb-button primary" type="submit" [disabled]="busy() || !current() || !next() || next() !== again()">Change password</button>
            <a class="back" routerLink="/">Back to scenarios</a>
          </div>
        </form>
      } @else {
        <p class="sub">Passwords are for Local sign-in. This Scenario Builder signs people in another way.</p>
        <a class="back" routerLink="/">Back to scenarios</a>
      }
    </section>`,
  styleUrl: './account.scss'
})
export class PasswordComponent {
  private readonly http = inject(HttpClient);
  private readonly me = inject(MeService).me;

  protected readonly local = computed(() => this.me()?.mode === 'Local' && !!this.me()?.signedIn);
  protected readonly user = computed(() => this.me()?.user ?? '');
  protected readonly current = signal('');
  protected readonly next = signal('');
  protected readonly again = signal('');
  protected readonly busy = signal(false);
  protected readonly done = signal(false);
  protected readonly error = signal<string | null>(null);

  protected async submit(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set(null);
    this.done.set(false);
    try {
      await firstValueFrom(this.http.post(apiUrl('auth/password'), { currentPassword: this.current(), newPassword: this.next() }));
      this.current.set('');
      this.next.set('');
      this.again.set('');
      this.done.set(true);
    } catch (error: unknown) {
      const detail = error instanceof HttpErrorResponse ? (error.error as { detail?: string; message?: string } | null) : null;
      this.error.set(detail?.detail ?? detail?.message ?? 'Scenario Builder couldn’t change your password just now. Try again in a moment.');
    } finally {
      this.busy.set(false);
    }
  }
}
