import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Observable } from 'rxjs';
import {
  AnsweredView, AnswerValue, DocumentView, Member, MembershipRole, ScenarioType, ScenarioTypeSummary, ScenarioTypeUpdatePlan, LogEntry, ModelUse, PassageView, PluginView, Progress, ProposalView, ScenarioSummary, SourceView
} from '../models/builder.model';
import {
  BaseJobView, EnclaveAnswer, EnclaveView, FollowView, GraySpaceOffers, GraySpaceStatus, GsInstance, GsJob, GsPreflight, GsPutEnclaveResult, GsValidateResult,
  EnclaveSpec, DeployAnswer, GraySpaceCall, ReviewView } from '../models/grayspace.model';
import {
  AddedEvent, AssignmentItem, DeliveryItem, ExecutionPreview, ExecutionTimeline, ExecutionView, ScenarioTimeline, TimelineEventView
} from '../models/execution.model';
import { apiUrl } from './address';

/**
 * Mission Control's API, called as the person at the keyboard: these calls never send X-Via,
 * so a person's answer is always stated. The agent calls the same API through its own client.
 */
@Injectable({ providedIn: 'root' })
export class BuilderApiService {
  private readonly http = inject(HttpClient);
  private readonly base = apiUrl('').replace(/\/$/, '');

  /** Who is on the scenario, Owners first. */
  getMembers(id: number): Observable<Member[]> {
    return this.http.get<Member[]>(`${this.base}/scenarios/${id}/members`);
  }

  /** As an owner: add someone, or change their role. */
  putMember(id: number, username: string, role: MembershipRole): Observable<Member> {
    return this.http.put<Member>(`${this.base}/scenarios/${id}/members/${encodeURIComponent(username)}`, { role });
  }

  /** As an owner: take someone off the scenario. */
  removeMember(id: number, username: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/scenarios/${id}/members/${encodeURIComponent(username)}`);
  }

  getScenarioTypes(): Observable<ScenarioTypeSummary[]> {
    return this.http.get<ScenarioTypeSummary[]>(`${this.base}/scenario-types`);
  }

  /** A scenario type's latest version, or the one given: a scenario's scenario type is the version it was made on. */
  getScenarioType(id: string, version?: string): Observable<ScenarioType> {
    const query = version ? `?version=${encodeURIComponent(version)}` : '';
    return this.http.get<ScenarioType>(`${this.base}/scenario-types/${encodeURIComponent(id)}${query}`);
  }

  /** What updating to the latest version of the scenario's type would do. */
  getScenarioTypeUpdate(id: number): Observable<ScenarioTypeUpdatePlan> {
    return this.http.get<ScenarioTypeUpdatePlan>(`${this.base}/scenarios/${id}/scenario-type-update`);
  }

  /** As the owner: update to the version reviewed. */
  applyScenarioTypeUpdate(id: number, version: string): Observable<ScenarioTypeUpdatePlan> {
    return this.http.post<ScenarioTypeUpdatePlan>(`${this.base}/scenarios/${id}/scenario-type-update`, { version });
  }

  getScenarios(): Observable<ScenarioSummary[]> {
    return this.http.get<ScenarioSummary[]>(`${this.base}/scenarios`);
  }

  createScenario(name: string, scenarioTypeId: string): Observable<ScenarioSummary> {
    return this.http.post<ScenarioSummary>(`${this.base}/scenarios`, { name, scenarioTypeId });
  }

  /** As the owner: hide a scenario from the list, or bring it back. */
  archive(id: number, archived: boolean): Observable<ScenarioSummary> {
    return this.http.put<ScenarioSummary>(`${this.base}/scenarios/${id}/archive`, { archived });
  }

  /** As the owner: give the scenario a new name. Its slug stays. */
  rename(id: number, name: string): Observable<ScenarioSummary> {
    return this.http.put<ScenarioSummary>(`${this.base}/scenarios/${id}/name`, { name });
  }

  getSources(id: number): Observable<SourceView[]> {
    return this.http.get<SourceView[]>(`${this.base}/scenarios/${id}/sources`);
  }

  addTextSource(id: number, name: string, text: string): Observable<SourceView> {
    return this.http.post<SourceView>(`${this.base}/scenarios/${id}/sources/text`, { name, text });
  }

  /** The API fetches the page now; a page it can't reach is refused with the reason. */
  addUrlSource(id: number, url: string, name?: string): Observable<SourceView> {
    return this.http.post<SourceView>(`${this.base}/scenarios/${id}/sources/url`, { url, name: name || undefined });
  }

  uploadSource(id: number, file: File): Observable<SourceView> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<SourceView>(`${this.base}/scenarios/${id}/sources/file`, form);
  }

  /** One passage of a source, which is what opening a citation shows. For the scenario's owners and editors. */
  getPassage(id: number, sourceId: number, passage: number): Observable<PassageView> {
    return this.http.get<PassageView>(`${this.base}/scenarios/${id}/sources/${sourceId}/passages/${passage}`);
  }

  removeSource(id: number, sourceId: number): Observable<void> {
    return this.http.delete<void>(`${this.base}/scenarios/${id}/sources/${sourceId}`);
  }

  getProgress(id: number): Observable<Progress> {
    return this.http.get<Progress>(`${this.base}/scenarios/${id}/progress`);
  }

  answer(id: number, questionId: string, value: AnswerValue): Observable<AnsweredView> {
    return this.http.put<AnsweredView>(`${this.base}/scenarios/${id}/decisions/${encodeURIComponent(questionId)}`, { value });
  }

  /** Records that a question doesn't apply to this scenario, and why: it counts as answered, and the scenario carries nothing for it. */
  notApplicable(id: number, questionId: string, reason: string): Observable<AnsweredView> {
    return this.http.put<AnsweredView>(`${this.base}/scenarios/${id}/decisions/${encodeURIComponent(questionId)}`, { notApplicable: true, reason });
  }

  getProposals(id: number, status?: ProposalView['status']): Observable<ProposalView[]> {
    return this.http.get<ProposalView[]>(`${this.base}/scenarios/${id}/proposals`, { params: status ? { status } : {} });
  }

  applyProposal(id: number, proposalId: number): Observable<ProposalView> {
    return this.http.post<ProposalView>(`${this.base}/scenarios/${id}/proposals/${proposalId}/apply`, null);
  }

  discardProposal(id: number, proposalId: number): Observable<ProposalView> {
    return this.http.post<ProposalView>(`${this.base}/scenarios/${id}/proposals/${proposalId}/discard`, null);
  }

  draft(id: number, field: string, text: string): Observable<{ field: string; text: string }> {
    return this.http.put<{ field: string; text: string }>(`${this.base}/scenarios/${id}/drafts/${encodeURIComponent(field)}`, { text });
  }

  advance(id: number): Observable<{ stage: number }> {
    return this.http.post<{ stage: number }>(`${this.base}/scenarios/${id}/advance`, null);
  }

  /** As the owner: hand every remaining decision to the agent, or take them back. */
  setDelegation(id: number, on: boolean): Observable<{ delegated: boolean }> {
    return this.http.put<{ delegated: boolean }>(`${this.base}/scenarios/${id}/delegation`, { on });
  }

  getLog(id: number): Observable<LogEntry[]> {
    return this.http.get<LogEntry[]>(`${this.base}/scenarios/${id}/log`);
  }

  /** The scenario's model calls, added up: counts and outcomes, never what was said. */
  getModelUse(id: number): Observable<ModelUse> {
    return this.http.get<ModelUse>(`${this.base}/scenarios/${id}/model-use`);
  }

  pull(id: number): Observable<Record<string, unknown>> {
    return this.http.get<Record<string, unknown>>(`${this.base}/scenarios/${id}`);
  }

  /** The pull document, or the same scenario as Markdown, as a file download; a link, so the browser saves it. */
  exportUrl(id: number, format: 'json' | 'markdown' = 'json'): string {
    return `${this.base}/scenarios/${id}/export${format === 'markdown' ? '?format=markdown' : ''}`;
  }

  exportMarkdown(id: number): Observable<string> {
    return this.http.get(this.exportUrl(id, 'markdown'), { responseType: 'text' });
  }

  getDocuments(id: number): Observable<DocumentView[]> {
    return this.http.get<DocumentView[]>(`${this.base}/scenarios/${id}/documents`);
  }

  /** The rendered document to read, or with download its .html or .md file. */
  documentUrl(id: number, library: string, template: string, download = false): string {
    const url = `${this.base}/scenarios/${id}/documents/${encodeURIComponent(library)}/${encodeURIComponent(template)}`;
    return download ? `${url}?download=true` : url;
  }

  getPlugins(): Observable<PluginView[]> {
    return this.http.get<PluginView[]>(`${this.base}/plugins`);
  }

  /** As an admin: connect a plugin to its app by the app's API address. */
  connectPlugin(plugin: string, url: string): Observable<PluginView> {
    return this.http.put<PluginView>(`${this.base}/plugins/${encodeURIComponent(plugin)}`, { url });
  }

  disconnectPlugin(plugin: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/plugins/${encodeURIComponent(plugin)}`);
  }

  /** Hands the scenario to a connected plugin's app. Sending isn't built for any app yet, so this errors with the API's reason. */
  send(id: number, target: string): Observable<never> {
    return this.http.post<never>(`${this.base}/scenarios/${id}/send/${encodeURIComponent(target)}`, null);
  }

  getGraySpace(): Observable<GraySpaceStatus> {
    return this.http.get<GraySpaceStatus>(`${this.base}/grayspace`);
  }

  /** As an admin: connect GraySpace by its address and GRAYSPACE_API_TOKEN. The API saves them once GraySpace accepts the token. */
  connectGraySpace(url: string, token: string, routerPassword = ''): Observable<GraySpaceStatus> {
    return this.http.put<GraySpaceStatus>(`${this.base}/grayspace`, routerPassword ? { url, token, routerPassword } : { url, token });
  }

  disconnectGraySpace(): Observable<void> {
    return this.http.delete<void>(`${this.base}/grayspace`);
  }

  /** What GraySpace offers a scenario, read in the scenario's own deployment (made, and named after it, the first time). */
  getGraySpaceOffers(scenario: number): Observable<GraySpaceOffers> {
    return this.http.get<GraySpaceOffers>(`${this.base}/grayspace/offers`, { params: { scenario } });
  }

  /** As an admin: whether GraySpace's site can deploy a core version at a scope. */
  getBasePreflight(scenario: number, version: string, scope: string): Observable<GsPreflight> {
    return this.http.get<GsPreflight>(`${this.base}/grayspace/base/preflight`, { params: { scenario, version, scope } });
  }

  /** As an admin: deploy a core version at a scope, or configure the deployed core again. GraySpace runs either as a job. */
  baseAction(scenario: number, action: 'deploy' | 'configure', version?: string, scope?: string): Observable<unknown> {
    return this.http.post(`${this.base}/grayspace/base/${action}`, action === 'deploy' ? { version, scope } : null, { params: { scenario } });
  }

  /** As an admin: destroy the core. GraySpace refuses while any instance is live. */
  destroyBase(scenario: number): Observable<unknown> {
    return this.http.delete(`${this.base}/grayspace/base`, { params: { scenario } });
  }

  followBase(scenario: number): Observable<BaseJobView> {
    return this.http.get<BaseJobView>(`${this.base}/grayspace/base/job`, { params: { scenario } });
  }

  baseJobAction(scenario: number, action: 'cancel' | 'retry'): Observable<unknown> {
    return this.http.post(`${this.base}/grayspace/base/job/${action}`, null, { params: { scenario } });
  }

  getEnclave(id: number): Observable<EnclaveView> {
    return this.http.get<EnclaveView>(`${this.base}/scenarios/${id}/enclave`);
  }

  putEnclave(id: number, spec: EnclaveSpec): Observable<EnclaveView> {
    return this.http.put<EnclaveView>(`${this.base}/scenarios/${id}/enclave`, { spec });
  }

  /** Drafts the enclave from the scenario's stage 3 answers and what GraySpace offers, as the new draft. */
  draftEnclave(id: number): Observable<EnclaveView> {
    return this.http.post<EnclaveView>(`${this.base}/scenarios/${id}/enclave/draft`, null);
  }

  /** Makes an enclave already on GraySpace this scenario's draft. */
  reuseEnclave(id: number, slug: string): Observable<EnclaveAnswer> {
    return this.http.post<EnclaveAnswer>(`${this.base}/scenarios/${id}/enclave/reuse`, { slug });
  }

  validateEnclave(id: number): Observable<EnclaveAnswer<GsValidateResult>> {
    return this.http.post<EnclaveAnswer<GsValidateResult>>(`${this.base}/scenarios/${id}/enclave/validate`, null);
  }

  saveEnclave(id: number): Observable<EnclaveAnswer<GsPutEnclaveResult>> {
    return this.http.post<EnclaveAnswer<GsPutEnclaveResult>>(`${this.base}/scenarios/${id}/enclave/save`, null);
  }

  planEnclave(id: number): Observable<EnclaveAnswer> {
    return this.http.post<EnclaveAnswer>(`${this.base}/scenarios/${id}/enclave/plan`, null);
  }

  /** No version means the draft, saved first; a prefix other than the spec's runs a second copy. */
  createInstance(id: number, prefix: string, version: string): Observable<EnclaveAnswer> {
    return this.http.post<EnclaveAnswer>(`${this.base}/scenarios/${id}/enclave/instance`, { prefix: prefix || null, version: version || null });
  }

  /**
   * Deploy everything: one GraySpace rollout in the scenario's own deployment (the core if none is deployed, an
   * instance of the enclave, and the Player view). GraySpace carries it through; followEnclave follows it.
   */
  deployEverything(id: number, coreVersion: string, coreScope: string): Observable<DeployAnswer> {
    return this.http.post<DeployAnswer>(`${this.base}/scenarios/${id}/enclave/deploy`, { coreVersion: coreVersion || null, coreScope: coreScope || null });
  }

  /** As an admin: the calls Mission Control made to GraySpace for a scenario, newest first. Kept in the API's memory. */
  getGraySpaceCalls(scenario: number): Observable<GraySpaceCall[]> {
    return this.http.get<GraySpaceCall[]>(`${this.base}/grayspace/calls`, { params: { scenario } });
  }

  /** Whether the scenario's network gets a Crucible Player view when it deploys. */
  getPlayerView(id: number): Observable<{ enabled: boolean }> {
    return this.http.get<{ enabled: boolean }>(`${this.base}/scenarios/${id}/enclave/player`);
  }

  setPlayerView(id: number, enabled: boolean): Observable<{ enabled: boolean }> {
    return this.http.put<{ enabled: boolean }>(`${this.base}/scenarios/${id}/enclave/player`, { enabled });
  }

  /** Whether the scenario's network is deployed to GraySpace for review, apart from its executions. */
  getReview(id: number): Observable<ReviewView> {
    return this.http.get<ReviewView>(`${this.base}/scenarios/${id}/enclave/review`);
  }

  /** Makes the scenario's own GraySpace deployment, or takes it (and whatever is deployed in it) off again. */
  setReview(id: number, deployed: boolean): Observable<ReviewView> {
    return this.http.put<ReviewView>(`${this.base}/scenarios/${id}/enclave/review`, { deployed });
  }

  followEnclave(id: number): Observable<FollowView> {
    return this.http.get<FollowView>(`${this.base}/scenarios/${id}/enclave/instance`);
  }

  destroyInstance(id: number): Observable<EnclaveAnswer> {
    return this.http.delete<EnclaveAnswer>(`${this.base}/scenarios/${id}/enclave/instance`);
  }

  jobAction(id: number, action: 'cancel' | 'retry'): Observable<EnclaveAnswer> {
    return this.http.post<EnclaveAnswer>(`${this.base}/scenarios/${id}/enclave/job/${action}`, null);
  }

  /** The scenario's timeline: its events grouped by phase, each with who carries it out in the scenario's record. */
  getTimeline(id: number): Observable<ScenarioTimeline> {
    return this.http.get<ScenarioTimeline>(`${this.base}/scenarios/${id}/timeline`);
  }

  /** Gives an event to exercise control in the scenario's record; each execution made after copies it. */
  giveToExcon(id: number, plannedEventId: string, how?: string): Observable<AssignmentItem> {
    return this.http.post<AssignmentItem>(`${this.base}/scenarios/${id}/timeline/${encodeURIComponent(plannedEventId)}/excon`, how ? { how } : {});
  }

  /** Confirms an app's proposed assignment in the scenario's record. */
  confirmAssignment(id: number, assignmentId: string): Observable<AssignmentItem> {
    return this.http.post<AssignmentItem>(`${this.base}/scenarios/${id}/assignments/${encodeURIComponent(assignmentId)}/confirm`, null);
  }

  /** Every execution the person can see, newest first; with progress (read from Chronicle) for those that have started. */
  getAllExecutions(): Observable<ExecutionView[]> {
    return this.http.get<ExecutionView[]>(`${this.base}/executions`);
  }

  /** The scenario's executions, newest first. */
  getExecutions(id: number): Observable<ExecutionView[]> {
    return this.http.get<ExecutionView[]>(`${this.base}/scenarios/${id}/executions`);
  }

  getExecution(id: number, executionId: number): Observable<ExecutionDetail> {
    return this.http.get<ExecutionDetail>(`${this.base}/scenarios/${id}/executions/${executionId}`);
  }

  /** What an execution made now would be made from: what stops it, what the scenario lacks, and what changed since the last one. */
  getExecutionPreview(id: number): Observable<ExecutionPreview> {
    return this.http.get<ExecutionPreview>(`${this.base}/scenarios/${id}/executions/preview`);
  }

  /**
   * A new execution of the scenario as it stands, with its own Chronicle record; with a network, its own GraySpace deployment
   * too, built from here (202). Left empty, the name is "{Scenario} execution {n}" and the core is the connected deployment's.
   * basedOn is the preview's: the API refuses (VERSION_CHANGED) when the scenario changed after it.
   */
  createExecution(id: number, name: string, basedOn: string, coreVersion = '', coreScope = ''): Observable<ExecutionView> {
    return this.http.post<ExecutionView>(`${this.base}/scenarios/${id}/executions`,
      { name: name || null, coreVersion: coreVersion || null, coreScope: coreScope || null, basedOn });
  }

  /** Moves an execution's clock; each move is published to its record as a milestone. */
  moveClock(id: number, executionId: number, move: 'start' | 'pause' | 'resume' | 'end', note?: string): Observable<ExecutionView> {
    return this.http.post<ExecutionView>(`${this.base}/scenarios/${id}/executions/${executionId}/${move}`, note ? { note } : {});
  }

  /**
   * Starts an execution's clock while a readiness finding stops it. The reason is sent as "anyway", never as the start
   * milestone's note, which participants read: the API keeps it as an observation only exercise control can read.
   */
  startAnyway(id: number, executionId: number, reason: string): Observable<ExecutionView> {
    return this.http.post<ExecutionView>(`${this.base}/scenarios/${id}/executions/${executionId}/start`, { anyway: reason });
  }

  /** The execution's timeline from its record: each event, whether it happened and its results, the next, counts, and the feed. */
  getExecutionTimeline(id: number, executionId: number): Observable<ExecutionTimeline> {
    return this.http.get<ExecutionTimeline>(`${this.base}/scenarios/${id}/executions/${executionId}/timeline`);
  }

  /** Adds an event to this execution only, in its record; the scenario stays as it is. */
  addExecutionEvent(id: number, executionId: number, event: AddedEvent): Observable<TimelineEventView> {
    return this.http.post<TimelineEventView>(`${this.base}/scenarios/${id}/executions/${executionId}/events`, event);
  }

  /** A person carried the event out by hand: its delivery goes into the execution's record. */
  carryOut(id: number, executionId: number, plannedEventId: string, note?: string, to?: string[]): Observable<DeliveryItem> {
    const body: { note?: string; to?: string[] } = {};
    if (note?.trim()) body.note = note.trim();
    if (to?.length) body.to = to;
    return this.http.post<DeliveryItem>(`${this.base}/scenarios/${id}/executions/${executionId}/events/${encodeURIComponent(plannedEventId)}/carried-out`, body);
  }

  /** Gives an event to exercise control in this execution's record only. */
  giveToExconInExecution(id: number, executionId: number, plannedEventId: string, how?: string): Observable<AssignmentItem> {
    return this.http.post<AssignmentItem>(`${this.base}/scenarios/${id}/executions/${executionId}/events/${encodeURIComponent(plannedEventId)}/excon`, how ? { how } : {});
  }

  /** Confirms an app's assignment in this execution's record. */
  confirmAssignmentInExecution(id: number, executionId: number, assignmentId: string): Observable<AssignmentItem> {
    return this.http.post<AssignmentItem>(`${this.base}/scenarios/${id}/executions/${executionId}/assignments/${encodeURIComponent(assignmentId)}/confirm`, null);
  }

  /** Tears the execution's network down: its instance and core are destroyed, then its deployment removed. */
  teardownExecution(id: number, executionId: number): Observable<ExecutionView> {
    return this.http.delete<ExecutionView>(`${this.base}/scenarios/${id}/executions/${executionId}`);
  }

  /** A network halted on a failed rollout or destroy carries on from there. */
  retryExecution(id: number, executionId: number): Observable<ExecutionView> {
    return this.http.post<ExecutionView>(`${this.base}/scenarios/${id}/executions/${executionId}/retry`, null);
  }
}

/** GET /api/scenarios/{id}/executions/{executionId}: the execution, and what its deployment says now. */
export interface ExecutionDetail {
  execution: ExecutionView;
  job?: GsJob;
  log?: string;
  instance?: GsInstance;
  unavailable?: string;
}

/** The API's own message for a refusal, or a plain one when there is none. */
export function errorMessage(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    const body = (typeof error.error === 'string' ? parsed(error.error) : error.error) as { message?: string } | null;
    return body?.message ?? (error.status === 0 ? 'Mission Control’s API is not reachable.' : `The API answered HTTP ${error.status}.`);
  }
  return String(error);
}

/** The API's code for a refusal (VERSION_CHANGED, say), when it gave one. */
export function errorCode(error: unknown): string | null {
  if (error instanceof HttpErrorResponse) {
    const body = (typeof error.error === 'string' ? parsed(error.error) : error.error) as { code?: string } | null;
    return body?.code ?? null;
  }
  return null;
}

/** A text response's error body, which the API still writes as JSON. */
function parsed(text: string): unknown {
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}
