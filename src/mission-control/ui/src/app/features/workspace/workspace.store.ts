import { Injectable, OnDestroy, computed, inject, signal } from '@angular/core';
import { forkJoin, switchMap } from 'rxjs';
import { BuilderApiService, errorMessage } from '../../core/services/builder-api.service';
import { AnsweredView, ChronicleStatus, ScenarioType, Progress, ScenarioStatus } from '../../core/models/builder.model';
import { ScenarioTimeline } from '../../core/models/execution.model';
import { canDeploy, canEdit, canOwn, participantType, readsAsParticipant } from '../../core/services/access';
import { MeService } from '../../core/services/me.service';

/** What the scenario's head shows of it, read from the pull document. */
export interface ScenarioFacts {
  slug: string | null;
  status: ScenarioStatus;
  /** The version its last execution was made from; null before the first. */
  version: number | null;
  /** Where its Chronicle record stands; null from an API that doesn't say. */
  chronicle: ChronicleStatus | null;
  executions: number;
  /** The scenario's objectives, by id (O1), for the timeline's tags. */
  objectives: { id: string; text: string }[];
}

/**
 * One scenario's state for its workspace pages and agent panel, provided by the scenario shell.
 * Every write is followed by refresh(), so each page shows what the API now holds.
 */
@Injectable()
export class WorkspaceStore implements OnDestroy {
  private readonly api = inject(BuilderApiService);
  private readonly me = inject(MeService).me;

  readonly scenarioId = signal(0);
  readonly name = signal<string | null>(null);
  /** The version of the scenario format the pull document is in, read from the document itself. */
  readonly schemaVersion = signal<string | null>(null);
  /** The scenario's type as the person reads it: for someone who is only a Participant, without what participants don't read. */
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
  /** Renames, archives, hands over decisions and manages members (Owner, Administrator). */
  readonly canOwn = computed(() => canOwn(this.me(), this.yourRole()));
  /**
   * Reads the scenario as a participant: the API gives them what participants read, so the workspace shows no more
   * than that. Nobody does until the scenario is read, which is when their membership is known.
   */
  readonly asParticipant = computed(() => !!this.progress() && readsAsParticipant(this.me(), this.yourRole()));
  readonly answers = computed(() => new Map((this.progress()?.answered ?? []).map(a => [a.id, a] as const)));

  private openStage = -1;
  /** The next look at the document while its Chronicle record is catching up. */
  private catchUp: ReturnType<typeof setTimeout> | null = null;

  ngOnDestroy(): void {
    this.stopCatchUp();
  }

  load(scenarioId: number): void {
    this.scenarioId.set(scenarioId);
    this.api.getProgress(scenarioId).pipe(
      switchMap(progress => forkJoin({ progress: [progress], scenarioType: this.api.getScenarioType(progress.scenarioTypeId, progress.scenarioTypeVersion), doc: this.api.pull(scenarioId) }))
    ).subscribe({
      next: ({ progress, scenarioType, doc }) => {
        this.scenarioType.set(readsAsParticipant(this.me(), progress.yourRole) ? participantType(scenarioType) : scenarioType);
        this.readDocument(doc);
        this.apply(progress);
      },
      error: e => this.error.set(errorMessage(e))
    });
    this.loadTimeline();
  }

  /** The pull document again: after anything the head shows may have changed. */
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
    const chronicle = (doc['chronicle'] as ChronicleStatus | undefined) ?? null;
    const objectives = Array.isArray(doc['objectives']) ? (doc['objectives'] as { id?: unknown; text?: unknown }[]) : [];
    this.facts.set({
      slug: typeof doc['slug'] === 'string' ? doc['slug'] : null,
      status: doc['status'] === 'ready' ? 'ready' : 'building',
      version: typeof doc['version'] === 'number' ? doc['version'] : null,
      chronicle,
      executions: typeof doc['executions'] === 'number' ? doc['executions'] : 0,
      objectives: objectives
        .filter(o => typeof o.id === 'string' && typeof o.text === 'string')
        .map(o => ({ id: o.id as string, text: o.text as string }))
    });
    // Mission Control writes the record a moment after a change: look again until it says so, less often while Chronicle is down.
    this.stopCatchUp();
    // A record Chronicle refused is looked at again too, as seldom as one it couldn't reach: it may be put right there.
    if (chronicle?.state === 'waiting' || chronicle?.state === 'refused') {
      this.catchUp = setTimeout(() => {
        this.reloadDocument();
        this.loadTimeline();
      }, chronicle.error ? CHRONICLE_DOWN_MS : CHRONICLE_SOON_MS);
    }
  }

  private stopCatchUp(): void {
    if (this.catchUp) {
      clearTimeout(this.catchUp);
    }
    this.catchUp = null;
  }

  /** Progress again after a write, and the pull document with it: the head shows its status and where its record stands. */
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
      // The open stage, or, where the person isn't shown it, the last stage before it that they are.
      const stages = this.scenarioType()?.stages ?? [];
      const shown = stages.some(s => s.number === progress.stage) ? progress.stage
        : (stages.filter(s => s.number < progress.stage).at(-1) ?? stages[0])?.number ?? progress.stage;
      this.selectedStage.set(shown);
    }
    this.progress.set(progress);
    this.error.set(null);
  }
}

/** How long after a change the document is read again for its Chronicle record, and how long while Chronicle isn't taking it. */
const CHRONICLE_SOON_MS = 3_000;
const CHRONICLE_DOWN_MS = 20_000;
