import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { AssignmentView } from '../../core/models/execution.model';
import { carrierName, wontCarryOut } from './execution-labels';

/**
 * One assignment of an event, as both event drawers show it: who carries the event out, how, and where that stands.
 * A proposed assignment can be confirmed here when the person may; one that needs approval is approved in its own app,
 * unless the app drafted nothing (no reference): then it is saying it won't carry the event out, in its own words.
 */
@Component({
  selector: 'app-assignment',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'assignment', '[attr.data-state]': 'assignment().state' },
  styles: `
    :host { display: block; }
    p { margin: 6px 0 0; color: var(--sb-body); }
    .end { display: flex; gap: 8px; margin-top: 10px; }
  `,
  template: `
    @let a = assignment();
    <span class="sb-pill" [class.agent]="a.state !== 'confirmed' && !wontCarryOut(a)" [class.warn]="wontCarryOut(a)"><span class="sb-dot" [class.ok]="a.state === 'confirmed'" [class.warn]="a.state !== 'confirmed'"></span>{{ carrierName(a.by) }}</span>
    @switch (a.state) {
      @case ('confirmed') {
        @if (a.by === 'excon') {
          <p>A person on the exercise control team delivers this event when its time comes.@if (a.how) { {{ a.how }} }</p>
        } @else if (executing()) {
          <p>{{ carrierName(a.by) }} does this@if (a.how) { with: <strong>{{ a.how }}</strong>}, on the clock.</p>
        } @else {
          <p>{{ carrierName(a.by) }} will do this@if (a.how) { with: <strong>{{ a.how }}</strong>}.</p>
        }
      }
      @case ('proposed') {
        <p>{{ carrierName(a.by) }} matched this event to: <strong>{{ a.how ?? a.reference ?? 'a way of its own' }}</strong>. It was matched from the event’s wording, so check it is right.</p>
        @if (canConfirm()) {
          <div class="end"><button class="sb-button primary" type="button" [disabled]="busy()" (click)="confirmed.emit()">Confirm</button></div>
        }
      }
      @case ('needsApproval') {
        @if (wontCarryOut(a)) {
          <p data-testid="wont-carry-out">{{ carrierName(a.by) }} will not carry this event out as things stand.@if (a.how) { It says: <strong>{{ a.how }}</strong>}</p>
        } @else {
          <p>Nothing {{ carrierName(a.by) }} already has fits this event, so it drafted something new@if (a.how) {: <strong>{{ a.how }}</strong>}. A person approves it in {{ carrierName(a.by) }} before it can run.</p>
        }
      }
    }`
})
export class AssignmentComponent {
  readonly assignment = input.required<AssignmentView>();
  /** The person may confirm a proposed assignment here. */
  readonly canConfirm = input(false);
  readonly busy = input(false);
  /** Shown in an execution, where the app acts on the clock, not in the scenario's plan. */
  readonly executing = input(false);

  readonly confirmed = output<void>();

  protected readonly carrierName = carrierName;
  protected readonly wontCarryOut = wontCarryOut;
}
