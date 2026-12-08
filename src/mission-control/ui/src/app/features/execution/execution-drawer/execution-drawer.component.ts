import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, afterNextRender, computed, inject, input, output, signal } from '@angular/core';
import { CdkTrapFocus } from '@angular/cdk/a11y';
import { DatePipe } from '@angular/common';
import { AssignmentView, ClockState, TimelineEventView } from '../../../core/models/execution.model';
import { AssignmentComponent } from '../../../shared/execution/assignment.component';
import { carrierName, offsetText } from '../../../shared/execution/execution-labels';
import { objectiveLabel } from '../execution-view';

/**
 * One event of an execution, in a drawer on the right: its details, what has been reported of it, and who carries it
 * out, with what a person can do about that in this execution (give it to exercise control, confirm an app's
 * proposal). An event that hasn't happened can be done now, by hand: what the person says goes into the record.
 */
@Component({
  selector: 'app-execution-drawer',
  standalone: true,
  imports: [DatePipe, AssignmentComponent, CdkTrapFocus],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '(document:keydown.escape)': 'closed.emit()' },
  templateUrl: './execution-drawer.component.html',
  styleUrls: ['../../workspace/timeline-page/event-drawer/event-drawer.component.scss', './execution-drawer.component.scss']
})
export class ExecutionDrawerComponent {
  readonly event = input.required<TimelineEventView>();
  readonly clock = input.required<ClockState>();
  /** The person may run the execution. */
  readonly canControl = input(false);
  readonly busy = input(false);
  /** The scenario's objectives, by id (O1), for their names. */
  readonly objectives = input<{ id: string; text: string }[]>([]);

  readonly closed = output<void>();
  readonly carriedOut = output<{ event: TimelineEventView; note: string }>();
  readonly giveToExcon = output<TimelineEventView>();
  readonly confirmAssignment = output<{ event: TimelineEventView; assignment: AssignmentView }>();

  protected readonly note = signal('');
  protected readonly carrierName = carrierName;
  protected readonly offsetText = offsetText;
  protected readonly objectiveLabel = objectiveLabel;

  protected readonly ended = computed(() => this.clock() === 'ended');
  protected readonly hasExcon = computed(() => this.event().assignments.some(a => a.by === 'excon'));
  /** Done by hand: an event not yet happened, once the clock has started and until it ends. */
  protected readonly canDoNow = computed(() =>
    this.canControl() && !this.event().happened && (this.clock() === 'running' || this.clock() === 'paused'));
  /** A person carries it out: exercise control has it, or nobody does. */
  protected readonly byHand = computed(() => this.hasExcon() || !this.event().assignments.length);

  private readonly host = inject(ElementRef<HTMLElement>);

  constructor() {
    const before = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    afterNextRender(() => setTimeout(() => (this.host.nativeElement as HTMLElement).querySelector<HTMLElement>('.close')?.focus()));
    inject(DestroyRef).onDestroy(() => before?.focus());
  }

  protected objectiveName(id: string): string {
    const label = objectiveLabel(id);
    return this.objectives().find(o => o.id.toLowerCase() === label.toLowerCase())?.text ?? '';
  }

  protected doNow(): void {
    this.carriedOut.emit({ event: this.event(), note: this.note().trim() });
  }

  protected backdrop(event: MouseEvent): void {
    if (event.target === event.currentTarget) {
      this.closed.emit();
    }
  }
}
