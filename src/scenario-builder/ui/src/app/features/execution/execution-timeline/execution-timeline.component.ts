import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { ExecutionTimeline, TimelineEventView } from '../../../core/models/execution.model';
import { carrierName, carriers, clockText, offsetText } from '../../../shared/execution/execution-labels';
import { EventResult, nowIndex, objectiveLabel, resultOf } from '../execution-view';

/** One line of the table: a phase's head, the "now" line, or an event. */
type Line =
  | { kind: 'phase'; key: string; number: number; name: string | null; starts: string | null; total: number }
  | { kind: 'now'; key: string }
  | { kind: 'event'; key: string; event: TimelineEventView; number: string; result: EventResult };

/**
 * An execution's timeline as it happens: the scenario's table (grouped by phase, with when, the event, how it arrives,
 * from, to and who carries it out) with a Result column and a red "now" line between what is due by now and what is
 * coming. Filter by who carries the events out, or search; choosing an event opens it.
 */
@Component({
  selector: 'app-execution-timeline',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './execution-timeline.component.html',
  styleUrls: ['../../../shared/execution/timeline-table.scss', './execution-timeline.component.scss']
})
export class ExecutionTimelineComponent {
  readonly timeline = input.required<ExecutionTimeline>();
  /** The time on the clock now, in seconds: the page ticks it while the clock runs. */
  readonly elapsed = input(0);
  /** The event open in the drawer, by its planned event id. */
  readonly selected = input<string | null>(null);
  readonly choose = output<TimelineEventView>();

  protected readonly by = signal('all');
  protected readonly query = signal('');
  protected readonly carrierName = carrierName;
  protected readonly offsetText = offsetText;
  protected readonly objectiveLabel = objectiveLabel;

  protected readonly events = computed(() => this.timeline().phases.flatMap(p => p.events));
  protected readonly carriers = computed(() => carriers(this.events()));
  protected readonly nowText = computed(() => clockText(this.elapsed()));

  protected readonly lines = computed<Line[]>(() => {
    const t = this.timeline();
    const words = this.query().trim().toLowerCase();
    const by = this.by();
    const elapsed = this.elapsed();
    const nextId = t.next?.id ?? null;
    const started = t.clock.state !== 'notStarted';
    const shown = t.phases.map((phase, p) => ({
      phase, p,
      events: phase.events.map((event, i) => ({ event, number: `${p + 1}.${String(i + 1).padStart(2, '0')}` }))
        .filter(r => matches(r.event, by) && (!words || text(r.event).includes(words)))
    }));
    const flat = shown.flatMap(s => s.events.map(r => r.event));
    const now = nowIndex(flat, t.clock, elapsed);
    const lines: Line[] = [];
    let n = 0;
    const named = t.phases.length > 1 || t.phases.some(p => p.name);
    for (const { phase, p, events } of shown) {
      if (!events.length) {
        continue;
      }
      const head: Line | null = named ? {
        kind: 'phase', key: `phase-${p}`, number: p + 1, name: phase.name ?? null, total: phase.events.length,
        starts: phase.events.map(e => e.offset).filter((o): o is string => !!o).sort().map(o => offsetText(o))[0] ?? null
      } : null;
      events.forEach((r, i) => {
        if (n === now) {
          // The line goes above the phase's head when the phase's first event is the first still to come.
          if (i === 0 && head) {
            lines.push({ kind: 'now', key: 'now' }, head);
          } else {
            lines.push({ kind: 'now', key: 'now' });
          }
        } else if (i === 0 && head) {
          lines.push(head);
        }
        lines.push({ kind: 'event', key: r.event.id, event: r.event, number: r.number, result: resultOf(r.event, nextId, started ? elapsed : null) });
        n++;
      });
    }
    if (now === n && n > 0) {
      lines.push({ kind: 'now', key: 'now' });
    }
    return lines;
  });
  protected readonly shown = computed(() => this.lines().filter(l => l.kind === 'event').length);

  protected keyed(event: KeyboardEvent, row: TimelineEventView): void {
    if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault();
      this.choose.emit(row);
    }
  }
}

function matches(event: TimelineEventView, by: string): boolean {
  if (by === 'all') return true;
  if (by === '') return !event.assignments.length;
  return event.assignments.some(a => a.by === by);
}

function text(e: TimelineEventView): string {
  return [e.id, e.title, e.phase, e.channel, e.from, ...e.to, e.content, e.expectedResponse,
    ...e.assignments.map(a => `${a.by} ${a.how ?? ''}`), ...(e.results ?? []).map(r => r.text ?? '')]
    .filter(Boolean).join(' ').toLowerCase();
}
