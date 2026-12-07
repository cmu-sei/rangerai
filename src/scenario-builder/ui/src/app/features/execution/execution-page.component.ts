import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { ExecutionView } from '../../core/models/execution.model';
import { BuilderApiService, errorMessage } from '../../core/services/builder-api.service';
import { TopBarComponent } from '../../shared/components/top-bar/top-bar.component';
import { EXECUTION_STATUS, clockText } from '../../shared/execution/execution-labels';

/**
 * An execution's page, at /scenarios/{id}/executions/{executionId}: for now its name, status and clock, with links to
 * its scenario and its record. The live page (the clock's controls, the timeline as it happens, the feed) replaces it.
 */
@Component({
  selector: 'app-execution-page',
  standalone: true,
  imports: [DatePipe, RouterLink, TopBarComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-top-bar [crumb]="execution()?.scenarioName ?? null" />
    <div class="scroll">
      <section class="sheet">
        @if (error(); as e) { <p class="error" role="alert">{{ e }}</p> }
        @if (execution(); as e) {
          <span class="sb-label">Execution · of <a [routerLink]="['/scenarios', e.scenarioId, 'timeline']">{{ e.scenarioName }}</a>@if (e.scenarioVersion) {, version {{ e.scenarioVersion }}}</span>
          <h1>{{ e.name }}</h1>
          <p class="facts">
            <span class="sb-pill" [class]="status[e.status].tone">{{ status[e.status].label }}</span>
            <span class="mono">{{ clock(e) }}</span>
            <span class="meta">Created {{ e.created | date: 'MMM d, HH:mm' }} by {{ e.createdBy }}</span>
          </p>
          <p class="links">
            <a class="sb-button" [routerLink]="['/']">All executions</a>
            <a class="sb-button" [routerLink]="['/scenarios', e.scenarioId, 'timeline']">Open the scenario</a>
            @if (e.chronicleUrl) { <a class="sb-button" [href]="e.chronicleUrl" target="_blank" rel="noopener">Open its record in Chronicle</a> }
          </p>
        } @else if (!error()) {
          <p class="meta" role="status">Reading the execution…</p>
        }
      </section>
    </div>`,
  styles: [`
    :host { display: flex; flex-direction: column; height: 100%; }
    .scroll { flex: 1; min-height: 0; overflow: auto; }
    .sheet { max-width: 1400px; margin: 24px auto; padding: 0 24px; }
    .sb-label { display: block; margin-bottom: 8px; }
    .sb-label a { color: inherit; }
    h1 { font-size: 22px; }
    .facts { display: flex; align-items: center; gap: 12px; margin: 10px 0; }
    .mono { font: 500 17px var(--sb-mono); }
    .meta { font-size: var(--sb-small); color: var(--sb-muted); }
    .links { display: flex; gap: 8px; }
    .links .sb-button { display: inline-flex; align-items: center; text-decoration: none; }
    .error { color: var(--sb-error); }
  `]
})
export class ExecutionPageComponent implements OnInit {
  private readonly api = inject(BuilderApiService);
  private readonly route = inject(ActivatedRoute);
  protected readonly execution = signal<ExecutionView | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly status = EXECUTION_STATUS;

  ngOnInit(): void {
    // The scenario's id is its parent route's.
    const params = Object.assign({}, ...this.route.snapshot.pathFromRoot.map(r => r.params)) as Record<string, string>;
    const id = Number(params['id']);
    const executionId = Number(params['executionId']);
    this.api.getExecution(id, executionId).subscribe({
      next: d => this.execution.set(d.execution),
      error: e => this.error.set(errorMessage(e))
    });
  }

  protected clock(e: ExecutionView): string {
    return clockText(e.clock.elapsedSeconds);
  }
}
