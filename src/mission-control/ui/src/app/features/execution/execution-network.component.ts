import { ChangeDetectionStrategy, Component, computed, input, linkedSignal, output } from '@angular/core';
import { DatePipe } from '@angular/common';
import { RunState } from '../../core/models/grayspace.model';
import { ExecutionDetail } from '../../core/services/builder-api.service';

/** States a network moves out of by itself; the page follows it more often while it is in one and not halted. */
export const MOVING: RunState[] = ['creating', 'preparing', 'deploying', 'tearingDown', 'removing'];

const LABELS: Record<RunState, string> = {
  creating: 'Creating its deployment',
  preparing: 'Preparing',
  deploying: 'Deploying the core and the enclave',
  live: 'Live',
  tearingDown: 'Tearing down',
  removing: 'Removing its deployment',
  removed: 'Removed'
};

/**
 * An execution's network on GraySpace: its own deployment, with its own core and an instance of the scenario's
 * enclave. While it is being built, its state, job, hosts and log show open; once it is live, a line that opens to
 * them. Retry a halted step, and tear the network down when the execution is over. A participant is told where it
 * stands and is given no details: the API keeps its job, hosts and log from them.
 */
@Component({
  selector: 'app-execution-network',
  standalone: true,
  imports: [DatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (detail().execution.network; as n) {
      <section class="network" [class.problem]="n.halted || !!n.problem" aria-labelledby="network-title">
        <div class="head">
          <h2 id="network-title">Network</h2>
          <span class="state" data-testid="network-state" [class.is-live]="n.state === 'live'" [class.is-halted]="n.halted">
            {{ label(n.state) }}@if (n.halted) { (stopped) }@if (moving()) { … }
          </span>
          <span class="meta">
            @if (n.deployment) { GraySpace deployment <code>{{ n.deployment }}</code> · }core {{ n.coreVersion }} ({{ n.coreScope }}) · enclave {{ n.enclave }}@if (n.enclaveVersion) { {{ n.enclaveVersion }}}
            @if (n.removed) { · removed {{ n.removed | date: 'MMM d HH:mm' }} }
          </span>
          <span class="buttons">
            @if (details()) {
              <button class="sb-button ghost" type="button" [attr.aria-expanded]="open()" (click)="open.set(!open())">{{ open() ? 'Hide details' : 'Details' }}</button>
            }
            @if (canControl()) {
              @if (n.halted) {
                <button class="sb-button" type="button" data-testid="retry" [disabled]="busy()" (click)="retry.emit()">Retry</button>
              }
              @if (canTearDown()) {
                <button class="sb-button" type="button" data-testid="teardown" [disabled]="busy() || !tearDownNow()" [attr.title]="tearDownNow() ? null : 'End the execution first.'"
                  (click)="teardown.emit()">Tear down</button>
              }
            }
          </span>
        </div>
        @if (n.problem) {
          <p class="error" data-testid="network-problem">{{ n.problem }}</p>
        }
        @if (n.state !== 'live' && n.state !== 'removed' && !n.halted && !n.teardownRequested) {
          <p class="aside">GraySpace is building this execution’s own network. It takes a while, and carries on with the page closed. The clock can start once it is live.</p>
        }
        @if (canControl() && canTearDown() && !tearDownNow()) {
          <p class="aside">End the execution before you tear its network down.</p>
        }
        @if (details() && open()) {
          <div class="detail">
            @if (n.url && n.state !== 'removed') {
              <p class="aside">GraySpace address for GHOSTS and other apps: <code data-testid="network-url">{{ n.url }}</code></p>
            }
            @if (detail().unavailable; as why) { <p class="aside">{{ why }}</p> }
            @if (detail().job; as job) {
              <p class="aside">{{ job.kind }} job <code>{{ job.id }}</code>: {{ job.state }}@if (job.stage) { at {{ job.stage }} }</p>
            }
            @if (detail().instance?.hosts?.length) {
              <ul class="hosts" aria-label="Hosts">
                @for (h of detail().instance!.hosts!; track h.name) {
                  <li><code>{{ h.hostname ?? h.name }}</code>@if (h.ip) { {{ h.ip }} }@if (h.public_ip) { · public {{ h.public_ip }} }@if (h.status) { · {{ h.status }} }</li>
                }
              </ul>
            }
            @if (detail().log) {
              <pre class="log" aria-label="Network job log">{{ detail().log }}</pre>
            }
          </div>
        }
      </section>
    }`,
  styles: [`
    .network { margin-bottom: 14px; padding: 12px 16px; border: 1px solid var(--sb-line); border-radius: var(--sb-radius); background: var(--sb-surface); }
    .network.problem { border-color: var(--sb-error-line); }
    .head { display: flex; align-items: center; flex-wrap: wrap; gap: 8px 14px; }
    h2 { font-size: 14px; }
    .state { font-size: var(--sb-small); font-weight: 500; color: var(--sb-attention); }
    .state.is-live { color: var(--sb-pass); }
    .state.is-halted { color: var(--sb-error); }
    .meta { font-size: var(--sb-small); color: var(--sb-muted); }
    .buttons { display: flex; gap: 8px; margin-left: auto; }
    .aside { margin: 8px 0 0; font-size: var(--sb-small); color: var(--sb-muted); }
    .error { margin: 8px 0 0; color: var(--sb-error); }
    .hosts { margin: 8px 0 0; padding-left: 18px; font-size: var(--sb-small); }
    .log { max-height: 240px; margin: 8px 0 0; padding: 8px 10px; overflow: auto; border-radius: 6px; background: var(--sb-canvas); font: 12px / 1.4 var(--sb-mono); white-space: pre-wrap; }
    code { font-family: var(--sb-mono); }
  `]
})
export class ExecutionNetworkComponent {
  readonly detail = input.required<ExecutionDetail>();
  readonly canControl = input(false);
  /** Whether how the network is built (its job, hosts and log) is this person's to read. */
  readonly details = input(true);
  readonly busy = input(false);
  readonly retry = output<void>();
  readonly teardown = output<void>();

  /** Open while the network is being built or has a problem; a person can open or close it either way. */
  private readonly building = computed(() => {
    const n = this.detail().execution.network;
    return !!n && (n.state !== 'live' && n.state !== 'removed' || n.halted || !!n.problem);
  });
  protected readonly open = linkedSignal(() => this.building());
  protected readonly moving = computed(() => {
    const n = this.detail().execution.network;
    return !!n && MOVING.includes(n.state) && !n.halted;
  });
  protected readonly canTearDown = computed(() => {
    const n = this.detail().execution.network;
    return !!n && n.state !== 'removed' && (!n.teardownRequested || n.halted);
  });
  /** The clock is where teardown leaves it: tear down before the start or after the end, not while it runs. */
  protected readonly tearDownNow = computed(() => {
    const clock = this.detail().execution.clock.state;
    return clock === 'notStarted' || clock === 'ended';
  });

  protected label(state: RunState): string {
    return LABELS[state] ?? state;
  }
}
