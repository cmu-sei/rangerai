import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { of } from 'rxjs';
import { BuilderApiService } from '../../core/services/builder-api.service';
import { MeService } from '../../core/services/me.service';
import { WorkspaceStore } from './workspace.store';

const doc = (chronicle: object, extra: object = {}) => ({ slug: 'harbor', name: 'Harbor Blackout', schemaVersion: '0.7.0', status: 'building', executions: 0, chronicle, ...extra });
const waiting = { state: 'waiting', chronicleId: 'harbor', url: 'http://chronicle/events/harbor' };
const synced = { ...waiting, state: 'synced', synced: '2026-12-04T12:00:00Z' };

const question = (id: string, visibility?: string) => ({ id, text: `${id}?`, why: 'w', answer: 'text', path: `/${id}`, visibility });
const mixedType = {
  id: 'tabletop', version: '1', name: 'Tabletop',
  drafts: [{ field: 'executiveSummary', dueAfterStage: 1, path: '/s', visibility: 'excon' }, { field: 'playerBrief', dueAfterStage: 2, path: '/b', visibility: 'participant' }],
  stages: [
    { number: 0, title: 'Context', questions: [question('audience'), question('sponsor', 'designer')] },
    { number: 1, title: 'Ground truth', questions: [question('patientZero', 'excon')] },
    { number: 2, title: 'Briefing', questions: [question('rules', 'participant')] }
  ]
};

/** A store for a scenario of the mixed type, its second stage open, as someone with this membership and these app roles reads it. */
function reader(yourRole: string | null, me: object) {
  const api = {
    pull: vi.fn(() => of(doc(synced))),
    getProgress: vi.fn(() => of({ scenarioTypeId: 'tabletop', scenarioTypeVersion: '1', stage: 1, answered: [], gate: { passes: false, findings: [] }, yourRole })),
    getScenarioType: vi.fn(() => of(mixedType)),
    getTimeline: vi.fn(() => of({ phases: [], counts: {} }))
  };
  TestBed.configureTestingModule({
    providers: [WorkspaceStore, { provide: BuilderApiService, useValue: api }, { provide: MeService, useValue: { me: signal(me) } }]
  });
  const store = TestBed.inject(WorkspaceStore);
  store.load(7);
  return store;
}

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

  it('shows someone who is only a Participant the questions and drafts participants read, and no stage left with nothing', () => {
    const store = reader('Participant', { user: 'pat', admin: false, roles: [], permissions: [] });

    expect(store.asParticipant()).toBe(true);
    expect(store.scenarioType()!.stages.map(s => [s.number, s.questions.map(q => q.id)])).toEqual([[0, ['audience']], [2, ['rules']]]);
    expect(store.scenarioType()!.drafts.map(d => d.field)).toEqual(['playerBrief']);
    // The open stage has nothing for them: the page shows the last one before it that has.
    expect(store.selectedStage()).toBe(0);
  });

  it('reads as a participant whoever the API gives no findings: neither a designer nor someone who may execute it', () => {
    for (const [role, me] of [
      ['Participant', { user: 'cd', admin: false, roles: ['Content Developer'], permissions: ['CreateScenarios'] }],
      [null, { user: 'cd', admin: false, roles: ['Content Developer'], permissions: ['CreateScenarios'] }]
    ] as const) {
      const store = reader(role, me);

      expect(store.asParticipant(), `${role} ${me.user}`).toBe(true);
      expect(store.scenarioType()!.stages.flatMap(s => s.questions.map(q => q.id))).toEqual(['audience', 'rules']);
      TestBed.resetTestingModule();
    }
  });

  it('is nobody’s participant before the scenario is read', () => {
    TestBed.configureTestingModule({
      providers: [WorkspaceStore, { provide: BuilderApiService, useValue: {} }, { provide: MeService, useValue: { me: signal({ user: 'pat', admin: false, roles: [], permissions: [] }) } }]
    });
    expect(TestBed.inject(WorkspaceStore).asParticipant()).toBe(false);
  });

  it('shows everyone else the whole scenario type: an editor, and a Participant who is a Range Operator or an Administrator', () => {
    for (const [role, me] of [
      ['Owner', { user: 'kim', admin: false, roles: [], permissions: [] }],
      ['Editor', { user: 'lee', admin: false, roles: [], permissions: [] }],
      ['Deployer', { user: 'dee', admin: false, roles: [], permissions: [] }],
      ['Participant', { user: 'ro', admin: false, roles: ['Range Operator'], permissions: ['DeployAny'] }],
      ['Participant', { user: 'root', admin: true, roles: ['Administrator'], permissions: ['Administer', 'DeployAny'] }],
      [null, { user: 'root', admin: true }]
    ] as const) {
      const store = reader(role, me);

      expect(store.asParticipant(), `${role} ${me.user}`).toBe(false);
      expect(store.scenarioType()!.stages.flatMap(s => s.questions).length).toBe(4);
      expect(store.selectedStage()).toBe(1);
      TestBed.resetTestingModule();
    }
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
