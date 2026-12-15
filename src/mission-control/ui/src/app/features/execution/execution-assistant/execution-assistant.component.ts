import { ChangeDetectionStrategy, Component, ElementRef, afterRenderEffect, inject, input, output, signal, viewChild } from '@angular/core';
import type { EventProposal } from '@mission-control/agent-web';
import { TimelineEventView } from '../../../core/models/execution.model';
import { offsetText } from '../../../shared/execution/execution-labels';
import { objectiveLabel } from '../execution-view';
import { ExecutionAssistantService } from './execution-assistant.service';

/**
 * The assistant beside an execution's feed. It starts when asked, reads the execution's timeline and what has
 * happened, and proposes events. Each proposal is violet until a person adds it (as it is, or after editing it) or
 * dismisses it; only a person adds an event.
 */
@Component({
  selector: 'app-execution-assistant',
  standalone: true,
  providers: [ExecutionAssistantService],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './execution-assistant.component.html',
  styleUrls: ['./execution-assistant.component.scss']
})
export class ExecutionAssistantComponent {
  protected readonly assistant = inject(ExecutionAssistantService);

  readonly scenarioId = input.required<number>();
  readonly executionId = input.required<number>();
  /** The person may run the execution, so may add the events the assistant proposes. */
  readonly canControl = input(false);
  /** Whether the person is one of the scenario's designers, who alone read its sources: the assistant searches them only then. */
  readonly canReadSources = input(false);
  /** The execution has ended: it takes no new events. */
  readonly ended = input(false);
  /** An event the person added from a proposal. */
  readonly added = output<TimelineEventView>();
  /** The person wants to change a proposal before adding it. */
  readonly edit = output<EventProposal>();

  protected readonly draft = signal('');
  protected readonly offsetText = offsetText;
  protected readonly objectiveLabel = objectiveLabel;
  private readonly log = viewChild<ElementRef<HTMLElement>>('log');

  constructor() {
    afterRenderEffect(() => {
      this.assistant.items();
      const el = this.log()?.nativeElement;
      if (el) {
        el.scrollTop = el.scrollHeight;
      }
    });
  }

  protected start(): void {
    void this.assistant.start(this.scenarioId(), this.executionId(), !this.canControl(), this.canReadSources());
  }

  protected send(): void {
    this.assistant.send(this.draft());
    this.draft.set('');
  }

  protected ask(text: string): void {
    this.assistant.send(text);
  }

  protected enter(event: Event): void {
    const key = event as KeyboardEvent;
    if (!key.shiftKey) {
      key.preventDefault();
      this.send();
    }
  }

  protected async add(proposal: EventProposal): Promise<void> {
    const added = await this.assistant.add(proposal);
    if (added) {
      this.added.emit(added);
    }
  }

  /** The page added a proposal after the person changed it. */
  markAdded(proposalId: string, added: TimelineEventView): void {
    this.assistant.markAdded(proposalId, added);
  }

  protected picked(event: Event): void {
    this.assistant.setModel((event.target as HTMLSelectElement).value);
  }
}
