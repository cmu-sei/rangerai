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
  basedOn: 41, status: 'ready', version: 1, canExecute: true, stops: [], lacks: [], warnings: [], previous: null, changes: [], networkChanged: false, chronicle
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

    expect(api.createExecution).toHaveBeenCalledWith(1, 'December cohort', 41);   // the edit the person was shown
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
      expect.stringMatching(/^Key events Was: Not answered ?Now: Phishing email; The press calls ?The assistant, for lee, Dec 4, \d\d:\d\d$/)
    ]);
    expect(api.getGraySpace).not.toHaveBeenCalled();
  });

  it('says nothing changed since the last execution, and shows no list', async () => {
    const { root } = await render({ ...first, version: 2, previous: { id: 5, name: 'Dry run', scenarioVersion: 2, created: '2026-12-01T09:00:00Z' } });

    expect(checks(root)[0]).toEqual({ tone: 'ok', text: 'It will be version 2 Nothing has changed since Dry run.' });
    expect(root.querySelector('[data-testid="execute-changes"]')).toBeNull();
  });

  it('reports what the scenario still lacks without stopping the execution', async () => {
    const { root } = await render({ ...first, status: 'building', lacks: [open('participants'), open('objectives'), { ...open('x'), code: 'DRAFT_MISSING' }] });

    expect(checks(root)[0]).toEqual({ tone: 'warn', text: 'The scenario is still being built 2 questions are still open, and 1 draft isn’t written. It can be executed as it is. Open the questions' });
    expect(create(root).disabled).toBe(false);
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
    api.getExecutionPreview.mockReturnValue(of({ ...first, basedOn: 42, lacks: [open('participants')] }));
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    create(root).click();
    await fixture.whenStable();

    expect(api.getExecutionPreview).toHaveBeenCalledTimes(2);
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('The scenario changed while this was open');
    expect(checks(root)[0].text).toContain('1 question is still open');

    create(root).click();
    await fixture.whenStable();
    expect(api.createExecution).toHaveBeenLastCalledWith(1, '', 42);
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
