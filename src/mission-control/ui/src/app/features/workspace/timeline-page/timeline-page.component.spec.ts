import { signal } from '@angular/core';
import { CdkTrapFocus } from '@angular/cdk/a11y';
import { By } from '@angular/platform-browser';
import { MatSnackBar } from '@angular/material/snack-bar';
import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { AnsweredView, ScenarioType, TimelineEvent } from '../../../core/models/builder.model';
import { ScenarioTimeline, TimelineEventView } from '../../../core/models/execution.model';
import { BuilderApiService } from '../../../core/services/builder-api.service';
import { WorkspaceStore } from '../workspace.store';
import { TimelinePageComponent } from './timeline-page.component';

const scenarioType = (answer: 'events' | 'list'): ScenarioType => ({
  id: 'ttx', version: '1', name: 'Tabletop', drafts: [],
  stages: [
    { number: 0, title: 'Objectives', questions: [{ id: 'objectives', text: 'Objectives?', why: 'w', answer: 'list', idPrefix: 'O', path: '/objectives' }] },
    { number: 1, title: 'Events', questions: [{ id: 'keyEvents', text: 'What happens, and when?', why: 'w', answer, idPrefix: answer === 'events' ? 'E' : undefined, path: '/scenario/keyEvents' }] }
  ]
});

const view = (id: string, title: string, extra: Partial<TimelineEventView> = {}): TimelineEventView => ({
  number: 1, id, plannedEventId: `pe-${id.toLowerCase()}`, title, to: [], objectiveIds: [], visibility: 'excon', assignments: [], inRecord: true, ...extra
});
const phish = view('E1', 'Phishing email reaches the billing clerk', {
  phase: 'Break-in', offset: '00:05:00', channel: 'Email', from: 'Attacker', to: ['Billing staff'], objectiveIds: ['O1'],
  content: 'An invoice from a known shipping agent.', expectedResponse: 'A clerk reports it.',
  assignments: [{ id: 'as-ghosts-pe-e1', by: 'ghosts', how: 'Send email workflow', state: 'confirmed', standing: 'stated' }]
});
const alert = view('E2', 'Security alert on BILL-02', { phase: 'Break-in', offset: '00:35:00', channel: 'Report' });
const chat = view('E3', 'Staff report locked files in chat', {
  phase: 'Spread', offset: '00:50:00', channel: 'Chat',
  assignments: [{ id: 'as-ghosts-pe-e3', by: 'ghosts', how: 'Chat message workflow', state: 'proposed', standing: 'proposed' }]
});
const timeline: ScenarioTimeline = {
  scenarioId: 7, chronicleId: 'harbor', published: true,
  phases: [{ name: 'Break-in', events: [phish, alert] }, { name: 'Spread', events: [chat] }],
  counts: { events: 3, assigned: 2, unassigned: 1, proposed: 1, needsApproval: 0 }
};
const stored: AnsweredView = {
  id: 'keyEvents', stage: 1, who: 'stated', by: 'dev', via: 'person', time: '2026-12-01T10:00:00Z',
  value: [
    { id: 'E1', title: phish.title, phase: 'Break-in', offset: '00:05:00', channel: 'Email', from: 'Attacker', to: ['Billing staff'], objectiveIds: ['O1'] },
    { id: 'E2', title: alert.title, phase: 'Break-in', offset: '00:35:00', channel: 'Report' },
    { id: 'E3', title: chat.title, phase: 'Spread', offset: '00:50:00', channel: 'Chat' }
  ]
};

async function render(options: { answer?: 'events' | 'list'; canEdit?: boolean; openStage?: number; value?: AnsweredView; timeline?: ScenarioTimeline } = {}) {
  const api = {
    answer: vi.fn(() => of({})),
    giveToExcon: vi.fn(() => of({})),
    confirmAssignment: vi.fn(() => of({}))
  };
  const value = options.value ?? stored;
  const store = {
    scenarioId: signal(7),
    scenarioType: signal(scenarioType(options.answer ?? 'events')),
    progress: signal({ stage: options.openStage ?? 1 }),
    canEdit: signal(options.canEdit ?? true),
    timeline: signal(options.timeline ?? timeline),
    timelineError: signal(null),
    facts: signal({ objectives: [{ id: 'O1', text: 'Detect and triage' }, { id: 'O2', text: 'Contain the spread' }] }),
    answer: (id: string) => id === 'keyEvents' ? value : undefined,
    refresh: vi.fn(),
    loadTimeline: vi.fn()
  };
  TestBed.configureTestingModule({
    providers: [{ provide: BuilderApiService, useValue: api }, { provide: WorkspaceStore, useValue: store }]
  });
  const fixture = TestBed.createComponent(TimelinePageComponent);
  await fixture.whenStable();
  return { fixture, api, store, root: fixture.nativeElement as HTMLElement };
}

const titles = (root: HTMLElement) => Array.from(root.querySelectorAll('tr.event .ev-title')).map(t => t.textContent?.trim());
const button = (root: Element, label: string) =>
  Array.from(root.querySelectorAll('button')).find(b => b.textContent?.replace(/\s+/g, ' ').trim() === label) as HTMLButtonElement | undefined;
const fill = (root: Element, name: string, value: string) => {
  const field = root.querySelector<HTMLInputElement | HTMLTextAreaElement>(`[name="${name}"]`)!;
  field.value = value;
  field.dispatchEvent(new Event('input'));
};

describe('TimelinePageComponent', () => {
  beforeEach(() => vi.spyOn(window, 'confirm').mockReturnValue(true));

  it('groups the events by phase, with when, how it arrives, from, to and who carries each out', async () => {
    const { root } = await render();

    expect(Array.from(root.querySelectorAll('tr.phase')).map(r => r.textContent?.replace(/\s+/g, ' ').trim())).toEqual([
      'Phase 1Break-in starts 00:05 · 2 events', 'Phase 2Spread starts 00:50 · 1 event'
    ]);
    const first = root.querySelector('tr.event[data-id="E1"]')!;
    const cells = Array.from(first.querySelectorAll('td')).map(td => td.textContent?.replace(/\s+/g, ' ').trim());
    expect(cells).toEqual(['1.01', '00:05', 'Phishing email reaches the billing clerkE1O1', 'Email', 'Attacker', 'Billing staff', 'GHOSTS', 'Send email workflow']);
    expect(root.querySelector('tr.event[data-id="E2"] td.by')?.textContent?.trim()).toBe('Nobody yet');
    expect(root.querySelector('tr.event[data-id="E3"] .how')?.textContent).toContain('Proposed, confirm it');
  });

  it('marks what an app drafted as needing approval, and what an app will not carry out as not scheduled, with the app’s reason', async () => {
    const { fixture, store, root } = await render();
    const needs = (reference?: string) => ({ ...timeline, phases: [timeline.phases[0], { name: 'Spread', events: [{ ...chat,
      assignments: [{ id: 'as-ghosts-pe-e3', by: 'ghosts', how: 'Not scheduled: this event has no time.', reference, state: 'needsApproval' as const, standing: 'stated' }] }] }] });

    store.timeline.set(needs('draft-1'));
    await fixture.whenStable();
    expect(root.querySelector('tr.event[data-id="E3"] .how')?.textContent).toContain('Needs approval');

    store.timeline.set(needs());
    await fixture.whenStable();
    const how = root.querySelector('tr.event[data-id="E3"] .how')!;
    expect(how.textContent?.replace(/\s+/g, ' ').trim()).toBe('Not scheduled: this event has no time. Not scheduled');
    expect(how.querySelector('.sb-tag')!.classList).toContain('warn');
  });

  it('filters by who carries the events out, and searches them', async () => {
    const { fixture, root } = await render();
    const seg = root.querySelector('[aria-label="Carried out by"]')!;
    expect(Array.from(seg.querySelectorAll('button')).map(b => b.textContent?.replace(/\s+/g, ' ').trim())).toEqual(['All3', 'GHOSTS2', 'Nobody yet1']);

    button(seg, 'Nobody yet1')!.click();
    await fixture.whenStable();
    expect(titles(root)).toEqual(['Security alert on BILL-02']);
    expect(root.querySelectorAll('tr.phase').length).toBe(1);

    button(seg, 'All3')!.click();
    const search = root.querySelector<HTMLInputElement>('input[aria-label="Search events"]')!;
    search.value = 'chat';
    search.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    expect(titles(root)).toEqual(['Staff report locked files in chat']);

    search.value = 'no such thing';
    search.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    expect(root.querySelector('tr.none')?.textContent).toContain('No matching events.');
  });

  it('opens an event in the drawer with its details and who carries it out', async () => {
    const { fixture, root } = await render();

    root.querySelector<HTMLElement>('tr.event[data-id="E1"]')!.click();
    await fixture.whenStable();

    const drawer = root.querySelector('.drawer[role="dialog"]')!;
    expect(drawer.querySelector('h2')?.textContent?.trim()).toBe('Phishing email reaches the billing clerk');
    expect(drawer.querySelector('.sb-label')?.textContent?.trim()).toBe('Event · E1');
    const facts = Object.fromEntries(Array.from(drawer.querySelectorAll('dl > div')).map(d => [d.querySelector('dt')?.textContent?.trim(), d.querySelector('dd')?.textContent?.replace(/\s+/g, ' ').trim()]));
    expect(facts).toEqual({
      'Phase': 'Break-in', 'When': '00:05 after the start', 'From': 'Attacker', 'To': 'Billing staff', 'How it arrives': 'Email',
      'Objectives': 'O1 Detect and triage', 'What happens': 'An invoice from a known shipping agent.', 'What we expect people to do': 'A clerk reports it.'
    });
    expect(drawer.querySelector('.carry')?.textContent).toContain('GHOSTS will do this with: Send email workflow.');
    expect(root.querySelector('tr.event[data-id="E1"]')?.classList).toContain('selected');

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    await fixture.whenStable();
    expect(root.querySelector('.drawer')).toBeNull();
  });

  it('gives an event nobody carries out to exercise control', async () => {
    const { fixture, api, store, root } = await render();

    root.querySelector<HTMLElement>('tr.event[data-id="E2"]')!.click();
    await fixture.whenStable();
    const drawer = root.querySelector('.drawer')!;
    expect(drawer.textContent).toContain('No app has taken this event.');
    button(drawer, 'Give it to exercise control')!.click();

    expect(api.giveToExcon).toHaveBeenCalledWith(7, 'pe-e2');
    expect(store.loadTimeline).toHaveBeenCalled();
  });

  it("confirms an app's proposed way of carrying an event out", async () => {
    const { fixture, api, root } = await render();

    root.querySelector<HTMLElement>('tr.event[data-id="E3"]')!.click();
    await fixture.whenStable();
    const drawer = root.querySelector('.drawer')!;
    expect(drawer.textContent).toContain('GHOSTS matched this event to: Chat message workflow.');
    button(drawer, 'Confirm')!.click();

    expect(api.confirmAssignment).toHaveBeenCalledWith(7, 'as-ghosts-pe-e3');
  });

  it("gives an event that isn't in the scenario's record yet to exercise control all the same", async () => {
    const { fixture, api, root, store } = await render();
    store.timeline.set({ ...timeline, phases: [{ name: 'Break-in', events: [{ ...alert, inRecord: false }] }] });
    await fixture.whenStable();

    root.querySelector<HTMLElement>('tr.event[data-id="E2"]')!.click();
    await fixture.whenStable();

    expect(root.querySelector('tr.event[data-id="E2"]')?.textContent).toContain('On its way to Chronicle');
    const drawer = root.querySelector('.drawer')!;
    expect(drawer.textContent).not.toMatch(/release/i);
    button(drawer, 'Give it to exercise control')!.click();

    expect(api.giveToExcon).toHaveBeenCalledWith(7, 'pe-e2');   // the API brings the record up to date first
  });

  it('adds an event in its place by time, writing the whole timeline answer with the others kept as they are', async () => {
    const { fixture, api, store, root } = await render();

    button(root, 'Add event')!.click();
    await fixture.whenStable();
    const drawer = root.querySelector('.drawer')!;
    expect(drawer.querySelector('h2')?.textContent?.trim()).toBe('Add an event');
    fill(drawer, 'title', 'Help desk phones light up');
    fill(drawer, 'phase', 'Spread');
    fill(drawer, 'offset', '40m');
    fill(drawer, 'channel', 'Phone');
    fill(drawer, 'to', 'IT operations, Security team');
    drawer.querySelector<HTMLInputElement>('.objectives input[type="checkbox"]')!.click();
    await fixture.whenStable();
    button(drawer, 'Add event')!.click();
    await fixture.whenStable();

    expect(api.answer).toHaveBeenCalledWith(7, 'keyEvents', [
      { id: 'E1', title: phish.title, phase: 'Break-in', offset: '00:05:00', channel: 'Email', from: 'Attacker', to: ['Billing staff'], objectiveIds: ['O1'] },
      { id: 'E2', title: alert.title, phase: 'Break-in', offset: '00:35:00', channel: 'Report' },
      { title: 'Help desk phones light up', phase: 'Spread', offset: '40m', channel: 'Phone', to: ['IT operations', 'Security team'], objectiveIds: ['O1'] },
      { id: 'E3', title: chat.title, phase: 'Spread', offset: '00:50:00', channel: 'Chat' }
    ]);
    expect(store.refresh).toHaveBeenCalled();
    expect(store.loadTimeline).toHaveBeenCalled();
    expect(root.querySelector('.drawer')).toBeNull();
  });

  it('keeps a fraction of a second in an offset when an event is edited and its time is left alone', async () => {
    const late = { ...alert, offset: '00:05:30.5000000' };   // as another app may write one
    const { fixture, api, root } = await render({ timeline: { ...timeline, phases: [{ name: 'Break-in', events: [phish, late] }, timeline.phases[1]] } });

    root.querySelector<HTMLElement>('tr.event[data-id="E2"]')!.click();
    await fixture.whenStable();
    button(root.querySelector('.drawer')!, 'Edit event')!.click();
    await fixture.whenStable();
    const drawer = root.querySelector('.drawer')!;
    expect(drawer.querySelector<HTMLInputElement>('[name="offset"]')!.value).toBe('00:05:30');   // shown without it
    fill(drawer, 'from', 'Exercise control');
    button(drawer, 'Save')!.click();
    await fixture.whenStable();

    const written = (api.answer.mock.calls[0] as unknown[])[2] as { offset?: string }[];
    expect(written[1].offset).toBe('00:05:30.5000000');
  });

  it('edits an event in place, keeping its id, and removes one', async () => {
    const { fixture, api, root } = await render();

    root.querySelector<HTMLElement>('tr.event[data-id="E2"]')!.click();
    await fixture.whenStable();
    button(root.querySelector('.drawer')!, 'Edit event')!.click();
    await fixture.whenStable();
    const drawer = root.querySelector('.drawer')!;
    expect(drawer.querySelector<HTMLInputElement>('[name="title"]')!.value).toBe(alert.title);
    expect(drawer.querySelector<HTMLInputElement>('[name="offset"]')!.value).toBe('00:35');
    fill(drawer, 'from', 'Exercise control');
    button(drawer, 'Save')!.click();
    await fixture.whenStable();

    const written = (api.answer.mock.calls[0] as unknown[])[2] as { id?: string; from?: string }[];
    expect(written.map(e => e.id)).toEqual(['E1', 'E2', 'E3']);
    expect(written[1]).toEqual({ id: 'E2', title: alert.title, phase: 'Break-in', offset: '00:35:00', channel: 'Report', from: 'Exercise control' });   // the offset as it was, untouched

    button(root.querySelector('.drawer')!, 'Edit event')!.click();
    await fixture.whenStable();
    button(root.querySelector('.drawer')!, 'Remove the event')!.click();
    await fixture.whenStable();
    const removed = (api.answer.mock.calls[1] as unknown[])[2] as { id?: string }[];
    expect(removed.map(e => e.id)).toEqual(['E1', 'E3']);
  });

  it('keeps the only event: a timeline can’t be left empty, so it says so instead of failing', async () => {
    const { fixture, api, root } = await render({ value: { ...stored, value: (stored.value as TimelineEvent[]).slice(0, 1) } });
    const said = vi.spyOn(fixture.debugElement.injector.get(MatSnackBar), 'open');

    root.querySelector<HTMLElement>('tr.event[data-id="E1"]')!.click();
    await fixture.whenStable();
    button(root.querySelector('.drawer')!, 'Edit event')!.click();
    await fixture.whenStable();
    button(root.querySelector('.drawer')!, 'Remove the event')!.click();
    await fixture.whenStable();

    expect(api.answer).not.toHaveBeenCalled();
    expect(said).toHaveBeenCalledWith(expect.stringContaining('only event'), 'Close');
  });

  it('traps focus in the drawer, as a modal does', async () => {
    const { fixture, root } = await render();

    root.querySelector<HTMLElement>('tr.event[data-id="E2"]')!.click();
    await fixture.whenStable();

    const trap = fixture.debugElement.query(By.directive(CdkTrapFocus));
    expect(trap?.nativeElement).toBe(root.querySelector('.drawer[aria-modal="true"]'));
  });

  it('writes titles only for a scenario type from before events', async () => {
    const { fixture, api, root } = await render({ answer: 'list', value: { ...stored, value: [phish.title, alert.title, chat.title] } });

    expect(root.textContent).toContain('takes each event’s title only');
    button(root, 'Add event')!.click();
    await fixture.whenStable();
    const drawer = root.querySelector('.drawer')!;
    expect(drawer.querySelector('[name="offset"]')).toBeNull();
    fill(drawer, 'title', 'Ransom note appears');
    await fixture.whenStable();
    button(drawer, 'Add event')!.click();

    expect(api.answer).toHaveBeenCalledWith(7, 'keyEvents', [phish.title, alert.title, chat.title, 'Ransom note appears']);
  });

  it("is read-only for someone who can't edit, and until the timeline's stage is open", async () => {
    const reader = await render({ canEdit: false });
    expect(button(reader.root, 'Add event')).toBeUndefined();
    reader.root.querySelector<HTMLElement>('tr.event[data-id="E2"]')!.click();
    await reader.fixture.whenStable();
    expect(button(reader.root.querySelector('.drawer')!, 'Edit event')).toBeUndefined();
    expect(button(reader.root.querySelector('.drawer')!, 'Give it to exercise control')).toBeUndefined();
    TestBed.resetTestingModule();

    const early = await render({ openStage: 0 });
    expect(button(early.root, 'Add event')).toBeUndefined();
    expect(early.root.textContent).toContain('The timeline is answered in stage 1. Complete stage 0 first.');
  });
});
