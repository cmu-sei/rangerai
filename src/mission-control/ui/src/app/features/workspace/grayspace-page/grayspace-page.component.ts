import { peopleLines } from '../../../shared/execution/execution-labels';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, effect, inject, signal, untracked } from '@angular/core';
import { DOCUMENT, DatePipe, JsonPipe, NgTemplateOutlet } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { Observable, Subscription, firstValueFrom } from 'rxjs';
import { AnswerValue } from '../../../core/models/builder.model';
import { ReviewView,
  BaseJobView, EnclaveAnswer, EnclaveView, FollowView, GraySpaceOffers, GraySpaceStatus, GsAttach, GsFinding, GsHost, GsJob, GsPreflight,
  GsPutEnclaveResult, GsRole, GsServer, GsValidateResult, EnclaveSpec, GraySpaceCall
} from '../../../core/models/grayspace.model';
import { BuilderApiService, errorMessage } from '../../../core/services/builder-api.service';
import { can } from '../../../core/services/access';
import { MeService } from '../../../core/services/me.service';
import { labelFor } from '../../../shared/labels/question-label';
import { WorkspaceStore } from '../workspace.store';
import { EnclaveDiagramComponent } from './enclave-diagram/enclave-diagram.component';
import { OVERVIEW } from '../topology-page/topology-page.component';

/** One GraySpace decision: what it settles, the Terrain API routes behind it, and the network answers that feed it. */
interface Decision {
  id: string;
  title: string;
  decides: string;
  api: string[];
  answers: string[];
}

/** A place a site's edge or an internet host can join the core, as a select option. */
interface AttachOption {
  value: string;
  label: string;
  attach: GsAttach;
}

/**
 * Deploying a scenario's range to GraySpace, decision by decision: connect, see what GraySpace offers beside the scenario's
 * answers, build the enclave (saved as a draft as it's edited), then validate, save, plan, create, follow and destroy it.
 * The builder's API makes every GraySpace call; the token never reaches the browser.
 */
/** Addresses a container uses to reach Docker's host, which a browser on the host can't use. */
const DOCKER_INTERNAL_HOSTS = new Set(['172.17.0.1', 'host.docker.internal', 'gateway.docker.internal', '192.168.65.254']);

@Component({
  selector: 'app-grayspace-page',
  standalone: true,
  imports: [RouterLink, DatePipe, JsonPipe, NgTemplateOutlet, EnclaveDiagramComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './grayspace-page.component.html',
  styleUrls: ['./grayspace-page.component.scss']
})
export class GraySpacePageComponent {
  private readonly document = inject(DOCUMENT);
  protected readonly store = inject(WorkspaceStore);
  /** For the back link: show every target, rather than come straight back here. */
  protected readonly overview = OVERVIEW;
  private readonly api = inject(BuilderApiService);
  private readonly me = inject(MeService);

  protected readonly decisions: Decision[] = [
    { id: 'connection', title: 'Connection', decides: 'Which GraySpace builds the range, and whether it can run jobs now.', api: ['GET /deployments/{id}', 'GET /capabilities'], answers: [] },
    {
      id: 'core', title: 'Core', decides: 'The simulated internet the enclave joins: its version and health. An admin deploys, configures or destroys it.',
      api: ['GET /core', 'GET /core/versions', 'GET /core/preflight', 'POST /core/deploy', 'POST /core/configure', 'DELETE /core', 'GET /jobs?target=base'], answers: []
    },
    {
      id: 'enclave', title: 'Enclave', decides: 'Build a new enclave from this scenario, or reuse one already on GraySpace. Each save is a new version.',
      api: ['GET /enclaves', 'GET /enclaves/{slug}'], answers: ['rangeReference', 'buildLimits']
    },
    {
      id: 'sites', title: 'Sites and Segments', decides: 'Where each site’s edge router joins the core, how it’s addressed, and the segments behind it.',
      api: ['GET /attachment-points', 'GET /map'], answers: ['segments', 'connectivity']
    },
    {
      id: 'hosts', title: 'Hosts', decides: 'Each host’s segment, image, roles, size and count, and whether it gets a public address.',
      api: ['GET /capabilities'], answers: ['hosts', 'services', 'platforms', 'monitoring', 'telemetry', 'simulatedUsers', 'personas', 'planted']
    },
    { id: 'roles', title: 'Role Settings', decides: 'The values a role needs to be set up, given once for the enclave.', api: ['GET /capabilities'], answers: ['identity'] },
    { id: 'dns', title: 'DNS and Certificates', decides: 'The enclave’s domains and records, and the certificates its hosts serve.', api: ['GET /capabilities'], answers: [] },
    { id: 'conditions', title: 'Network Conditions', decides: 'Latency, jitter, loss and bandwidth on the core’s links while the instance runs.', api: ['GET /map'], answers: [] },
    {
      id: 'deploy', title: 'Deploy', decides: 'Check the enclave, plan it, and try an instance of it on the connected deployment. Executions go under Executions.',
      api: ['POST /enclaves/{slug}/validate', 'PUT /enclaves/{slug}', 'POST /enclaves/{slug}/plan', 'POST /instances', 'GET /instances/{id}', 'GET /jobs/{id}/log',
        'POST /jobs/{id}/cancel', 'POST /jobs/{id}/retry', 'DELETE /instances/{id}'], answers: []
    },
    {
      id: 'runs', title: 'Executions', decides: 'Each execution of the scenario gets a GraySpace deployment of its own, with its own core. Its page follows it, and removes it all when the execution is over.',
      api: ['POST /deployments', 'PUT /draft', 'POST /deploy', 'DELETE /base?destroy_instances=true', 'DELETE /deployments/{id}'], answers: []
    }
  ];

  protected readonly status = signal<GraySpaceStatus | null>(null);
  protected readonly offers = signal<GraySpaceOffers | null>(null);
  protected readonly enclave = signal<EnclaveView | null>(null);
  protected readonly follow = signal<FollowView | null>(null);
  protected readonly baseFollow = signal<BaseJobView | null>(null);
  /** The last check of the chosen version and scope; picking another clears it, so Deploy waits for a new check. */
  protected readonly preflight = signal<GsPreflight | null>(null);
  /** What the last core step said, or why it failed. */
  protected readonly baseNote = signal<string | null>(null);
  /** What Deploy everything is doing now, or where it stopped. */
  protected readonly quick = signal<string | null>(null);
  protected readonly quickRunning = signal(false);
  /** The last validate or save's findings, or a refusal's. */
  protected readonly findings = signal<GsFinding[] | null>(null);
  /** What the last deploy step said, or why it failed. */
  protected readonly note = signal<string | null>(null);
  protected readonly connectionError = signal<string | null>(null);
  protected readonly draftError = signal<string | null>(null);
  /** The step running now; every GraySpace button waits for it. */
  protected readonly busy = signal<string | null>(null);

  /** The address a connect is trying now; pressing Connect again drops that try for a new one. */
  protected readonly connectingTo = signal<string | null>(null);
  protected readonly draftUrl = signal('');
  protected readonly draftToken = signal('');
  protected readonly draftRouterPassword = signal('');
  protected readonly reuseSlug = signal('');
  protected readonly instancePrefix = signal('');
  protected readonly instanceVersion = signal('');
  protected readonly baseVersion = signal('');
  protected readonly baseScope = signal('');

  protected readonly admin = computed(() => can(this.me.me(), 'Administer'));
  /** A GraySpace is saved, though it may not answer now. */
  protected readonly saved = computed(() => this.status()?.connected ?? false);
  /** The saved GraySpace answered just now; every GraySpace step waits for it. */
  protected readonly connected = computed(() => this.saved() && !!this.status()?.answering);
  /** Whether the scenario's network is on GraySpace for review: off unless someone ticked it. */
  protected readonly review = signal<ReviewView | null>(null);
  /** GraySpace answers and the scenario has a deployment of its own there: what checks, plans and deploys the scenario's network needs. */
  protected readonly live = computed(() => this.connected() && this.review()?.state === 'on');
  /**
   * GraySpace's own UI, which opens on its map, for the link beside "Connected to". The saved address is
   * the one the builder's API reaches it on. A Docker-internal host there (the bridge gateway, say) means
   * nothing to the browser, so the link swaps in the host the browser has the builder open on, same port.
   */
  protected readonly mapUrl = computed(() => {
    const saved = this.status()?.url;
    if (!this.connected() || !saved) return null;
    try {
      const url = new URL(saved);
      if (DOCKER_INTERNAL_HOSTS.has(url.hostname)) url.hostname = this.document.location.hostname;
      // The map is GraySpace's UI at the server, not under the deployment's path (/deployments/{id}).
      const at = url.pathname.toLowerCase().indexOf('/deployments/');
      if (at >= 0) url.pathname = url.pathname.slice(0, at) || '/';
      url.search = '';
      url.hash = '';
      return url.toString();
    } catch {
      return null;
    }
  });
  protected readonly spec = computed(() => this.enclave()?.spec ?? null);
  protected readonly server = computed(() => this.offers()?.server ?? null);
  protected readonly capabilities = computed(() => this.offers()?.capabilities ?? null);
  protected readonly images = computed(() => this.server()?.images ?? []);
  protected readonly roles = computed(() => this.server()?.roles ?? []);
  protected readonly links = computed(() => (this.offers()?.map?.features ?? []).filter(f => f.properties.kind === 'link'));
  protected readonly segments = computed(() => (this.spec()?.sites ?? []).flatMap(site => site.segments.map(s => ({ site: site.name, name: s.name }))));
  protected readonly versions = computed(() => this.offers()?.enclaves?.find(s => s.slug === this.spec()?.slug)?.versions ?? []);
  protected readonly running = computed(() => !!this.follow()?.job && !this.follow()!.job!.finished);
  protected readonly baseRunning = computed(() => !!this.baseFollow()?.job && !this.baseFollow()!.job!.finished);
  protected readonly baseDeployed = computed(() => !!this.offers()?.core && this.offers()!.core!.status !== 'not_deployed');
  /** Whether a core job can start now: GraySpace can run them, and none is running. */
  protected readonly baseReady = computed(() => this.live() && !this.busy() && !this.baseRunning() && !!this.server()?.core_jobs);
  /** The version a deploy uses: the one picked, else the deployed one, else the first GraySpace ships. */
  protected readonly chosenVersion = computed(() =>
    this.baseVersion() || this.offers()?.versions?.find(v => v.deployed)?.name || this.offers()?.versions?.[0]?.name || '');
  /** The scope a deploy uses: the one picked, else the deployed one, else tier1, the smaller core and the quickest to a working network. */
  protected readonly chosenScope = computed(() => this.baseScope() || this.offers()?.core?.version?.scope || 'tier1');
  /** The default host's image for an empty draft: the container image needing the least memory, else the first image. */
  protected readonly smallestImage = computed(() =>
    this.images().filter(i => i.type === 'lxc').sort((a, b) => (a.memory ?? 0) - (b.memory ?? 0))[0] ?? this.images()[0]);
  /** The decisions that edit the enclave: read-only without Edit. Connection and core are an Administrator's, deploy has its own rule. */
  protected edits(decision: string): boolean {
    return !['connection', 'core', 'deploy', 'runs'].includes(decision);
  }

  /** Deploy everything runs when nothing else of the page's is, and there is a core to build on: one deployed, or a version to deploy. */
  protected readonly canDeployAll = computed(() =>
    this.live() && !this.busy() && !this.quickRunning() && !this.running() && (this.baseDeployed() || !!this.chosenVersion()));

  /** Every place a site or an internet host can join the core: an ISP, a location, or an exact router. */
  protected readonly attachOptions = computed<AttachOption[]>(() => {
    const isps = this.capabilities()?.isps ?? [];
    const points = this.offers()?.attachmentPoints ?? [];
    const locations = [...new Set([...isps.flatMap(i => i.locations), ...points.map(p => p.location).filter((l): l is string => !!l)])];
    return [
      ...isps.map(i => ({ value: `isp:${i.name}`, label: `ISP: ${i.name}`, attach: { isp: i.name } })),
      ...locations.map(l => ({ value: `location:${l}`, label: `Location: ${l}`, attach: { location: l } })),
      ...points.map(p => ({ value: `router:${p.router}`, label: `Router: ${p.router} (${[p.isp, p.location].filter(Boolean).join(', ')})`, attach: { router: p.router } }))
    ];
  });

  /** The roles the enclave's hosts take that read variables, each with its variables. */
  protected readonly roleSettings = computed(() => {
    const used = new Set((this.spec()?.hosts ?? []).flatMap(h => h.roles ?? []));
    return this.roles()
      .filter(r => used.has(r.name) && Object.keys(r.variables ?? {}).length > 0)
      .map(r => ({ role: r.name, variables: Object.entries(r.variables!).map(([name, v]) => ({ name, ...v })) }));
  });

  private timer?: ReturnType<typeof setTimeout>;
  private baseTimer?: ReturnType<typeof setTimeout>;
  private destroyed = false;
  private connecting?: Subscription;

  constructor() {
    effect(() => {
      const id = this.store.scenarioId();
      if (id) {
        untracked(() => this.load(id));
      }
    });
    inject(DestroyRef).onDestroy(() => {
      this.destroyed = true;
      clearTimeout(this.timer);
      clearTimeout(this.baseTimer);
      this.connecting?.unsubscribe();
      clearTimeout(this.reviewTimer);
    });
  }

  /**
   * <paramref name="seen"/> for an answer about the scenario that is open now: one asked for before the scenario
   * changed says nothing of this one.
   */
  private current<T>(seen: (value: T) => void): (value: T) => void {
    const id = this.store.scenarioId();
    return value => {
      if (id === this.store.scenarioId()) {
        seen(value);
      }
    };
  }

  private load(id: number): void {
    // Another scenario's deployment, offers, jobs and messages are not this one's.
    this.busy.set(null);
    this.note.set(null);
    this.quick.set(null);
    this.draftError.set(null);
    this.connectionError.set(null);
    clearTimeout(this.reviewTimer);
    clearTimeout(this.timer);
    clearTimeout(this.baseTimer);
    this.review.set(null);
    this.offers.set(null);
    this.follow.set(null);
    this.baseFollow.set(null);
    this.findings.set(null);
    this.loadPlayerView();
    this.api.getEnclave(id).subscribe({
      next: this.current(e => {
        this.enclave.set(e);
        // An empty enclave is drafted from the network answers on first open; with nothing to draft from, it stays empty.
        if (!e.spec.sites?.length && !e.spec.hosts?.length) {
          this.api.draftEnclave(id).subscribe({
            next: this.current(drafted => {
              this.enclave.set(drafted);
              this.note.set('Drafted from the scenario’s network answers. Change anything below.');
            }),
            error: () => undefined
          });
        }
      }),
      error: this.current(e => this.draftError.set(errorMessage(e)))
    });
    this.api.getGraySpace().subscribe({
      next: this.current(s => {
        this.status.set(s);
        if (s.answering) {
          this.loadReview();
        } else if (s.problem) {
          this.connectionError.set(s.problem);
        }
      }),
      error: this.current(e => this.connectionError.set(errorMessage(e)))
    });
  }

  private reviewTimer?: ReturnType<typeof setTimeout>;

  /**
   * Whether the scenario has a GraySpace deployment of its own; with one, what GraySpace offers and what is deployed
   * there. Without, nothing is asked of GraySpace: the design is Mission Control's until an execution builds it.
   * Asked again every 3 s while the deployment is being removed.
   */
  private loadReview(): void {
    clearTimeout(this.reviewTimer);
    this.api.getReview(this.store.scenarioId()).subscribe({
      next: this.current(r => this.reviewed(r)),
      error: this.current(e => this.connectionError.set(errorMessage(e)))
    });
  }

  private reviewed(r: ReviewView): void {
    const was = this.review()?.state;
    this.review.set(r);
    if (r.state === 'on' && was !== 'on') {
      this.loadOffers();
      this.refresh();
      this.refreshBase();
    } else if (r.state !== 'on') {
      // Nothing of the scenario's is there to show.
      clearTimeout(this.timer);
      clearTimeout(this.baseTimer);
      this.offers.set(null);
      this.follow.set(null);
      this.baseFollow.set(null);
      this.findings.set(null);
      if (was === 'on') {
        this.api.getEnclave(this.store.scenarioId()).subscribe({ next: this.current(e => this.enclave.set(e)), error: () => undefined });
      }
    }
    if (r.state === 'removing' && !this.destroyed) {
      this.reviewTimer = setTimeout(() => this.loadReview(), 3000);
    }
  }

  /** Ticks or unticks "Deploy this scenario's network for review". Unticking destroys what is deployed there, so it asks first. */
  protected setReview(deployed: boolean, box: HTMLInputElement): void {
    const deployment = this.review()?.deployment;
    if (!deployed) {
      const there = this.baseDeployed() || !!this.follow()?.instance ? 'Its core and any trial instance are destroyed, then ' : 'Nothing is deployed in it: ';
      if (!confirm(`Remove this scenario’s network from GraySpace? ${there}deployment ${deployment ?? ''} is removed. The design stays in Mission Control. Executions are not touched.`)) {
        box.checked = true;
        return;
      }
    }
    this.busy.set('review');
    this.quick.set(null);
    this.api.setReview(this.store.scenarioId(), deployed).subscribe({
      next: this.current(r => {
        this.busy.set(null);
        this.reviewed(r);
      }),
      error: this.current(e => {
        this.busy.set(null);
        box.checked = !deployed;
        this.quick.set(errorMessage(e));
      })
    });
  }

  private loadPlayerView(): void {
    this.api.getPlayerView(this.store.scenarioId()).subscribe({ next: this.current(p => this.playerView.set(p.enabled)), error: () => undefined });
  }

  private loadOffers(): void {
    this.api.getGraySpaceOffers(this.store.scenarioId()).subscribe({
      next: this.current(o => {
        this.offers.set(o);
        this.connectionError.set(null);
      }),
      error: this.current(e => this.connectionError.set(errorMessage(e)))
    });
  }

  /** What GraySpace says of the last instance and job; again every 2 s while the job runs. */
  protected refresh(): void {
    clearTimeout(this.timer);
    this.api.followEnclave(this.store.scenarioId()).subscribe({
      next: this.current(f => {
        this.follow.set(f);
        if (f.job && !f.job.finished) {
          this.timer = setTimeout(() => this.refresh(), 2000);
        }
      }),
      error: this.current(e => this.note.set(errorMessage(e)))
    });
  }

  /** GraySpace's latest core job; again every 2 s while it runs, and the offers again once it finishes, for the core it left. */
  protected refreshBase(): void {
    clearTimeout(this.baseTimer);
    this.api.followBase(this.store.scenarioId()).subscribe({
      next: this.current(f => {
        const wasRunning = this.baseRunning();
        this.baseFollow.set(f);
        if (f.job && !f.job.finished) {
          this.baseTimer = setTimeout(() => this.refreshBase(), 2000);
        } else if (wasRunning) {
          this.loadOffers();
        }
      }),
      error: this.current(e => this.baseNote.set(errorMessage(e)))
    });
  }

  /** An address that never answers holds a try until the API gives up, so a new press cancels it (the API cancels its call too). */
  protected connect(): void {
    this.connecting?.unsubscribe();
    const url = this.draftUrl().trim();
    this.busy.set('connect');
    this.connectingTo.set(url);
    this.connectionError.set(null);
    this.connecting = this.api.connectGraySpace(url, this.draftToken(), this.draftRouterPassword()).subscribe({
      next: s => {
        this.busy.set(null);
        this.connectingTo.set(null);
        this.status.set(s);
        this.draftToken.set('');
        this.draftRouterPassword.set('');
        // Another server has none of the scenarios' deployments: what this one has is asked afresh.
        this.review.set(null);
        this.loadReview();
      },
      error: e => {
        this.busy.set(null);
        this.connectingTo.set(null);
        this.connectionError.set(errorMessage(e));
      }
    });
  }

  protected disconnect(): void {
    this.api.disconnectGraySpace().subscribe({
      next: () => {
        clearTimeout(this.timer);
        clearTimeout(this.baseTimer);
        this.status.set({ connected: false });
        clearTimeout(this.reviewTimer);
        this.review.set(null);
        this.offers.set(null);
        this.follow.set(null);
        this.baseFollow.set(null);
        this.preflight.set(null);
      },
      error: e => this.connectionError.set(errorMessage(e))
    });
  }

  /**
   * Deploys whatever is missing, as one GraySpace rollout in the scenario's own deployment: the enclave as drafted, or
   * drafted from the scenario if the draft is empty (a small office when the scenario has no network yet); the core
   * (the chosen version and scope) if none is deployed; an instance of the enclave; and the Player view when the box
   * is ticked. GraySpace carries the rollout through, so leaving the page doesn't stop it: the page follows it while
   * it is open, and picks it up again when it is opened later.
   */
  protected async deployAll(): Promise<void> {
    this.quickRunning.set(true);
    const id = this.store.scenarioId();
    // The scenario was left for another meanwhile: GraySpace carries the rollout on, and this page says nothing of it.
    const left = () => id !== this.store.scenarioId();
    try {
      // A core job somebody started on its own: GraySpace starts no rollout until it is done.
      if (this.baseRunning()) {
        await this.waitFor(() => this.api.followBase(id), f => left() || this.baseFollow.set(f), 'Deploying the core', left);
      }
      if (left()) {
        return;
      }
      this.quick.set('Starting the deployment…');
      const answer = await this.call(this.api.deployEverything(id, this.chosenVersion(), this.chosenScope()));
      if (left()) {
        return;
      }
      this.enclave.set(answer.enclave);
      // What the checks found in the network answers goes with whatever else there is to say.
      const player = (answer.playerProblem ? ` ${answer.playerProblem}` : '') + (answer.findings ?? []).map(f => ` ${f.message}${f.hint ? ` ${f.hint}` : ''}`).join('');
      if (!answer.graySpace?.job) {
        // Nothing to do, or GraySpace didn't say whether it started: the answer's note says which, and what to do.
        this.quick.set(`${answer.note ?? 'Nothing to deploy.'}${player}${answer.outcome === 'unknown' && answer.operation ? ` (Reference ${answer.operation}.)` : ''}`);
        this.refresh();
        return;
      }
      const job = await this.waitFor(() => this.api.followEnclave(id), f => left() || this.follow.set(f), 'Deploying', left);
      const offers = left() ? null : await this.call(this.api.getGraySpaceOffers(id));
      if (left()) {
        return;
      }
      this.offers.set(offers);
      this.refreshBase();
      const instance = this.follow()?.instance;
      this.quick.set((job?.state === 'succeeded'
        ? `Deployed: instance ${instance?.id ?? answer.enclave.instanceId} is ${instance?.state ?? 'built'}.`
        : `The deployment ${job?.state ?? 'stopped'}${job?.stage ? ` at ${job.stage}` : ''}: see Deploy for its log.`) + player + (answer.note ? ` ${answer.note}` : ''));
    } catch (e) {
      if (left()) {
        return;
      }
      const reference = e instanceof HttpErrorResponse ? e.headers?.get('X-Operation-Id') : null;
      // No answer from Mission Control is not a failed deployment: it may have started before the line dropped.
      this.quick.set(e instanceof HttpErrorResponse && (e.status === 0 || e.status === 504)
        ? 'Mission Control didn’t answer, so this page can’t say whether the deployment started. Nothing is lost: reload the page in a minute. '
          + 'A deployment that is running shows under Deploy, and Deploy everything is safe to press again: it builds only what is missing.'
        : errorMessage(e) + (reference ? ` (Reference ${reference}.)` : ''));
      this.refresh();
    } finally {
      this.quickRunning.set(false);
    }
  }

  /** What Mission Control said to GraySpace for this scenario, and what it answered: read when the panel is opened. */
  protected readonly calls = signal<GraySpaceCall[] | null>(null);
  protected readonly callsError = signal<string | null>(null);

  protected loadCalls(): void {
    this.api.getGraySpaceCalls(this.store.scenarioId()).subscribe({
      next: c => { this.calls.set(c); this.callsError.set(null); },
      error: e => this.callsError.set(errorMessage(e))
    });
  }

  /** A call's address without the server: its deployment and route. */
  protected callPath(call: GraySpaceCall): string {
    const path = call.url.replace(/^[a-z]+:\/\/[^/]+/i, '');
    const at = path.indexOf('/deployments/');
    return at >= 0 ? path.slice(at) : path;
  }

  /** A body as text to read: JSON indented, anything else as it came. */
  protected pretty(body: string | null | undefined): string {
    if (!body) {
      return '';
    }
    try {
      return JSON.stringify(JSON.parse(body), null, 2);
    } catch {
      return body;
    }
  }

  /** Whether the scenario's network gets a Player view when it deploys: on unless someone turned it off. */
  protected readonly playerView = signal(true);

  protected setPlayerView(enabled: boolean): void {
    this.playerView.set(enabled);
    this.api.setPlayerView(this.store.scenarioId(), enabled).subscribe({
      next: p => this.playerView.set(p.enabled),
      error: e => { this.playerView.set(!enabled); this.quick.set(errorMessage(e)); }
    });
  }

  /** Follows a job until it finishes, every 2 s, showing where it is; its last state, or none when there's no job. */
  private async waitFor<T extends { job?: GsJob | null }>(follow: () => Observable<T>, seen: (f: T) => void, doing: string, left: () => boolean): Promise<GsJob | null | undefined> {
    for (;;) {
      const f = await firstValueFrom(follow());
      seen(f);
      if (!f.job || f.job.finished || this.destroyed || left()) {
        return f.job;
      }
      this.quick.set(`${doing}: ${f.job.state}${f.job.stage ? ` at ${f.job.stage}` : ''}…`);
      await new Promise(done => setTimeout(done, 2000));
    }
  }

  /** One call of Deploy everything; every GraySpace button waits for it. */
  private async call<T>(call: Observable<T>): Promise<T> {
    const id = this.store.scenarioId();
    this.busy.set('deploy-all');
    try {
      return await firstValueFrom(call);
    } finally {
      // Left for another scenario meanwhile, what is busy there is that scenario's.
      if (id === this.store.scenarioId()) {
        this.busy.set(null);
      }
    }
  }

  protected setBaseVersion(value: string): void {
    this.baseVersion.set(value);
    this.preflight.set(null);
  }

  protected setBaseScope(value: string): void {
    this.baseScope.set(value);
    this.preflight.set(null);
  }

  protected checkBase(): void {
    this.baseStep('preflight', this.api.getBasePreflight(this.store.scenarioId(), this.chosenVersion(), this.chosenScope()), p => this.preflight.set(p));
  }

  protected deployBase(): void {
    this.baseStep('deploy-base', this.api.baseAction(this.store.scenarioId(), 'deploy', this.chosenVersion(), this.chosenScope()), () => {
      this.preflight.set(null);
      this.refreshBase();
    });
  }

  protected configureBase(): void {
    this.baseStep('configure-base', this.api.baseAction(this.store.scenarioId(), 'configure'), () => this.refreshBase());
  }

  protected destroyBase(): void {
    if (!confirm('Destroy the core on GraySpace? Its routers and services are taken down for everyone. GraySpace refuses while any instance is live.')) {
      return;
    }
    this.baseStep('destroy-base', this.api.destroyBase(this.store.scenarioId()), () => this.refreshBase());
  }

  protected baseJob(action: 'cancel' | 'retry'): void {
    this.baseStep(`base-${action}`, this.api.baseJobAction(this.store.scenarioId(), action), () => this.refreshBase());
  }

  /** Runs one core step; a refusal's message shows under Core. */
  private baseStep<T>(name: string, call: Observable<T>, done: (answer: T) => void): void {
    this.busy.set(name);
    this.baseNote.set(null);
    call.subscribe({
      next: answer => {
        this.busy.set(null);
        done(answer);
      },
      error: e => {
        this.busy.set(null);
        this.baseNote.set(errorMessage(e));
      }
    });
  }

  /** Changes the draft and saves it to the builder. Nothing goes to GraySpace until a deploy step. */
  private edit(change: (spec: EnclaveSpec) => void): void {
    const current = this.spec();
    if (!current) {
      return;
    }
    const spec = structuredClone(current);
    change(spec);
    this.enclave.update(e => e && { ...e, spec });
    this.api.putEnclave(this.store.scenarioId(), spec).subscribe({ next: () => this.draftError.set(null), error: e => this.draftError.set(errorMessage(e)) });
  }

  protected setField(field: 'slug' | 'prefix' | 'owner', value: string): void {
    this.edit(s => {
      s[field] = value.trim();
    });
  }

  /** Replaces the draft with one drafted from the scenario's network answers. */
  protected draft(): void {
    this.busy.set('draft');
    this.note.set(null);
    this.api.draftEnclave(this.store.scenarioId()).subscribe({
      next: drafted => {
        this.busy.set(null);
        this.enclave.set(drafted);
        this.note.set('Drafted from the scenario’s network answers.');
      },
      error: e => {
        this.busy.set(null);
        this.draftError.set(errorMessage(e));
      }
    });
  }

  protected reuse(): void {
    this.step('reuse', this.api.reuseEnclave(this.store.scenarioId(), this.reuseSlug()), () => this.note.set(`This scenario now uses ${this.reuseSlug()}.`));
  }

  protected addSite(): void {
    this.edit(s => (s.sites ??= []).push({
      name: `site-${s.sites.length + 1}`, attach: this.attachOptions()[0]?.attach ?? {}, segments: [{ name: `segment-${this.segments().length + 1}` }]
    }));
  }

  protected removeSite(site: number): void {
    this.edit(s => s.sites!.splice(site, 1));
  }

  protected setSiteName(site: number, value: string): void {
    this.edit(s => {
      s.sites![site].name = value.trim();
    });
  }

  protected setAttach(site: number, value: string): void {
    this.edit(s => {
      s.sites![site].attach = this.attachOf(value);
    });
  }

  protected setRouted(site: number, value: string): void {
    this.edit(s => {
      s.sites![site].routed = value === 'routed';
    });
  }

  protected addSegment(site: number): void {
    this.edit(s => s.sites![site].segments.push({ name: `segment-${this.segments().length + 1}` }));
  }

  protected removeSegment(site: number, segment: number): void {
    this.edit(s => s.sites![site].segments.splice(segment, 1));
  }

  /** A blank or auto CIDR is left out, so GraySpace allocates one from its pool. */
  protected setSegment(site: number, segment: number, field: 'name' | 'cidr', value: string): void {
    this.edit(s => {
      const target = s.sites![site].segments[segment];
      const v = value.trim();
      if (field === 'cidr' && (!v || v === 'auto')) {
        delete target.cidr;
      } else {
        target[field] = v;
      }
    });
  }

  /** An attach's select value: its router, else its location, else its ISP. */
  protected attachValue(attach: GsAttach | null | undefined): string {
    return attach?.router ? `router:${attach.router}` : attach?.location ? `location:${attach.location}` : attach?.isp ? `isp:${attach.isp}` : '';
  }

  private attachOf(value: string): GsAttach {
    return this.attachOptions().find(o => o.value === value)?.attach ?? {};
  }

  protected addHost(): void {
    this.edit(s => (s.hosts ??= []).push({ name: `host-${s.hosts.length + 1}`, image: this.images()[0]?.name ?? '', segment: this.segments()[0]?.name ?? null, roles: [] }));
  }

  protected removeHost(host: number): void {
    this.edit(s => s.hosts!.splice(host, 1));
  }

  protected setHostName(host: number, value: string): void {
    this.edit(s => {
      s.hosts![host].name = value.trim();
    });
  }

  /** A new image drops the roles it can't take, and the size goes back to the image's. */
  protected setImage(host: number, value: string): void {
    this.edit(s => {
      const h = s.hosts![host];
      h.image = value;
      h.size = null;
      h.roles = (h.roles ?? []).filter(r => this.rolesFor(h).some(role => role.name === r));
    });
  }

  /** A host is on one of the enclave's segments, or directly on the internet at an attach point. */
  protected placementValue(h: GsHost): string {
    return h.internet ? `internet:${this.attachValue(h.internet)}` : h.segment ? `segment:${h.segment}` : '';
  }

  protected setPlacement(host: number, value: string): void {
    this.edit(s => {
      const h = s.hosts![host];
      const internet = value.startsWith('internet:');
      h.internet = internet ? this.attachOf(value.slice('internet:'.length)) : null;
      h.segment = internet ? null : value.slice('segment:'.length);
    });
  }

  /** Blank is one host, named as it is; more are named name-01, name-02… */
  protected setCount(host: number, value: string): void {
    this.edit(s => {
      const n = parseInt(value, 10);
      s.hosts![host].count = n > 0 ? n : null;
    });
  }

  /** GraySpace takes a whole size or none: a blank field is the image's, and the image's own size is none. */
  protected setSize(host: number, field: 'cores' | 'memory' | 'disk', value: string): void {
    this.edit(s => {
      const h = s.hosts![host];
      const image = this.imageOf(h.image);
      const size = { cores: h.size?.cores ?? image?.cores ?? 0, memory: h.size?.memory ?? image?.memory ?? 0, disk: h.size?.disk ?? image?.disk ?? 0 };
      const n = parseInt(value, 10);
      size[field] = n > 0 ? n : image?.[field] ?? 0;
      h.size = image && size.cores === image.cores && size.memory === image.memory && size.disk === image.disk ? null : size;
    });
  }

  protected toggleRole(host: number, role: string, on: boolean): void {
    this.edit(s => {
      const h = s.hosts![host];
      h.roles = on ? [...new Set([...(h.roles ?? []), role])] : (h.roles ?? []).filter(r => r !== role);
    });
  }

  protected setPublish(host: number, on: boolean): void {
    this.edit(s => {
      s.hosts![host].publish = on;
    });
  }

  /** The GHOSTS simulated-users pool a host belongs to, as its ghosts.pool label; blank removes it. */
  protected setPool(host: number, value: string): void {
    this.edit(s => {
      const h = s.hosts![host];
      const labels = { ...(h.labels ?? {}) };
      if (value.trim()) {
        labels['ghosts.pool'] = value.trim();
      } else {
        delete labels['ghosts.pool'];
      }
      h.labels = labels;
    });
  }

  protected setRoleVar(role: string, name: string, value: string): void {
    this.edit(s => {
      const vars = { ...(s.role_vars?.[role] ?? {}) };
      if (value.trim()) {
        vars[name] = value.trim();
      } else {
        delete vars[name];
      }
      s.role_vars = { ...(s.role_vars ?? {}), [role]: vars };
    });
  }

  protected imageOf(name: string) {
    return this.images().find(i => i.name === name);
  }

  /** The roles a host's image can take; every role when GraySpace doesn't say the image's OS. */
  protected rolesFor(h: GsHost): GsRole[] {
    const os = this.imageOf(h.image)?.os_family;
    return os ? this.roles().filter(r => r.os_families.includes(os)) : this.roles();
  }

  protected requiredVariables(role: GsRole): string[] {
    return Object.entries(role.variables ?? {}).filter(([, v]) => v.required).map(([name]) => name);
  }

  protected validate(): void {
    this.step('validate', this.api.validateEnclave(this.store.scenarioId()), (a: EnclaveAnswer<GsValidateResult>) => {
      this.findings.set(a.graySpace?.findings ?? []);
      this.note.set(a.graySpace?.valid ? 'GraySpace finds it valid.' : 'Not valid yet: see the findings.');
    });
  }

  protected save(): void {
    this.step('save', this.api.saveEnclave(this.store.scenarioId()), (a: EnclaveAnswer<GsPutEnclaveResult>) => {
      this.findings.set(a.graySpace?.findings ?? []);
      this.note.set(`Saved to GraySpace as version ${this.short(a.graySpace?.version)}${a.graySpace?.created ? '' : ', the same as before'}.`);
      this.loadOffers();
    });
  }

  protected plan(): void {
    this.step('plan', this.api.planEnclave(this.store.scenarioId()), () => {
      this.loadOffers();
      this.refresh();
    });
  }

  protected create(): void {
    this.step('create', this.api.createInstance(this.store.scenarioId(), this.instancePrefix().trim(), this.instanceVersion()), () => {
      this.loadOffers();
      this.refresh();
    });
  }

  protected job(action: 'cancel' | 'retry'): void {
    this.step(action, this.api.jobAction(this.store.scenarioId(), action), () => this.refresh());
  }

  protected destroy(): void {
    if (!confirm(`Destroy instance ${this.enclave()?.instanceId} on GraySpace? Its hosts are taken down; GraySpace keeps the record.`)) {
      return;
    }
    this.step('destroy', this.api.destroyInstance(this.store.scenarioId()), () => this.refresh());
  }

  /** Runs one GraySpace step: the enclave comes back with it; a refusal's message and findings show under Deploy. */
  private step<T extends EnclaveAnswer>(name: string, call: Observable<T>, done: (answer: T) => void): void {
    this.busy.set(name);
    this.note.set(null);
    this.findings.set(null);
    call.subscribe({
      next: this.current(answer => {
        this.busy.set(null);
        this.enclave.set(answer.enclave);
        done(answer);
      }),
      error: this.current(e => {
        this.busy.set(null);
        this.note.set(errorMessage(e));
        const findings = e instanceof HttpErrorResponse ? e.error?.detail?.findings : undefined;
        this.findings.set(Array.isArray(findings) ? findings : null);
      })
    });
  }

  /** A version's first characters, without sha256:. */
  protected short(version?: string | null): string {
    return version ? version.replace(/^sha256:/, '').slice(0, 12) : '';
  }

  protected hostnames(servers: GsServer[]): string {
    return servers.map(s => s.hostname).join(', ');
  }

  protected gib(bytes?: number | null): string {
    return bytes ? `${Math.round(bytes / 2 ** 30)} GiB` : '?';
  }

  protected value(event: Event): string {
    return (event.target as HTMLInputElement).value;
  }

  protected checked(event: Event): boolean {
    return (event.target as HTMLInputElement).checked;
  }

  /** The answers that feed a decision, for the questions this scenario type asks. */
  protected answersFor(decision: Decision): { label: string; value?: AnswerValue }[] {
    const scenarioType = this.store.scenarioType();
    const asked = new Set(scenarioType?.stages.flatMap(s => s.questions.map(q => q.id)));
    return decision.answers.filter(id => asked.has(id)).map(id => ({ label: labelFor(id, scenarioType), value: peopleLines(this.store.answer(id)?.value) }));
  }

  protected isList(value: AnswerValue): value is string[] {
    return Array.isArray(value);
  }
}
