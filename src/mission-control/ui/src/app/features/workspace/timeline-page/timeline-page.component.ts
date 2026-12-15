import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { AnswerValue, TimelineEvent } from '../../../core/models/builder.model';
import { AssignmentView, TimelineEventView } from '../../../core/models/execution.model';
import { BuilderApiService, errorMessage } from '../../../core/services/builder-api.service';
import { carrierName, carriers, eventsOf, eventsQuestion, offsetSeconds, offsetText, wontCarryOut } from '../../../shared/execution/execution-labels';
import { WorkspaceStore } from '../workspace.store';
import { EventDrawerComponent } from './event-drawer/event-drawer.component';

/** An event as the table shows it: its place in its phase, and its phase's. */
interface Row {
  event: TimelineEventView;
  /** 1.01: the phase's place, then the event's within it. */
  number: string;
  phase: number;
}

interface PhaseRow {
  number: number;
  name: string | null;
  starts: string | null;
  rows: Row[];
  /** How many events the phase has, filtered or not. */
  total: number;
}

/**
 * The scenario's timeline: its events grouped by phase, each with when it happens, how it arrives, from whom and to
 * whom, and who carries it out (read from the scenario's Chronicle record). Filter by who carries them out, or search.
 * Choosing an event opens a drawer with its details and what can be done about who carries it out; Add event and Edit
 * write the same events answer the Questions page shows, so there is one timeline.
 */
@Component({
  selector: 'app-timeline-page',
  standalone: true,
  imports: [MatSnackBarModule, EventDrawerComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './timeline-page.component.html',
  styleUrls: ['../../../shared/execution/timeline-table.scss', './timeline-page.component.scss']
})
export class TimelinePageComponent {
  protected readonly store = inject(WorkspaceStore);
  private readonly api = inject(BuilderApiService);
  private readonly snackBar = inject(MatSnackBar);

  protected readonly by = signal<string>('all');
  protected readonly query = signal('');
  /** The event open in the drawer, by its answer id; 'new' while adding one. */
  protected readonly open = signal<string | null>(null);
  protected readonly editing = signal(false);
  protected readonly busy = signal(false);

  protected readonly carrierName = carrierName;
  protected readonly wontCarryOut = wontCarryOut;
  protected readonly offsetText = offsetText;

  /** The question the timeline answers, and its stage. */
  protected readonly question = computed(() => eventsQuestion(this.store.scenarioType()));
  /** Events with every field; a scenario type from before events takes titles only. */
  protected readonly structured = computed(() => this.question()?.question.answer === 'events');
  /** The person may change the timeline, and its stage is open. */
  protected readonly canChange = computed(() => {
    const q = this.question();
    const progress = this.store.progress();
    return !!q && !!progress && this.store.canEdit() && q.stage <= progress.stage;
  });
  /** Why the timeline can't be changed now, when the person could otherwise. */
  protected readonly lockedWhy = computed(() => {
    const q = this.question();
    const progress = this.store.progress();
    if (!q || !progress || !this.store.canEdit() || q.stage <= progress.stage) {
      return null;
    }
    return `The timeline is answered in stage ${q.stage}. Complete stage ${progress.stage} first.`;
  });

  protected readonly events = computed(() => (this.store.timeline()?.phases ?? []).flatMap(p => p.events));
  protected readonly carriers = computed(() => carriers(this.events()));
  protected readonly phaseNames = computed(() => [...new Set(this.events().map(e => e.phase).filter((p): p is string => !!p))]);
  protected readonly channels = computed(() => [...new Set(['Email', 'Chat', 'Phone', 'Social', 'File', 'Report', 'Network', 'Computer use',
    ...this.events().map(e => e.channel).filter((c): c is string => !!c)])]);

  protected readonly phases = computed<PhaseRow[]>(() => {
    const words = this.query().trim().toLowerCase();
    const by = this.by();
    return (this.store.timeline()?.phases ?? []).map((phase, p) => {
      const rows = phase.events.map((event, i) => ({ event, phase: p + 1, number: `${p + 1}.${String(i + 1).padStart(2, '0')}` }));
      const offsets = phase.events.map(e => e.offset).filter((o): o is string => !!o).sort();
      return {
        number: p + 1,
        name: phase.name ?? null,
        starts: offsets.length ? offsetText(offsets[0]) : null,
        total: rows.length,
        rows: rows.filter(r => matches(r.event, by) && (!words || text(r.event).includes(words)))
      };
    });
  });
  protected readonly shown = computed(() => this.phases().reduce((n, p) => n + p.rows.length, 0));

  protected readonly selected = computed(() => {
    const id = this.open();
    return id && id !== 'new' ? this.events().find(e => e.id === id) ?? null : null;
  });

  protected choose(event: TimelineEventView): void {
    this.editing.set(false);
    this.open.set(event.id);
  }

  protected add(): void {
    this.open.set('new');
    this.editing.set(true);
  }

  protected close(): void {
    this.open.set(null);
    this.editing.set(false);
  }

  protected keyed(event: KeyboardEvent, row: TimelineEventView): void {
    if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault();
      this.choose(row);
    }
  }

  /** Writes the whole events answer with this one event added or changed. */
  protected save(changed: TimelineEvent): void {
    const list = this.stored();
    const at = changed.id ? list.findIndex(e => e.id === changed.id) : -1;
    if (at >= 0) {
      list[at] = { ...changed };
    } else {
      // A new event goes in its place by time: before the first event that comes after it. Without a time, at the end.
      const when = offsetSeconds(changed.offset);
      const before = when === null ? -1 : list.findIndex(e => (offsetSeconds(e.offset) ?? -1) > when);
      list.splice(before < 0 ? list.length : before, 0, { ...changed, id: undefined });
    }
    this.write(list, at >= 0 ? `Saved “${changed.title}”.` : `Added “${changed.title}”.`, () => {
      this.editing.set(false);
      if (at < 0) {
        this.open.set(null);
      }
    });
  }

  protected remove(event: TimelineEventView): void {
    // A timeline is answered with at least one event, so the last one can't be taken away, only changed.
    if (this.stored().length <= 1) {
      this.snackBar.open(`“${event.title}” is the timeline’s only event, and a timeline keeps at least one. Change it, or add another event first.`, 'Close');
      return;
    }
    if (!confirm(`Remove “${event.title}” from the timeline?`)) {
      return;
    }
    this.write(this.stored().filter(e => e.id !== event.id), `Removed “${event.title}”.`, () => this.close());
  }

  protected giveToExcon(event: TimelineEventView): void {
    this.act(this.api.giveToExcon(this.store.scenarioId(), event.plannedEventId), `“${event.title}” is given to exercise control.`);
  }

  protected confirmAssignment(event: TimelineEventView, assignment: AssignmentView): void {
    this.act(this.api.confirmAssignment(this.store.scenarioId(), assignment.id), `${carrierName(assignment.by)} carries out “${event.title}”.`);
  }

  /** The stored answer as events, each with the id it reads with (E1 for the first without one). */
  private stored(): TimelineEvent[] {
    const q = this.question();
    if (!q) {
      return [];
    }
    const prefix = q.question.idPrefix ?? 'E';
    return eventsOf(this.store.answer(q.question.id)?.value).map((e, i) => ({ ...e, id: e.id ?? `${prefix}${i + 1}` }));
  }

  private write(list: TimelineEvent[], done: string, then: () => void): void {
    const q = this.question();
    if (!q) {
      return;
    }
    // Before events, the answer was a list of titles: write it the same way.
    const value: AnswerValue = this.structured() ? list.map(clean) : list.map(e => e.title);
    this.busy.set(true);
    this.api.answer(this.store.scenarioId(), q.question.id, value).subscribe({
      next: () => {
        this.busy.set(false);
        this.snackBar.open(done, 'Close', { duration: 4000 });
        then();
        this.store.refresh();
        this.store.loadTimeline();
      },
      error: e => {
        this.busy.set(false);
        this.snackBar.open(errorMessage(e), 'Close');
      }
    });
  }

  private act(call: ReturnType<BuilderApiService['giveToExcon']>, done: string): void {
    this.busy.set(true);
    call.subscribe({
      next: () => {
        this.busy.set(false);
        this.snackBar.open(done, 'Close', { duration: 4000 });
        this.store.loadTimeline();
      },
      error: e => {
        this.busy.set(false);
        this.snackBar.open(errorMessage(e), 'Close');
      }
    });
  }
}

/** Whether an event is carried out by <paramref name="by"/>: all, none (nobody yet), or an app or role. */
function matches(event: TimelineEventView, by: string): boolean {
  if (by === 'all') return true;
  if (by === '') return !event.assignments.length;
  return event.assignments.some(a => a.by === by);
}

function text(e: TimelineEventView): string {
  return [e.id, e.title, e.phase, e.channel, e.from, ...e.to, e.content, e.expectedResponse, ...e.assignments.map(a => `${a.by} ${a.how ?? ''}`)]
    .filter(Boolean).join(' ').toLowerCase();
}

/** An event as the API takes it: what is empty left out. */
function clean(e: TimelineEvent): TimelineEvent {
  const out: TimelineEvent = { title: e.title.trim() };
  if (e.id) out.id = e.id;
  for (const key of ['phase', 'offset', 'channel', 'from', 'content', 'expectedResponse'] as const) {
    const v = e[key]?.trim();
    if (v) out[key] = v;
  }
  if (e.to?.length) out.to = e.to;
  if (e.objectiveIds?.length) out.objectiveIds = e.objectiveIds;
  return out;
}
