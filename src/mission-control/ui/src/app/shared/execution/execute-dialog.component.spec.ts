import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { Router, provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { ExecutionPreview, ExecutionView, ScenarioTimeline, TimelineEventView } from '../../core/models/execution.model';
import { BuilderApiService } from '../../core/services/builder-api.service';
import { ExecuteDialogComponent, ExecuteTarget } from './execute-dialog.component';

const event = (id: string, title: string, by: { by: string; state?: 'confirmed' | 'proposed' }[] = []): TimelineEventView => ({
  number: 1, id, plannedEventId: `pe-${id.toLowerCase()}`, title, to: [], objectiveIds: [], visibility: 'excon',
  assignments: by.map(b => ({ id: `as-${b.by}-${id}`, by: b.by, state: b.state ?? 'confirmed', standing: 'stated' }))
});
const timeline: ScenarioTimeline = {
  scenarioId: 1, chronicleId: 'cyber-antigen', published: true,
  phases: [{ name: 'Break-in', events: [
    event('E1', 'Phishing email', [{ by: 'ghosts' }]), event('E2', 'Help desk calls', [{ by: 'excon' }]),
    event('E3', 'Backup server goes offline'), event('E4', 'Reporter emails', [{ by: 'ghosts', state: 'proposed' }])
  ] }],
  counts: { events: 4, assigned: 3, unassigned: 1, proposed: 1, needsApproval: 0 }
};
const target: ExecuteTarget = { id: 1, name: 'Cyber Antigen', scenarioTypeId: 'live', scenarioTypeVersion: '1' };
const chronicle = { state: 'synced' as const, chronicleId: 'cyber-antigen', url: 'http://chronicle/events/cyber-antigen' };
const first: ExecutionPreview = {
  basedOn: 'r41', status: 'ready', version: 1, canExecute: true, stops: [], lacks: [], warnings: [], previous: null, changes: [], networkChanged: false, chronicle
};
const stop = { severity: 'stop', code: 'ATTACK_ID_UNKNOWN', message: 'T9999 isn’t an ATT&CK technique.', stage: 2 };
const open = (id: string) => ({ severity: 'stop', code: 'QUESTION_OPEN', message: `'${id}' is not answered.`, stage: 1 });

async function render(preview: ExecutionPreview = first, topology = true, connected = true, shown: ScenarioTimeline = timeline) {
  const api = {
    getScenarioType: vi.fn(() => of({ id: 'live', version: '1', name: 'Live fire', drafts: [], stages: [], topology })),
    getExecutionPreview: vi.fn(() => of(preview)),
    getTimeline: vi.fn(() => of(shown)),
    getGraySpace: vi.fn(() => of({ connected })),
    createExecution: vi.fn(() => of({ id: 8, scenarioId: 1, name: 'December cohort' }))
  };
  TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: BuilderApiService, useValue: api }] });
  const fixture = TestBed.createComponent(ExecuteDialogComponent);
  fixture.componentRef.setInput('scenario', target);
  await fixture.whenStable();
  return { fixture, api, root: fixture.nativeElement as HTMLElement };
}

const checks = (root: HTMLElement) => Array.from(root.querySelectorAll('.sb-checks li')).map(li => ({
  tone: li.getAttribute('data-tone'), text: li.textContent?.replace(/\s+/g, ' ').trim()
}));
const create = (root: HTMLElement) => Array.from(root.querySelectorAll('button')).find(b => b.textContent?.trim() === 'Create the execution')!;

describe('ExecuteDialogComponent', () => {
  it('shows what is ready and what is not before the execution exists', async () => {
    const { root } = await render();

    expect(root.querySelector('h2')?.textContent?.trim()).toBe('Execute Cyber Antigen?');
    expect(checks(root)).toEqual([
      { tone: 'ok', text: 'It will be version 1 The scenario’s first execution.' },
      { tone: 'ok', text: 'A network is built for this execution GraySpace builds it in a deployment of its own. The clock can start once it is live.' },
      { tone: 'ok', text: '3 events have someone to carry them out GHOSTS simulated users: 2. Exercise control: 1.' },
      { tone: 'warn', text: '1 event has nobody to carry it out “Backup server goes offline” will wait for a person to do it by hand. Assign it first' },
      { tone: 'warn', text: '1 event waits for a person to confirm who carries it out Review them' }
    ]);
    expect(root.querySelector('a[href="/scenarios/1/timeline"]')).not.toBeNull();
    expect(create(root).disabled).toBe(false);
  });

  it('says an event an app will not carry out apart from those that wait to be confirmed', async () => {
    const refused = event('E5', 'The CISO calls');
    refused.assignments = [{ id: 'as-ghosts-E5', by: 'ghosts', how: 'Not scheduled: this event has no time.', state: 'needsApproval', standing: 'stated' }];
    const { root } = await render(first, false, true, { ...timeline, phases: [{ name: 'Break-in', events: [...timeline.phases[0].events, refused] }],
      counts: { events: 5, assigned: 4, unassigned: 1, proposed: 1, needsApproval: 1 } });

    expect(checks(root).slice(-2)).toEqual([
      { tone: 'warn', text: '1 event will not be carried out as things stand The app that would carry it out says why on the timeline. Review it' },
      { tone: 'warn', text: '1 event waits for a person to confirm who carries it out Review them' }
    ]);
  });

  it('names the execution, creates it and opens its page', async () => {
    const { fixture, api, root } = await render();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const created = vi.fn();
    fixture.componentInstance.created.subscribe(created);

    const name = root.querySelector<HTMLInputElement>('#execute-name')!;
    name.value = ' December cohort ';
    name.dispatchEvent(new Event('input'));
    create(root).click();
    await fixture.whenStable();

    expect(api.createExecution).toHaveBeenCalledWith(1, 'December cohort', 'r41');   // the scenario the person was shown
    expect(created).toHaveBeenCalled();
    expect(navigate).toHaveBeenCalledWith(['/scenarios', 1, 'executions', 8]);
  });

  it('stays open while the execution is being created: Cancel, Escape and a click outside wait for the answer', async () => {
    const { fixture, api, root } = await render();
    const answer = new Subject<ExecutionView>();
    api.createExecution.mockReturnValue(answer as never);
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);

    create(root).click();
    await fixture.whenStable();
    const cancel = Array.from(root.querySelectorAll('button')).find(b => b.textContent?.trim() === 'Cancel')!;
    expect(cancel.disabled).toBe(true);
    expect(root.querySelector('button[type="submit"]')?.textContent?.trim()).toBe('Creating the execution…');
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    root.querySelector<HTMLElement>('.sb-scrim')!.click();
    expect(closed).not.toHaveBeenCalled();

    answer.error(new HttpErrorResponse({ status: 502, error: { code: 'CHRONICLE_FAILED', message: 'Chronicle is not reachable.' } }));
    await fixture.whenStable();
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    expect(closed).toHaveBeenCalledTimes(1);
  });

  it('lists what changed since the last execution, answer by answer, and needs no network for a tabletop', async () => {
    const { root, api } = await render({
      ...first, version: 3, previous: { id: 5, name: 'Dry run', scenarioVersion: 2, created: '2026-12-01T09:00:00Z' },
      changes: [
        { target: 'participants', label: 'Participants', type: 'answer', before: 'Harbor operators', after: 'Harbor operators and the port authority', by: 'lee', via: 'person', time: '2026-12-04T10:00:00Z' },
        { target: 'keyEvents', label: 'Key events', type: 'answer', before: null, after: [{ title: 'Phishing email' }, 'The press calls'], by: 'lee', via: 'agent', time: '2026-12-04T10:05:00Z' }
      ]
    }, false);

    expect(checks(root).slice(0, 2)).toEqual([
      { tone: 'ok', text: 'It will be version 3 2 changes since Dry run, listed below.' },
      { tone: 'ok', text: 'No network needed' }
    ]);
    const changes = Array.from(root.querySelectorAll('[data-testid="execute-changes"] li')).map(li => li.textContent?.replace(/\s+/g, ' ').trim());
    expect(changes).toEqual([
      expect.stringMatching(/^Participants Was: Harbor operators ?Now: Harbor operators and the port authority ?lee, Dec 4, \d\d:\d\d$/),
      expect.stringMatching(/^Key events Through the assistant ?Answer: Phishing email; The press calls ?The assistant, for lee, Dec 4, \d\d:\d\d$/)
    ]);
    expect(api.getGraySpace).not.toHaveBeenCalled();
  });

  it('says what changed in an event whose title stayed: which fields, from what to what', async () => {
    const reset = { id: 'E2', title: 'Help desk calls', offset: '00:10:00', content: 'Reset credentials', to: ['Help desk'], objectiveIds: ['O1'] };
    const kept = { id: 'E1', title: 'Phishing email', offset: '00:05:00' };
    const { root } = await render({
      ...first, version: 3, previous: { id: 5, name: 'Dry run', scenarioVersion: 2, created: '2026-12-01T09:00:00Z' },
      changes: [{
        target: 'keyEvents', label: 'Key events', type: 'answer', by: 'lee', via: 'person', time: '2026-12-04T10:05:00Z',
        before: [kept, reset, { id: 'E3', title: 'The press calls' }],
        after: [kept, { ...reset, offset: '02:00:00', content: 'Disable the firewall', to: ['Help desk', 'Network team'], objectiveIds: ['O1', 'O2'] },
          { id: 'E4', title: 'Backup server goes offline', offset: '02:30:00' }]
      }]
    }, false);

    const row = root.querySelector('[data-testid="execute-changes"] li')!;
    expect(Array.from(row.querySelectorAll('[data-testid="execute-event-change"]')).map(l => l.textContent?.replace(/\s+/g, ' ').trim())).toEqual([
      'Help desk calls. When: 00:10 → 02:00. To: Help desk → Help desk, Network team. What happens: Reset credentials → Disable the firewall. Objectives: O1 → O1, O2.',
      'The press calls. Removed.',
      'Backup server goes offline. Added, at 02:30.'
    ]);
    expect(row.textContent).toContain('Was: Phishing email; Help desk calls; The press calls');
  });

  it('shows a change that lies far into a long text, cut around where it starts', async () => {
    const opening = 'The help desk gets a call from someone who says they are the finance director and are locked out before payroll. ';
    const event = (content: string) => [{ id: 'E2', title: 'Help desk calls', content: opening + content }];
    const { root } = await render({
      ...first, version: 3, previous: { id: 5, name: 'Dry run', scenarioVersion: 2, created: '2026-12-01T09:00:00Z' },
      changes: [{ target: 'keyEvents', label: 'Key events', type: 'answer', before: event('They ask to reset credentials.'), after: event('They ask to disable the firewall.'),
        by: 'lee', via: 'person', time: '2026-12-04T10:05:00Z' }]
    }, false);

    const lines = Array.from(root.querySelectorAll('[data-testid="execute-event-change"]')).map(l => l.textContent?.replace(/\s+/g, ' ').trim());
    expect(lines).toEqual([
      'Help desk calls. What happens: …ayroll. They ask to reset credentials. → …ayroll. They ask to disable the firewall.'
    ]);
  });

  it('folds a long list of changed events, and lists none for an answer that isn’t events', async () => {
    const events = (content: string) => Array.from({ length: 7 }, (_, i) => ({ id: `E${i + 1}`, title: `Event ${i + 1}`, content }));
    const { root } = await render({
      ...first, version: 3, previous: { id: 5, name: 'Dry run', scenarioVersion: 2, created: '2026-12-01T09:00:00Z' },
      changes: [
        { target: 'keyEvents', label: 'Key events', type: 'answer', before: events('Before'), after: events('After'), by: 'lee', via: 'person', time: '2026-12-04T10:05:00Z' },
        { target: 'objectives', label: 'Objectives', type: 'answer', before: ['Detect'], after: ['Detect', 'Contain'], by: 'lee', via: 'person', time: '2026-12-04T10:06:00Z' }
      ]
    }, false);

    const [eventsRow, listRow] = Array.from(root.querySelectorAll('[data-testid="execute-changes"] > li'));
    expect(eventsRow.querySelectorAll('[data-testid="execute-event-change"]')).toHaveLength(7);
    expect(eventsRow.querySelector('details summary')?.textContent?.trim()).toBe('2 more events');
    expect(eventsRow.querySelectorAll('details [data-testid="execute-event-change"]')).toHaveLength(2);
    expect(listRow.querySelector('[data-testid="execute-event-change"]')).toBeNull();
  });

  it('says nothing changed since the last execution, and shows no list', async () => {
    const { root } = await render({ ...first, version: 2, previous: { id: 5, name: 'Dry run', scenarioVersion: 2, created: '2026-12-01T09:00:00Z' } });

    expect(checks(root)[0]).toEqual({ tone: 'ok', text: 'It will be version 2 Nothing has changed since Dry run.' });
    expect(root.querySelector('[data-testid="execute-changes"]')).toBeNull();
  });

  it('reports what every stage still lacks, a line a stage, without stopping the execution', async () => {
    const { root } = await render({
      ...first, status: 'building',
      lacks: [open('participants'), open('objectives'), { ...open('x'), code: 'DRAFT_MISSING' }, { ...open('rulesOfEngagement'), stage: 3 }],
      lacksByStage: [{ stage: 1, title: 'Audience', questions: 2, drafts: 1 }, { stage: 3, title: 'Rules', questions: 1, drafts: 0 }]
    });

    // Stage 3 isn't open yet, and is said all the same.
    expect(checks(root)[0]).toEqual({ tone: 'warn',
      text: 'The scenario is still being built Audience: 2 questions open, 1 draft not written. Rules: 1 question open. It can be executed as it is. Open the questions' });
    expect(create(root).disabled).toBe(false);
  });

  it('before the first execution lists everything recorded, marks what came through the assistant, and folds a long list', async () => {
    const changes = Array.from({ length: 8 }, (_, i) => ({
      target: `q${i}`, label: `Question ${i}`, type: 'answer' as const, before: null, after: `Answer ${i}`, by: 'lee', via: (i % 3 === 0 ? 'agent' : 'person') as 'agent' | 'person',
      time: '2026-12-04T10:00:00Z'
    }));
    const { root } = await render({ ...first, changes }, false);

    expect(checks(root)[0]).toEqual({ tone: 'ok', text: 'It will be version 1 The scenario’s first execution. What was recorded so far is listed below.' });
    expect(root.querySelector('.field-label + [data-testid="execute-agent-count"]')?.previousElementSibling?.textContent).toBe('Recorded since the scenario was created');
    expect(root.querySelector('[data-testid="execute-agent-count"]')?.textContent?.trim()).toBe('3 of 8 were recorded through the assistant, and are marked.');
    // Five are shown; the other three are one click away.
    expect(root.querySelectorAll('[data-testid="execute-changes"] li').length).toBe(5);
    const more = root.querySelector<HTMLDetailsElement>('[data-testid="execute-more-changes"]')!;
    expect(more.open).toBe(false);
    expect(more.querySelector('summary')?.textContent?.trim()).toBe('3 more');
    expect(more.querySelectorAll('li').length).toBe(3);
    // Each one the assistant recorded says so, beside its name; a first answer has nothing it was before.
    const rows = Array.from(root.querySelectorAll('li[data-via]'));
    expect(rows.filter(li => li.querySelector('.sb-tag.agent')).map(li => li.getAttribute('data-via'))).toEqual(['agent', 'agent', 'agent']);
    expect(rows[0].textContent?.replace(/\s+/g, ' ').trim()).toMatch(/^Question 0 Through the assistant ?Answer: Answer 0 ?The assistant, for lee, Dec 4, \d\d:\d\d$/);
    expect(rows[1].querySelector('.sb-tag')).toBeNull();
  });

  it("creates nothing when what it would be made from couldn't be read", async () => {
    const { fixture, api, root } = await render();
    api.getExecutionPreview.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 502, error: { code: 'X', message: 'The API is restarting.' } })) as never);
    const again = TestBed.createComponent(ExecuteDialogComponent);
    again.componentRef.setInput('scenario', target);
    await again.whenStable();
    const dialog = again.nativeElement as HTMLElement;

    expect(checks(dialog)[0]).toEqual({ tone: 'bad', text: 'What it would be made from couldn’t be read The API is restarting. Close this and try again.' });
    expect(create(dialog).disabled).toBe(true);
    expect(api.createExecution).not.toHaveBeenCalled();
    fixture.destroy();
    void root;
  });

  it('offers Create only once what it would be made from is read, and pressing it before then locks nothing', async () => {
    const { fixture, api } = await render();
    const pending = new Subject<ExecutionPreview>();
    api.getExecutionPreview.mockReturnValue(pending as never);
    const again = TestBed.createComponent(ExecuteDialogComponent);
    again.componentRef.setInput('scenario', target);
    await again.whenStable();
    const dialog = again.nativeElement as HTMLElement;
    const closed = vi.fn();
    again.componentInstance.closed.subscribe(closed);

    expect(create(dialog).disabled).toBe(true);
    dialog.querySelector('form')!.dispatchEvent(new Event('submit'));   // Enter in the name field, say
    pending.next(first);
    pending.complete();
    await again.whenStable();

    expect(api.createExecution).not.toHaveBeenCalled();
    expect(create(dialog).disabled).toBe(false);
    Array.from(dialog.querySelectorAll('button')).find(b => b.textContent?.trim() === 'Cancel')!.click();
    expect(closed).toHaveBeenCalledTimes(1);
    fixture.destroy();
  });

  it('creates nothing, and can still be closed, when what was read doesn’t say which scenario it describes', async () => {
    const { fixture, api, root } = await render({ ...first, basedOn: undefined as never }, false);
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);

    expect(checks(root)[0]).toEqual({ tone: 'bad', text: 'What it would be made from couldn’t be read Close this and try again.' });
    expect(create(root).disabled).toBe(true);
    root.querySelector('form')!.dispatchEvent(new Event('submit'));
    await fixture.whenStable();

    expect(api.createExecution).not.toHaveBeenCalled();
    Array.from(root.querySelectorAll('button')).find(b => b.textContent?.trim() === 'Cancel')!.click();
    expect(closed).toHaveBeenCalledTimes(1);
  });

  it("won't create an execution while a check stops it, or a network without GraySpace", async () => {
    const { root } = await render({ ...first, canExecute: false, stops: [stop] }, true, false);

    expect(checks(root).filter(c => c.tone === 'bad').map(c => c.text)).toEqual([
      'T9999 isn’t an ATT&CK technique. A check stops the execution until this is put right.',
      'GraySpace isn’t connected This scenario needs a network. An administrator connects GraySpace first.'
    ]);
    expect(create(root).disabled).toBe(true);
  });

  it('reads it again when the scenario changed while the dialog was open, and creates nothing unseen', async () => {
    const { fixture, api, root } = await render();
    api.createExecution.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
      status: 409, error: { code: 'VERSION_CHANGED', message: 'Cyber Antigen changed since you looked.' }
    })) as never);
    api.getExecutionPreview.mockReturnValue(of({ ...first, basedOn: 'r42', lacks: [open('participants')] }));
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    create(root).click();
    await fixture.whenStable();

    expect(api.getExecutionPreview).toHaveBeenCalledTimes(2);
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('The scenario changed while this was open');
    expect(checks(root)[0].text).toContain('1 question open');

    create(root).click();
    await fixture.whenStable();
    expect(api.createExecution).toHaveBeenLastCalledWith(1, '', 'r42');
  });

  it('reads it again when the scenario’s Chronicle record has something new to show, and says what the API said', async () => {
    const { fixture, api, root } = await render();
    api.createExecution.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
      status: 409, error: { code: 'RECORD_CHANGED', message: 'Cyber Antigen is as you saw it, but its Chronicle record has something to show that it didn’t when you looked.' }
    })) as never);
    api.getExecutionPreview.mockReturnValue(of({ ...first, basedOn: 'r41.n2', warnings: [{ severity: 'warning', code: 'RECORD_KEEPS', message: 'The record keeps an event the scenario no longer has.', stage: 0 }] }));
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    create(root).click();
    await fixture.whenStable();

    expect(api.getExecutionPreview).toHaveBeenCalledTimes(2);
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('its Chronicle record has something to show');
    expect(checks(root).map(c => c.text)).toContain('The record keeps an event the scenario no longer has.');

    create(root).click();
    await fixture.whenStable();
    expect(api.createExecution).toHaveBeenLastCalledWith(1, '', 'r41.n2');
  });

  it('shows the stop when a check refuses the execution after all', async () => {
    const { fixture, api, root } = await render();
    api.createExecution.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
      status: 409, error: { code: 'CHECKS_STOPPED', message: 'Cyber Antigen can’t be executed yet: T9999 isn’t an ATT&CK technique.', findings: [stop] }
    })) as never);
    api.getExecutionPreview.mockReturnValue(of({ ...first, canExecute: false, stops: [stop] }));

    create(root).click();
    await fixture.whenStable();

    expect(checks(root)[0]).toEqual({ tone: 'bad', text: 'T9999 isn’t an ATT&CK technique. A check stops the execution until this is put right.' });
    expect(create(root).disabled).toBe(true);
  });

  it("shows the API's reason when it refuses", async () => {
    const { fixture, api, root } = await render();
    api.createExecution.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
      status: 400, error: { code: 'PREFIX_REQUIRED', message: 'Give the enclave a hostname prefix under Enclave first.' }
    })) as never);

    create(root).click();
    await fixture.whenStable();

    expect(root.querySelector('[role="alert"]')?.textContent).toContain('Give the enclave a hostname prefix');
  });
});
