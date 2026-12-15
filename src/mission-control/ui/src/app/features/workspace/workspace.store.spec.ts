import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { of } from 'rxjs';
import { BuilderApiService } from '../../core/services/builder-api.service';
import { MeService } from '../../core/services/me.service';
import { WorkspaceStore } from './workspace.store';

const doc = (chronicle: object, extra: object = {}) => ({ slug: 'harbor', name: 'Harbor Blackout', schemaVersion: '0.6.0', status: 'building', executions: 0, chronicle, ...extra });
const waiting = { state: 'waiting', chronicleId: 'harbor', url: 'http://chronicle/events/harbor' };
const synced = { ...waiting, state: 'synced', synced: '2026-12-04T12:00:00Z' };

function setup(...documents: object[]) {
  const pull = vi.fn();
  documents.forEach(d => pull.mockReturnValueOnce(of(d)));
  const api = {
    pull,
    getProgress: vi.fn(() => of({ scenarioTypeId: 'tabletop', scenarioTypeVersion: '1', stage: 0, answered: [], gate: { passes: false, findings: [] } })),
    getScenarioType: vi.fn(() => of({ id: 'tabletop', version: '1', name: 'Tabletop', drafts: [], stages: [] })),
    getTimeline: vi.fn(() => of({ phases: [], counts: {} }))
  };
  TestBed.configureTestingModule({
    providers: [WorkspaceStore, { provide: BuilderApiService, useValue: api }, { provide: MeService, useValue: { me: signal({ user: 'dev', admin: true }) } }]
  });
  return { store: TestBed.inject(WorkspaceStore), api };
}

describe('WorkspaceStore', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('reads the status, the version and where the Chronicle record stands from the pull document', () => {
    const { store } = setup(doc(synced, { status: 'ready', version: 3 }));

    store.load(7);

    expect(store.facts()).toMatchObject({ status: 'ready', version: 3, chronicle: { state: 'synced' } });
  });

  it('looks again while Chronicle is catching up, and stops once it has', () => {
    const { store, api } = setup(doc(waiting), doc(waiting), doc(synced));

    store.load(7);
    expect(store.facts()?.chronicle?.state).toBe('waiting');
    vi.advanceTimersByTime(3_000);
    expect(api.pull).toHaveBeenCalledTimes(2);
    vi.advanceTimersByTime(3_000);
    expect(store.facts()?.chronicle?.state).toBe('synced');

    vi.advanceTimersByTime(60_000);
    expect(api.pull).toHaveBeenCalledTimes(3);
  });

  it('looks less often while Chronicle is down', () => {
    const { store, api } = setup(doc({ ...waiting, error: 'Chronicle is not reachable.' }), doc(synced));

    store.load(7);
    vi.advanceTimersByTime(19_000);
    expect(api.pull).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(1_000);
    expect(api.pull).toHaveBeenCalledTimes(2);
  });
});
