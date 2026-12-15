import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { Router, provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { Me, ScenarioSummary } from '../../core/models/builder.model';
import { ExecutionView } from '../../core/models/execution.model';
import { MeService } from '../../core/services/me.service';
import { BuilderApiService } from '../../core/services/builder-api.service';
import { HelpService } from '../../shared/help/help.service';
import { HomeComponent } from './home.component';

const scenario = (id: number, name: string, extra: Partial<ScenarioSummary> = {}): ScenarioSummary => ({
  id, slug: name.toLowerCase().replace(/ /g, '-'), name, scenarioTypeId: 'crucible-tabletop', scenarioTypeVersion: '0.1.0', owner: 'dev', stage: 0,
  created: '2026-10-01T09:00:00Z', updated: '2026-10-01T09:00:00Z', archived: false, status: 'building', executions: 0, ...extra
});

const harbor = scenario(1, 'Harbor Blackout', {
  stage: 3, updated: '2026-10-30T09:00:00Z', status: 'ready', version: 2, executions: 2, yourRole: 'Deployer'
});
const rail = scenario(2, 'Rail Freeze', { owner: 'lee', stage: 1, updated: '2026-10-20T09:00:00Z', yourRole: 'Owner' });
const old = scenario(3, 'Old Drill', { archived: true, updated: '2026-09-01T09:00:00Z' });

const clock = (state: ExecutionView['clock']['state'], elapsedSeconds = 0) =>
  ({ state, elapsedSeconds, pauses: 0, ...(state === 'notStarted' ? {} : { startedAt: '2026-12-07T09:00:00Z' }) });
const execution = (id: number, name: string, status: ExecutionView['status'], extra: Partial<ExecutionView> = {}): ExecutionView => ({
  id, scenarioId: 1, scenarioSlug: 'harbor-blackout', scenarioName: 'Harbor Blackout', name, status, scenarioVersion: 2,
  clock: clock(status === 'running' ? 'running' : status === 'ended' ? 'ended' : 'notStarted'), createdBy: 'dev',
  created: '2026-12-07T08:00:00Z', updated: '2026-12-07T09:00:00Z', ...extra
});
const december = execution(5, 'December cohort', 'running', {
  clock: { ...clock('running', 4360), runningSince: '2026-12-07T09:00:00Z' },
  progress: { events: 10, happened: 6, next: { plannedEventId: 'pe-e7', title: 'Phishing email reaches the finance team', offset: '01:40:00' }, carriedOutBy: ['ghosts', 'excon'] }
});
const dry = execution(4, 'Dry run', 'ended', { clock: clock('ended', 5412), progress: { events: 10, happened: 9, carriedOutBy: ['ghosts'] } });
const night = execution(6, 'Night shift', 'ready');

const admin: Me = { user: 'dev', admin: true, roles: ['Administrator'], permissions: ['Administer', 'CreateScenarios', 'SeeAllScenarios', 'DeployAny'] };

async function render(me: Me = admin, executions: ExecutionView[] = [december, dry, night], scenarios: ScenarioSummary[] = [rail, harbor, old]) {
  localStorage.clear();
  const api = {
    getScenarios: vi.fn(() => of(scenarios)),
    getAllExecutions: vi.fn(() => of(executions)),
    getScenarioTypes: () => of([
      { id: 'crucible-tabletop', version: '0.1.0', name: 'Crucible tabletop exercise', kind: 'exercise' as const },
      { id: 'lab', version: '0.1.0', name: 'Solo lab', kind: 'training' as const }
    ]),
    getScenarioType: vi.fn(() => of({ id: 'crucible-tabletop', version: '0.1.0', name: 'Crucible tabletop exercise', drafts: [], stages: [] })),
    getTimeline: vi.fn(() => of({ scenarioId: 1, chronicleId: 'harbor-blackout', published: true, phases: [], counts: { events: 0, assigned: 0, unassigned: 0, proposed: 0, needsApproval: 0 } })),
    getExecutionPreview: vi.fn(() => of({ basedOn: 'r3', status: 'ready', version: 3, canExecute: true, stops: [], lacks: [], warnings: [], previous: null, changes: [], networkChanged: false })),
    getGraySpace: vi.fn(() => of({ connected: true })),
    createScenario: vi.fn(() => of(scenario(9, 'New One'))),
    moveClock: vi.fn(() => of(december)),
    archive: vi.fn((id: number, archived: boolean) => of({ ...[harbor, rail, old].find(s => s.id === id)!, archived }))
  };
  TestBed.configureTestingModule({
    providers: [provideRouter([]), { provide: BuilderApiService, useValue: api }, { provide: MeService, useValue: { me: signal(me) } }]
  });
  const fixture = TestBed.createComponent(HomeComponent);
  await fixture.whenStable();
  return { fixture, api, root: fixture.nativeElement as HTMLElement };
}

const table = (root: HTMLElement, label: string) => root.querySelector(`table[aria-label="${label}"]`)!;
const names = (root: HTMLElement, label: string) => Array.from(table(root, label).querySelectorAll('tbody tr .title')).map(t => t.textContent?.trim());
const rowOf = (root: HTMLElement, label: string, name: string) =>
  Array.from(table(root, label).querySelectorAll('tbody tr')).find(r => r.querySelector('.title')?.textContent?.trim() === name)!;
const button = (root: Element, label: string) =>
  Array.from(root.querySelectorAll<HTMLElement>('button, a')).find(b => b.textContent?.trim() === label) as HTMLButtonElement | undefined;
const type = (input: HTMLInputElement, value: string) => {
  input.value = value;
  input.dispatchEvent(new Event('input'));
};

describe('HomeComponent', () => {
  afterEach(() => TestBed.inject(HelpService).dismissWelcome());

  it('reads as Mission Control, with How it works until it is hidden', async () => {
    const { fixture, root } = await render();

    expect(root.querySelector('h1')?.textContent?.trim()).toBe('Mission Control');
    expect(root.querySelector('app-how-it-works')).not.toBeNull();
    TestBed.inject(HelpService).dismissWelcome();
    await fixture.whenStable();
    expect(root.querySelector('app-how-it-works')).toBeNull();
  });

  it('lists unarchived scenarios, most recently changed first, each with its status, executions and one next step', async () => {
    const { root } = await render();

    expect(names(root, 'Scenarios')).toEqual(['Harbor Blackout', 'Rail Freeze']);
    const ready = rowOf(root, 'Scenarios', 'Harbor Blackout');
    expect(ready.textContent).toContain('Ready to execute');
    expect(ready.textContent).toContain('Updated Oct 30. Last executed as version 2.');
    expect(ready.textContent).toContain('2, one running');
    expect(ready.querySelector('.next')?.textContent?.trim()).toBe('Execute');
    const building = rowOf(root, 'Scenarios', 'Rail Freeze');
    expect(building.querySelector('.sb-pill:not(.role)')?.textContent?.trim()).toBe('Building');
    expect(building.textContent).toContain('None yet');
    expect(building.querySelector('.next')?.textContent?.trim()).toBe('Keep building');
    expect(building.querySelector('.next')?.getAttribute('href')).toBe('/scenarios/2/questions');
  });

  it('filters scenarios by status and searches them', async () => {
    const { fixture, root } = await render();
    const seg = root.querySelector('[aria-label="Show scenarios"]')!;
    expect(Array.from(seg.querySelectorAll('button')).map(b => b.textContent?.replace(/\s+/g, ' ').trim())).toEqual(['All2', 'Building1', 'Ready to execute1']);

    button(seg, 'Ready to execute1')!.click();
    await fixture.whenStable();
    expect(names(root, 'Scenarios')).toEqual(['Harbor Blackout']);

    button(seg, 'All2')!.click();
    type(root.querySelector<HTMLInputElement>('input[aria-label="Search scenarios"]')!, 'lee');
    await fixture.whenStable();
    expect(names(root, 'Scenarios')).toEqual(['Rail Freeze']);

    type(root.querySelector<HTMLInputElement>('input[aria-label="Search scenarios"]')!, 'nothing like it');
    await fixture.whenStable();
    expect(table(root, 'Scenarios').textContent).toContain('No matching scenarios.');
  });

  it('shows archived scenarios when asked, and lets an owner archive and restore', async () => {
    const { fixture, root, api } = await render();

    button(rowOf(root, 'Scenarios', 'Harbor Blackout'), 'Archive')!.click();
    await fixture.whenStable();
    expect(api.archive).toHaveBeenCalledWith(1, true);
    expect(names(root, 'Scenarios')).toEqual(['Rail Freeze']);

    root.querySelector<HTMLInputElement>('.archived-toggle input')!.click();
    await fixture.whenStable();
    expect(names(root, 'Scenarios')).toEqual(['Harbor Blackout', 'Rail Freeze', 'Old Drill']);
    button(rowOf(root, 'Scenarios', 'Old Drill'), 'Restore')!.click();
    expect(api.archive).toHaveBeenCalledWith(3, false);
  });

  it("says why when it can't archive someone else's scenario", async () => {
    const { fixture, root, api } = await render();
    api.archive.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
      status: 403, error: { code: 'NOT_OWNER', message: 'Only lee, the scenario\'s owner, can archive it.' }
    })));

    button(rowOf(root, 'Scenarios', 'Rail Freeze'), 'Archive')!.click();
    await fixture.whenStable();

    expect(root.querySelector('[role="alert"]')!.textContent).toContain("Only lee, the scenario's owner, can archive it.");
  });

  it('marks what the person owns, and offers Execute only to someone who may execute', async () => {
    const { root } = await render({ user: 'lee', admin: false, roles: ['Content Developer'], permissions: ['CreateScenarios'] });

    expect(rowOf(root, 'Scenarios', 'Rail Freeze').querySelector('.sb-pill.role')!.textContent).toBe('Owner');
    expect(button(rowOf(root, 'Scenarios', 'Rail Freeze'), 'Archive')).toBeTruthy();
    // A Deployer on Harbor Blackout may execute it; lee is only listed there because Content Developers create.
    const harborRow = rowOf(root, 'Scenarios', 'Harbor Blackout');
    expect(harborRow.querySelector('.next')?.textContent?.trim()).toBe('Execute');
    expect(button(harborRow, 'Archive')).toBeFalsy();
  });

  it('opens a ready scenario, without Execute or New scenario, for someone who may do neither', async () => {
    const { root } = await render({ user: 'pat', admin: false, roles: [], permissions: [] }, [], [{ ...harbor, yourRole: 'Participant' }]);

    const harborRow = rowOf(root, 'Scenarios', 'Harbor Blackout');
    expect(harborRow.querySelector('.next')?.textContent?.trim()).toBe('Open');
    expect(button(harborRow, 'Archive')).toBeFalsy();
    expect(button(root, 'New scenario')).toBeFalsy();
  });

  it('shows a card for each execution running now, with its clock, events and who carries them out', async () => {
    const { root } = await render();

    const cards = root.querySelectorAll('.run');
    expect(cards.length).toBe(1);
    const card = cards[0];
    expect(card.querySelector('.run-title a')?.textContent?.trim()).toBe('December cohort');
    expect(card.querySelector('.run-title a')?.getAttribute('href')).toBe('/scenarios/1/executions/5');
    expect(card.querySelector('.clock')?.textContent?.trim()).toMatch(/^01:12:4\d$/);
    expect(card.querySelector('[role="progressbar"]')?.getAttribute('aria-valuenow')).toBe('6');
    expect(card.textContent?.replace(/\s+/g, ' ')).toContain('6 of 10 done. Next at 01:40: Phishing email reaches the finance team');
    expect(Array.from(card.querySelectorAll('.owners li')).map(li => li.textContent?.trim())).toEqual(['GHOSTS simulated users', 'Exercise control']);
  });

  it('reads the executions again while one is under way, so what others did shows, and says when progress isn’t known', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval', 'Date'] });
    try {
      const { fixture, api, root } = await render(admin, [{ ...december, progress: undefined }, dry]);
      expect(Array.from(root.querySelectorAll('.run .note')).map(n => n.textContent?.trim())).toContain('Not known just now.');
      expect(root.querySelector('.run')?.textContent).not.toContain('Nobody has taken an event yet');

      // A refresh that fails says so and keeps what it had; the next one is still tried.
      api.getAllExecutions.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
      vi.advanceTimersByTime(16_000);
      fixture.detectChanges();
      expect(root.querySelector('.running [role="status"]')?.textContent).toContain('couldn’t be read again');
      expect(root.querySelectorAll('.run').length).toBe(1);
      expect(root.querySelector('.error')).toBeNull();

      // Someone else ended it meanwhile.
      api.getAllExecutions.mockReturnValue(of([{ ...december, status: 'ended', clock: clock('ended', 4400) } as ExecutionView, dry]));
      vi.advanceTimersByTime(16_000);
      fixture.detectChanges();

      expect(api.getAllExecutions).toHaveBeenCalledTimes(3);
      expect(root.querySelectorAll('.run').length).toBe(0);
      vi.advanceTimersByTime(60_000);   // nothing under way: no more reading
      expect(api.getAllExecutions).toHaveBeenCalledTimes(3);
    } finally {
      vi.useRealTimers();
    }
  });

  it('pauses a running execution from its card', async () => {
    const { api, root } = await render();

    button(root.querySelector('.run')!, 'Pause')!.click();

    expect(api.moveClock).toHaveBeenCalledWith(1, 5, 'pause');
    expect(api.getAllExecutions).toHaveBeenCalledTimes(2);
  });

  it('reads nothing more once the page is left, even when a pause answers afterwards', async () => {
    const { api, fixture, root } = await render();
    const paused = new Subject<ExecutionView>();
    api.moveClock.mockReturnValue(paused);
    button(root.querySelector('.run')!, 'Pause')!.click();

    fixture.destroy();
    paused.next(december);

    expect(api.getAllExecutions).toHaveBeenCalledTimes(1);
  });

  it('lists every execution, filters running and finished ones, and offers Open or Review', async () => {
    const { fixture, root } = await render();

    expect(names(root, 'Executions')).toEqual(['December cohort', 'Dry run', 'Night shift']);
    expect(rowOf(root, 'Executions', 'Dry run').querySelector('.next')?.textContent?.trim()).toBe('Review');
    expect(rowOf(root, 'Executions', 'December cohort').querySelector('.next')?.textContent?.trim()).toBe('Open');
    expect(rowOf(root, 'Executions', 'Dry run').textContent).toContain('9 of 10 done');
    expect(rowOf(root, 'Executions', 'Night shift').textContent).toContain('Not started');

    const seg = root.querySelector('[aria-label="Show executions"]')!;
    button(seg, 'Finished1')!.click();
    await fixture.whenStable();
    expect(names(root, 'Executions')).toEqual(['Dry run']);
    button(seg, 'Running1')!.click();
    await fixture.whenStable();
    expect(names(root, 'Executions')).toEqual(['December cohort']);
  });

  it('makes a new scenario from the dialog, its types grouped by kind, and opens it on its Context page', async () => {
    const { fixture, root, api } = await render();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    button(root, 'New scenario')!.click();
    await fixture.whenStable();
    const dialog = root.querySelector('[role="dialog"]')!;
    expect(dialog.querySelector('h2')?.textContent).toBe('New scenario');
    const picker = dialog.querySelector<HTMLSelectElement>('select')!;
    expect(Array.from(picker.querySelectorAll('optgroup')).map(g => [g.label, ...Array.from(g.querySelectorAll('option')).map(o => o.textContent?.trim())]))
      .toEqual([['Training', 'Solo lab'], ['Exercises', 'Crucible tabletop exercise']]);
    expect(button(dialog, 'Create and start building')!.disabled).toBe(true);

    type(dialog.querySelector<HTMLInputElement>('input[name="name"]')!, 'New One');
    await fixture.whenStable();
    button(dialog, 'Create and start building')!.click();
    await fixture.whenStable();

    expect(api.createScenario).toHaveBeenCalledWith('New One', 'crucible-tabletop');
    expect(navigate).toHaveBeenCalledWith(['/scenarios', 9, 'context']);
    expect(root.querySelector('[role="dialog"]')).toBeNull();
  });

  it('opens Execute for a ready scenario, and closes it with Cancel', async () => {
    const { fixture, root } = await render();

    button(rowOf(root, 'Scenarios', 'Harbor Blackout'), 'Execute')!.click();
    await fixture.whenStable();
    expect(root.querySelector('[role="dialog"] h2')?.textContent?.trim()).toBe('Execute Harbor Blackout?');

    button(root.querySelector('[role="dialog"]')!, 'Cancel')!.click();
    await fixture.whenStable();
    expect(root.querySelector('[role="dialog"]')).toBeNull();
  });
});
