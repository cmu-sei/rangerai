import { ChangeDetectionStrategy, Component, computed, effect, inject, signal, untracked } from '@angular/core';
import { DatePipe } from '@angular/common';
import { RouterLink } from '@angular/router';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { ExecutionView } from '../../../core/models/execution.model';
import { BuilderApiService, errorMessage } from '../../../core/services/builder-api.service';
import { ExecuteDialogComponent, ExecuteTarget } from '../../../shared/execution/execute-dialog.component';
import { isUnderway, kindLabel, timelineSummary } from '../../../shared/execution/execution-labels';
import { WorkspaceStore } from '../workspace.store';

/**
 * A scenario's head, over every one of its pages: what it is, its name, and a row of facts (its status, the version
 * released, its owners, its network, its timeline, its executions), with Release for its owner and Execute once it is
 * ready.
 */
@Component({
  selector: 'app-scenario-head',
  standalone: true,
  imports: [DatePipe, RouterLink, MatSnackBarModule, ExecuteDialogComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './scenario-head.component.html',
  styleUrls: ['./scenario-head.component.scss']
})
export class ScenarioHeadComponent {
  protected readonly store = inject(WorkspaceStore);
  private readonly api = inject(BuilderApiService);
  private readonly snackBar = inject(MatSnackBar);

  protected readonly owners = signal<string[]>([]);
  protected readonly executions = signal<ExecutionView[]>([]);
  protected readonly releasing = signal(false);
  protected readonly executing = signal(false);

  protected readonly label = computed(() => {
    const type = this.store.scenarioType();
    return type ? `Scenario · ${kindLabel(type.kind)}, ${type.name}` : 'Scenario';
  });
  protected readonly ready = computed(() => this.store.facts()?.status === 'ready');
  protected readonly timelineText = computed(() => {
    const timeline = this.store.timeline();
    return timeline ? timelineSummary(timeline.phases) : null;
  });
  /** The execution running now, if one is. */
  protected readonly underway = computed(() => this.executions().find(isUnderway) ?? null);
  protected readonly executionsText = computed(() => {
    const count = Math.max(this.store.facts()?.executions ?? 0, this.executions().length);
    if (!count) {
      return 'None yet';
    }
    const running = this.executions().filter(isUnderway).length;
    return running ? `${count}, ${running === 1 ? 'one' : running} running` : String(count);
  });

  protected readonly target = computed<ExecuteTarget | null>(() => {
    const progress = this.store.progress();
    const facts = this.store.facts();
    if (!progress || !facts) {
      return null;
    }
    return {
      id: this.store.scenarioId(),
      name: this.store.name() ?? 'this scenario',
      scenarioTypeId: progress.scenarioTypeId,
      scenarioTypeVersion: progress.scenarioTypeVersion,
      releasedVersion: facts.release?.version,
      released: facts.release?.released,
      changedSinceRelease: facts.release?.changedSince,
      releaseIncomplete: facts.release?.incomplete
    };
  });

  constructor() {
    effect(() => {
      const id = this.store.scenarioId();
      if (id) {
        untracked(() => this.loadAround(id));
      }
    });
  }

  protected release(): void {
    this.releasing.set(true);
    this.api.release(this.store.scenarioId()).subscribe({
      next: released => {
        this.releasing.set(false);
        this.snackBar.open(`Version ${released.version} is ready to execute.`, 'Close', { duration: 6000 });
        this.store.reloadDocument();
        this.store.loadTimeline();
      },
      error: e => {
        this.releasing.set(false);
        this.snackBar.open(errorMessage(e), 'Close');
        this.store.reloadDocument(); // a release that stopped part-way shows as unfinished
      }
    });
  }

  protected executed(): void {
    this.executing.set(false);
  }

  private loadAround(id: number): void {
    this.api.getMembers(id).subscribe({
      next: members => this.owners.set(members.filter(m => m.role === 'Owner').map(m => m.username)),
      error: () => this.owners.set([])
    });
    this.api.getExecutions(id).subscribe({
      next: executions => this.executions.set(executions),
      error: () => this.executions.set([])
    });
  }
}
