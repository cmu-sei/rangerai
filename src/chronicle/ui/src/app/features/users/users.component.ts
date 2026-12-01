import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { ChronicleApiService, errorMessage } from '../../core/chronicle-api.service';
import { LocalUser, ROLES } from '../../core/chronicle.model';

/**
 * /users — Local mode's users, for Administrators: add a user, give and take roles, disable and enable, and set a
 * password (which unlocks the user and signs them out). There is always an enabled Administrator left; the API says so
 * when a change would leave none.
 */
@Component({
  selector: 'app-users',
  standalone: true,
  imports: [DatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="sheet">
      <header class="head">
        <h2>Users</h2>
        <p class="sub">The people who sign in to this Chronicle with a password.</p>
      </header>

      @if (error(); as error) {
        <p class="error" role="alert">{{ error }}</p>
      }
      @if (notice(); as notice) {
        <p class="notice" role="status">{{ notice }}</p>
      }

      <form class="add" (submit)="$event.preventDefault(); add()" aria-label="Add a user">
        <input class="ch-field" name="username" placeholder="Username" aria-label="Username" [value]="username()" (input)="username.set($any($event.target).value)" />
        <input class="ch-field" name="displayName" placeholder="Name (optional)" aria-label="Name" [value]="displayName()" (input)="displayName.set($any($event.target).value)" />
        <input class="ch-field" name="password" type="password" autocomplete="new-password" placeholder="Password" aria-label="Password" [value]="password()"
          (input)="password.set($any($event.target).value)" />
        <button class="primary" type="submit" [disabled]="!username().trim() || !password()">Add user</button>
      </form>

      <div class="grid">
        <table>
          <thead>
            <tr><th>User</th><th>Roles</th><th>Last signed in</th><th class="actions"><span class="visually-hidden">Actions</span></th></tr>
          </thead>
          <tbody>
            @for (user of users(); track user.username) {
              <tr [attr.data-user]="user.username" [class.disabled]="user.disabled">
                <td class="name">
                  <span class="title">{{ user.username }}</span>
                  @if (user.displayName) { <span class="meta">{{ user.displayName }}</span> }
                  @if (user.disabled) { <span class="pill">Disabled</span> }
                  @if (user.lockedOut) { <span class="pill">Locked out</span> }
                </td>
                <td class="roles">
                  @for (role of roles; track role) {
                    <label class="role">
                      <input type="checkbox" [checked]="user.roles.includes(role)" (change)="toggleRole(user, role, $any($event.target).checked)" />
                      {{ role }}
                    </label>
                  }
                </td>
                <td class="meta">{{ user.lastSignInAt ? (user.lastSignInAt | date: 'MMM d, y, HH:mm') : 'Never' }}</td>
                <td class="actions">
                  <button class="ghost" type="button" (click)="setDisabled(user, !user.disabled)">{{ user.disabled ? 'Enable' : 'Disable' }}</button>
                  <button class="ghost" type="button" (click)="reset(user)">Set password</button>
                </td>
              </tr>
            }
          </tbody>
        </table>
      </div>
    </section>`,
  styles: [`
    :host { display: block; height: 100%; overflow: auto; }
    .sheet { max-width: 1000px; margin: 28px auto 32px; padding: 0 24px; }
    .head { margin-bottom: 14px; }
    h2 { margin: 0; font-size: 20px; font-weight: 600; color: var(--ch-ink); }
    .sub { margin: 4px 0 0; color: var(--ch-muted); }
    .error { margin: 0 0 8px; color: var(--ch-error); }
    .notice { margin: 0 0 8px; color: var(--ch-ok); }
    .add { display: flex; gap: 8px; margin: 0 0 14px; input { max-width: 220px; } }
    .grid { border: 1px solid var(--ch-line); border-radius: var(--ch-radius); background: var(--ch-surface); overflow: hidden; }
    table { width: 100%; border-collapse: collapse; }
    th { padding: 8px 16px; text-align: left; border-bottom: 1px solid var(--ch-line); background: var(--ch-canvas);
      font: 500 10px / 1.4 var(--ch-mono); letter-spacing: 0.1em; text-transform: uppercase; color: var(--ch-muted); }
    td { padding: 9px 16px; border-bottom: 1px solid var(--ch-line); vertical-align: middle; }
    tbody tr:last-child td { border-bottom: 0; }
    tr.disabled .title { color: var(--ch-muted); }
    .title { font-weight: 500; color: var(--ch-ink); margin-right: 8px; }
    .meta { font-size: var(--ch-small); color: var(--ch-muted); margin-right: 8px; }
    .pill { font-size: 10.5px; padding: 1px 6px; border-radius: 999px; border: 1px solid var(--ch-line-strong); color: var(--ch-muted); margin-right: 4px; }
    .roles { display: flex; flex-wrap: wrap; gap: 4px 12px; }
    .role { display: flex; align-items: center; gap: 4px; font-size: var(--ch-small); white-space: nowrap; input { accent-color: var(--ch-coral); } }
    td.actions { white-space: nowrap; text-align: right; }
    .primary {
      height: 30px; padding: 0 14px; border: 1px solid var(--ch-coral); border-radius: var(--ch-radius);
      background: var(--ch-coral); color: var(--ch-on-accent); font: 600 var(--ch-small) var(--ch-font); cursor: pointer;
      &:disabled { opacity: 0.45; cursor: default; }
    }
    .ghost {
      border: 1px solid var(--ch-line-strong); border-radius: var(--ch-radius); background: var(--ch-surface); color: var(--ch-ink);
      font: 500 var(--ch-small) var(--ch-font); padding: 5px 10px; cursor: pointer; margin-left: 6px;
      &:hover { border-color: var(--ch-coral); color: var(--ch-coral); }
    }
  `]
})
export class UsersComponent implements OnInit {
  private readonly api = inject(ChronicleApiService);

  protected readonly roles = ROLES;
  protected readonly users = signal<LocalUser[]>([]);
  protected readonly error = signal<string | null>(null);
  protected readonly notice = signal<string | null>(null);
  protected readonly username = signal('');
  protected readonly displayName = signal('');
  protected readonly password = signal('');

  /** Asks for a new password; a seam for tests. */
  ask: (message: string) => string | null = message => prompt(message);

  ngOnInit(): void {
    this.reload();
  }

  protected add(): void {
    this.api
      .addUser({ username: this.username().trim(), password: this.password(), displayName: this.displayName().trim() || undefined, roles: [] })
      .subscribe({
        next: user => {
          this.username.set('');
          this.displayName.set('');
          this.password.set('');
          this.done(`Added ${user.username}.`);
        },
        error: e => this.fail(e)
      });
  }

  protected toggleRole(user: LocalUser, role: string, on: boolean): void {
    const roles = on ? [...user.roles, role] : user.roles.filter(r => r !== role);
    this.api.updateUser(user.username, { roles }).subscribe({ next: () => this.done(null), error: e => this.fail(e) });
  }

  protected setDisabled(user: LocalUser, disabled: boolean): void {
    this.api.updateUser(user.username, { disabled }).subscribe({
      next: () => this.done(disabled ? `Disabled ${user.username}; they're signed out.` : `Enabled ${user.username}.`),
      error: e => this.fail(e)
    });
  }

  protected reset(user: LocalUser): void {
    const password = this.ask(`New password for ${user.username}:`);
    if (!password) return;
    this.api.resetPassword(user.username, password).subscribe({
      next: () => this.done(`Set ${user.username}'s password. They're unlocked and signed out.`),
      error: e => this.fail(e)
    });
  }

  private done(notice: string | null): void {
    this.error.set(null);
    this.notice.set(notice);
    this.reload();
  }

  /** Says why, and shows the users as they are now (a refused checkbox goes back). */
  private fail(error: unknown): void {
    this.notice.set(null);
    this.error.set(errorMessage(error));
    this.reload();
  }

  private reload(): void {
    this.api.users().subscribe({ next: users => this.users.set(users), error: e => this.error.set(errorMessage(e)) });
  }
}
