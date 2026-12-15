import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { ReadinessFinding } from '../../core/models/execution.model';
import { DialogComponent } from '../../shared/components/dialog/dialog.component';

/**
 * Start anyway: shown instead of starting while a readiness finding stops the start. It lists what isn't ready and
 * asks why the person starts all the same; the reason is kept in the execution's record as an observation only exercise
 * control can read, not in the start milestone, which participants read.
 */
@Component({
  selector: 'app-start-anyway-dialog',
  standalone: true,
  imports: [DialogComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <app-dialog labelledBy="start-anyway-title" (closed)="dismiss()">
      <h2 id="start-anyway-title">Start anyway?</h2>
      <p class="lede">{{ stops().length === 1 ? 'This isn’t ready, and may not happen as the timeline says:' : 'These aren’t ready, and may not happen as the timeline says:' }}</p>
      <ul class="sb-checks" aria-label="Not ready">
        @for (f of stops(); track $index) {
          <li data-tone="bad"><span class="sb-dot bad"></span><div>{{ f.message }}</div></li>
        }
      </ul>
      <form (submit)="$event.preventDefault(); submit()">
        <label for="start-anyway-reason">Why start anyway? Your reason is kept in the execution’s record.</label>
        <textarea class="sb-field" id="start-anyway-reason" name="reason" rows="2" maxlength="500" required placeholder="For example, The NPC emails are optional today."
          [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea>
        @if (error(); as e) { <p class="error" role="alert">{{ e }}</p> }
        <div class="end">
          <button class="sb-button ghost" type="button" [disabled]="busy()" (click)="dismiss()">Cancel</button>
          <button class="sb-button primary" type="submit" [disabled]="busy() || !ready()">Start anyway</button>
        </div>
      </form>
    </app-dialog>`
})
export class StartAnywayDialogComponent {
  /** The findings that stop the start. */
  readonly stops = input.required<ReadinessFinding[]>();
  readonly busy = input(false);
  /** Why the API refused, when it did. */
  readonly error = input<string | null>(null);
  readonly closed = output<void>();
  /** The reason, trimmed and not blank. */
  readonly start = output<string>();

  protected readonly reason = signal('');
  protected readonly ready = computed(() => this.reason().trim().length > 0);

  protected submit(): void {
    if (!this.busy() && this.ready()) {
      this.start.emit(this.reason().trim());
    }
  }

  protected dismiss(): void {
    if (!this.busy()) {
      this.closed.emit();
    }
  }
}
