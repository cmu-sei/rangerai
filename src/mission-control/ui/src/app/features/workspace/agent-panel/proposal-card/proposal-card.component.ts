import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { answerText } from '../../../../shared/execution/execution-labels';
import { ProposalView } from '../../../../core/models/builder.model';
import { CitationsComponent } from '../../../../shared/citations/citations.component';

/**
 * A change the agent proposed to a stated answer. Only the owner applies or discards it. The passages it cites are
 * chips that open, so the owner can read what the change came from before deciding.
 */
@Component({
  selector: 'app-proposal-card',
  standalone: true,
  imports: [CitationsComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="card" [attr.data-status]="proposal().status">
      <div class="title">The agent proposes a change to {{ proposal().questionId }}</div>
      <div class="change">
        <span class="before">{{ show(proposal().before) }}</span>
        <span class="after">{{ proposal().after === null ? 'Doesn’t apply' : show(proposal().after) }}</span>
      </div>
      <div class="reason">{{ proposal().reason }}</div>
      @if (proposal().citations?.length) {
        <app-citations [citations]="proposal().citations!" [scenarioId]="scenarioId()" />
      }
      @if (proposal().status === 'pending') {
        @if (isOwner()) {
          <div class="actions">
            <button class="sb-button ghost" type="button" (click)="discard.emit()">Discard</button>
            <button class="sb-button primary" type="button" (click)="apply.emit()">Apply</button>
          </div>
        } @else {
          <div class="reason">Waiting for an owner or editor.</div>
        }
      } @else {
        <div class="status">{{ proposal().status === 'applied' ? 'Applied' : 'Discarded' }}</div>
      }
    </div>`,
  styles: [`
    .card { margin: 10px 0; padding: 12px; border: 1px solid var(--sb-agent); border-radius: var(--sb-radius); background: var(--sb-agent-soft); }
    .card[data-status='applied'], .card[data-status='discarded'] { border-color: var(--sb-line); background: var(--sb-surface); }
    .title { font-weight: 500; color: var(--sb-agent-ink); }
    .change { display: flex; flex-direction: column; gap: 2px; margin: 8px 0; overflow-wrap: anywhere; }
    .before { color: var(--sb-muted); text-decoration: line-through; }
    .after { color: var(--sb-ink); font-weight: 500; }
    .reason, .status { font-size: var(--sb-small); color: var(--sb-muted); }
    .actions { display: flex; justify-content: flex-end; gap: 6px; margin-top: 8px; }
  `]
})
export class ProposalCardComponent {
  readonly proposal = input.required<ProposalView>();
  /** Owners and editors (and Administrators) apply and discard; everyone else waits for them. */
  readonly isOwner = input(true);
  /** The scenario, to open the passages the proposal cites. */
  readonly scenarioId = input(0);
  readonly apply = output<void>();
  readonly discard = output<void>();

  protected show(value: unknown): string {
    return answerText(value);
  }
}
