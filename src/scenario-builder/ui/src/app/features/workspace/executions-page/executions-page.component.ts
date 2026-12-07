import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { DatePipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { catchError, forkJoin, map, of } from 'rxjs';
import { ExecutionView } from '../../../core/models/execution.model';
import { BuilderApiService, errorMessage } from '../../../core/services/builder-api.service';
import { EXECUTION_STATUS, clockText, elapsedAt, isFinished, isUnderway } from '../../../shared/execution/execution-labels';
import { WorkspaceStore } from '../workspace.store';

/** An execution with how many of its events have happened, read from its record once its clock has started. */
interface Row {
  execution: ExecutionView;
  events: { happened: number; total: number } | null;
}

/**
 * The scenario's executions, newest first: each one's status, when it started, its clock, how many events are done,
 * and Open (or Review once it has finished). Execute, in the scenario's head, makes a new one.
 */
@Component({
  selector: 'app-executions-page',
  standalone: true,
  imports: [DatePipe, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="sheet">
      <h1>Executions</h1>
      <p class="sub">Each execution is one run of this scenario, with its own record and, when the scenario has a network, its own network. Execute it from the scenario’s head once it is ready.</p>
      @if (error(); as e) { <p class="error" role="alert">{{ e }}</p> }
      <div class="grid">
        <table aria-label="Executions">
          <thead><tr><th scope="col">Execution</th><th scope="col">Status</th><th scope="col">Started</th><th scope="col">Clock</th><th scope="col">Events</th><th scope="col"><span class="hidden">Open</span></th></tr></thead>
          <tbody>
            @for (row of rows(); track row.execution.id) {
              @let e = row.execution;
              <tr [attr.data-id]="e.id">
                <td>
                  <a class="title" [routerLink]="['/scenarios', e.scenarioId, 'executions', e.id]">{{ e.name }}</a>
                  <span class="meta">Created by {{ e.createdBy }}@if (e.scenarioVersion) { from version {{ e.scenarioVersion }}}</span>
                </td>
                <td><span class="sb-pill" [class]="status[e.status].tone">@if (e.status === 'running') {<span class="sb-dot ok"></span>}{{ status[e.status].label }}</span></td>
                <td class="meta">{{ e.clock.startedAt ? (e.clock.startedAt | date: 'MMM d, HH:mm') : 'Not started' }}</td>
                <td class="meta mono">{{ clock(e) }}</td>
                <td class="meta">{{ row.events ? row.events.happened + ' of ' + row.events.total + ' done' : '—' }}</td>
                <td class="actions"><a class="sb-button" [class.primary]="underway(e)" [routerLink]="['/scenarios', e.scenarioId, 'executions', e.id]">{{ finished(e) ? 'Review' : 'Open' }}</a></td>
              </tr>
            } @empty {
              <tr class="none"><td colspan="6">{{ loaded() ? 'No executions yet.' : 'Reading the executions…' }}</td></tr>
            }
          </tbody>
        </table>
      </div>
    </section>`,
  styles: [`
    .sheet { max-width: 1400px; margin: 20px auto 40px; padding: 0 24px; }
    h1 { font-size: var(--sb-title); }
    .sub { margin: 4px 0 12px; color: var(--sb-muted); }
    .error { color: var(--sb-error); }
    .grid { border: 1px solid var(--sb-line); border-radius: var(--sb-radius); background: var(--sb-surface); overflow: hidden; }
    table { width: 100%; border-collapse: collapse; }
    th { padding: 8px 12px; border-bottom: 1px solid var(--sb-line); background: var(--sb-canvas); font: 500 10px / 1.4 var(--sb-mono); letter-spacing: 0.12em;
      text-transform: uppercase; color: var(--sb-muted); text-align: left; white-space: nowrap; }
    td { padding: 10px 12px; border-bottom: 1px solid var(--sb-line); vertical-align: middle; }
    tbody tr:last-child td { border-bottom: 0; }
    .title { display: block; font-weight: 600; color: var(--sb-ink); text-decoration: none; }
    .title:hover { color: var(--sb-person); }
    .meta { font-size: var(--sb-small); color: var(--sb-muted); }
    .mono { font-family: var(--sb-mono); }
    .actions { text-align: right; }
    .actions .sb-button { display: inline-flex; text-decoration: none; }
    .none td { padding: 20px 12px; color: var(--sb-muted); }
    .hidden { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); }
  `]
})
export class ExecutionsPageComponent {
  private readonly api = inject(BuilderApiService);
  private readonly store = inject(WorkspaceStore);
  protected readonly rows = signal<Row[]>([]);
  protected readonly loaded = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly status = EXECUTION_STATUS;
  protected readonly underway = isUnderway;
  protected readonly finished = isFinished;

  private readonly readAt = signal(Date.now());
  private readonly now = signal(Date.now());
  private readonly running = computed(() => this.rows().some(r => r.execution.clock.state === 'running'));

  constructor() {
    effect(() => {
      const id = this.store.scenarioId();
      if (id) {
        untracked(() => this.load(id));
      }
    });
    // Running clocks tick.
    const tick = setInterval(() => {
      if (this.running()) this.now.set(Date.now());
    }, 1000);
    inject(DestroyRef).onDestroy(() => clearInterval(tick));
  }

  protected clock(e: ExecutionView): string {
    return e.clock.state === 'notStarted' ? '—' : clockText(elapsedAt(e, this.readAt(), this.now()));
  }

  private load(id: number): void {
    this.api.getExecutions(id).subscribe({
      next: list => {
        this.readAt.set(Date.now());
        this.now.set(Date.now());
        this.rows.set(list.map(execution => ({ execution, events: null })));
        this.loaded.set(true);
        // How far each started one got, from its record; one that can't be read just shows no count.
        const started = list.filter(e => e.clock.state !== 'notStarted' && e.chronicleId);
        if (!started.length) return;
        forkJoin(started.map(e => this.api.getExecutionTimeline(id, e.id).pipe(
          map(t => ({ id: e.id, events: t.unavailable ? null : { happened: t.counts.happened ?? 0, total: t.counts.events } })),
          catchError(() => of({ id: e.id, events: null }))
        ))).subscribe(counts => {
          const byId = new Map(counts.map(c => [c.id, c.events] as const));
          this.rows.update(rows => rows.map(r => byId.has(r.execution.id) ? { ...r, events: byId.get(r.execution.id) ?? null } : r));
        });
      },
      error: e => {
        this.loaded.set(true);
        this.error.set(errorMessage(e));
      }
    });
  }
}
