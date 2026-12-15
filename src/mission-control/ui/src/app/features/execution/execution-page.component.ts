import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal, viewChild } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { Observable, forkJoin } from 'rxjs';
import type { EventProposal } from '@mission-control/agent-web';
import { MembershipRole, TimelineEvent } from '../../core/models/builder.model';
import { AddedEvent, AssignmentView, ExecutionTimeline, ExecutionView, ReadinessFinding, TimelineEventView } from '../../core/models/execution.model';
import { canDeploy, canEdit, readsAsParticipant } from '../../core/services/access';
import { BuilderApiService, ExecutionDetail, errorCode, errorMessage } from '../../core/services/builder-api.service';
import { MeService } from '../../core/services/me.service';
import { TopBarComponent } from '../../shared/components/top-bar/top-bar.component';
import { carrierName, elapsedAt } from '../../shared/execution/execution-labels';
import { EventDrawerComponent } from '../workspace/timeline-page/event-drawer/event-drawer.component';
import { ExecutionAssistantComponent } from './execution-assistant/execution-assistant.component';
import { ExecutionDrawerComponent } from './execution-drawer/execution-drawer.component';
import { ExecutionFeedComponent } from './execution-feed.component';
import { ExecutionNetworkComponent, MOVING } from './execution-network.component';
import { ExecutionReadinessComponent } from './execution-readiness.component';
import { ClockMove, ExecutionStripComponent } from './execution-strip.component';
import { ExecutionTimelineComponent } from './execution-timeline/execution-timeline.component';
import { StartAnywayDialogComponent } from './start-anyway-dialog.component';

/** How often the page reads the execution again: while its network is being built, and while it is live. */
export const REFRESH = { moving: 3000, live: 5000 };

const MOVES: Record<ClockMove, { done: string; ask?: string }> = {
  start: { done: 'The execution has started. The apps follow its clock.' },
  pause: { done: 'Paused. Nothing is carried out until you resume.' },
  resume: { done: 'Resumed.' },
  end: { done: 'The execution has ended. Its record is kept for the review.', ask: 'End the execution? The apps stop carrying out its events, and it can’t be started again.' }
};

/**
 * An execution's page, at /scenarios/{id}/executions/{executionId}: the strip with its status, clock, counts and next
 * event, and the controls for its clock; its network while GraySpace builds it; its timeline as it happens, with a
 * result for each event and the "now" line; what is being reported; and the assistant. Until the clock starts, what
 * isn't ready is listed above the strip, and Start asks for a reason while something there stops it. It reads the
 * execution again every few seconds while it is live, and the clock ticks between reads.
 */
@Component({
  selector: 'app-execution-page',
  standalone: true,
  imports: [
    RouterLink, MatSnackBarModule, TopBarComponent, ExecutionStripComponent, ExecutionNetworkComponent, ExecutionTimelineComponent,
    ExecutionFeedComponent, ExecutionDrawerComponent, ExecutionAssistantComponent, EventDrawerComponent, ExecutionReadinessComponent,
    StartAnywayDialogComponent
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './execution-page.component.html',
  styleUrls: ['./execution-page.component.scss']
})
export class ExecutionPageComponent implements OnInit {
  private readonly api = inject(BuilderApiService);
  private readonly route = inject(ActivatedRoute);
  private readonly snackBar = inject(MatSnackBar);
  private readonly me = inject(MeService).me;

  protected readonly scenarioId = signal(0);
  protected readonly executionId = signal(0);
  protected readonly detail = signal<ExecutionDetail | null>(null);
  protected readonly timeline = signal<ExecutionTimeline | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly busy = signal(false);
  /** The person's membership of the scenario, for what they may do. */
  private readonly role = signal<MembershipRole | null>(null);
  /** The person's membership has been read: until then nobody is taken for a participant. */
  private readonly roleRead = signal(false);
  protected readonly objectives = signal<{ id: string; text: string }[]>([]);

  /** The event open in the drawer, by its planned event id. */
  protected readonly open = signal<string | null>(null);
  /** Adding an event: from nothing, or from the assistant's proposal. */
  protected readonly adding = signal<{ from: EventProposal | null } | null>(null);

  /** When the execution was last read, and now: the clock counts between reads. */
  private readonly readAt = signal(Date.now());
  protected readonly now = signal(Date.now());

  protected readonly execution = computed(() => this.detail()?.execution ?? null);
  protected readonly canControl = computed(() => canDeploy(this.me(), this.role()));
  /** The scenario's designers read its sources; a Deployer or a Participant doesn't, and neither does their assistant. */
  /** Reads the scenario as a participant: the API gives them the execution without how its network is built. */
  protected readonly asParticipant = computed(() => this.roleRead() && readsAsParticipant(this.me(), this.role()));
  protected readonly canReadSources = computed(() => canEdit(this.me(), this.role()));
  protected readonly elapsed = computed(() => {
    const e = this.execution();
    if (!e) {
      return 0;
    }
    return elapsedAt(e, this.readAt(), this.now());
  });
  protected readonly ended = computed(() => this.execution()?.clock.state === 'ended');
  /** What stands between the execution and its start. It is about starting: gone once the clock has. */
  protected readonly readiness = computed(() => this.execution()?.clock.state === 'notStarted' ? this.timeline()?.readiness ?? [] : []);
  protected readonly stops = computed(() => this.readiness().filter(f => f.severity === 'stop'));
  /** The Start anyway dialog is open, and why the API refused the last try. */
  protected readonly startingAnyway = signal(false);
  protected readonly startError = signal<string | null>(null);
  protected readonly selected = computed(() => {
    const id = this.open();
    return id ? (this.timeline()?.phases ?? []).flatMap(p => p.events).find(e => e.id === id) ?? null : null;
  });
  protected readonly phaseNames = computed(() =>
    [...new Set((this.timeline()?.phases ?? []).map(p => p.name).filter((n): n is string => !!n))]);
  protected readonly channels = computed(() => [...new Set(['Email', 'Chat', 'Phone', 'Social', 'File', 'Report', 'Network', 'Computer use',
    ...(this.timeline()?.phases ?? []).flatMap(p => p.events).map(e => e.channel).filter((c): c is string => !!c)])]);
  private readonly assistant = viewChild(ExecutionAssistantComponent);
  protected readonly initial = computed<TimelineEvent | null>(() => this.adding()?.from?.event ?? null);

  private refreshTimer: ReturnType<typeof setTimeout> | null = null;
  private tick: ReturnType<typeof setInterval> | null = null;
  private gone = false;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.gone = true;
      this.stopRefresh();
      if (this.tick) clearInterval(this.tick);
    });
  }

  ngOnInit(): void {
    // The scenario's id is its parent route's.
    const params = Object.assign({}, ...this.route.snapshot.pathFromRoot.map(r => r.params)) as Record<string, string>;
    this.scenarioId.set(Number(params['id']));
    this.executionId.set(Number(params['executionId']));
    this.api.getProgress(this.scenarioId()).subscribe({
      next: p => {
        this.role.set(p.yourRole ?? null);
        this.roleRead.set(true);
      },
      error: () => this.role.set(null)
    });
    this.api.pull(this.scenarioId()).subscribe({
      next: doc => {
        const list = Array.isArray(doc['objectives']) ? (doc['objectives'] as { id?: unknown; text?: unknown }[]) : [];
        this.objectives.set(list.filter(o => typeof o.id === 'string' && typeof o.text === 'string').map(o => ({ id: o.id as string, text: o.text as string })));
      },
      error: () => this.objectives.set([])
    });
    this.load();
  }

  /** The execution and its timeline; again in a few seconds while it is live. */
  protected load(): void {
    this.stopRefresh();
    forkJoin({ detail: this.api.getExecution(this.scenarioId(), this.executionId()), timeline: this.api.getExecutionTimeline(this.scenarioId(), this.executionId()) })
      .subscribe({
        next: ({ detail, timeline }) => {
          this.detail.set(detail);
          this.timeline.set(timeline);
          this.readAt.set(Date.now());
          this.now.set(Date.now());
          this.error.set(null);
          // Settled while the person was being asked: Start is plain Start again.
          if (!this.stops().length) this.startingAnyway.set(false);
          this.follow(detail.execution);
        },
        error: e => {
          this.error.set(errorMessage(e));
          // A page left open keeps trying while the execution was live when last read.
          const last = this.execution();
          if (last) this.follow(last);
        }
      });
  }

  protected move(move: ClockMove): void {
    if (move === 'start') {
      this.start();
      return;
    }
    const ask = MOVES[move].ask;
    if (ask && !confirm(ask)) {
      return;
    }
    this.act(this.api.moveClock(this.scenarioId(), this.executionId(), move), MOVES[move].done);
  }

  /** Starts the clock, or, while something stops the start, asks why the person starts anyway. */
  private start(): void {
    if (this.stops().length) {
      this.startError.set(null);
      this.startingAnyway.set(true);
      return;
    }
    this.busy.set(true);
    this.api.moveClock(this.scenarioId(), this.executionId(), 'start').subscribe({
      next: () => this.started(),
      error: e => {
        this.busy.set(false);
        if (errorCode(e) === 'NOT_READY') {
          // An app decided since the page last read: show what stops it now, and ask.
          const findings = (e as { error?: { findings?: ReadinessFinding[] } }).error?.findings ?? [];
          const timeline = this.timeline();
          if (timeline) {
            this.timeline.set({ ...timeline, readiness: [...findings, ...(timeline.readiness ?? []).filter(f => f.severity !== 'stop')] });
          }
          this.startError.set(null);
          this.startingAnyway.set(true);
          this.load();
        } else {
          this.snackBar.open(errorMessage(e), 'Close');
        }
      }
    });
  }

  protected startAnyway(reason: string): void {
    this.busy.set(true);
    this.startError.set(null);
    this.api.startAnyway(this.scenarioId(), this.executionId(), reason).subscribe({
      next: () => {
        this.startingAnyway.set(false);
        this.started();
      },
      error: e => {
        this.busy.set(false);
        this.startError.set(errorMessage(e));
      }
    });
  }

  private started(): void {
    this.busy.set(false);
    this.snackBar.open(MOVES.start.done, 'Close', { duration: 4000 });
    this.load();
  }

  protected retry(): void {
    this.act(this.api.retryExecution(this.scenarioId(), this.executionId()), 'Retrying the network from where it stopped.');
  }

  protected teardown(): void {
    const e = this.execution();
    if (!e || !confirm(`Tear down ${e.name}’s network? Its instance and core are destroyed and its GraySpace deployment ${e.network?.deployment ?? ''} removed.`)) {
      return;
    }
    this.act(this.api.teardownExecution(this.scenarioId(), this.executionId()), `Tearing down ${e.name}’s network.`);
  }

  protected choose(event: TimelineEventView): void {
    this.openEvent(event.id);
  }

  protected openEvent(id: string): void {
    this.adding.set(null);
    this.open.set(id);
  }

  protected carryOut(change: { event: TimelineEventView; note: string }): void {
    this.act(this.api.carryOut(this.scenarioId(), this.executionId(), change.event.plannedEventId, change.note),
      `“${change.event.title}” is recorded as carried out.`, () => this.open.set(null));
  }

  protected giveToExcon(event: TimelineEventView): void {
    this.act(this.api.giveToExconInExecution(this.scenarioId(), this.executionId(), event.plannedEventId), `“${event.title}” is given to exercise control.`);
  }

  protected confirmAssignment(event: TimelineEventView, assignment: AssignmentView): void {
    this.act(this.api.confirmAssignmentInExecution(this.scenarioId(), this.executionId(), assignment.id),
      `${carrierName(assignment.by)} carries out “${event.title}”.`);
  }

  protected addEvent(): void {
    this.open.set(null);
    this.adding.set({ from: null });
  }

  protected editProposal(proposal: EventProposal): void {
    this.open.set(null);
    this.adding.set({ from: proposal });
  }

  /** Adds the event the person wrote, or changed from the assistant's proposal, to this execution. */
  protected saveEvent(event: TimelineEvent): void {
    const assistant = this.assistant();
    const from = this.adding()?.from ?? null;
    const body: AddedEvent = { visibility: from?.event.visibility ?? 'excon', ...withoutId(event) };
    this.busy.set(true);
    this.api.addExecutionEvent(this.scenarioId(), this.executionId(), body).subscribe({
      next: added => {
        this.busy.set(false);
        this.adding.set(null);
        if (from && assistant) assistant.markAdded(from.id, added);
        this.snackBar.open(`Added “${added.title}” to this execution.`, 'Close', { duration: 4000 });
        this.load();
      },
      error: e => {
        this.busy.set(false);
        this.snackBar.open(errorMessage(e), 'Close');
      }
    });
  }

  protected proposalAdded(event: TimelineEventView): void {
    this.snackBar.open(`Added “${event.title}” to this execution.`, 'Close', { duration: 4000 });
    this.load();
  }

  private act(call: Observable<unknown>, done: string, then?: () => void): void {
    this.busy.set(true);
    call.subscribe({
      next: () => {
        this.busy.set(false);
        this.snackBar.open(done, 'Close', { duration: 4000 });
        then?.();
        this.load();
      },
      error: e => {
        this.busy.set(false);
        this.snackBar.open(errorMessage(e), 'Close');
      }
    });
  }

  /** Reads again soon while the network moves or the execution is live, and ticks the clock while it runs. */
  private follow(e: ExecutionView): void {
    if (this.gone) {
      return;
    }
    const moving = !!e.network && MOVING.includes(e.network.state) && !e.network.halted;
    const live = e.status !== 'ended' && e.status !== 'removed' && e.status !== 'failed';
    if (moving || live) {
      this.refreshTimer = setTimeout(() => this.load(), moving ? REFRESH.moving : REFRESH.live);
    }
    if (e.clock.state === 'running' && !this.tick) {
      this.tick = setInterval(() => this.now.set(Date.now()), 1000);
    } else if (e.clock.state !== 'running' && this.tick) {
      clearInterval(this.tick);
      this.tick = null;
    }
  }

  private stopRefresh(): void {
    if (this.refreshTimer) clearTimeout(this.refreshTimer);
    this.refreshTimer = null;
  }
}

function withoutId(e: TimelineEvent): Omit<TimelineEvent, 'id'> {
  const { id: _, ...rest } = e;
  const out: Record<string, unknown> = {};
  for (const [k, v] of Object.entries(rest)) {
    if (v !== undefined && !(Array.isArray(v) && !v.length)) out[k] = v;
  }
  return out as Omit<TimelineEvent, 'id'>;
}
