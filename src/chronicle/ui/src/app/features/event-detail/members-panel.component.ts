import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { ChronicleApiService, errorMessage } from '../../core/chronicle-api.service';
import { Audience, Member } from '../../core/chronicle.model';

/**
 * An event's members, for its Designers: who reads it, and how far. Each member's rung is the highest audience they may
 * read. The last Designer stays, so someone can always manage the event.
 */
@Component({
  selector: 'app-members-panel',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="members" aria-label="Members">
      <h2 class="ch-label">Members</h2>
      @if (error(); as error) {
        <p class="error" role="alert">{{ error }}</p>
      }
      <ul>
        @for (m of members(); track m.username) {
          <li [attr.data-member]="m.username">
            <span class="who">{{ m.username }}</span>
            <select class="ch-field rung" [attr.aria-label]="'Rung for ' + m.username" [value]="m.rung" (change)="change(m, $any($event.target).value)">
              @for (r of rungs; track r.key) { <option [value]="r.key" [selected]="r.key === m.rung">{{ r.label }}</option> }
            </select>
            <button type="button" class="ghost remove" [attr.aria-label]="'Remove ' + m.username" (click)="remove(m)">Remove</button>
          </li>
        } @empty {
          <li class="none">No members yet.</li>
        }
      </ul>
      <form class="add" (submit)="$event.preventDefault(); add()">
        <input class="ch-field" name="username" placeholder="Username" aria-label="New member's username" [value]="username()"
          (input)="username.set($any($event.target).value)" />
        <select class="ch-field rung" name="rung" aria-label="New member's rung" (change)="rung.set($any($event.target).value)">
          @for (r of rungs; track r.key) { <option [value]="r.key" [selected]="r.key === rung()">{{ r.label }}</option> }
        </select>
        <button type="submit" class="ghost" [disabled]="!username().trim()">Add</button>
      </form>
    </section>`,
  styles: [`
    .members { margin: 20px 0; padding: 14px 16px; background: var(--ch-surface); border: 1px solid var(--ch-line); border-radius: var(--ch-radius); }
    h2 { margin: 0 0 10px; color: var(--ch-muted); }
    ul { list-style: none; margin: 0 0 10px; padding: 0; display: flex; flex-direction: column; gap: 6px; }
    li { display: flex; align-items: center; gap: 10px; }
    .who { flex: 1; font-weight: 500; color: var(--ch-ink); }
    .none { color: var(--ch-muted); }
    .rung { width: auto; }
    .add { display: flex; gap: 8px; margin: 0; input { max-width: 220px; } }
    .error { margin: 0 0 8px; color: var(--ch-error); }
    button.ghost {
      border: 1px solid var(--ch-line-strong); border-radius: var(--ch-radius); background: var(--ch-surface); color: var(--ch-ink);
      font: 500 var(--ch-small) var(--ch-font); padding: 5px 10px; cursor: pointer;
      &:hover:not(:disabled) { border-color: var(--ch-coral); color: var(--ch-coral); }
      &:disabled { opacity: 0.45; cursor: default; }
    }
  `]
})
export class MembersPanelComponent implements OnInit {
  private readonly api = inject(ChronicleApiService);

  readonly chronicleId = input.required<string>();
  protected readonly rungs: { key: Audience; label: string }[] = [
    { key: 'designer', label: 'Designer' },
    { key: 'excon', label: 'Exercise control' },
    { key: 'participant', label: 'Participant' }
  ];
  protected readonly members = signal<Member[]>([]);
  protected readonly error = signal<string | null>(null);
  protected readonly username = signal('');
  protected readonly rung = signal<Audience>('participant');

  ngOnInit(): void {
    this.reload();
  }

  protected add(): void {
    const username = this.username().trim();
    if (!username) return;
    this.api.setMember(this.chronicleId(), username, this.rung()).subscribe({
      next: () => {
        this.username.set('');
        this.reload();
      },
      error: e => this.error.set(errorMessage(e))
    });
  }

  protected change(member: Member, rung: Audience): void {
    this.api.setMember(this.chronicleId(), member.username, rung).subscribe({ next: () => this.reload(), error: e => this.fail(e) });
  }

  protected remove(member: Member): void {
    this.api.removeMember(this.chronicleId(), member.username).subscribe({ next: () => this.reload(), error: e => this.fail(e) });
  }

  /** Shows why, and puts the list back as the API has it. */
  private fail(error: unknown): void {
    this.reload(errorMessage(error));
  }

  private reload(error: string | null = null): void {
    this.api.members(this.chronicleId()).subscribe({
      next: members => {
        this.members.set(members);
        this.error.set(error);
      },
      error: e => this.error.set(errorMessage(e))
    });
  }
}
