import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ExecutionTimeline, ExecutionView } from '../../../core/models/execution.model';
import { BuilderApiService } from '../../../core/services/builder-api.service';
import { WorkspaceStore } from '../workspace.store';
import { ExecutionsPageComponent } from './executions-page.component';

const execution = (id: number, name: string, status: ExecutionView['status'], extra: Partial<ExecutionView> = {}): ExecutionView => ({
  id, scenarioId: 7, scenarioSlug: 'harbor', scenarioName: 'Harbor', name, status, chronicleId: `harbor-x${id}`, scenarioVersion: 2,
  clock: { state: 'running', startedAt: '2026-12-07T09:00:00Z', elapsedSeconds: 4360, pauses: 0 }, network: null,
  createdBy: 'jordan', created: '2026-12-07T08:50:00Z', updated: '2026-12-07T09:00:00Z', ...extra
});
const december = execution(2, 'December cohort', 'running');
const dry = execution(1, 'Dry run', 'ended', { clock: { state: 'ended', startedAt: '2026-12-01T10:00:00Z', endedAt: '2026-12-01T11:30:12Z', elapsedSeconds: 5412, pauses: 1 } });
const next = execution(3, 'January cohort', 'ready', { clock: { state: 'notStarted', elapsedSeconds: 0, pauses: 0 } });

const counts = (happened: number, events: number): ExecutionTimeline => ({
  executionId: 0, clock: december.clock, phases: [], feed: [], counts: { events, happened, remaining: events - happened, assigned: 0, unassigned: 0, proposed: 0, needsApproval: 0 }
});

async function render(failTimeline = false) {
  const api = {
    getExecutions: vi.fn(() => of([next, december, dry])),
    getExecutionTimeline: vi.fn((_: number, id: number) => failTimeline && id === 1 ? throwError(() => new Error('down')) : of(id === 2 ? counts(6, 10) : counts(9, 10)))
  };
  TestBed.configureTestingModule({
    providers: [provideRouter([]), { provide: BuilderApiService, useValue: api }, { provide: WorkspaceStore, useValue: { scenarioId: signal(7) } }]
  });
  const fixture = TestBed.createComponent(ExecutionsPageComponent);
  await fixture.whenStable();
  fixture.detectChanges();
  return { fixture, api, root: fixture.nativeElement as HTMLElement };
}

const text = (el: Element | null | undefined) => el?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
const cells = (root: HTMLElement, id: number) => Array.from(root.querySelectorAll(`tr[data-id="${id}"] td`)).map(text);

describe('ExecutionsPageComponent', () => {
  it('lists the scenario’s executions with status, start, clock and events done, each opening its page', async () => {
    const { root, api } = await render();

    expect(api.getExecutions).toHaveBeenCalledWith(7);
    expect(api.getExecutionTimeline.mock.calls.map(c => c[1]).sort()).toEqual([1, 2]);
    expect(cells(root, 2)).toEqual(['December cohortCreated by jordan from version 2', 'Running', expect.stringMatching(/^Dec 7, /), expect.stringMatching(/^01:12:4\d$/), '6 of 10 done', 'Open']);
    expect(cells(root, 1)).toEqual(['Dry runCreated by jordan from version 2', 'Finished', expect.stringMatching(/^Dec 1, /), '01:30:12', '9 of 10 done', 'Review']);
    expect(cells(root, 3)).toEqual(['January cohortCreated by jordan from version 2', 'Ready to start', 'Not started', '—', '—', 'Open']);
    expect(root.querySelector('tr[data-id="2"] a.title')?.getAttribute('href')).toBe('/scenarios/7/executions/2');
    expect(root.querySelector('tr[data-id="1"] .actions a')?.getAttribute('href')).toBe('/scenarios/7/executions/1');
  });

  it('leaves the count out for an execution whose record can’t be read', async () => {
    const { root } = await render(true);

    expect(cells(root, 1)[4]).toBe('—');
    expect(cells(root, 2)[4]).toBe('6 of 10 done');
  });
});
