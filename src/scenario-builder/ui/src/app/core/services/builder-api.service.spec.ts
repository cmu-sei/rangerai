import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ExecutionView } from '../models/execution.model';
import { BuilderApiService } from './builder-api.service';

const execution = (id: number, network: ExecutionView['network']): ExecutionView => ({
  id, scenarioId: 7, scenarioSlug: 'harbor', scenarioName: 'Harbor', name: `Harbor execution ${id}`, status: 'deploying',
  clock: { state: 'notStarted', elapsedSeconds: 0, pauses: 0 }, network, createdBy: 'lee', created: '2026-12-07T09:00:00Z', updated: '2026-12-07T09:05:00Z'
});

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { api: TestBed.inject(BuilderApiService), backend: TestBed.inject(HttpTestingController) };
}

describe('BuilderApiService', () => {
  it('releases a scenario and reads its timeline', () => {
    const { api, backend } = setup();

    api.release(7).subscribe();
    expect(backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/release').request.body).toBeNull();
    api.getTimeline(7).subscribe();
    backend.expectOne('/api/scenarios/7/timeline');
    api.giveToExcon(7, 'pe-e2').subscribe();
    expect(backend.expectOne('/api/scenarios/7/timeline/pe-e2/excon').request.body).toEqual({});
    api.confirmAssignment(7, 'as-ghosts-pe-e3').subscribe();
    backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/assignments/as-ghosts-pe-e3/confirm');
    backend.verify();
  });

  it('creates an execution, and lists every execution with progress unless asked not to', () => {
    const { api, backend } = setup();

    api.createExecution(7, 'December cohort').subscribe();
    expect(backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/executions').request.body)
      .toEqual({ name: 'December cohort', coreVersion: null, coreScope: null });
    api.getAllExecutions().subscribe();
    expect(backend.expectOne(r => r.url === '/api/executions').request.params.keys()).toEqual([]);
    api.getAllExecutions(false).subscribe();
    expect(backend.expectOne(r => r.url === '/api/executions').request.params.get('progress')).toBe('false');
    api.moveClock(7, 3, 'pause').subscribe();
    backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/executions/3/pause');
    backend.verify();
  });

  it('lists the executions with a network as the GraySpace page reads them', () => {
    const { api, backend } = setup();
    let runs: unknown;

    api.getRuns(7).subscribe(r => (runs = r));
    backend.expectOne('/api/scenarios/7/executions').flush([
      execution(2, {
        deployment: 'r7kq', url: 'http://gs.test/deployments/r7kq', enclave: 'harbor', prefix: 'harb', coreVersion: '2026.10', coreScope: 'tier1',
        state: 'deploying', halted: false
      }),
      execution(1, null)
    ]);

    expect(runs).toEqual([{
      id: 2, name: 'Harbor execution 2', deployment: 'r7kq', url: 'http://gs.test/deployments/r7kq', enclave: 'harbor', enclaveVersion: undefined,
      prefix: 'harb', coreVersion: '2026.10', coreScope: 'tier1', state: 'deploying', jobId: undefined, problem: undefined, halted: false,
      startedBy: 'lee', started: '2026-12-07T09:00:00Z', updated: '2026-12-07T09:05:00Z', teardownBy: undefined, teardownRequested: undefined, ended: undefined
    }]);
  });

  it('tears down and retries an execution’s network on the executions routes', () => {
    const { api, backend } = setup();

    api.teardownRun(7, 2).subscribe();
    backend.expectOne(r => r.method === 'DELETE' && r.url === '/api/scenarios/7/executions/2');
    api.retryRun(7, 2).subscribe();
    backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/executions/2/retry');
    api.getRun(7, 2).subscribe();
    backend.expectOne('/api/scenarios/7/executions/2');
    backend.verify();
  });
});
