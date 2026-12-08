import { Injectable, computed, inject, signal } from '@angular/core';
import { forkJoin, switchMap } from 'rxjs';
import { BuilderApiService, errorMessage } from '../../core/services/builder-api.service';
import { AnsweredView, ScenarioType, Progress, ScenarioStatus } from '../../core/models/builder.model';
import { ScenarioTimeline } from '../../core/models/execution.model';
import { canDeploy, canEdit, canOwn } from '../../core/services/access';
import { MeService } from '../../core/services/me.service';

/** What the scenario's head shows of it, read from the pull document. */
export interface ScenarioFacts {
  slug: string | null;
  status: ScenarioStatus;
  release: { version: number; released: string; by: string; changedSince: boolean; incomplete?: boolean } | null;
  executions: number;
  /** The scenario's objectives, by id (O1), for the timeline's tags. */
  objectives: { id: string; text: string }[];
}

/**
 * One scenario's state for its workspace pages and agent panel, provided by the scenario shell.
 * Every write is followed by refresh(), so each page shows what the API now holds.
 */
@Injectable()
export class WorkspaceStore {
  private readonly api = inject(BuilderApiService);
  private readonly me = inject(MeService).me;

  readonly scenarioId = signal(0);
  readonly name = signal<string | null>(null);
  /** The version of the scenario format the pull document is in, read from the document itself. */
  readonly schemaVersion = signal<string | null>(null);
  readonly scenarioType = signal<ScenarioType | null>(null);
  readonly progress = signal<Progress | null>(null);
  readonly facts = signal<ScenarioFacts | null>(null);
  /** The timeline, with who carries out each event; read by the Timeline page and the head. */
  readonly timeline = signal<ScenarioTimeline | null>(null);
  readonly timelineError = signal<string | null>(null);
  readonly error = signal<string | null>(null);
  /** The stage the Questions page shows. It follows the open stage whenever a new one opens. */
  readonly selectedStage = signal(0);

  /** The person's membership of the scenario (Owner, Editor, Deployer or Participant); null when they have none. */
  readonly yourRole = computed(() => this.progress()?.yourRole ?? null);
  /** Changes the scenario (Owner, Editor, Administrator); anyone else gets a read-only workspace. */
  readonly canEdit = computed(() => canEdit(this.me(), this.yourRole()));
  /** Deploys its range (Owner, Deployer, Range Operator, Administrator). */
  readonly canDeploy = computed(() => canDeploy(this.me(), this.yourRole()));
  /** Renames, archives, hands over decisions, publishes and manages members (Owner, Administrator). */
  readonly canOwn = computed(() => canOwn(this.me(), this.yourRole()));
  readonly answers = computed(() => new Map((this.progress()?.answered ?? []).map(a => [a.id, a] as const)));

  private openStage = -1;

  load(scenarioId: number): void {
    this.scenarioId.set(scenarioId);
    this.api.getProgress(scenarioId).pipe(
      switchMap(progress => forkJoin({ progress: [progress], scenarioType: this.api.getScenarioType(progress.scenarioTypeId, progress.scenarioTypeVersion), doc: this.api.pull(scenarioId) }))
    ).subscribe({
      next: ({ progress, scenarioType, doc }) => {
        this.scenarioType.set(scenarioType);
        this.readDocument(doc);
        this.apply(progress);
      },
      error: e => this.error.set(errorMessage(e))
    });
    this.loadTimeline();
  }

  /** The pull document again: after a release, or anything else the head shows. */
  reloadDocument(): void {
    this.api.pull(this.scenarioId()).subscribe({
      next: doc => this.readDocument(doc),
      error: e => this.error.set(errorMessage(e))
    });
  }

  loadTimeline(): void {
    this.api.getTimeline(this.scenarioId()).subscribe({
      next: timeline => {
        this.timeline.set(timeline);
        this.timelineError.set(null);
      },
      error: e => this.timelineError.set(errorMessage(e))
    });
  }

  private readDocument(doc: Record<string, unknown>): void {
    this.name.set(typeof doc['name'] === 'string' ? doc['name'] : null);
    this.schemaVersion.set(typeof doc['schemaVersion'] === 'string' ? doc['schemaVersion'] : null);
    const release = doc['release'] as ScenarioFacts['release'] | undefined;
    const objectives = Array.isArray(doc['objectives']) ? (doc['objectives'] as { id?: unknown; text?: unknown }[]) : [];
    this.facts.set({
      slug: typeof doc['slug'] === 'string' ? doc['slug'] : null,
      status: doc['status'] === 'ready' || release ? 'ready' : 'building',
      release: release ?? null,
      executions: typeof doc['executions'] === 'number' ? doc['executions'] : 0,
      objectives: objectives
        .filter(o => typeof o.id === 'string' && typeof o.text === 'string')
        .map(o => ({ id: o.id as string, text: o.text as string }))
    });
  }

  /** Progress again after a write, and the pull document with it: the head shows whether it changed since its release. */
  refresh(): void {
    this.api.getProgress(this.scenarioId()).subscribe({
      next: progress => this.apply(progress),
      error: e => this.error.set(errorMessage(e))
    });
    this.reloadDocument();
  }

  answer(questionId: string): AnsweredView | undefined {
    return this.answers().get(questionId);
  }

  /** Shows progress just read from the API. */
  apply(progress: Progress): void {
    if (progress.stage !== this.openStage) {
      this.openStage = progress.stage;
      this.selectedStage.set(progress.stage);
    }
    this.progress.set(progress);
    this.error.set(null);
  }
}
