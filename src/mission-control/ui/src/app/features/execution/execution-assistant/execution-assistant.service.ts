import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import type { EventProposal, ModelInfo, WebAgent, WebAgentEvent } from '@mission-control/agent-web';
import { TimelineEventView } from '../../../core/models/execution.model';
import { appRoot } from '../../../core/services/address';
import { BuilderApiService, errorMessage } from '../../../core/services/builder-api.service';

/** A proposed event and what the person did with it. */
export interface ProposedItem {
  kind: 'eventProposal';
  proposal: EventProposal;
  status: 'pending' | 'added' | 'dismissed';
  /** The event as the execution now has it, once added. */
  added?: TimelineEventView;
}

export type AssistantItem =
  | { kind: 'user'; text: string }
  | { kind: 'assistant'; id: string; text: string }
  | { kind: 'tool'; name: string; summary: string; error?: string }
  | ProposedItem
  | { kind: 'error'; text: string };

/**
 * The assistant on an execution's page: the agent bundle's WebAgent for this execution, and its conversation as items.
 * It reads the execution's timeline and proposes events; a person adds a proposal here, as themselves, through the
 * API, and the assistant is told with their next message. The assistant itself never adds an event.
 */
@Injectable()
export class ExecutionAssistantService {
  private readonly api = inject(BuilderApiService);

  readonly items = signal<AssistantItem[]>([]);
  readonly busy = signal(false);
  readonly started = signal(false);
  readonly models = signal<ModelInfo[]>([]);
  readonly model = signal('');
  /** Why the assistant can't start or answer. The page still works by hand. */
  readonly error = signal<string | null>(null);
  /** Adding a proposal, by its id. */
  readonly adding = signal<string | null>(null);

  private agent: WebAgent | null = null;
  private scenarioId = 0;
  private executionId = 0;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.agent?.abort());
  }

  /**
   * Starts the assistant for the execution; one that only reads when the person can't run it, and that can search the
   * scenario's sources only for its designers.
   */
  async start(scenarioId: number, executionId: number, readOnly = false, sources = false): Promise<void> {
    this.scenarioId = scenarioId;
    this.executionId = executionId;
    this.started.set(true);
    try {
      const { createWebAgent } = await import('@mission-control/agent-web');
      this.attach(await createWebAgent({ apiUrl: appRoot(), scenarioId, executionId, readOnly, sources }));
    } catch (e) {
      this.error.set(`The assistant can't start: ${errorMessage(e)}`);
    }
  }

  /** Uses this agent; tests pass a stand-in. */
  attach(agent: WebAgent, scenarioId = this.scenarioId, executionId = this.executionId): void {
    this.agent = agent;
    this.scenarioId = scenarioId;
    this.executionId = executionId;
    this.started.set(true);
    agent.subscribe(event => this.on(event));
    this.models.set(agent.models);
    this.model.set(agent.model.id);
    this.error.set(null);
  }

  setModel(id: string): void {
    this.agent?.setModel(id);
    this.model.set(id);
  }

  stop(): void {
    this.agent?.abort();
  }

  send(text: string): void {
    const trimmed = text.trim();
    if (!trimmed || !this.agent) {
      return;
    }
    this.push({ kind: 'user', text: trimmed });
    this.agent.send(trimmed).catch(e => this.push({ kind: 'error', text: errorMessage(e) }));
  }

  /** Adds the proposed event to the execution, as the person. Resolves with the event added, or null when refused. */
  async add(proposal: EventProposal): Promise<TimelineEventView | null> {
    this.adding.set(proposal.id);
    try {
      const added = await firstValueFrom(this.api.addExecutionEvent(this.scenarioId, this.executionId, { visibility: 'excon', ...proposal.event }));
      this.markAdded(proposal.id, added);
      return added;
    } catch (e) {
      this.push({ kind: 'error', text: `Couldn't add ${proposal.id}: ${errorMessage(e)}` });
      return null;
    } finally {
      this.adding.set(null);
    }
  }

  /** The person added the proposal, as it was or after changing it. */
  markAdded(proposalId: string, added: TimelineEventView): void {
    this.update(proposalId, { status: 'added', added });
    this.agent?.note(`[added ${proposalId} as ${added.plannedEventId}]`);
  }

  dismiss(proposal: EventProposal): void {
    this.update(proposal.id, { status: 'dismissed' });
    this.agent?.note(`[dismissed ${proposal.id}]`);
  }

  private update(proposalId: string, change: Partial<ProposedItem>): void {
    this.items.update(items => items.map(i => i.kind === 'eventProposal' && i.proposal.id === proposalId ? { ...i, ...change } : i));
  }

  private on(event: WebAgentEvent): void {
    switch (event.type) {
      case 'busy':
        this.busy.set(event.busy);
        return;
      case 'text':
        this.items.update(items => {
          const at = items.findIndex(i => i.kind === 'assistant' && i.id === event.id);
          const item: AssistantItem = { kind: 'assistant', id: event.id, text: event.text };
          return at < 0 ? [...items, item] : items.map((i, n) => (n === at ? item : i));
        });
        return;
      case 'tool':
        this.push({ kind: 'tool', name: event.name, summary: event.summary, error: event.error });
        return;
      case 'eventProposal':
        this.push({ kind: 'eventProposal', proposal: event.proposal, status: 'pending' });
        return;
      case 'error':
        this.push({ kind: 'error', text: event.message });
        return;
    }
  }

  private push(item: AssistantItem): void {
    this.items.update(items => [...items, item]);
  }
}
