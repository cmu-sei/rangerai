import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, OnInit, afterNextRender, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { ChronicleApiService, errorMessage } from '../../core/chronicle-api.service';
import { ChronicleSummary } from '../../core/chronicle.model';

type SortKey = 'name' | 'scenarioType' | 'entries' | 'created';
type Motion = 'draw' | 'pop';

/** One 24-second loop for the four stages' drawings, as Mission Control's home has at twice the speed: each piece waits for its moment, plays, holds, and resets at the end. */
const LOOP = 24000;
const FRAMES: Record<Motion, [Keyframe, Keyframe]> = {
  // Hidden until its moment: a line not yet drawn would still show its round end as a dot
  draw: [{ strokeDashoffset: 1, opacity: 0 }, { strokeDashoffset: 0, opacity: 1 }],
  pop: [{ opacity: 0, transform: 'scale(0.3)' }, { opacity: 1, transform: 'scale(1)' }]
};

/**
 * What Chronicle is, then every event it records as a small grid to search, sort, open and archive. Each of the four
 * stages has a small line drawing that plays left to right, one stage after another, then starts again. With reduced
 * motion asked for, nothing plays and the drawings show their finished state.
 */
@Component({
  selector: 'app-events-list',
  standalone: true,
  imports: [DatePipe, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './events-list.component.html',
  styleUrls: ['./events-list.component.scss']
})
export class EventsListComponent implements OnInit {
  private readonly api = inject(ChronicleApiService);
  private readonly router = inject(Router);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private animations: Animation[] = [];

  protected readonly stages = [
    { n: '01', name: 'Imagine', adds: 'World, Intent', by: 'Mission Control' },
    { n: '02', name: 'Build', adds: 'As Built', by: 'GraySpace, GHOSTS, Pandora' },
    { n: '03', name: 'Run', adds: 'As Run', by: 'GHOSTS, exercise apps' },
    { n: '04', name: 'Remember', adds: 'Lessons', by: 'After-action review' }
  ];

  protected readonly columns: { key: SortKey; label: string }[] = [
    { key: 'name', label: 'Name' },
    { key: 'scenarioType', label: 'Scenario Type' },
    { key: 'entries', label: 'Entries' },
    { key: 'created', label: 'Created' }
  ];

  protected readonly events = signal<ChronicleSummary[]>([]);
  protected readonly loaded = signal(false);
  protected readonly query = signal('');
  protected readonly sort = signal<{ key: SortKey; ascending: boolean }>({ key: 'created', ascending: false });
  protected readonly showArchived = signal(false);
  protected readonly error = signal<string | null>(null);

  protected readonly archivedCount = computed(() => this.events().filter(e => e.archived).length);
  /** The events the grid can show: every one, or only those not archived. */
  protected readonly shown = computed(() => this.events().filter(e => this.showArchived() || !e.archived));

  protected readonly rows = computed(() => {
    const words = this.query().trim().toLowerCase();
    const { key, ascending } = this.sort();
    return this.shown()
      .filter(e => !words || [e.name, e.id, e.kind, e.scenarioType?.id ?? ''].some(v => v.toLowerCase().includes(words)))
      .sort((a, b) => (ascending ? 1 : -1) * compare(value(a, key), value(b, key)));
  });

  constructor() {
    afterNextRender(() => this.play());
    inject(DestroyRef).onDestroy(() => this.animations.forEach(a => a.cancel()));
  }

  /** Starts the stages' drawings: each piece from nothing to drawn at its place in the loop (data-at, for data-d of it). */
  private play(): void {
    if (typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches) return;
    this.host.nativeElement.querySelectorAll<SVGElement>('.art [data-a]').forEach(el => {
      if (typeof el.animate !== 'function') return;
      const [from, to] = FRAMES[el.dataset['a'] as Motion];
      const at = Number(el.dataset['at']);
      const d = Number(el.dataset['d'] ?? 0.05);
      this.animations.push(el.animate([
        { ...from, offset: 0 },
        { ...from, offset: at, easing: 'ease-out' },
        { ...to, offset: at + d },
        { ...to, offset: 0.95, easing: 'ease-in' },
        { ...from, offset: 1 }
      ], { duration: LOOP, iterations: Infinity }));
    });
  }

  ngOnInit(): void {
    this.api.getChronicles().subscribe({
      next: events => {
        this.events.set(events);
        this.loaded.set(true);
      },
      error: e => {
        this.error.set(errorMessage(e));
        this.loaded.set(true);
      }
    });
  }

  /** The whole row opens the event; the name is also a real link, for the keyboard and new tabs. */
  protected open(event: ChronicleSummary): void {
    this.router.navigate(['/events', event.id]);
  }

  /** Archives an event, or brings it back; the row's own click doesn't open it. */
  protected archive(event: ChronicleSummary, archived: boolean, click: Event): void {
    click.stopPropagation();
    this.error.set(null);
    this.api.archive(event.id, archived).subscribe({
      next: changed => this.events.update(all => all.map(e => (e.id === changed.id ? changed : e))),
      error: e => this.error.set(errorMessage(e))
    });
  }

  protected toggledArchived(event: Event): void {
    this.showArchived.set((event.target as HTMLInputElement).checked);
  }

  /** A column sorts ascending first; the same column again reverses it. */
  protected sortBy(key: SortKey): void {
    this.sort.update(sort => ({ key, ascending: sort.key === key ? !sort.ascending : true }));
  }

  protected ariaSort(key: SortKey): string | null {
    const sort = this.sort();
    return sort.key === key ? (sort.ascending ? 'ascending' : 'descending') : null;
  }

  protected searched(event: Event): void {
    this.query.set((event.target as HTMLInputElement).value);
  }
}

function value(e: ChronicleSummary, key: SortKey): string | number {
  return key === 'scenarioType' ? (e.scenarioType?.id ?? '') : e[key];
}

function compare(a: string | number, b: string | number): number {
  return typeof a === 'number' && typeof b === 'number'
    ? a - b
    : String(a).localeCompare(String(b), undefined, { sensitivity: 'base' });
}
