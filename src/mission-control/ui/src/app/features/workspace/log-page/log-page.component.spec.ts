import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { LogEntry, ModelUse } from '../../../core/models/builder.model';
import { BuilderApiService } from '../../../core/services/builder-api.service';
import { MeService } from '../../../core/services/me.service';
import { WorkspaceStore } from '../workspace.store';
import { LogPageComponent } from './log-page.component';

const entries: LogEntry[] = [{ time: '2026-12-15T10:00:00Z', type: 'answer', target: 'audience', after: 'Port staff', by: 'dev', via: 'agent' }];

const use: ModelUse = {
  calls: 3,
  retries: 0,
  byModel: [{ model: 'gemma4:26b', calls: 3, input: 1200, output: 90, cacheRead: 0, cacheWrite: 0, missing: 1 }],
  stopReasons: [{ reason: 'stop', calls: 2 }, { reason: 'length', calls: 1 }]
};

async function render(modelUse = of(use), yourRole: string | null = null) {
  const api = { getLog: vi.fn(() => of(entries)), getModelUse: vi.fn(() => modelUse) };
  TestBed.configureTestingModule({ providers: [WorkspaceStore, { provide: BuilderApiService, useValue: api }, { provide: MeService, useValue: { me: signal({ user: 'pat', admin: false, roles: [], permissions: [] }) } }] });
  TestBed.inject(WorkspaceStore).scenarioId.set(7);
  TestBed.inject(WorkspaceStore).progress.set({ yourRole } as never);
  const fixture = TestBed.createComponent(LogPageComponent);
  await fixture.whenStable();
  return { api, root: fixture.nativeElement as HTMLElement };
}

describe('LogPageComponent', () => {
  it('shows the scenario\'s model use under the decision log', async () => {
    const { api, root } = await render();

    expect(api.getModelUse).toHaveBeenCalledWith(7);
    const section = root.querySelector('.model-use')!;
    expect(section.querySelector('h2')?.textContent).toBe('Model Use');
    expect(section.querySelector('[data-testid="model-use-calls"]')?.textContent?.trim()).toBe('3 calls');
    expect(Array.from(section.querySelectorAll('tbody tr')).map(r => Array.from(r.children).map(c => c.textContent?.trim())))
      .toEqual([['gemma4:26b', '3', '1,200', '0', '0', '90']]);
    expect(section.querySelector('[data-testid="model-use-endings"]')?.textContent).toContain('reached the output limit');
    expect(section.querySelector('[data-testid="model-use-missing"]')?.textContent).toContain('1 of 3 calls came with no token counts');
    // The log itself is still there, above it.
    expect(root.querySelector('.table tbody tr')?.textContent).toContain('Port staff');
  });

  it('says to a participant that the log is of what participants read', async () => {
    const { root } = await render(of(use), 'Participant');
    expect(root.querySelector('.head .sub')?.textContent).toBe('The answers and drafts participants read, as they were decided, newest first.');
    TestBed.resetTestingModule();

    const all = await render(of(use), 'Editor');
    expect(all.root.querySelector('.head .sub')?.textContent).toBe('Every answer, draft and proposal, newest first.');
  });

  it('still shows the decision log when model use can\'t be read', async () => {
    const { root } = await render(throwError(() => new Error('down')));

    expect(root.querySelector('.model-use')).toBeNull();
    expect(root.querySelector('.table tbody tr')?.textContent).toContain('Port staff');
  });
});
