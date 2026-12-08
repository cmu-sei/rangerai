import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { Router, provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { ExecutionView, ScenarioTimeline, TimelineEventView } from '../../core/models/execution.model';
import { BuilderApiService } from '../../core/services/builder-api.service';
import { ExecuteDialogComponent, ExecuteTarget } from './execute-dialog.component';

const event = (id: string, title: string, by: { by: string; state?: 'confirmed' | 'proposed' }[] = []): TimelineEventView => ({
  number: 1, id, plannedEventId: `pe-${id.toLowerCase()}`, title, to: [], objectiveIds: [], visibility: 'excon',
  assignments: by.map(b => ({ id: `as-${b.by}-${id}`, by: b.by, state: b.state ?? 'confirmed', standing: 'stated' }))
});
const timeline: ScenarioTimeline = {
  scenarioId: 1, chronicleId: 'cyber-antigen', published: true,
  phases: [{ name: 'Break-in', events: [
    event('E1', 'Phishing email', [{ by: 'ghosts' }]), event('E2', 'Help desk calls', [{ by: 'excon' }]),
    event('E3', 'Backup server goes offline'), event('E4', 'Reporter emails', [{ by: 'ghosts', state: 'proposed' }])
  ] }],
  counts: { events: 4, assigned: 3, unassigned: 1, proposed: 1, needsApproval: 0 }
};
const ready: ExecuteTarget = { id: 1, name: 'Cyber Antigen', scenarioTypeId: 'live', scenarioTypeVersion: '1', releasedVersion: 2, released: '2026-12-04T10:00:00Z' };

async function render(target: ExecuteTarget = ready, topology = true, connected = true) {
  const api = {
    getScenarioType: vi.fn(() => of({ id: 'live', version: '1', name: 'Live fire', drafts: [], stages: [], topology })),
    getTimeline: vi.fn(() => of(timeline)),
    getGraySpace: vi.fn(() => of({ connected })),
    createExecution: vi.fn(() => of({ id: 8, scenarioId: 1, name: 'December cohort' }))
  };
  TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: BuilderApiService, useValue: api }] });
  const fixture = TestBed.createComponent(ExecuteDialogComponent);
  fixture.componentRef.setInput('scenario', target);
  await fixture.whenStable();
  return { fixture, api, root: fixture.nativeElement as HTMLElement };
}

const checks = (root: HTMLElement) => Array.from(root.querySelectorAll('.sb-checks li')).map(li => ({
  tone: li.getAttribute('data-tone'), text: li.textContent?.replace(/\s+/g, ' ').trim()
}));
const create = (root: HTMLElement) => Array.from(root.querySelectorAll('button')).find(b => b.textContent?.trim() === 'Create the execution')!;

describe('ExecuteDialogComponent', () => {
  it('shows what is ready and what is not before the execution exists', async () => {
    const { root } = await render();

    expect(root.querySelector('h2')?.textContent?.trim()).toBe('Execute Cyber Antigen?');
    expect(checks(root)).toEqual([
      { tone: 'ok', text: expect.stringMatching(/^It runs version 2 Released Dec 4, \d\d:\d\d\.$/) },
      { tone: 'ok', text: 'A network is built for this execution GraySpace builds it in a deployment of its own. The clock can start once it is live.' },
      { tone: 'ok', text: '3 events have someone to carry them out GHOSTS simulated users: 2. Exercise control: 1.' },
      { tone: 'warn', text: '1 event has nobody to carry it out “Backup server goes offline” will wait for a person to do it by hand. Assign it first' },
      { tone: 'warn', text: '1 event waits for a person to confirm who carries it out Review them' }
    ]);
    expect(root.querySelector('a[href="/scenarios/1/timeline"]')).not.toBeNull();
    expect(create(root).disabled).toBe(false);
  });

  it('names the execution, creates it and opens its page', async () => {
    const { fixture, api, root } = await render();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const created = vi.fn();
    fixture.componentInstance.created.subscribe(created);

    const name = root.querySelector<HTMLInputElement>('#execute-name')!;
    name.value = ' December cohort ';
    name.dispatchEvent(new Event('input'));
    create(root).click();
    await fixture.whenStable();

    expect(api.createExecution).toHaveBeenCalledWith(1, 'December cohort');
    expect(created).toHaveBeenCalled();
    expect(navigate).toHaveBeenCalledWith(['/scenarios', 1, 'executions', 8]);
  });

  it('stays open while the execution is being created: Cancel, Escape and a click outside wait for the answer', async () => {
    const { fixture, api, root } = await render();
    const answer = new Subject<ExecutionView>();
    api.createExecution.mockReturnValue(answer as never);
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    const closed = vi.fn();
    fixture.componentInstance.closed.subscribe(closed);

    create(root).click();
    await fixture.whenStable();
    const cancel = Array.from(root.querySelectorAll('button')).find(b => b.textContent?.trim() === 'Cancel')!;
    expect(cancel.disabled).toBe(true);
    expect(root.querySelector('button[type="submit"]')?.textContent?.trim()).toBe('Creating the execution…');
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    root.querySelector<HTMLElement>('.sb-scrim')!.click();
    expect(closed).not.toHaveBeenCalled();

    answer.error(new HttpErrorResponse({ status: 409, error: { code: 'RELEASE_INCOMPLETE', message: 'Release it again.' } }));
    await fixture.whenStable();
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    expect(closed).toHaveBeenCalledTimes(1);
  });

  it('says when the scenario changed since its release, and needs no network for a tabletop', async () => {
    const { root, api } = await render({ ...ready, changedSinceRelease: true }, false);

    expect(checks(root).slice(0, 2)).toEqual([
      { tone: 'warn', text: 'It runs version 2 The scenario changed after version 2 was released. Release it again to include the changes.' },
      { tone: 'ok', text: 'No network needed' }
    ]);
    expect(api.getGraySpace).not.toHaveBeenCalled();
  });

  it("won't create an execution that can't be made: no release, or a network without GraySpace", async () => {
    const { root } = await render({ ...ready, releasedVersion: undefined }, true, false);

    expect(checks(root).filter(c => c.tone === 'bad').map(c => c.text)).toEqual([
      'The scenario isn’t ready to execute Its owner releases it first.',
      'GraySpace isn’t connected This scenario needs a network. An administrator connects GraySpace first.'
    ]);
    expect(create(root).disabled).toBe(true);
  });

  it("won't create an execution while the last release is unfinished", async () => {
    const { root } = await render({ ...ready, releaseIncomplete: true });

    expect(checks(root)[0]).toEqual({ tone: 'bad', text: 'The last release didn’t finish Its record in Chronicle may hold only part of it. Its owner releases it again first.' });
    expect(create(root).disabled).toBe(true);
  });

  it("shows the API's reason when it refuses", async () => {
    const { fixture, api, root } = await render();
    api.createExecution.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
      status: 400, error: { code: 'PREFIX_REQUIRED', message: 'Give the enclave a hostname prefix under Enclave first.' }
    })) as never);

    create(root).click();
    await fixture.whenStable();

    expect(root.querySelector('[role="alert"]')?.textContent).toContain('Give the enclave a hostname prefix');
  });
});
