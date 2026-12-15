import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { WorkspaceStore } from '../workspace.store';
import { AgentPanelComponent } from './agent-panel.component';
import { AgentItem, AgentService } from './agent.service';

function stubAgent(busy: boolean, delegated = false, items: AgentItem[] = []) {
  return {
    items: signal(items),
    busy: signal(busy),
    delegated: signal(delegated),
    takeBack: vi.fn(() => Promise.resolve()),
    models: signal([{ id: 'fake', contextWindow: 32768 }]),
    model: signal('fake'),
    error: signal<string | null>(null),
    start: vi.fn(() => Promise.resolve()),
    stop: vi.fn(),
    send: vi.fn(),
    setModel: vi.fn()
  };
}

async function render(busy: boolean, delegated = false, edit = true, items: AgentItem[] = []) {
  const agent = stubAgent(busy, delegated, items);
  TestBed.overrideComponent(AgentPanelComponent, { set: { providers: [{ provide: AgentService, useValue: agent }] } });
  TestBed.configureTestingModule({
    providers: [{ provide: WorkspaceStore, useValue: { scenarioId: () => 1, progress: signal({}), canEdit: signal(edit), canOwn: signal(edit), asParticipant: signal(false) } }]
  });
  const fixture = TestBed.createComponent(AgentPanelComponent);
  await fixture.whenStable();
  return { fixture, agent };
}

const button = (root: HTMLElement, label: string) =>
  Array.from(root.querySelectorAll('button')).find(b => b.textContent?.trim() === label);
const stopButton = (root: HTMLElement) => button(root, 'Stop');

describe('AgentPanelComponent', () => {
  it('offers Stop while the agent is answering, and stops it', async () => {
    const { fixture, agent } = await render(true);

    stopButton(fixture.nativeElement)!.click();

    expect(agent.stop).toHaveBeenCalledTimes(1);
  });

  it('offers no Stop while the agent is idle', async () => {
    const { fixture } = await render(false);

    expect(stopButton(fixture.nativeElement)).toBeUndefined();
  });

  it('shows the handover while the agent decides, and takes control back', async () => {
    const { fixture, agent } = await render(false, true);
    const root = fixture.nativeElement as HTMLElement;

    expect(root.textContent).toContain('The agent is deciding the rest of this scenario.');
    button(root, 'Take back control')!.click();

    expect(agent.takeBack).toHaveBeenCalledTimes(1);
  });

  it('shows no handover strip while the designer decides', async () => {
    const { fixture } = await render(false, false);

    expect(button(fixture.nativeElement, 'Take back control')).toBeUndefined();
  });

  it('starts an agent that only reads for someone who can\'t change the scenario, and offers no interview', async () => {
    const { fixture, agent } = await render(false, true, false);
    const root = fixture.nativeElement as HTMLElement;
    expect(agent.start).toHaveBeenCalledWith(1, true);
    expect(button(root, 'Take back control')).toBeUndefined();
  });

  it('starts the full agent for an owner or editor', async () => {
    const { agent } = await render(false);
    expect(agent.start).toHaveBeenCalledWith(1, false);
  });

  for (const [name, line] of [
    ['an empty reply', 'The model sent an empty reply. Send your message again.'],
    ['a reply cut off at the output limit', 'The model reached its output limit before it finished. Send your message again, or ask for less at once.']
  ]) {
    it(`shows a plain line for ${name}, under what the agent said, and leaves the message box open`, async () => {
      const { fixture } = await render(false, false, true, [
        { kind: 'user', text: 'Draft the summary.' },
        { kind: 'assistant', id: 'm-1', text: 'The summary begins' },
        { kind: 'error', text: line }
      ]);
      const root = fixture.nativeElement as HTMLElement;

      const lines = Array.from(root.querySelectorAll('.log > div')).map(d => [d.className, d.textContent?.trim()]);
      expect(lines).toEqual([['user', 'Draft the summary.'], ['assistant', 'The summary begins'], ['error', line]]);
      expect(root.querySelector('.banner')).toBeNull();
      expect(root.querySelector('textarea')!.disabled).toBe(false);
    });
  }
});
