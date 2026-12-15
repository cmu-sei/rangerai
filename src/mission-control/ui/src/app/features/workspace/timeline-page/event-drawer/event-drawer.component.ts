import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, afterNextRender, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { CdkTrapFocus } from '@angular/cdk/a11y';
import { TimelineEvent } from '../../../../core/models/builder.model';
import { AssignmentView, TimelineEventView } from '../../../../core/models/execution.model';
import { AssignmentComponent } from '../../../../shared/execution/assignment.component';
import { offsetText } from '../../../../shared/execution/execution-labels';

/** The editor's fields, as typed. */
interface Draft {
  title: string;
  phase: string;
  offset: string;
  channel: string;
  from: string;
  to: string;
  content: string;
  expectedResponse: string;
  objectiveIds: string[];
}

const EMPTY: Draft = { title: '', phase: '', offset: '', channel: '', from: '', to: '', content: '', expectedResponse: '', objectiveIds: [] };

/**
 * The drawer on the right of the timeline: one event's details and who carries it out, with what a person can do about
 * that (give it to exercise control, confirm an app's proposal); or, editing, the event's fields. An event that is new
 * opens straight in the editor.
 */
@Component({
  selector: 'app-event-drawer',
  standalone: true,
  imports: [AssignmentComponent, CdkTrapFocus],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '(document:keydown.escape)': 'closed.emit()' },
  templateUrl: './event-drawer.component.html',
  styleUrls: ['./event-drawer.component.scss']
})
export class EventDrawerComponent {
  /** The event; null while adding one. */
  readonly event = input<TimelineEventView | null>(null);
  readonly editing = input(false);
  /** Every field, or the title only (a scenario type from before events). */
  readonly structured = input(true);
  /** The person may edit the timeline now. */
  readonly canChange = input(false);
  /** The person may say who carries an event out (an Owner, an Editor or an Administrator). */
  readonly canAssign = input(false);
  readonly busy = input(false);
  readonly phases = input<string[]>([]);
  readonly channels = input<string[]>([]);
  readonly objectives = input<{ id: string; text: string }[]>([]);
  /** A new event's fields to start from, such as one the assistant proposed. */
  readonly initial = input<TimelineEvent | null>(null);
  /** What adding a new event is called: "Add event", or "Add to the execution" on an execution's page. */
  readonly addLabel = input('Add event');

  readonly closed = output<void>();
  readonly edit = output<void>();
  readonly cancelEdit = output<void>();
  readonly saved = output<TimelineEvent>();
  readonly removed = output<TimelineEventView>();
  readonly giveToExcon = output<TimelineEventView>();
  readonly confirmAssignment = output<{ event: TimelineEventView; assignment: AssignmentView }>();

  protected readonly draft = signal<Draft>(EMPTY);
  protected readonly offsetText = offsetText;

  protected readonly label = computed(() => {
    const e = this.event();
    return e ? `Event · ${e.id}` : 'New event';
  });
  protected readonly hasExcon = computed(() => (this.event()?.assignments ?? []).some(a => a.by === 'excon'));

  private readonly host = inject(ElementRef<HTMLElement>);

  constructor() {
    // The editor starts from the event as it stands, each time it opens.
    effect(() => {
      if (this.editing()) {
        const e = untracked(() => this.event() ?? this.initial());
        this.draft.set(e ? {
          title: e.title, phase: e.phase ?? '', offset: offsetText(e.offset), channel: e.channel ?? '', from: e.from ?? '',
          to: (e.to ?? []).join(', '), content: e.content ?? '', expectedResponse: e.expectedResponse ?? '', objectiveIds: [...(e.objectiveIds ?? [])]
        } : { ...EMPTY });
        untracked(() => this.focusSoon());
      }
    });
    const before = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    afterNextRender(() => this.focusSoon());
    inject(DestroyRef).onDestroy(() => before?.focus());
  }

  protected objectiveName(id: string): string {
    return this.objectives().find(o => o.id === id)?.text ?? '';
  }

  protected set(field: keyof Omit<Draft, 'objectiveIds'>, event: Event): void {
    const value = (event.target as HTMLInputElement | HTMLTextAreaElement).value;
    this.draft.update(d => ({ ...d, [field]: value }));
  }

  protected toggleObjective(id: string, on: boolean): void {
    this.draft.update(d => ({ ...d, objectiveIds: on ? [...d.objectiveIds, id] : d.objectiveIds.filter(o => o !== id) }));
  }

  protected submit(): void {
    const d = this.draft();
    if (!d.title.trim()) {
      return;
    }
    const e = this.event();
    // The editor shows the time without a fraction of a second; left as it was shown, the event keeps the time it had,
    // whichever the editor started from: the event, or what a new one starts from (an assistant's proposal).
    const had = (e ?? this.initial())?.offset;
    const offset = d.offset.trim();
    this.saved.emit({
      id: e?.id,
      title: d.title.trim(),
      phase: d.phase.trim() || undefined,
      offset: (had && offset === offsetText(had) ? had : offset) || undefined,
      channel: d.channel.trim() || undefined,
      from: d.from.trim() || undefined,
      to: d.to.split(',').map(t => t.trim()).filter(Boolean),
      content: d.content.trim() || undefined,
      expectedResponse: d.expectedResponse.trim() || undefined,
      objectiveIds: d.objectiveIds
    });
  }

  protected backdrop(event: MouseEvent): void {
    if (event.target === event.currentTarget) {
      this.closed.emit();
    }
  }

  private focusSoon(): void {
    setTimeout(() => {
      const root = this.host.nativeElement as HTMLElement;
      (root.querySelector<HTMLElement>('form input') ?? root.querySelector<HTMLElement>('.close'))?.focus();
    });
  }
}
