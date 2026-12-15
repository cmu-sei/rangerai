import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { BuilderApiService } from './builder-api.service';

function setup() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  return { api: TestBed.inject(BuilderApiService), backend: TestBed.inject(HttpTestingController) };
}

describe('BuilderApiService', () => {
  it('reads a scenario\'s timeline, and gives and confirms who carries out an event', () => {
    const { api, backend } = setup();

    api.getTimeline(7).subscribe();
    backend.expectOne('/api/scenarios/7/timeline');
    api.giveToExcon(7, 'pe-e2').subscribe();
    expect(backend.expectOne('/api/scenarios/7/timeline/pe-e2/excon').request.body).toEqual({});
    api.confirmAssignment(7, 'as-ghosts-pe-e3').subscribe();
    backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/assignments/as-ghosts-pe-e3/confirm');
    backend.verify();
  });

  it('creates an execution, and lists every execution', () => {
    const { api, backend } = setup();

    api.getExecutionPreview(7).subscribe();
    backend.expectOne('/api/scenarios/7/executions/preview');
    api.createExecution(7, 'December cohort', '12.41.ab12cd34ef56').subscribe();
    expect(backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/executions').request.body)
      .toEqual({ name: 'December cohort', coreVersion: null, coreScope: null, basedOn: '12.41.ab12cd34ef56' });   // the preview's, as it came
    api.getAllExecutions().subscribe();
    expect(backend.expectOne(r => r.url === '/api/executions').request.params.keys()).toEqual([]);
    api.moveClock(7, 3, 'pause').subscribe();
    backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/executions/3/pause');
    backend.verify();
  });

  it('sends the reason to start anyway apart from the start milestone’s note, which participants read', () => {
    const { api, backend } = setup();

    api.startAnyway(7, 3, 'The NPC emails are optional today.').subscribe();
    expect(backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/executions/3/start').request.body)
      .toEqual({ anyway: 'The NPC emails are optional today.' });
    backend.verify();
  });

  it('reads an execution and its timeline, and tears down and retries its network', () => {
    const { api, backend } = setup();

    api.getExecution(7, 2).subscribe();
    backend.expectOne('/api/scenarios/7/executions/2');
    api.getExecutionTimeline(7, 2).subscribe();
    backend.expectOne('/api/scenarios/7/executions/2/timeline');
    api.teardownExecution(7, 2).subscribe();
    backend.expectOne(r => r.method === 'DELETE' && r.url === '/api/scenarios/7/executions/2');
    api.retryExecution(7, 2).subscribe();
    backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/executions/2/retry');
    backend.verify();
  });

  it('adds an event to an execution, carries one out by hand, and says who carries one out, in the execution’s record', () => {
    const { api, backend } = setup();

    api.addExecutionEvent(7, 2, { title: 'Reporter calls', offset: '01:30', visibility: 'excon' }).subscribe();
    expect(backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/executions/2/events').request.body)
      .toEqual({ title: 'Reporter calls', offset: '01:30', visibility: 'excon' });
    api.carryOut(7, 2, 'pe-e2', '  Told the security team.  ').subscribe();
    expect(backend.expectOne('/api/scenarios/7/executions/2/events/pe-e2/carried-out').request.body).toEqual({ note: 'Told the security team.' });
    api.carryOut(7, 2, 'pe-e3').subscribe();
    expect(backend.expectOne('/api/scenarios/7/executions/2/events/pe-e3/carried-out').request.body).toEqual({});
    api.giveToExconInExecution(7, 2, 'pe-e4').subscribe();
    expect(backend.expectOne('/api/scenarios/7/executions/2/events/pe-e4/excon').request.body).toEqual({});
    api.confirmAssignmentInExecution(7, 2, 'as-ghosts-pe-e3').subscribe();
    backend.expectOne(r => r.method === 'POST' && r.url === '/api/scenarios/7/executions/2/assignments/as-ghosts-pe-e3/confirm');
    backend.verify();
  });
});
