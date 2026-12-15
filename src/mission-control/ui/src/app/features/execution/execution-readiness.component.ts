import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { ReadinessFinding } from '../../core/models/execution.model';

/**
 * What stands between an execution and its start, above the strip with Start: the events that won't happen as the
 * timeline says, as the API found them in the execution's record. What stops the start comes first; what is only
 * worth knowing sits under it, closed when there is a lot of it. Each opens its event, where it can be settled.
 */
@Component({
  selector: 'app-execution-readiness',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="readiness" aria-labelledby="readiness-title">
      <h2 id="readiness-title">Before you start</h2>
      <p class="sub" data-testid="readiness-summary">{{ summary() }}</p>
      @if (stops().length) {
        <ul class="sb-checks" aria-label="Stops the start">
          @for (f of stops(); track $index) {
            <li data-tone="bad"><span class="sb-dot bad"></span><ng-container *ngTemplateOutlet="finding; context: { $implicit: f }" /></li>
          }
        </ul>
      }
      @if (warnings().length) {
        <details [open]="warnings().length <= foldAt">
          <summary>{{ warnings().length }} to know about</summary>
          <ul class="sb-checks" aria-label="To know about">
            @for (f of warnings(); track $index) {
              <li data-tone="warn"><span class="sb-dot warn"></span><ng-container *ngTemplateOutlet="finding; context: { $implicit: f }" /></li>
            }
          </ul>
        </details>
      }
    </section>
    <ng-template #finding let-f>
      <div>
        @if (f.plannedEventId) {
          <button class="open" type="button" [attr.data-code]="f.code" (click)="open.emit(f.plannedEventId)">{{ f.message }}</button>
        } @else {
          <span [attr.data-code]="f.code">{{ f.message }}</span>
        }
        @if (f.hint) { <small>{{ f.hint }}</small> }
      </div>
    </ng-template>`,
  styles: [`
    .readiness { margin-bottom: 14px; }
    h2 { font-size: 14px; }
    .sub { margin: 2px 0 8px; font-size: var(--sb-small); color: var(--sb-muted); }
    details { margin-top: 8px; }
    summary { margin-bottom: 6px; font-size: var(--sb-small); color: var(--sb-muted); cursor: pointer; }
    .open { padding: 0; border: 0; background: none; font: inherit; text-align: left; color: var(--sb-person); cursor: pointer; }
    .open:hover { text-decoration: underline; }
  `],
  imports: [NgTemplateOutlet]
})
export class ExecutionReadinessComponent {
  readonly findings = input.required<ReadinessFinding[]>();
  /** The event to open, by its planned event id. */
  readonly open = output<string>();

  /** More warnings than this start closed, so a tabletop's page stays short. */
  protected readonly foldAt = 5;

  protected readonly stops = computed(() => this.findings().filter(f => f.severity === 'stop'));
  protected readonly warnings = computed(() => this.findings().filter(f => f.severity !== 'stop'));
  protected readonly summary = computed(() => {
    const stops = this.stops().length;
    return stops
      ? `${stops} ${stops === 1 ? 'thing stops' : 'things stop'} the start. Settle ${stops === 1 ? 'it' : 'each'}, or start anyway and say why.`
      : 'Nothing stops the start.';
  });
}
