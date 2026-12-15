import { Component, NO_ERRORS_SCHEMA, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { RouterLink, RouterLinkActive, RouterOutlet, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ScenarioType } from '../../../core/models/builder.model';
import { WorkspaceStore } from '../workspace.store';
import { ScenarioShellComponent } from './scenario-shell.component';

@Component({ template: '' })
class PageStub {}

const scenarioType: ScenarioType = { id: 'k', version: '1', name: 'K', drafts: [], stages: [{ number: 0, title: 'Stage', questions: [] }] };

async function harness(asParticipant = false, type: ScenarioType = scenarioType) {
  TestBed.configureTestingModule({
    providers: [provideRouter([{
      path: 'scenarios/:id', component: ScenarioShellComponent,
      children: ['context', 'questions', 'summary', 'log', 'topology', 'topology/grayspace', 'finish'].map(path => ({ path, component: PageStub }))
    }])]
  });
  // The rail, top bar and agent panel stay unrendered elements; the shell decides only whether the rail is there.
  TestBed.overrideComponent(ScenarioShellComponent, {
    set: {
      imports: [RouterOutlet, RouterLink, RouterLinkActive],
      schemas: [NO_ERRORS_SCHEMA],
      providers: [{
        provide: WorkspaceStore,
        useValue: { load: () => {}, scenarioId: signal(0), name: signal('S'), scenarioType: signal(type), progress: signal({}), selectedStage: signal(0), error: signal(null), canEdit: signal(!asParticipant), canOwn: signal(!asParticipant), asParticipant: signal(asParticipant) }
      }]
    }
  });
  return RouterTestingHarness.create();
}

describe('ScenarioShellComponent', () => {
  it('leaves Summary out for a participant whose scenario type keeps the executive summary from participants', async () => {
    const labels = (h: RouterTestingHarness) => Array.from((h.fixture.nativeElement as HTMLElement).querySelectorAll('nav.pages a')).map(a => a.textContent?.trim());
    const without = await harness(true);
    await without.navigateByUrl('/scenarios/7/questions');
    expect(labels(without)).toEqual(['Context', 'Questions', 'Timeline', 'Decision Log', 'Finish', 'Members', 'Executions']);
    TestBed.resetTestingModule();

    const withIt = await harness(true, { ...scenarioType, drafts: [{ field: 'executiveSummary', dueAfterStage: 1, path: '/s' }] });
    await withIt.navigateByUrl('/scenarios/7/questions');
    expect(labels(withIt)).toContain('Summary');
    TestBed.resetTestingModule();

    const designer = await harness();
    await designer.navigateByUrl('/scenarios/7/questions');
    expect(labels(designer)).toContain('Summary');
  });

  it('shows the stage rail on the Questions page only', async () => {
    const h = await harness();
    const rail = () => (h.fixture.nativeElement as HTMLElement).querySelector('aside.rail');

    await h.navigateByUrl('/scenarios/7/questions');
    expect(rail()).not.toBeNull();

    for (const page of ['context', 'summary', 'log', 'topology', 'topology/grayspace', 'finish']) {
      await h.navigateByUrl(`/scenarios/7/${page}`);
      expect(rail(), page).toBeNull();
    }

    await h.navigateByUrl('/scenarios/7/questions');
    expect(rail()).not.toBeNull();
  });
});
