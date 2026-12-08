import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import type { EventProposal, WebAgent, WebAgentEvent } from '@scenario-builder/agent-web';
import { TimelineEventView } from '../../../core/models/execution.model';
import { BuilderApiService } from '../../../core/services/builder-api.service';
import { ExecutionAssistantComponent } from './execution-assistant.component';
import { ExecutionAssistantService } from './execution-assistant.service';

const proposal: EventProposal = {
  id: 'EP-1', executionId: 3, reason: 'Nobody has had to speak to the public yet.',
  event: { title: 'A local reporter emails the press office', offset: '01:30:00', channel: 'Email', to: ['Press office'], objectiveIds: ['O2'] }
};
const added: TimelineEventView = {
  number: 5, id: 'pe-a-local-reporter-emails-the-press-office', plannedEventId: 'pe-a-local-reporter-emails-the-press-office', title: proposal.event.title,
  to: ['Press office'], objectiveIds: ['obj-o2'], visibility: 'excon', assignments: [], addedDuringExecution: true
};

async function render(options: { canControl?: boolean; refuse?: boolean } = {}) {
  const listeners: ((e: WebAgentEvent) => void)[] = [];
  const agent = {
    models: [{ id: 'm', contextWindow: 1 }], model: { id: 'm', contextWindow: 1 },
    send: vi.fn(() => Promise.resolve()), answered: vi.fn(), delegated: vi.fn(), note: vi.fn(), abort: vi.fn(), setModel: vi.fn(),
    subscribe: (l: (e: WebAgentEvent) => void) => { listeners.push(l); return () => {}; }
  } as unknown as WebAgent & { note: ReturnType<typeof vi.fn>; send: ReturnType<typeof vi.fn> };
  const api = {
    addExecutionEvent: vi.fn(() => options.refuse
      ? throwError(() => new HttpErrorResponse({ status: 409, error: { code: 'CLOCK_ENDED', message: 'December cohort has ended.' } }))
      : of(added))
  };
  TestBed.configureTestingModule({ providers: [{ provide: BuilderApiService, useValue: api }] });
  const fixture = TestBed.createComponent(ExecutionAssistantComponent);
  fixture.componentRef.setInput('scenarioId', 7);
  fixture.componentRef.setInput('executionId', 3);
  fixture.componentRef.setInput('canControl', options.canControl ?? true);
  fixture.detectChanges();
  const service = fixture.debugElement.injector.get(ExecutionAssistantService);
  const emit = (e: WebAgentEvent) => {
    listeners.forEach(l => l(e));
    fixture.detectChanges();
  };
  return { fixture, api, agent, service, emit, root: fixture.nativeElement as HTMLElement };
}

const text = (el: Element | null | undefined) => el?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
const button = (root: Element, label: string) => Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find(b => text(b) === label);

describe('ExecutionAssistantComponent', () => {
  it('waits to be asked, and says it never adds an event itself', async () => {
    const { root } = await render();

    expect(text(root)).toContain('it never adds an event itself');
    expect(root.querySelector('[data-testid="assistant-start"]')).not.toBeNull();
    expect(root.querySelector('textarea')).toBeNull();
  });

  it('shows a proposed event in violet, and adds it to the execution as the person, then tells the assistant', async () => {
    const { fixture, root, api, agent, service, emit } = await render();
    service.attach(agent, 7, 3);
    fixture.detectChanges();
    const added$ = vi.fn();
    fixture.componentInstance.added.subscribe(added$);

    emit({ type: 'tool', name: 'propose_event', summary: 'proposed EP-1' });
    emit({ type: 'eventProposal', proposal });
    const card = root.querySelector('[data-testid="event-proposal"]')!;
    expect(text(card)).toContain('EP-1 · proposed by the assistant');
    expect(text(card.querySelector('h3'))).toBe('A local reporter emails the press office');
    expect(text(card)).toContain('01:30');
    expect(text(card)).toContain('Nobody has had to speak to the public yet.');
    expect(api.addExecutionEvent).not.toHaveBeenCalled();

    card.querySelector<HTMLButtonElement>('[data-testid="proposal-add"]')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(api.addExecutionEvent).toHaveBeenCalledWith(7, 3, { visibility: 'excon', ...proposal.event });
    expect(agent.note).toHaveBeenCalledWith('[added EP-1 as pe-a-local-reporter-emails-the-press-office]');
    expect(added$).toHaveBeenCalledWith(added);
    expect(text(root.querySelector('[data-testid="event-proposal"]'))).toContain('Added to the execution as pe-a-local-reporter-emails-the-press-office.');
    expect(agent.send).not.toHaveBeenCalled();
  });

  it('dismisses a proposal and tells the assistant with the next message', async () => {
    const { fixture, root, api, agent, service, emit } = await render();
    service.attach(agent, 7, 3);
    emit({ type: 'eventProposal', proposal });

    button(root, 'Dismiss')!.click();
    fixture.detectChanges();

    expect(text(root.querySelector('[data-testid="event-proposal"]'))).toContain('Dismissed.');
    expect(agent.note).toHaveBeenCalledWith('[dismissed EP-1]');
    expect(api.addExecutionEvent).not.toHaveBeenCalled();
  });

  it('hands a proposal to the page to edit before it is added', async () => {
    const { fixture, root, agent, service, emit } = await render();
    service.attach(agent, 7, 3);
    const edit = vi.fn();
    fixture.componentInstance.edit.subscribe(edit);
    emit({ type: 'eventProposal', proposal });

    button(root, 'Edit first')!.click();

    expect(edit).toHaveBeenCalledWith(proposal);
  });

  it('says why when the API refuses a proposal, and leaves it waiting', async () => {
    const { fixture, root, agent, service, emit } = await render({ refuse: true });
    service.attach(agent, 7, 3);
    emit({ type: 'eventProposal', proposal });

    root.querySelector<HTMLButtonElement>('[data-testid="proposal-add"]')!.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(text(root)).toContain('Couldn\'t add EP-1: December cohort has ended.');
    expect(root.querySelector('[data-testid="proposal-add"]')).not.toBeNull();
    expect(agent.note).not.toHaveBeenCalled();
  });

  it('leaves adding to someone who runs the execution', async () => {
    const { root, agent, service, emit } = await render({ canControl: false });
    service.attach(agent, 7, 3);
    emit({ type: 'eventProposal', proposal });

    expect(root.querySelector('[data-testid="proposal-add"]')).toBeNull();
    expect(text(root.querySelector('[data-testid="event-proposal"]'))).toContain('Someone who runs the execution can add it.');
  });

  it('sends what the person types, and offers a first question', async () => {
    const { fixture, root, agent, service } = await render();
    service.attach(agent, 7, 3);
    fixture.detectChanges();

    button(root, 'What has happened, and what’s next?')!.click();
    expect(agent.send).toHaveBeenCalledWith('What has happened so far, and what comes next?');
    const box = root.querySelector<HTMLTextAreaElement>('textarea')!;
    box.value = 'Anything for the press office?';
    box.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    button(root, 'Send')!.click();
    fixture.detectChanges();

    expect(agent.send).toHaveBeenLastCalledWith('Anything for the press office?');
    expect(text(root)).toContain('Anything for the press office?');
  });
});
