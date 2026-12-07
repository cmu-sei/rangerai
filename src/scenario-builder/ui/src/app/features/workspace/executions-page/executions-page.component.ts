import { ChangeDetectionStrategy, Component, effect, inject, signal, untracked } from '@angular/core';
import { DatePipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { ExecutionView } from '../../../core/models/execution.model';
import { BuilderApiService, errorMessage } from '../../../core/services/builder-api.service';
import { EXECUTION_STATUS } from '../../../shared/execution/execution-labels';
import { WorkspaceStore } from '../workspace.store';

/**
 * The scenario's executions, newest first, each linking to its page. A plain list for now: the page that follows and
 * controls executions replaces it.
 */
@Component({
  selector: 'app-executions-page',
  standalone: true,
  imports: [DatePipe, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="sheet">
      <h1>Executions</h1>
      <p class="sub">Each execution is one run of this scenario. Execute it from the scenario’s head.</p>
      @if (error(); as e) { <p class="error" role="alert">{{ e }}</p> }
      <ul class="list" aria-label="Executions">
        @for (e of executions(); track e.id) {
          <li>
            <a [routerLink]="['/scenarios', e.scenarioId, 'executions', e.id]">{{ e.name }}</a>
            <span class="sb-pill" [class]="status[e.status].tone">{{ status[e.status].label }}</span>
            <span class="meta">Created {{ e.created | date: 'MMM d, HH:mm' }} by {{ e.createdBy }}@if (e.scenarioVersion) {, version {{ e.scenarioVersion }}}</span>
          </li>
        } @empty {
          <li class="meta">No executions yet.</li>
        }
      </ul>
    </section>`,
  styles: [`
    .sheet { max-width: 1400px; margin: 20px auto 40px; padding: 0 24px; }
    h1 { font-size: var(--sb-title); }
    .sub { margin: 4px 0 12px; color: var(--sb-muted); }
    .error { color: var(--sb-error); }
    .list { margin: 0; padding: 0; list-style: none; border: 1px solid var(--sb-line); border-radius: var(--sb-radius); background: var(--sb-surface); }
    li { display: flex; align-items: center; gap: 10px; padding: 10px 16px; border-bottom: 1px solid var(--sb-line); }
    li:last-child { border-bottom: 0; }
    a { font-weight: 500; color: var(--sb-ink); text-decoration: none; }
    a:hover { color: var(--sb-person); }
    .meta { font-size: var(--sb-small); color: var(--sb-muted); }
  `]
})
export class ExecutionsPageComponent {
  private readonly api = inject(BuilderApiService);
  private readonly store = inject(WorkspaceStore);
  protected readonly executions = signal<ExecutionView[]>([]);
  protected readonly error = signal<string | null>(null);
  protected readonly status = EXECUTION_STATUS;

  constructor() {
    effect(() => {
      const id = this.store.scenarioId();
      if (id) {
        untracked(() => this.api.getExecutions(id).subscribe({
          next: list => this.executions.set(list),
          error: e => this.error.set(errorMessage(e))
        }));
      }
    });
  }
}
