import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { DatePipe } from '@angular/common';
import { Observable } from 'rxjs';
import { GsBaseVersion, RunDetail, RunState, RunView } from '../../../../core/models/grayspace.model';
import { BuilderApiService, errorMessage } from '../../../../core/services/builder-api.service';

/** States a run moves out of by itself; the list is polled while any run is in one and not halted. */
const MOVING: RunState[] = ['creating', 'preparing', 'deploying', 'tearingDown', 'removing'];

const LABELS: Record<RunState, string> = {
  creating: 'Creating its deployment',
  preparing: 'Preparing',
  deploying: 'Deploying',
  live: 'Live',
  tearingDown: 'Tearing down',
  removing: 'Removing its deployment',
  removed: 'Removed'
};

/**
 * The scenario's runs: each one a GraySpace deployment of its own, with its own core and an instance of the enclave,
 * so no run's injects reach another's, and tearing one down removes everything it had. Start one, follow it, retry it
 * when a job fails, and tear it down. The builder's API does the work, so a run carries on with the page closed.
 */
@Component({
  selector: 'app-runs-panel',
  standalone: true,
  imports: [DatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './runs-panel.component.html',
  styleUrls: ['./runs-panel.component.scss']
})
export class RunsPanelComponent {
  private readonly api = inject(BuilderApiService);

  readonly scenarioId = input.required<number>();
  /** GraySpace is connected and answering. */
  readonly connected = input(false);
  /** The person may deploy this scenario: start, retry and tear down runs. */
  readonly canDeploy = input(false);
  /** The core versions GraySpace ships, for the version picker. */
  readonly versions = input<GsBaseVersion[]>([]);

  protected readonly runs = signal<RunView[]>([]);
  /** The run opened for its job, log and hosts, as last read. */
  protected readonly detail = signal<RunDetail | null>(null);
  protected readonly openId = signal<number | null>(null);
  protected readonly busy = signal<string | null>(null);
  protected readonly note = signal<string | null>(null);
  protected readonly showRemoved = signal(false);

  protected readonly name = signal('');
  protected readonly coreVersion = signal('');
  protected readonly coreScope = signal('');

  protected readonly shown = computed(() => this.showRemoved() ? this.runs() : this.runs().filter(r => r.state !== 'removed'));
  protected readonly removedCount = computed(() => this.runs().filter(r => r.state === 'removed').length);
  private readonly moving = computed(() => this.runs().some(r => this.isMoving(r)));

  private timer: ReturnType<typeof setTimeout> | null = null;

  constructor() {
    effect(() => {
      const id = this.scenarioId();
      if (this.connected()) untracked(() => this.load(id));
    });
    inject(DestroyRef).onDestroy(() => this.stop());
  }

  protected label(run: RunView): string {
    return LABELS[run.state] ?? run.state;
  }

  protected isMoving(run: RunView): boolean {
    return MOVING.includes(run.state) && !run.halted;
  }

  protected canTearDown(run: RunView): boolean {
    return run.state !== 'removed' && (!run.teardownRequested || run.halted);
  }

  protected start(): void {
    this.act('start', this.api.startRun(this.scenarioId(), this.name().trim(), this.coreVersion(), this.coreScope()), run => {
      this.name.set('');
      this.note.set(`Created ${run.name}. It makes its own deployment on GraySpace, then deploys the core and the enclave in it; this takes a while.`);
    });
  }

  protected teardown(run: RunView): void {
    if (!confirm(`Tear down ${run.name}'s network? Its instance and core are destroyed and its deployment ${run.deployment || ''} removed from GraySpace.`)) {
      return;
    }
    this.act(`teardown-${run.id}`, this.api.teardownRun(this.scenarioId(), run.id), () => this.note.set(`Tearing down ${run.name}.`));
  }

  protected retry(run: RunView): void {
    this.act(`retry-${run.id}`, this.api.retryRun(this.scenarioId(), run.id), () => this.note.set(`Retrying ${run.name}.`));
  }

  protected toggle(run: RunView): void {
    if (this.openId() === run.id) {
      this.openId.set(null);
      this.detail.set(null);
      return;
    }
    this.openId.set(run.id);
    this.detail.set(null);
    this.readDetail(run.id);
  }

  protected value(event: Event): string {
    return (event.target as HTMLInputElement).value;
  }

  protected checked(event: Event): boolean {
    return (event.target as HTMLInputElement).checked;
  }

  /** The list, then again every 3 s while any run moves by itself; the open run's detail with it. */
  private load(id = this.scenarioId()): void {
    this.stop();
    this.api.getRuns(id).subscribe({
      next: runs => {
        this.runs.set(runs);
        const open = this.openId();
        if (open !== null) this.readDetail(open);
        if (this.moving()) this.timer = setTimeout(() => this.load(), 3000);
      },
      error: e => this.note.set(errorMessage(e))
    });
  }

  private readDetail(runId: number): void {
    this.api.getRun(this.scenarioId(), runId).subscribe({
      next: d => {
        if (this.openId() === runId) this.detail.set(d);
      },
      error: e => this.note.set(errorMessage(e))
    });
  }

  private act(name: string, call: Observable<RunView>, done: (run: RunView) => void): void {
    this.busy.set(name);
    this.note.set(null);
    call.subscribe({
      next: run => {
        this.busy.set(null);
        done(run);
        this.load();
      },
      error: e => {
        this.busy.set(null);
        this.note.set(errorMessage(e));
      }
    });
  }

  private stop(): void {
    if (this.timer) clearTimeout(this.timer);
    this.timer = null;
  }
}
