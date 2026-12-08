import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { BuilderApiService } from '../../../core/services/builder-api.service';
import { ScenarioFacts, WorkspaceStore } from '../workspace.store';
import { ScenarioHeadComponent } from './scenario-head.component';

const building: ScenarioFacts = { slug: 'harbor', status: 'building', release: null, executions: 0, objectives: [] };
const released: ScenarioFacts = {
  slug: 'harbor', status: 'ready', release: { version: 2, released: '2026-12-04T12:00:00Z', by: 'lee', changedSince: false }, executions: 2, objectives: []
};

async function render(facts: ScenarioFacts, options: { own?: boolean; deploy?: boolean } = {}) {
  const api = {
    getMembers: vi.fn(() => of([{ username: 'lee', role: 'Owner' }, { username: 'pat', role: 'Editor' }])),
    getExecutions: vi.fn(() => of([
      { id: 3, scenarioId: 7, name: 'December cohort', status: 'running' },
      { id: 2, scenarioId: 7, name: 'Dry run', status: 'ended' }
    ])),
    release: vi.fn(() => of({ version: 3 })),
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
    const { root } = await render(released);

    expect(root.querySelector('.sb-label')?.textContent?.trim()).toBe('Scenario · Exercise, Multi-team live fire');
    expect(root.querySelector('h1')?.textContent?.trim()).toBe('Harbor Port Ransomware');
    expect(facts(root)).toEqual({
      Status: 'Ready to execute', Version: '2, released Dec 4', Owner: 'lee', Network: 'Built for each execution',
      Timeline: '3 events in 2 phases', Executions: '2, one running'
    });
    expect(root.querySelector('a[href="/scenarios/7/executions/3"]')?.textContent?.trim()).toBe('Open the running execution');
  });

  it('offers Release while building, and releases', async () => {
    const { fixture, api, store, root } = await render(building);

    expect(facts(root)['Status']).toBe('Building');
    expect(facts(root)['Version']).toBe('Not released yet');
    expect(root.querySelector('[data-testid="execute"]')).toBeNull();
    const release = root.querySelector<HTMLButtonElement>('[data-testid="release"]')!;
    expect(release.textContent?.trim()).toBe('Release');
    release.click();
    await fixture.whenStable();

    expect(api.release).toHaveBeenCalledWith(7);
    expect(store.reloadDocument).toHaveBeenCalled();
    expect(store.loadTimeline).toHaveBeenCalled();
  });

  it('offers Release again only once the scenario changed since its release, and Execute once it is ready', async () => {
    const same = await render(released);
    expect(same.root.querySelector('[data-testid="release"]')).toBeNull();
    expect(same.root.querySelector('[data-testid="execute"]')).not.toBeNull();
    TestBed.resetTestingModule();

    const changed = await render({ ...released, release: { ...released.release!, changedSince: true } });
    expect(changed.root.querySelector('[data-testid="release"]')?.textContent?.trim()).toBe('Release again');
    expect(facts(changed.root)['Version']).toBe('2, released Dec 4 · changed since');
  });

  it('opens Execute from the head', async () => {
    const { fixture, root } = await render(released);

    root.querySelector<HTMLButtonElement>('[data-testid="execute"]')!.click();
    await fixture.whenStable();

    expect(root.querySelector('app-execute-dialog [role="dialog"] h2')?.textContent?.trim()).toBe('Execute Harbor Port Ransomware?');
  });

  it('says in Execute when the last release is unfinished, as the pull document reports it', async () => {
    const { fixture, root } = await render({ ...released, release: { ...released.release!, incomplete: true } });

    root.querySelector<HTMLButtonElement>('[data-testid="execute"]')!.click();
    await fixture.whenStable();

    expect(root.querySelector('app-execute-dialog .sb-checks li[data-tone="bad"]')?.textContent).toContain('The last release didn’t finish');
  });

  it("hides Release from someone who doesn't own the scenario, and Execute from someone who can't execute it", async () => {
    const { root } = await render(released, { own: false, deploy: false });
    expect(root.querySelector('[data-testid="release"]')).toBeNull();
    expect(root.querySelector('[data-testid="execute"]')).toBeNull();
  });
});
