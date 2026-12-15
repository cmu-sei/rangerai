import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { BuilderApiService } from '../../../core/services/builder-api.service';
import { ScenarioFacts, WorkspaceStore } from '../workspace.store';
import { ScenarioHeadComponent } from './scenario-head.component';

const synced = { state: 'synced' as const, chronicleId: 'harbor', url: 'http://chronicle/events/harbor', synced: '2026-12-04T12:00:00Z' };
const building: ScenarioFacts = { slug: 'harbor', status: 'building', version: null, chronicle: { ...synced, state: 'waiting', synced: undefined }, executions: 0, objectives: [] };
const ready: ScenarioFacts = { slug: 'harbor', status: 'ready', version: 2, chronicle: synced, executions: 2, objectives: [] };
const preview = { basedOn: 'r4', status: 'ready', version: 2, canExecute: true, stops: [], lacks: [], warnings: [], previous: null, changes: [], networkChanged: false, chronicle: synced };

async function render(facts: ScenarioFacts, options: { own?: boolean; deploy?: boolean } = {}) {
  const api = {
    getMembers: vi.fn(() => of([{ username: 'lee', role: 'Owner' }, { username: 'pat', role: 'Editor' }])),
    getExecutions: vi.fn(() => of([
      { id: 3, scenarioId: 7, name: 'December cohort', status: 'running' },
      { id: 2, scenarioId: 7, name: 'Dry run', status: 'ended' }
    ])),
    getExecutionPreview: vi.fn(() => of(preview)),
    // What the Execute dialog reads when it opens.
    getScenarioType: vi.fn(() => of({ id: 'live', version: '1', name: 'Multi-team live fire', drafts: [], stages: [], topology: true })),
    getTimeline: vi.fn(() => of({ phases: [], counts: { events: 0, assigned: 0, unassigned: 0, proposed: 0, needsApproval: 0 } })),
    getGraySpace: vi.fn(() => of({ connected: true }))
  };
  const store = {
    scenarioId: signal(7),
    name: signal('Harbor Port Ransomware'),
    scenarioType: signal({ id: 'live', version: '1', name: 'Multi-team live fire', kind: 'exercise', topology: true, drafts: [], stages: [] }),
    progress: signal({ scenarioTypeId: 'live', scenarioTypeVersion: '1' }),
    facts: signal(facts),
    timeline: signal({ phases: [{ name: 'Break-in', events: [{}, {}] }, { name: 'Spread', events: [{}] }] }),
    canOwn: signal(options.own ?? true),
    canDeploy: signal(options.deploy ?? true),
    reloadDocument: vi.fn(),
    loadTimeline: vi.fn()
  };
  TestBed.configureTestingModule({
    providers: [provideRouter([]), { provide: BuilderApiService, useValue: api }, { provide: WorkspaceStore, useValue: store }]
  });
  const fixture = TestBed.createComponent(ScenarioHeadComponent);
  await fixture.whenStable();
  return { fixture, api, store, root: fixture.nativeElement as HTMLElement };
}

const facts = (root: HTMLElement) => Object.fromEntries(Array.from(root.querySelectorAll('.facts-row > div'))
  .map(d => [d.querySelector('dt')?.textContent?.trim(), d.querySelector('dd')?.textContent?.replace(/\s+/g, ' ').trim()]));

describe('ScenarioHeadComponent', () => {
  it('names what the scenario is, and its facts', async () => {
    const { root } = await render(ready);

    expect(root.querySelector('.sb-label')?.textContent?.trim()).toBe('Scenario · Exercise, Multi-team live fire');
    expect(root.querySelector('h1')?.textContent?.trim()).toBe('Harbor Port Ransomware');
    expect(facts(root)).toEqual({
      Status: 'Ready to execute', Version: '2', Owner: 'lee', Network: 'Built for each execution',
      Timeline: '3 events in 2 phases', Executions: '2, one running', Chronicle: 'Up to date'
    });
    expect(root.querySelector('[data-testid="chronicle-status"] a')?.getAttribute('href')).toBe('http://chronicle/events/harbor');
    expect(root.querySelector('a[href="/scenarios/7/executions/3"]')?.textContent?.trim()).toBe('Open the running execution');
  });

  it('says a scenario is building, with Execute all the same and nothing to release or publish', async () => {
    const { root } = await render(building);

    expect(facts(root)['Status']).toBe('Building');
    expect(facts(root)['Version']).toBe('No execution yet');
    expect(root.querySelector('[data-testid="execute"]')).not.toBeNull();
    expect(root.querySelector('[data-testid="release"]')).toBeNull();
    expect(root.textContent).not.toMatch(/releas|publish/i);
  });

  it('says plainly, with the reason, when Chronicle refused the record', async () => {
    const { root } = await render({ ...building, chronicle: { ...building.chronicle!, state: 'refused', error: 'The record names a side it doesn’t have.' } });

    expect(root.querySelector('[data-testid="chronicle-status"] .sb-pill.warn')?.textContent?.trim()).toBe('Refused by Chronicle');
    expect(root.querySelector('[data-testid="chronicle-status"] .waiting')).toBeNull();
    const why = root.querySelector('[data-testid="chronicle-refused"]')!;
    expect(why.getAttribute('role')).toBe('status');
    expect(why.textContent).toContain('It said: The record names a side it doesn’t have.');
    expect(why.textContent).toContain('tries again every few minutes');
  });

  it('says what a write to Chronicle could not do, under the facts, and nothing when there is no note', async () => {
    const note = 'The record’s name couldn’t be updated: this Chronicle is older and keeps the name it was made with.';
    const { root } = await render({ ...ready, chronicle: { ...synced, note } });

    expect(root.querySelector('[data-testid="chronicle-status"] a')?.textContent?.trim()).toBe('Up to date');
    const said = root.querySelector('[data-testid="chronicle-note"]')!;
    expect(said.getAttribute('role')).toBe('status');
    expect(said.textContent?.trim()).toBe(note);
    TestBed.resetTestingModule();

    const plain = await render(ready);
    expect(plain.root.querySelector('[data-testid="chronicle-note"]')).toBeNull();
  });

  it('says quietly when Chronicle hasn\'t taken the scenario yet, with why on hover, and nothing when it isn\'t kept there', async () => {
    const down = await render({ ...building, chronicle: { ...building.chronicle!, error: 'Chronicle is not reachable.' } });
    const waiting = down.root.querySelector('[data-testid="chronicle-status"] .waiting')!;
    expect(waiting.textContent?.trim()).toBe('Waiting for Chronicle');
    expect(waiting.getAttribute('title')).toBe('Chronicle is not reachable.');
    expect(down.root.querySelector('[data-testid="chronicle-status"] a')).toBeNull();
    TestBed.resetTestingModule();

    const off = await render({ ...ready, chronicle: { ...synced, state: 'off' } });
    expect(off.root.querySelector('[data-testid="chronicle-status"]')).toBeNull();
  });

  it('opens Execute from the head, and reads the scenario again once an execution is made', async () => {
    const { fixture, store, root } = await render(ready);

    root.querySelector<HTMLButtonElement>('[data-testid="execute"]')!.click();
    await fixture.whenStable();

    expect(root.querySelector('app-execute-dialog [role="dialog"] h2')?.textContent?.trim()).toBe('Execute Harbor Port Ransomware?');
    expect(root.querySelector('app-execute-dialog .sb-checks')?.textContent).toContain('It will be version 2');
    (fixture.componentInstance as unknown as { executed(): void }).executed();
    expect(store.reloadDocument).toHaveBeenCalled();
  });

  it("hides Execute from someone who can't execute the scenario", async () => {
    const { root } = await render(ready, { own: false, deploy: false });
    expect(root.querySelector('[data-testid="execute"]')).toBeNull();
  });
});
