import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { ExecutionTimeline, ExecutionView } from '../../core/models/execution.model';
import { EXECUTION_STATUS, clockText, offsetText, wontCarryOut } from '../../shared/execution/execution-labels';

export type ClockMove = 'start' | 'pause' | 'resume' | 'end';

/**
 * The strip across an execution's page: its status, its clock (ticking while it runs), how many events are done,
 * waiting and in need of someone, the next event, and what the person can do: add an event, start, pause or resume,
 * and end. While a readiness finding stops the start, Start reads "Start anyway…" and is no longer the primary button.
 */
@Component({
  selector: 'app-execution-strip',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="strip" [attr.data-status]="execution().status">
      <span class="sb-pill" [class]="status().tone" data-testid="status"><span class="sb-dot" [class]="status().tone"></span>{{ status().label }}</span>
      <span class="clock" data-testid="clock" [attr.aria-label]="'Clock ' + clock()">{{ clock() }}</span>
      @if (timeline(); as t) {
        <span class="chips">
          <span class="sb-pill ok">{{ t.counts.happened ?? 0 }} done</span>
          <span class="sb-pill">{{ waiting() }} waiting</span>
          @if (needsSomeone()) { <span class="sb-pill warn">{{ needsSomeone() }} {{ needsSomeone() === 1 ? 'needs' : 'need' }} someone</span> }
          @if (toConfirm()) { <span class="sb-pill agent">{{ toConfirm() }} to confirm</span> }
          @if (notScheduled()) { <span class="sb-pill warn">{{ notScheduled() }} not scheduled</span> }
        </span>
        @if (t.next && execution().clock.state !== 'ended') {
          <span class="next" data-testid="next"><strong>Next@if (t.next.offset) { at {{ offsetText(t.next.offset) }}}:</strong> {{ t.next.title }}</span>
        }
      }
      <span class="end">
        @if (canControl() && execution().clock.state !== 'ended' && execution().chronicleId) {
          <button class="sb-button" type="button" data-testid="add-event" [disabled]="busy()" (click)="addEvent.emit()">
            <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M8 3v10M3 8h10" /></svg>Add event
          </button>
        }
        @if (canControl()) {
          @switch (execution().clock.state) {
            @case ('notStarted') {
              @if (execution().status !== 'removed') {
                <button class="sb-button" [class.primary]="!stops()" type="button" data-testid="start" [disabled]="busy() || !startable()" [attr.title]="startable() ? null : 'The network isn’t live yet.'" (click)="move.emit('start')">
                  <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M5 3l8 5-8 5z" /></svg>{{ stops() ? 'Start anyway…' : 'Start' }}
                </button>
              }
            }
            @case ('running') {
              <button class="sb-button" type="button" data-testid="pause" [disabled]="busy()" (click)="move.emit('pause')">
                <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M5.5 3.5v9M10.5 3.5v9" /></svg>Pause
              </button>
            }
            @case ('paused') {
              <button class="sb-button primary" type="button" data-testid="resume" [disabled]="busy()" (click)="move.emit('resume')">
                <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M5 3l8 5-8 5z" /></svg>Resume
              </button>
            }
          }
          @if (execution().clock.state === 'running' || execution().clock.state === 'paused') {
            <button class="sb-button" type="button" data-testid="end" [disabled]="busy()" (click)="move.emit('end')">End execution</button>
          }
        }
      </span>
    </div>`,
  styles: [`
    .strip { display: flex; align-items: center; flex-wrap: wrap; gap: 10px 20px; margin-bottom: 14px; padding: 12px 16px; border: 1px solid var(--sb-line);
      border-left: 3px solid var(--sb-line-strong); border-radius: var(--sb-radius); background: var(--sb-surface); }
    .strip[data-status='running'] { border-left-color: var(--sb-pass); }
    .strip[data-status='paused'], .strip[data-status='deploying'] { border-left-color: var(--sb-attention); }
    .strip[data-status='failed'] { border-left-color: var(--sb-error); }
    .strip[data-status='ready'] { border-left-color: var(--sb-person); }
    .clock { font: 500 20px var(--sb-mono); color: var(--sb-ink); font-variant-numeric: tabular-nums; }
    .chips { display: flex; flex-wrap: wrap; gap: 6px; }
    .next { color: var(--sb-body); }
    .next strong { font-weight: 600; color: var(--sb-ink); }
    .end { display: flex; gap: 8px; margin-left: auto; }
    .sb-button { display: inline-flex; align-items: center; gap: 6px; }
    .sb-button svg { width: 14px; height: 14px; fill: none; stroke: currentColor; stroke-width: 1.5; stroke-linecap: round; stroke-linejoin: round; }
  `]
})
export class ExecutionStripComponent {
  readonly execution = input.required<ExecutionView>();
  readonly timeline = input<ExecutionTimeline | null>(null);
  /** The time on the clock now, in seconds. */
  readonly elapsed = input(0);
  /** The person may run the execution: an Owner, a Deployer, a Range Operator or an Administrator. */
  readonly canControl = input(false);
  readonly busy = input(false);
  /** How many readiness findings stop the start. */
  readonly stops = input(0);
  readonly move = output<ClockMove>();
  readonly addEvent = output<void>();

  protected readonly offsetText = offsetText;
  protected readonly status = computed(() => EXECUTION_STATUS[this.execution().status]);
  protected readonly clock = computed(() => clockText(this.elapsed()));
  /** With a network, the clock starts once the network is live. */
  protected readonly startable = computed(() => this.execution().status === 'ready');
  protected readonly needsSomeone = computed(() =>
    (this.timeline()?.phases ?? []).flatMap(p => p.events).filter(e => !e.happened && !e.assignments.length).length);
  private readonly open = computed(() => (this.timeline()?.phases ?? []).flatMap(p => p.events).filter(e => !e.happened && !e.assignments.some(a => a.state === 'confirmed')));
  /** Events an app proposed for, or drafted something for: a person confirms here, or approves in the app. */
  protected readonly toConfirm = computed(() => this.open().filter(e => e.assignments.some(a => a.state !== 'confirmed' && !wontCarryOut(a))).length);
  /** Events every app that answered says it won't carry out as things stand. */
  protected readonly notScheduled = computed(() => this.open().filter(e => e.assignments.length && e.assignments.every(wontCarryOut)).length);
  protected readonly waiting = computed(() => {
    const t = this.timeline();
    return t ? Math.max(0, (t.counts.remaining ?? 0) - this.needsSomeone()) : 0;
  });
}
