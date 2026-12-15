import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { DecimalPipe } from '@angular/common';
import { ModelUse } from '../../core/models/builder.model';

/** How a call ended, in plain words; a reason not listed here shows as the model gave it. */
const ENDINGS: Record<string, string> = {
  stop: 'finished',
  tool_calls: 'called a tool',
  length: 'reached the output limit',
  content_filter: 'filtered',
  error: 'failed',
  timeout: 'stopped answering',
  cancelled: 'cancelled',
  none: 'ended without a reason'
};

export const endingLabel = (reason: string): string => ENDINGS[reason] ?? reason;

/**
 * Model use, added up: calls, tokens by model, and how the calls ended. The Log page shows a scenario's; Admin shows
 * every scenario's. Counts are the provider's own, so when some calls came with none it says the totals are short.
 */
@Component({
  selector: 'app-model-use',
  standalone: true,
  imports: [DecimalPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (use().calls === 0) {
      <p class="none" data-testid="model-use-none">No model calls recorded yet.</p>
    } @else {
      <p class="calls" data-testid="model-use-calls">
        {{ use().calls | number }} {{ use().calls === 1 ? 'call' : 'calls' }}@if (use().retries > 0) {<span>, {{ use().retries | number }} made again after the model was busy</span>}
      </p>
      <table>
        <thead>
          <tr>
            <th scope="col">Model</th>
            <th scope="col" class="n">Calls</th>
            <th scope="col" class="n">Input tokens</th>
            <th scope="col" class="n">From cache</th>
            <th scope="col" class="n">To cache</th>
            <th scope="col" class="n">Output tokens</th>
          </tr>
        </thead>
        <tbody>
          @for (row of use().byModel; track row.model) {
            <tr>
              <th scope="row">{{ row.model }}</th>
              <td class="n">{{ row.calls | number }}</td>
              <td class="n">{{ row.input | number }}</td>
              <td class="n">{{ row.cacheRead | number }}</td>
              <td class="n">{{ row.cacheWrite | number }}</td>
              <td class="n">{{ row.output | number }}</td>
            </tr>
          }
        </tbody>
      </table>
      <p class="key">Input tokens count everything the model read, including what it read from its cache and wrote to it.</p>
      @if (missing() > 0) {
        <p class="missing" data-testid="model-use-missing">
          {{ missing() | number }} of {{ use().calls | number }} {{ use().calls === 1 ? 'call' : 'calls' }} came with no token counts, so the totals are short by {{ missing() === 1 ? 'that call' : 'those calls' }}.
        </p>
      }
      <p class="endings" data-testid="model-use-endings">How calls ended: {{ endings() }}.</p>
    }`,
  styles: [`
    :host { display: block; }
    p { margin: 0 0 8px; }
    .none, .key, .endings { color: var(--sb-muted); }
    .key, .missing { font-size: var(--sb-small); }
    .missing { color: var(--sb-attention); }
    table { border-collapse: collapse; margin-bottom: 8px; }
    th, td { padding: 4px 20px 4px 0; text-align: left; font-weight: 400; border-bottom: 1px solid var(--sb-line); }
    thead th { font-size: var(--sb-small); color: var(--sb-muted); }
    .n { text-align: right; font-variant-numeric: tabular-nums; }
  `]
})
export class ModelUseComponent {
  readonly use = input.required<ModelUse>();

  protected readonly missing = computed(() => this.use().byModel.reduce((sum, row) => sum + row.missing, 0));

  /** "called a tool 8, finished 4": the most common ending first, as the API orders them. */
  protected readonly endings = computed(() =>
    this.use().stopReasons.map(ending => `${endingLabel(ending.reason)} ${ending.calls.toLocaleString('en-US')}`).join(', '));
}
