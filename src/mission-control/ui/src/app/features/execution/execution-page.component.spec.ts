import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import { Me } from '../../core/models/builder.model';
import { ExecutionTimeline, ExecutionView, ReadinessFinding, TimelineEventView } from '../../core/models/execution.model';
import { BuilderApiService, ExecutionDetail } from '../../core/services/builder-api.service';
import { MeService } from '../../core/services/me.service';
import { ExecutionPageComponent, REFRESH } from './execution-page.component';

const execution = (extra: Partial<ExecutionView> = {}): ExecutionView => ({
  id: 3, scenarioId: 7, scenarioSlug: 'harbor', scenarioName: 'Harbor Port Ransomware', name: 'December cohort', chronicleId: 'harbor-x3',
  chronicleUrl: 'http://chronicle.test/chronicles/harbor-x3', scenarioVersion: 2, status: 'running',
  clock: { state: 'running', startedAt: '2026-12-07T09:00:00Z', elapsedSeconds: 2400, runningSince: '2026-12-07T09:00:00Z', pauses: 0 },
  network: null, createdBy: 'jordan', created: '2026-12-07T08:50:00Z', updated: '2026-12-07T09:40:00Z', ...extra
});

const ev = (id: string, title: string, extra: Partial<TimelineEventView> = {}): TimelineEventView => ({
  number: 1, id, plannedEventId: id, title, to: [], objectiveIds: [], visibility: 'excon', assignments: [], ...extra
});
const phish = ev('pe-e1', 'Phishing email reaches the billing clerk', {
  phase: 'Break-in', offset: '00:05:00', channel: 'Email', from: 'Attacker', to: ['Billing staff'], objectiveIds: ['obj-o1'],
  assignments: [{ id: 'as-ghosts-pe-e1', by: 'ghosts', how: 'Send email workflow', state: 'confirmed', standing: 'stated' }],
  happened: true, results: [{ id: 'r1', kind: 'injectDelivery', text: 'Delivered to 4 of 4 mailboxes' }]
});
const alert = ev('pe-e2', 'Security alert on BILL-02', {
  phase: 'Break-in', offset: '00:35:00', channel: 'Report', to: ['Security team'],
  assignments: [{ id: 'as-excon-pe-e2', by: 'excon', state: 'confirmed', standing: 'stated' }]
});
const chat = ev('pe-e3', 'Staff report locked files in chat', {
  phase: 'Spread', offset: '00:50:00', channel: 'Chat',
  assignments: [{ id: 'as-ghosts-pe-e3', by: 'ghosts', how: 'Chat message workflow', state: 'proposed', standing: 'proposed' }]
});
const backup = ev('pe-e4', 'Backup server goes offline', { phase: 'Spread', offset: '01:55:00', channel: 'Network' });

const timeline = (extra: Partial<ExecutionTimeline> = {}): ExecutionTimeline => ({
  executionId: 3, chronicleId: 'harbor-x3', clock: execution().clock,
  phases: [{ name: 'Break-in', events: [phish, alert] }, { name: 'Spread', events: [chat, backup] }],
  next: alert,
  counts: { events: 4, assigned: 3, unassigned: 1, proposed: 1, needsApproval: 0, happened: 1, remaining: 3 },
  feed: [
    { sequence: 7, at: '2026-12-07T09:05:01Z', clockSeconds: 301, kind: 'injectDelivery', op: 'add', itemId: 'r1', plannedEventId: 'pe-e1', eventTitle: phish.title,
      text: 'Delivered to 4 of 4 mailboxes', app: 'ghosts', via: 'app', visibility: 'excon' },
    { sequence: 5, at: '2026-12-07T09:00:00Z', clockSeconds: 0, kind: 'milestone', op: 'add', itemId: 'ms-start', text: 'Started', app: 'mission-control', actor: 'jordan', via: 'person', visibility: 'participant' }
  ],
  ...extra
});

const notStarted = { state: 'notStarted' as const, elapsedSeconds: 0, pauses: 0 };
const stop: ReadinessFinding = {
  severity: 'stop', code: 'ASSIGNMENT_PROPOSED', stage: 0, plannedEventId: 'pe-e3', eventTitle: chat.title,
  message: '“Staff report locked files in chat” is proposed, not confirmed: ghosts matched it to “Chat message workflow” and waits for a person to confirm.',
  hint: 'Open the event and press Confirm: it is one click.'
};
const warning: ReadinessFinding = {
  severity: 'warning', code: 'EVENT_UNCARRIED', stage: 0, plannedEventId: 'pe-e4', eventTitle: backup.title,
  message: '“Backup server goes offline” has nobody to carry it out: no app has taken it, and it isn’t given to exercise control.'
};
/** An execution made and not started, with what its timeline says isn't ready. */
const before = (readiness: ReadinessFinding[]) => ({
  execution: execution({ status: 'ready', clock: notStarted }),
  timeline: timeline({ clock: notStarted, next: phish, readiness, phases: [{ name: 'Break-in', events: [{ ...phish, happened: false, results: [] }, alert] }, { name: 'Spread', events: [chat, backup] }] })
});

const deployer: Me = { user: 'jordan', admin: false, roles: [], permissions: [] };

async function render(options: { execution?: ExecutionView; timeline?: ExecutionTimeline; role?: string | null; detail?: Partial<ExecutionDetail> } = {}) {
  let current = options.execution ?? execution();
  const api = {
    getExecution: vi.fn(() => of<ExecutionDetail>({ execution: current, ...options.detail })),
    getExecutionTimeline: vi.fn(() => of(options.timeline ?? timeline())),
    getProgress: vi.fn(() => of({ yourRole: options.role === undefined ? 'Owner' : options.role })),
    pull: vi.fn(() => of({ objectives: [{ id: 'O1', text: 'Detect and triage' }] })),
    moveClock: vi.fn((_: number, __: number, move: string) => {
      current = move === 'pause'
        ? execution({ status: 'paused', clock: { ...current.clock, state: 'paused' } })
        : move === 'end' ? execution({ status: 'ended', clock: { ...current.clock, state: 'ended' } }) : execution();
      return of(current);
    }),
    startAnyway: vi.fn((_: number, __: number, _reason: string) => {
      current = execution();
      return of(current);
    }),
    carryOut: vi.fn(() => of({ kind: 'injectDelivery', id: 'delivery-pe-e2', at: 't', plannedEventId: 'pe-e2', visibility: 'excon' })),
    giveToExconInExecution: vi.fn(() => of({})),
    confirmAssignmentInExecution: vi.fn(() => of({})),
    addExecutionEvent: vi.fn((_: number, __: number, e: { title: string }) => of(ev('pe-reporter', e.title, { addedDuringExecution: true }))),
    retryExecution: vi.fn(() => of(current)),
    teardownExecution: vi.fn(() => of(current))
  };
  TestBed.configureTestingModule({
    providers: [
      provideRouter([{ path: 'scenarios/:id', children: [{ path: 'executions/:executionId', component: ExecutionPageComponent }] }]),
      { provide: BuilderApiService, useValue: api },
      { provide: MeService, useValue: { me: signal(deployer) } }
    ]
  });
  const harness = await RouterTestingHarness.create();
  await harness.navigateByUrl('/scenarios/7/executions/3', ExecutionPageComponent);
  harness.detectChanges();
  const root = harness.routeNativeElement as HTMLElement;
  return { harness, api, root, set: (e: ExecutionView) => (current = e) };
}

const text = (el: Element | null | undefined) => el?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
const button = (root: Element, label: string) =>
  Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find(b => text(b) === label);
const rows = (root: HTMLElement) => Array.from(root.querySelectorAll('tbody tr')).map(r => r.classList.contains('now') ? 'NOW' : r.classList.contains('phase') ? `[${text(r.querySelector('strong'))}]` : r.getAttribute('data-id'));

describe('ExecutionPageComponent', () => {
  beforeEach(() => vi.spyOn(window, 'confirm').mockReturnValue(true));
  afterEach(() => vi.restoreAllMocks());

  it('heads the page with the execution, its scenario and version, and links to its scenario, its executions and its record', async () => {
    const { root, api } = await render();

    expect(api.getExecution).toHaveBeenCalledWith(7, 3);
    expect(api.getExecutionTimeline).toHaveBeenCalledWith(7, 3);
    expect(text(root.querySelector('h1'))).toBe('December cohort');
    expect(text(root.querySelector('.page-head .sb-label'))).toBe('Execution · of Harbor Port Ransomware, version 2');
    const links = Array.from(root.querySelectorAll<HTMLAnchorElement>('.page-head .end a')).map(a => [text(a), a.getAttribute('href')]);
    expect(links).toEqual([
      ['All its executions', '/scenarios/7/executions'], ['Open the scenario', '/scenarios/7/timeline'],
      ['Its record in Chronicle', 'http://chronicle.test/chronicles/harbor-x3']
    ]);
  });

  it('shows the strip: status, clock, counts, the next event, and Add event, Pause and End for someone who runs it', async () => {
    const { root } = await render();
    const strip = root.querySelector('app-execution-strip')!;

    expect(text(strip.querySelector('[data-testid="status"]'))).toBe('Running');
    expect(text(strip.querySelector('[data-testid="clock"]'))).toMatch(/^00:40:0\d$/);
    expect(Array.from(strip.querySelectorAll('.chips .sb-pill')).map(text)).toEqual(['1 done', '2 waiting', '1 needs someone', '1 to confirm']);
    expect(text(strip.querySelector('[data-testid="next"]'))).toBe('Next at 00:35: Security alert on BILL-02');
    expect(Array.from(strip.querySelectorAll('.end button')).map(text)).toEqual(['Add event', 'Pause', 'End execution']);
  });

  it('shows a Participant the execution without its controls', async () => {
    const { root } = await render({ role: 'Participant' });

    expect(root.querySelectorAll('app-execution-strip .end button')).toHaveLength(0);
    expect(text(root.querySelector('[data-testid="status"]'))).toBe('Running');
  });

  it('moves the clock: pause, then resume, and asks before it ends', async () => {
    const { root, api, harness } = await render();

    button(root, 'Pause')!.click();
    harness.detectChanges();
    expect(api.moveClock).toHaveBeenCalledWith(7, 3, 'pause');
    expect(text(root.querySelector('[data-testid="status"]'))).toBe('Paused');
    expect(button(root, 'Resume')).toBeTruthy();

    button(root, 'End execution')!.click();
    harness.detectChanges();
    expect(window.confirm).toHaveBeenCalledWith(expect.stringContaining('End the execution?'));
    expect(api.moveClock).toHaveBeenLastCalledWith(7, 3, 'end');
    expect(text(root.querySelector('[data-testid="status"]'))).toBe('Finished');
    expect(button(root, 'Add event')).toBeUndefined();
  });

  it('waits for the network before the clock can start', async () => {
    const network = { deployment: 'r7kq', enclave: 'harbor', prefix: 'harb', coreVersion: '2026.11', coreScope: 'tier1', state: 'deploying' as const, halted: false };
    const { root } = await render({
      execution: execution({ status: 'deploying', clock: { state: 'notStarted', elapsedSeconds: 0, pauses: 0 }, network }),
      timeline: timeline({ clock: { state: 'notStarted', elapsedSeconds: 0, pauses: 0 } }),
      detail: { job: { id: 'job-1', kind: 'rollout', state: 'running', stage: 'terraform' }, log: 'terraform apply' }
    });

    expect(button(root, 'Start')!.disabled).toBe(true);
    const net = root.querySelector('app-execution-network')!;
    expect(text(net.querySelector('[data-testid="network-state"]'))).toBe('Deploying the core and the enclave …');
    expect(text(net)).toContain('rollout job job-1: running at terraform');
    expect(net.querySelector('pre.log')?.textContent).toBe('terraform apply');
    expect(text(net)).toContain('The clock can start once it is live.');
    // No now line before the start.
    expect(root.querySelector('[data-testid="now-line"]')).toBeNull();
  });

  it('starts once the network is live', async () => {
    const network = { deployment: 'r7kq', enclave: 'harbor', prefix: 'harb', coreVersion: '2026.11', coreScope: 'tier1', state: 'live' as const, halted: false };
    const { root, api } = await render({ execution: execution({ status: 'ready', clock: { state: 'notStarted', elapsedSeconds: 0, pauses: 0 }, network }) });

    expect(text(root.querySelector('[data-testid="network-state"]'))).toBe('Live');
    // Live, its details stay closed until asked for.
    expect(root.querySelector('app-execution-network .detail')).toBeNull();
    button(root, 'Start')!.click();

    expect(api.moveClock).toHaveBeenCalledWith(7, 3, 'start');
  });

  it('lists what isn’t ready above Start, stops first, and opens a finding’s event where it can be settled', async () => {
    const { root, api, harness } = await render(before([stop, warning]));

    const list = root.querySelector('app-execution-readiness')!;
    expect(list.compareDocumentPosition(root.querySelector('app-execution-strip')!) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(Array.from(list.querySelectorAll('li')).map(li => li.getAttribute('data-tone'))).toEqual(['bad', 'warn']);
    expect(text(list.querySelector('li'))).toContain('is proposed, not confirmed');
    expect(text(list.querySelector('li small'))).toBe('Open the event and press Confirm: it is one click.');

    list.querySelector<HTMLButtonElement>('button[data-code="ASSIGNMENT_PROPOSED"]')!.click();
    harness.detectChanges();
    const drawer = root.querySelector('app-execution-drawer')!;
    expect(text(drawer.querySelector('h2'))).toBe('Staff report locked files in chat');
    button(drawer, 'Confirm')!.click();
    expect(api.confirmAssignmentInExecution).toHaveBeenCalledWith(7, 3, 'as-ghosts-pe-e3');
  });

  it('asks for a reason before it starts while something stops the start, and starts anyway with it', async () => {
    const { root, api, harness } = await render(before([stop, warning]));

    const start = root.querySelector<HTMLButtonElement>('[data-testid="start"]')!;
    expect(text(start)).toBe('Start anyway…');
    expect(start.classList).not.toContain('primary');
    start.click();
    harness.detectChanges();

    expect(api.moveClock).not.toHaveBeenCalled();
    const dialog = root.querySelector('app-start-anyway-dialog')!;
    expect(Array.from(dialog.querySelectorAll('.sb-checks li')).map(text)).toEqual([stop.message]);   // the stops, not the warnings
    const reason = dialog.querySelector<HTMLTextAreaElement>('textarea[name="reason"]')!;
    reason.value = 'The chat message is optional today.';
    reason.dispatchEvent(new Event('input'));
    harness.detectChanges();
    button(dialog, 'Start anyway')!.click();
    harness.detectChanges();

    expect(api.startAnyway).toHaveBeenCalledWith(7, 3, 'The chat message is optional today.');
    expect(root.querySelector('app-start-anyway-dialog')).toBeNull();
    // Started: the list is about starting, so it is gone.
    expect(text(root.querySelector('[data-testid="status"]'))).toBe('Running');
    expect(root.querySelector('app-execution-readiness')).toBeNull();
  });

  it('starts at once when only warnings are open, and shows no list when everything is ready or the clock has started', async () => {
    const { root, api } = await render(before([warning]));

    expect(root.querySelector('app-execution-readiness')).not.toBeNull();
    const start = root.querySelector<HTMLButtonElement>('[data-testid="start"]')!;
    expect(text(start)).toBe('Start');
    start.click();
    expect(api.moveClock).toHaveBeenCalledWith(7, 3, 'start');
    expect(root.querySelector('app-start-anyway-dialog')).toBeNull();

    TestBed.resetTestingModule();
    expect((await render(before([]))).root.querySelector('app-execution-readiness')).toBeNull();
    TestBed.resetTestingModule();
    expect((await render({ timeline: timeline({ readiness: [stop] }) })).root.querySelector('app-execution-readiness')).toBeNull();
  });

  it('asks for a reason when the API refuses the start because an app decided since the page last read', async () => {
    const { root, api, harness } = await render(before([]));
    api.moveClock.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 409, error: { code: 'NOT_READY', message: 'Not ready.', findings: [stop] } })) as never);
    api.getExecutionTimeline.mockReturnValue(of(before([stop]).timeline));

    button(root, 'Start')!.click();
    harness.detectChanges();

    const dialog = root.querySelector('app-start-anyway-dialog')!;
    expect(Array.from(dialog.querySelectorAll('.sb-checks li')).map(text)).toEqual([stop.message]);
    expect(root.querySelector('app-execution-readiness')).not.toBeNull();
  });

  it('shows a participant where the network stands, and offers no details of how it is built', async () => {
    const network = { deployment: 'r7kq', enclave: 'harbor', prefix: 'harb', coreVersion: '2026.11', coreScope: 'tier1', state: 'deploying' as const, halted: false };
    const building = execution({ status: 'deploying', clock: { state: 'notStarted', elapsedSeconds: 0, pauses: 0 }, network });
    // As the API answers a participant: the execution alone.
    const theirs = await render({ execution: building, role: 'Participant', detail: { job: null, log: null, instance: null, unavailable: null } as never });

    const net = theirs.root.querySelector('app-execution-network')!;
    expect(text(net.querySelector('[data-testid="network-state"]'))).toBe('Deploying the core and the enclave …');
    expect(net.querySelector('.detail')).toBeNull();
    expect(button(net as HTMLElement, 'Details')).toBeUndefined();
    expect(button(net as HTMLElement, 'Hide details')).toBeUndefined();
    TestBed.resetTestingModule();

    const deployers = await render({ execution: building, role: 'Deployer' });
    expect(deployers.root.querySelector('app-execution-network .detail')).not.toBeNull();
  });

  it('retries a halted network, and tears one down only before the start or after the end', async () => {
    const network = { deployment: 'r7kq', enclave: 'harbor', prefix: 'harb', coreVersion: '2026.11', coreScope: 'tier1', state: 'deploying' as const, halted: true, problem: 'Rollout failed at terraform.' };
    const { root, api } = await render({ execution: execution({ status: 'failed', clock: { state: 'notStarted', elapsedSeconds: 0, pauses: 0 }, network }) });

    expect(text(root.querySelector('[data-testid="network-problem"]'))).toBe('Rollout failed at terraform.');
    root.querySelector<HTMLButtonElement>('[data-testid="retry"]')!.click();
    expect(api.retryExecution).toHaveBeenCalledWith(7, 3);
    root.querySelector<HTMLButtonElement>('[data-testid="teardown"]')!.click();
    expect(window.confirm).toHaveBeenCalledWith(expect.stringContaining('r7kq'));
    expect(api.teardownExecution).toHaveBeenCalledWith(7, 3);
  });

  it('won’t tear down the network while the clock runs', async () => {
    const network = { deployment: 'r7kq', enclave: 'harbor', prefix: 'harb', coreVersion: '2026.11', coreScope: 'tier1', state: 'live' as const, halted: false };
    const { root } = await render({ execution: execution({ network }) });

    expect(root.querySelector<HTMLButtonElement>('[data-testid="teardown"]')!.disabled).toBe(true);
    expect(text(root.querySelector('app-execution-network'))).toContain('End the execution before you tear its network down.');
  });

  it('shows the timeline by phase with a result for each event and the now line between what is due and what is coming', async () => {
    const { root } = await render();

    expect(rows(root)).toEqual(['[Break-in]', 'pe-e1', 'pe-e2', 'NOW', '[Spread]', 'pe-e3', 'pe-e4']);
    expect(text(root.querySelector('[data-testid="now-line"]'))).toMatch(/^NOW · 00:40:0\dEvents above are due by now/);
    const result = (id: string) => {
      const cell = root.querySelector(`tr.event[data-id="${id}"] td.result`);
      return `${text(cell?.querySelector('.sb-pill'))} ${text(cell?.querySelector('small'))}`;
    };
    expect(result('pe-e1')).toBe('Done Delivered to 4 of 4 mailboxes');
    expect(result('pe-e2')).toBe('Due now Delivered by a person');
    expect(result('pe-e3')).toBe('Not confirmed Chat message workflow');
    expect(result('pe-e4')).toBe('Needs someone Nobody carries it out; do it by hand');
    expect(Array.from(root.querySelectorAll('tr.event[data-id="pe-e1"] .ev-tags .sb-tag')).map(text)).toEqual(['pe-e1', 'O1']);
    expect(root.querySelector('tr.event[data-id="pe-e1"]')!.classList).toContain('done');
  });

  it('filters by who carries the events out, and searches', async () => {
    const { root, harness } = await render();

    button(root, 'Exercise control1')!.click();
    harness.detectChanges();
    expect(rows(root).filter(r => r?.startsWith('pe-'))).toEqual(['pe-e2']);
    button(root, 'Nobody yet1')!.click();
    harness.detectChanges();
    expect(rows(root).filter(r => r?.startsWith('pe-'))).toEqual(['pe-e4']);
    button(root, 'All4')!.click();
    const search = root.querySelector<HTMLInputElement>('input[type="search"]')!;
    search.value = 'mailboxes';
    search.dispatchEvent(new Event('input'));
    harness.detectChanges();
    expect(rows(root).filter(r => r?.startsWith('pe-'))).toEqual(['pe-e1']);
  });

  it('shows what is happening, newest first, on the execution’s clock', async () => {
    const { root } = await render();

    const entries = Array.from(root.querySelectorAll('app-execution-feed li')).map(li => [text(li.querySelector('time')), text(li.querySelector('div'))]);
    expect(entries).toEqual([
      ['00:05:01', 'Phishing email reaches the billing clerk Delivered to 4 of 4 mailboxes.GHOSTS · event pe-e1'],
      ['00:00:00', 'Execution started by jordan.Mission Control']
    ]);
  });

  it('opens an event, and records one a person does now, by hand, with what they said', async () => {
    const { root, api, harness } = await render();

    root.querySelector<HTMLElement>('tr.event[data-id="pe-e2"]')!.click();
    harness.detectChanges();
    const drawer = root.querySelector('app-execution-drawer')!;
    expect(text(drawer.querySelector('h2'))).toBe('Security alert on BILL-02');
    expect(text(drawer)).toContain('A person on the exercise control team delivers this event');
    expect(text(drawer)).toContain('Nothing reported yet.');
    const note = drawer.querySelector<HTMLTextAreaElement>('textarea[name="note"]')!;
    note.value = 'Told the security team by phone.';
    note.dispatchEvent(new Event('input'));
    drawer.querySelector<HTMLButtonElement>('[data-testid="do-it-now"]')!.click();
    harness.detectChanges();

    expect(api.carryOut).toHaveBeenCalledWith(7, 3, 'pe-e2', 'Told the security team by phone.');
    expect(root.querySelector('app-execution-drawer')).toBeNull();
  });

  it('shows a done event’s results, with nothing to do now', async () => {
    const { root, harness } = await render();

    root.querySelector<HTMLElement>('tr.event[data-id="pe-e1"]')!.click();
    harness.detectChanges();
    const drawer = root.querySelector('app-execution-drawer')!;
    expect(text(drawer.querySelector('[data-testid="results"]'))).toBe('Delivered to 4 of 4 mailboxes');
    expect(drawer.querySelector('[data-testid="do-it-now"]')).toBeNull();
    expect(text(drawer)).toContain('O1 Detect and triage');
  });

  it('confirms an app’s assignment, and gives an event nobody has to exercise control, in the execution’s record', async () => {
    const { root, api, harness } = await render();

    root.querySelector<HTMLElement>('tr.event[data-id="pe-e3"]')!.click();
    harness.detectChanges();
    button(root.querySelector('app-execution-drawer')!, 'Confirm')!.click();
    expect(api.confirmAssignmentInExecution).toHaveBeenCalledWith(7, 3, 'as-ghosts-pe-e3');

    root.querySelector<HTMLElement>('tr.event[data-id="pe-e4"]')!.click();
    harness.detectChanges();
    button(root.querySelector('app-execution-drawer')!, 'Give it to exercise control')!.click();
    expect(api.giveToExconInExecution).toHaveBeenCalledWith(7, 3, 'pe-e4');
  });

  it('adds an event to this execution from Add event', async () => {
    const { root, api, harness } = await render();

    button(root, 'Add event')!.click();
    harness.detectChanges();
    const drawer = root.querySelector('app-event-drawer')!;
    const fill = (name: string, value: string) => {
      const field = drawer.querySelector<HTMLInputElement>(`[name="${name}"]`)!;
      field.value = value;
      field.dispatchEvent(new Event('input'));
    };
    fill('title', 'A reporter calls the press office');
    fill('offset', '01:30');
    fill('to', 'Press office');
    harness.detectChanges();
    button(drawer, 'Add to the execution')!.click();
    harness.detectChanges();

    expect(api.addExecutionEvent).toHaveBeenCalledWith(7, 3, { title: 'A reporter calls the press office', offset: '01:30', to: ['Press office'], visibility: 'excon' });
    expect(root.querySelector('app-event-drawer')).toBeNull();
  });

  it('keeps a fraction of a second in an assistant’s proposal that is edited and its time left alone', async () => {
    const { root, api, harness } = await render();

    const page = harness.routeDebugElement!.componentInstance as unknown as { editProposal(p: unknown): void };
    page.editProposal({ id: 'EP-1', executionId: 3, reason: 'r', event: { title: 'A reporter calls', offset: '00:05:30.5000000' } });
    harness.detectChanges();
    await harness.fixture.whenStable();
    const drawer = root.querySelector('app-event-drawer')!;
    expect(drawer.querySelector<HTMLInputElement>('[name="offset"]')!.value).toBe('00:05:30');   // shown without it
    const from = drawer.querySelector<HTMLInputElement>('[name="from"]')!;
    from.value = 'Harbor Ledger';
    from.dispatchEvent(new Event('input'));
    harness.detectChanges();
    button(drawer, 'Add to the execution')!.click();

    expect(api.addExecutionEvent).toHaveBeenCalledWith(7, 3, expect.objectContaining({ title: 'A reporter calls', offset: '00:05:30.5000000', from: 'Harbor Ledger' }));
  });

  it('reads the execution again while it is live, and stops once it has ended', async () => {
    const before = { ...REFRESH };
    REFRESH.live = 5;
    REFRESH.moving = 5;
    try {
      const { api, set } = await render();
      const reads = () => api.getExecution.mock.calls.length;
      // However slowly the timers fire, it keeps reading while the execution is live.
      await vi.waitFor(() => expect(reads()).toBeGreaterThan(2), { timeout: 5000 });

      // The read already on its way finds it ended, and is the last.
      const live = reads();
      set(execution({ status: 'ended', clock: { ...execution().clock, state: 'ended' } }));
      await vi.waitFor(() => expect(reads()).toBe(live + 1), { timeout: 5000 });
      await new Promise(r => setTimeout(r, 40));
      expect(reads()).toBe(live + 1);
    } finally {
      Object.assign(REFRESH, before);
    }
  });

  it('says why when the execution can’t be read', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'scenarios/:id', children: [{ path: 'executions/:executionId', component: ExecutionPageComponent }] }]),
        {
          provide: BuilderApiService, useValue: {
            getExecution: () => throwError(() => new HttpErrorResponse({ status: 404, error: { code: 'EXECUTION_UNKNOWN', message: 'Scenario 7 has no execution 3.' } })),
            getExecutionTimeline: () => of(timeline()), getProgress: () => of({}), pull: () => of({})
          }
        },
        { provide: MeService, useValue: { me: signal(deployer) } }
      ]
    });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/scenarios/7/executions/3', ExecutionPageComponent);
    harness.detectChanges();

    expect(text((harness.routeNativeElement as HTMLElement).querySelector('[role="alert"]'))).toBe('Scenario 7 has no execution 3.');
  });
});
