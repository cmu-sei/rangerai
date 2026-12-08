import { Subscription } from 'rxjs';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { Router, RouterLink } from '@angular/router';
import { BuilderApiService, errorMessage } from '../../core/services/builder-api.service';
import { EventKind, ScenarioSummary, ScenarioTypeSummary } from '../../core/models/builder.model';
import { ExecutionView } from '../../core/models/execution.model';
import { byKind } from '../../core/models/event-kinds';
import { can, canDeploy, canOwn } from '../../core/services/access';
import { MeService } from '../../core/services/me.service';
import { TopBarComponent } from '../../shared/components/top-bar/top-bar.component';
import { DialogComponent } from '../../shared/components/dialog/dialog.component';
import { ExecuteDialogComponent } from '../../shared/execution/execute-dialog.component';
import {
  EXECUTION_STATUS, carrierName, clockText, elapsedAt, isFinished, isUnderway, offsetText
} from '../../shared/execution/execution-labels';
import { HelpService } from '../../shared/help/help.service';
import { HowItWorksComponent } from './how-it-works/how-it-works.component';

type ScenarioFilter = 'all' | 'building' | 'ready';
type ExecutionFilter = 'all' | 'running' | 'finished';

/**
 * Mission Control's home page, a centred sheet: how it works, the executions running now, every scenario with its one
 * next step (Keep building, or Execute), and every execution. New scenario and Execute open their dialogs here.
 */
@Component({
  selector: 'app-home',
  standalone: true,
  imports: [DatePipe, RouterLink, TopBarComponent, DialogComponent, ExecuteDialogComponent, HowItWorksComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './home.component.html',
  styleUrls: ['./home.component.scss']
})
export class HomeComponent implements OnInit {
  private readonly api = inject(BuilderApiService);
  private readonly router = inject(Router);
  private readonly me = inject(MeService).me;
  protected readonly help = inject(HelpService);

  /** Content Developers and Administrators create scenarios. */
  protected readonly canCreate = computed(() => can(this.me(), 'CreateScenarios'));

  protected readonly scenarios = signal<ScenarioSummary[]>([]);
  protected readonly executions = signal<ExecutionView[]>([]);
  protected readonly scenarioTypes = signal<ScenarioTypeSummary[]>([]);
  protected readonly scenarioTypeGroups = computed(() => byKind(this.scenarioTypes()));
  protected readonly error = signal<string | null>(null);
  protected readonly loaded = signal(false);

  // The scenario list's filter, search and archived toggle.
  protected readonly scenarioFilter = signal<ScenarioFilter>('all');
  protected readonly query = signal('');
  protected readonly showArchived = signal(false);
  // The executions list's.
  protected readonly executionFilter = signal<ExecutionFilter>('all');
  protected readonly executionQuery = signal('');

  // The dialogs.
  protected readonly creating = signal(false);
  protected readonly newName = signal('');
  protected readonly newType = signal('');
  protected readonly createError = signal<string | null>(null);
  protected readonly executing = signal<ScenarioSummary | null>(null);

  /** Now, every second while an execution is under way, so its clock counts. */
  protected readonly now = signal(Date.now());
  /** When the executions were read: a running clock counts on from there. */
  private readAt = Date.now();
  private timer: ReturnType<typeof setInterval> | null = null;
  /** Set when reading the executions again failed: what is shown is as of then. */
  protected readonly stale = signal<Date | null>(null);
  private reading = false;
  private pending: Subscription | null = null;
  /** The page was left: nothing is read after that, whatever answers late. */
  private gone = false;
  /** When the executions were last asked for, answered or not. */
  private askedAt = 0;

  protected readonly status = EXECUTION_STATUS;
  protected readonly carrierName = carrierName;
  protected readonly offsetText = offsetText;

  private readonly listed = computed(() => this.scenarios().filter(s => this.showArchived() || !s.archived));
  protected readonly archivedCount = computed(() => this.scenarios().filter(s => s.archived).length);
  protected readonly scenarioCounts = computed(() => {
    const all = this.listed();
    return { all: all.length, building: all.filter(s => !ready(s)).length, ready: all.filter(ready).length };
  });

  protected readonly scenarioRows = computed(() => {
    const words = this.query().trim().toLowerCase();
    const filter = this.scenarioFilter();
    return this.listed()
      .filter(s => filter === 'all' || (filter === 'ready') === ready(s))
      .filter(s => !words || [s.name, s.slug, s.owner, this.scenarioTypeName(s.scenarioTypeId)].some(v => v.toLowerCase().includes(words)))
      .sort((a, b) => b.updated.localeCompare(a.updated));
  });

  protected readonly running = computed(() => this.executions().filter(isUnderway));

  protected readonly executionCounts = computed(() => {
    const all = this.executions();
    return { all: all.length, running: all.filter(isUnderway).length, finished: all.filter(isFinished).length };
  });

  protected readonly executionRows = computed(() => {
    const words = this.executionQuery().trim().toLowerCase();
    const filter = this.executionFilter();
    return this.executions()
      .filter(e => filter === 'all' || (filter === 'running' ? isUnderway(e) : isFinished(e)))
      .filter(e => !words || [e.name, e.scenarioName].some(v => v.toLowerCase().includes(words)));
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      // An answer after this would start the clock again, and with it the reading.
      this.gone = true;
      this.pending?.unsubscribe();
      this.stopClock();
    });
  }

  ngOnInit(): void {
    this.api.getScenarios().subscribe({
      next: scenarios => {
        this.scenarios.set(scenarios);
        this.loaded.set(true);
      },
      error: e => this.error.set(errorMessage(e))
    });
    this.loadExecutions();
    this.api.getScenarioTypes().subscribe(types => {
      this.scenarioTypes.set(types);
      this.newType.set(types[0]?.id ?? '');
    });
  }

  // ---- Scenarios ----

  protected owns(s: ScenarioSummary): boolean {
    return canOwn(this.me(), s.yourRole);
  }

  protected canExecute(s: ScenarioSummary): boolean {
    return canDeploy(this.me(), s.yourRole);
  }

  protected isReady(s: ScenarioSummary): boolean {
    return ready(s);
  }

  /** The line under a scenario's name: where it has got to. */
  protected where(s: ScenarioSummary): string {
    if (s.archived) {
      return 'Archived.';
    }
    if (!ready(s)) {
      return `Stage ${s.stage}. Updated ${new DatePipe('en-US').transform(s.updated, 'MMM d')}.`;
    }
    const released = s.released ? `, released ${new DatePipe('en-US').transform(s.released, 'MMM d')}` : '';
    return s.changedSinceRelease
      ? `Version ${s.releasedVersion}${released}. Changed since; release it again to include the changes.`
      : `Version ${s.releasedVersion}${released}.`;
  }

  /** How many executions, and how many of those are running. */
  protected executionsOf(s: ScenarioSummary): string {
    const count = s.executions ?? 0;
    if (!count) {
      return 'None yet';
    }
    const underway = this.executions().filter(e => e.scenarioId === s.id && isUnderway(e)).length;
    return underway ? `${count}, ${underway === 1 ? 'one' : underway} running` : String(count);
  }

  protected scenarioTypeName(id: string): string {
    return this.scenarioTypes().find(k => k.id === id)?.name ?? id;
  }

  /** The scenario type's kind of event, for its colour; none for a type no longer offered. */
  protected scenarioTypeKind(id: string): EventKind | null {
    const type = this.scenarioTypes().find(k => k.id === id);
    return type ? (type.kind ?? 'exercise') : null;
  }

  protected archive(s: ScenarioSummary, archived: boolean): void {
    this.error.set(null);
    this.api.archive(s.id, archived).subscribe({
      next: changed => this.scenarios.update(all => all.map(x => x.id === changed.id ? { ...x, ...changed } : x)),
      error: e => this.error.set(errorMessage(e))
    });
  }

  protected openNew(): void {
    this.newName.set('');
    this.createError.set(null);
    this.creating.set(true);
  }

  protected create(): void {
    const name = this.newName().trim();
    if (!name || !this.newType()) {
      return;
    }
    this.createError.set(null);
    this.api.createScenario(name, this.newType()).subscribe({
      next: scenario => {
        this.creating.set(false);
        this.router.navigate(['/scenarios', scenario.id, 'context']);
      },
      error: e => this.createError.set(errorMessage(e))
    });
  }

  // ---- Executions ----

  protected clock(e: ExecutionView): string {
    return clockText(elapsedAt(e, this.readAt, this.now()));
  }

  protected progressPercent(e: ExecutionView): number {
    const p = e.progress;
    return p && p.events ? Math.round((p.happened / p.events) * 100) : 0;
  }

  /** The scenario's membership, for whether the person may pause an execution of it. */
  protected canControl(e: ExecutionView): boolean {
    const scenario = this.scenarios().find(s => s.id === e.scenarioId);
    return canDeploy(this.me(), scenario?.yourRole);
  }

  protected move(e: ExecutionView, move: 'pause' | 'resume'): void {
    this.error.set(null);
    this.api.moveClock(e.scenarioId, e.id, move).subscribe({
      next: () => this.loadExecutions(),
      error: err => this.error.set(errorMessage(err))
    });
  }

  protected executed(): void {
    this.executing.set(null);
  }

  /**
   * Reads the executions. While any is under way they are read again every REFRESH_MS, so a clock someone else paused
   * or ended, and the events done since, show without a reload; a refresh that fails is tried again at the next.
   */
  private loadExecutions(refresh = false): void {
    if (this.gone) {
      return;
    }
    // Only the latest request answers: one asked before a pause or resume would bring back the state from before it.
    this.pending?.unsubscribe();
    this.reading = true;
    this.askedAt = Date.now();
    this.pending = this.api.getAllExecutions().subscribe({
      next: executions => {
        this.reading = false;
        this.stale.set(null);
        this.readAt = Date.now();
        this.now.set(this.readAt);
        this.executions.set(executions);
        this.stopClock();
        if (executions.some(isUnderway)) {
          this.timer = setInterval(() => this.tick(), 1000);
        }
      },
      error: e => {
        this.reading = false;
        if (refresh) {
          this.stale.set(new Date(this.readAt));
        } else {
          this.error.set(errorMessage(e));
        }
      }
    });
  }

  private tick(): void {
    this.now.set(Date.now());
    if (!this.reading && Date.now() - this.askedAt >= REFRESH_MS) {
      this.loadExecutions(true);
    }
  }

  private stopClock(): void {
    if (this.timer) clearInterval(this.timer);
    this.timer = null;
  }
}

/** How often the executions are read again while one is under way. */
const REFRESH_MS = 15_000;

/** Released: ready to execute. */
function ready(s: ScenarioSummary): boolean {
  return s.status === 'ready' || !!s.releasedVersion;
}
