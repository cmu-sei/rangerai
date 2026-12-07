import { ChangeDetectionStrategy, Component, computed, effect, inject, signal } from '@angular/core';
import { MEMBERSHIP_ROLES, Member, MembershipRole } from '../../../core/models/builder.model';
import { canOwn } from '../../../core/services/access';
import { BuilderApiService, errorMessage } from '../../../core/services/builder-api.service';
import { MeService } from '../../../core/services/me.service';
import { WorkspaceStore } from '../workspace.store';

/** What each role may do on a scenario, in a line. */
const ROLE_HINTS: Record<MembershipRole, string> = {
  Owner: 'Everything, including members, publishing and archiving',
  Editor: 'Answers, drafts, context, proposals and topology',
  Deployer: 'Deploys and tears down the range',
  Participant: 'Reads the scenario'
};

/**
 * /scenarios/{id}/members — who is on the scenario and in what role. Owners (and Administrators) add, change and remove
 * members; everyone else sees the list. A scenario always keeps one owner, which the API holds to.
 */
@Component({
  selector: 'app-members-page',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="sheet">
      <header class="head">
        <h1>Members</h1>
        <p class="sub">
          @if (manage()) { Add people by username; they needn't have signed in yet. }
          @else { Who works on this scenario. Its owners add and change members. }
        </p>
      </header>

      @if (error(); as error) {
        <p class="error" role="alert">{{ error }}</p>
      }

      @if (manage()) {
        <form class="add" (submit)="$event.preventDefault(); add()">
          <input class="sb-field" name="username" placeholder="Username" aria-label="Username" [value]="username()"
            (input)="username.set($any($event.target).value)" />
          <select class="sb-field" name="role" aria-label="Role" [value]="role()" (change)="role.set($any($event.target).value)">
            @for (r of roles; track r) { <option [value]="r" [selected]="r === role()">{{ r }}</option> }
          </select>
          <button class="sb-button primary" type="submit" [disabled]="!username().trim()">Add</button>
        </form>
      }

      <ul class="members">
        @for (m of members(); track m.username) {
          <li class="member">
            <span class="avatar" aria-hidden="true">{{ m.username[0] }}</span>
            <span class="name">{{ m.username }}@if (m.username === me()?.user) { <span class="you">you</span> }</span>
            @if (manage()) {
              <select class="sb-field role" [attr.aria-label]="'Role of ' + m.username" [value]="m.role" (change)="change(m, $any($event.target).value)">
                @for (r of roles; track r) { <option [value]="r" [selected]="r === m.role">{{ r }}</option> }
              </select>
              <button class="sb-button ghost remove" type="button" [attr.aria-label]="'Remove ' + m.username" (click)="remove(m)">Remove</button>
            } @else {
              <span class="pill" [attr.data-role]="m.role">{{ m.role }}</span>
            }
            <span class="hint">{{ hints[m.role] }}</span>
          </li>
        } @empty {
          <li class="empty">No members yet.</li>
        }
      </ul>
    </section>`,
  styles: [`
    .sheet { max-width: 1400px; margin: 20px auto 40px; padding: 0 24px; }
    .head { margin-bottom: 12px; }
    h1 { font-size: var(--sb-title); }
    .sub { margin: 4px 0 0; color: var(--sb-muted); }
    .error { margin: 8px 0; color: var(--sb-error); }
    .add { display: grid; grid-template-columns: minmax(0, 1fr) 160px auto; gap: 8px; margin-bottom: 12px; }
    .members { margin: 0; padding: 0; list-style: none; border: 1px solid var(--sb-line); border-radius: var(--sb-radius); background: var(--sb-surface); }
    .member {
      display: grid; grid-template-columns: 24px minmax(0, 1fr) 150px auto; grid-template-rows: auto auto; column-gap: 10px;
      align-items: center; padding: 10px 14px; border-bottom: 1px solid var(--sb-line);
      &:last-child { border-bottom: 0; }
    }
    .avatar {
      display: grid; place-items: center; width: 24px; height: 24px; border-radius: 50%; grid-row: span 2;
      background: linear-gradient(135deg, var(--sb-person), var(--sb-agent)); color: var(--sb-on-accent);
      font: 600 11px/1 var(--sb-font); text-transform: uppercase;
    }
    .name { font-weight: 500; color: var(--sb-ink); overflow: hidden; text-overflow: ellipsis; }
    .you { margin-left: 6px; font-size: var(--sb-small); color: var(--sb-faint); font-weight: 400; }
    .pill { justify-self: start; padding: 1px 8px; border-radius: var(--sb-pill); background: var(--sb-person-soft); color: var(--sb-person-ink); font-size: var(--sb-small); }
    .hint { grid-column: 2 / -1; font-size: var(--sb-small); color: var(--sb-muted); }
    .empty { padding: 14px; color: var(--sb-muted); }
  `]
})
export class MembersPageComponent {
  protected readonly store = inject(WorkspaceStore);
  private readonly api = inject(BuilderApiService);
  protected readonly me = inject(MeService).me;

  protected readonly roles = MEMBERSHIP_ROLES;
  protected readonly hints = ROLE_HINTS;
  protected readonly members = signal<Member[]>([]);
  protected readonly username = signal('');
  protected readonly role = signal<MembershipRole>('Editor');
  protected readonly error = signal<string | null>(null);
  protected readonly manage = computed(() => canOwn(this.me(), this.store.yourRole()));

  constructor() {
    effect(() => {
      const id = this.store.scenarioId();
      if (id) this.load(id);
    });
  }

  protected add(): void {
    this.put(this.username().trim(), this.role(), () => this.username.set(''));
  }

  protected change(member: Member, role: MembershipRole): void {
    if (role !== member.role) this.put(member.username, role);
  }

  protected remove(member: Member): void {
    this.error.set(null);
    this.api.removeMember(this.store.scenarioId(), member.username).subscribe({
      next: () => this.load(this.store.scenarioId()),
      error: e => this.failed(e)
    });
  }

  private put(username: string, role: MembershipRole, done?: () => void): void {
    this.error.set(null);
    this.api.putMember(this.store.scenarioId(), username, role).subscribe({
      next: () => {
        done?.();
        this.load(this.store.scenarioId());
        // Your own role may have changed: what the workspace offers follows it.
        if (username === this.me()?.user) this.store.refresh();
      },
      error: e => this.failed(e)
    });
  }

  private failed(e: unknown): void {
    this.error.set(errorMessage(e));
    // A refused change (the last owner, say) leaves the select showing it: show what's stored.
    this.load(this.store.scenarioId());
  }

  private load(id: number): void {
    this.api.getMembers(id).subscribe({ next: m => this.members.set(m), error: e => this.error.set(errorMessage(e)) });
  }
}
