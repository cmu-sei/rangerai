import { ComponentRef } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { Observable, of, throwError } from 'rxjs';
import { RunDetail, RunView } from '../../../../core/models/grayspace.model';
import { BuilderApiService } from '../../../../core/services/builder-api.service';
import { RunsPanelComponent } from './runs-panel.component';

const run = (over: Partial<RunView> = {}): RunView => ({
  id: 1, name: 'Cyber Antigen run 1', deployment: 'r7kq', url: 'http://gs.test/deployments/r7kq', enclave: 'cyber-antigen', prefix: 'cyberant',
  coreVersion: 'grayspace/2026.11', coreScope: 'tier1', state: 'live', halted: false, startedBy: 'dev',
  started: '2026-12-01T09:00:00Z', updated: '2026-12-01T09:30:00Z', ...over
});

async function render(runs: RunView[], rights = { deploy: true }) {
  let list = runs;
  const api = {
    getRuns: vi.fn(() => of(list)),
    getRun: vi.fn((_: number, id: number): Observable<RunDetail> => of({
      run: list.find(r => r.id === id)!, job: { id: 'job-1', kind: 'rollout', state: 'succeeded' }, log: 'rollout done',
      instance: { id: 'cyberant', state: 'running', hosts: [{ name: 'ws', hostname: 'ws-01', ip: '192.168.1.10' }] }
    })),
    startRun: vi.fn(() => {
      const started = run({ id: 2, name: 'Night shift', state: 'creating', deployment: '' });
      list = [started, ...list];
      return of(started);
    }),
    teardownRun: vi.fn((_: number, id: number) => of({ ...list.find(r => r.id === id)!, teardownRequested: '2026-12-01T10:00:00Z' })),
    retryRun: vi.fn((_: number, id: number) => of({ ...list.find(r => r.id === id)!, halted: false }))
  };
  TestBed.configureTestingModule({ providers: [{ provide: BuilderApiService, useValue: api }] });
  const fixture = TestBed.createComponent(RunsPanelComponent);
  const ref: ComponentRef<RunsPanelComponent> = fixture.componentRef;
  ref.setInput('scenarioId', 7);
  ref.setInput('connected', true);
  ref.setInput('canDeploy', rights.deploy);
  ref.setInput('versions', [{ name: 'grayspace/2026.11', deployed: true }, { name: 'grayspace/2026.10', deployed: false }]);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  return { fixture, api, root: fixture.nativeElement as HTMLElement };
}

const byTest = <T extends HTMLElement = HTMLElement>(root: ParentNode, id: string) => root.querySelector<T>(`[data-testid="${id}"]`)!;

describe('RunsPanelComponent', () => {
  afterEach(() => vi.restoreAllMocks());

  it('lists the runs on GraySpace, hides removed ones until asked, and opens one for its hosts and log', async () => {
    const { fixture, api, root } = await render([run(), run({ id: 0, name: 'Old run', state: 'removed', ended: '2026-11-30T10:00:00Z' })]);

    expect(api.getRuns).toHaveBeenCalledWith(7);
    expect(root.querySelectorAll('[data-testid^="run-"][data-testid$="1"]').length).toBeGreaterThan(0);
    expect(root.textContent).not.toContain('Old run');
    expect(byTest(root.querySelector('[data-testid="run-1"]')!, 'run-state').textContent).toContain('Live');

    const show = root.querySelector<HTMLInputElement>('.show-removed input')!;
    show.checked = true;
    show.dispatchEvent(new Event('change'));
    fixture.detectChanges();
    expect(root.textContent).toContain('Old run');

    Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find(b => b.textContent?.trim() === 'Details')!.click();
    fixture.detectChanges();
    expect(api.getRun).toHaveBeenCalledWith(7, 1);
    expect(byTest(root, 'run-url').textContent).toBe('http://gs.test/deployments/r7kq');
    expect(root.textContent).toContain('ws-01');
    expect(root.querySelector('pre.log')?.textContent).toBe('rollout done');
  });

  it('starts a run with the name and core picked, and polls while it moves', async () => {
    vi.useFakeTimers();
    const { fixture, api, root } = await render([]);
    expect(byTest(root, 'runs-empty').textContent).toContain('No executions');

    const name = byTest<HTMLInputElement>(root, 'run-name');
    name.value = 'Night shift';
    name.dispatchEvent(new Event('input'));
    const version = byTest<HTMLSelectElement>(root, 'run-core-version');
    version.value = 'grayspace/2026.10';
    version.dispatchEvent(new Event('change'));
    byTest<HTMLButtonElement>(root, 'run-start').click();
    fixture.detectChanges();

    expect(api.startRun).toHaveBeenCalledWith(7, 'Night shift', 'grayspace/2026.10', '');
    expect(byTest(root, 'run-note').textContent).toContain('Created Night shift');
    expect(byTest(root.querySelector('[data-testid="run-2"]')!, 'run-state').textContent).toContain('Creating its deployment');
    const calls = api.getRuns.mock.calls.length;
    vi.advanceTimersByTime(3000);
    expect(api.getRuns.mock.calls.length).toBe(calls + 1);
    vi.useRealTimers();
  });

  it('tears a run down once confirmed, and retries a halted one', async () => {
    const { fixture, api, root } = await render([run(), run({ id: 3, name: 'Broken', state: 'deploying', halted: true, problem: 'The rollout failed at apply: no capacity' })]);
    const confirm = vi.spyOn(window, 'confirm').mockReturnValueOnce(false).mockReturnValueOnce(true);
    const live = root.querySelector('[data-testid="run-1"]')!;

    byTest<HTMLButtonElement>(live, 'run-teardown').click();
    expect(api.teardownRun).not.toHaveBeenCalled();
    byTest<HTMLButtonElement>(live, 'run-teardown').click();
    expect(confirm).toHaveBeenCalledTimes(2);
    expect(api.teardownRun).toHaveBeenCalledWith(7, 1);

    const broken = root.querySelector('[data-testid="run-3"]')!;
    expect(byTest(broken, 'run-problem').textContent).toContain('no capacity');
    expect(byTest(broken, 'run-state').textContent).toContain('(stopped)');
    byTest<HTMLButtonElement>(broken, 'run-retry').click();
    fixture.detectChanges();
    expect(api.retryRun).toHaveBeenCalledWith(7, 3);
  });

  it('shows a refusal, and nothing to start or tear down without the right to deploy', async () => {
    const { fixture, api, root } = await render([run()]);
    api.startRun.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 400, error: { code: 'ENCLAVE_NAME_REQUIRED', message: 'Give the enclave a name under Enclave first.' } })));
    byTest<HTMLButtonElement>(root, 'run-start').click();
    fixture.detectChanges();
    expect(byTest(root, 'run-note').textContent).toContain('Give the enclave a name');

    TestBed.resetTestingModule();
    const reader = await render([run()], { deploy: false });
    expect(byTest(reader.root, 'run-start')).toBeNull();
    expect(reader.root.querySelector('[data-testid="run-teardown"]')).toBeNull();
  });
});
