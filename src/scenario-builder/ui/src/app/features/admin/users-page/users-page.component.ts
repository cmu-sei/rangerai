import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { APP_ROLES, LocalUser } from '../../../core/models/builder.model';
import { AdminApiService } from '../../../core/services/admin-api.service';
import { errorMessage } from '../../../core/services/builder-api.service';
import { TopBarComponent } from '../../../shared/components/top-bar/top-bar.component';
import { AdminNavComponent } from '../admin-nav/admin-nav.component';

/**
 * Admin › Users — Local mode's users: add one, set their roles, disable or enable them, and set a new password (which
 * also unlocks them). The API keeps one enabled Administrator, and says so when a change would leave none.
 */
@Component({
  selector: 'app-users-page',
  standalone: true,
  imports: [DatePipe, TopBarComponent, AdminNavComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-top-bar crumb="Admin"><app-admin-nav /></app-top-bar>

    <section class="sheet">
      <header class="head">
        <h1>Users</h1>
        <p class="sub">People who sign in with a username and password. Roles decide what they may do across Mission Control.</p>
      </header>

      <form class="create" (submit)="$event.preventDefault(); create()">
        <input class="sb-field" name="username" placeholder="Username" aria-label="Username" autocomplete="off" [value]="username()"
          (input)="username.set($any($event.target).value)" />
        <input class="sb-field" name="displayName" placeholder="Name (optional)" aria-label="Display name" [value]="displayName()"
          (input)="displayName.set($any($event.target).value)" />
        <input class="sb-field" name="password" type="password" placeholder="Password" aria-label="Password" autocomplete="new-password"
          [value]="password()" (input)="password.set($any($event.target).value)" />
        <button class="sb-button primary" type="submit" [disabled]="!username().trim() || !password()">Add user</button>
        <fieldset class="roles">
          <legend class="visually-hidden">Roles of the new user</legend>
          @for (role of roles; track role) {
            <label><input type="checkbox" [checked]="newRoles().includes(role)" (change)="toggleNew(role)" /> {{ role }}</label>
          }
        </fieldset>
      </form>

      @if (error(); as error) {
        <p class="error" role="alert">{{ error }}</p>
      }
      <p class="note" role="status">{{ note() }}</p>

      <ul class="users">
        @for (user of users(); track user.username) {
          <li class="user" [class.disabled]="user.disabled">
            <div class="who">
              <span class="name">{{ user.displayName || user.username }}</span>
              <span class="meta">
                {{ user.username }}
                @if (user.disabled) { · <span class="flag">Disabled</span> }
                @if (user.lockedOut) { · <span class="flag">Locked out</span> }
                · {{ user.lastSignInAt ? 'signed in ' + (user.lastSignInAt | date: 'MMM d, HH:mm') : 'never signed in' }}
              </span>
            </div>
            <fieldset class="roles">
              <legend class="visually-hidden">Roles of {{ user.username }}</legend>
              @for (role of roles; track role) {
                <label><input type="checkbox" [checked]="user.roles.includes(role)" (change)="toggle(user, role)" /> {{ role }}</label>
              }
            </fieldset>
            <div class="actions">
              @if (resetting() === user.username) {
                <form class="reset" (submit)="$event.preventDefault(); reset(user)">
                  <input class="sb-field" type="password" placeholder="New password" [attr.aria-label]="'New password for ' + user.username"
                    autocomplete="new-password" [value]="newPassword()" (input)="newPassword.set($any($event.target).value)" />
                  <button class="sb-button primary" type="submit" [disabled]="!newPassword()">Set</button>
                  <button class="sb-button ghost" type="button" (click)="resetting.set(null)">Cancel</button>
                </form>
              } @else {
                <button class="sb-button ghost" type="button" (click)="startReset(user)">Set password</button>
                <button class="sb-button ghost" type="button" (click)="setDisabled(user, !user.disabled)">{{ user.disabled ? 'Enable' : 'Disable' }}</button>
              }
            </div>
          </li>
        }
      </ul>
    </section>`,
  styles: [`
    :host { display: block; height: 100%; overflow: auto; }
    .sheet { max-width: 1400px; margin: 32px auto; padding: 0 24px; }
    .head { margin-bottom: 16px; }
    h1 { font-size: 22px; }
    .sub { margin: 4px 0 0; color: var(--sb-muted); }
    .create { display: grid; grid-template-columns: 1fr 1fr 1fr auto; gap: 8px; margin-bottom: 8px; .sb-button { height: auto; } .roles { grid-column: 1 / -1; } }
    .roles { display: flex; flex-wrap: wrap; gap: 4px 14px; margin: 0; padding: 0; border: 0; font-size: var(--sb-small); color: var(--sb-body);
      label { display: inline-flex; align-items: center; gap: 5px; cursor: pointer; }
      input { accent-color: var(--sb-person); } }
    .error { margin: 8px 0 0; color: var(--sb-error); }
    .note { min-height: 1.45em; margin: 4px 0 8px; font-size: var(--sb-small); color: var(--sb-pass); }
    .users { margin: 0; padding: 0; list-style: none; border: 1px solid var(--sb-line); border-radius: var(--sb-radius); background: var(--sb-surface); }
    .user { display: grid; grid-template-columns: minmax(0, 1fr) auto; gap: 6px 16px; padding: 12px 16px; border-bottom: 1px solid var(--sb-line);
      &:last-child { border-bottom: 0; } &.disabled .name { color: var(--sb-faint); } .roles { grid-column: 1; } .actions { grid-row: 1 / span 2; grid-column: 2; align-self: center; } }
    .who { display: flex; flex-direction: column; gap: 2px; }
    .name { font-weight: 500; color: var(--sb-ink); }
    .meta { font-size: var(--sb-small); color: var(--sb-muted); }
    .flag { color: var(--sb-attention); }
    .actions { display: flex; gap: 6px; }
    .reset { display: flex; gap: 6px; .sb-field { width: 180px; } }
  `]
})
export class UsersPageComponent implements OnInit {
  private readonly admin = inject(AdminApiService);

  protected readonly roles = APP_ROLES;
  protected readonly users = signal<LocalUser[]>([]);
  protected readonly username = signal('');
  protected readonly displayName = signal('');
  protected readonly password = signal('');
  protected readonly newRoles = signal<string[]>(['Content Developer']);
  protected readonly resetting = signal<string | null>(null);
  protected readonly newPassword = signal('');
  protected readonly note = signal<string | null>(null);
  protected readonly error = signal<string | null>(null);

  ngOnInit(): void {
    this.load();
  }

  protected toggleNew(role: string): void {
    this.newRoles.update(roles => (roles.includes(role) ? roles.filter(r => r !== role) : [...roles, role]));
  }

  protected create(): void {
    this.begin();
    const username = this.username().trim();
    this.admin
      .createUser({ username, password: this.password(), displayName: this.displayName().trim() || undefined, roles: this.newRoles() })
      .subscribe({
        next: () => {
          this.username.set('');
          this.displayName.set('');
          this.password.set('');
          this.done(`Added ${username}.`);
        },
        error: e => this.error.set(errorMessage(e))
      });
  }

  protected toggle(user: LocalUser, role: string): void {
    const roles = user.roles.includes(role) ? user.roles.filter(r => r !== role) : [...user.roles, role];
    this.change(user, { roles }, `${user.username}'s roles are changed.`);
  }

  protected setDisabled(user: LocalUser, disabled: boolean): void {
    this.change(user, { disabled }, `${user.username} is ${disabled ? 'disabled' : 'enabled'}.`);
  }

  protected startReset(user: LocalUser): void {
    this.newPassword.set('');
    this.resetting.set(user.username);
  }

  protected reset(user: LocalUser): void {
    this.begin();
    this.admin.resetPassword(user.username, this.newPassword()).subscribe({
      next: () => {
        this.resetting.set(null);
        this.done(`${user.username} has a new password and isn't locked out.`);
      },
      error: e => this.error.set(errorMessage(e))
    });
  }

  private change(user: LocalUser, change: { roles?: string[]; disabled?: boolean }, message: string): void {
    this.begin();
    this.admin.updateUser(user.username, change).subscribe({
      next: () => this.done(message),
      // Refused (the last Administrator, say): show what's stored, not the box just clicked.
      error: e => {
        this.error.set(errorMessage(e));
        this.load();
      }
    });
  }

  private begin(): void {
    this.error.set(null);
    this.note.set(null);
  }

  private done(message: string): void {
    this.note.set(message);
    this.load();
  }

  private load(): void {
    this.admin.users().subscribe({ next: users => this.users.set(users), error: e => this.error.set(errorMessage(e)) });
  }
}
