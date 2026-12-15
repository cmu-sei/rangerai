import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { AnsweredView, Progress, ScenarioType } from '../../../core/models/builder.model';
import { BuilderApiService } from '../../../core/services/builder-api.service';
import { WorkspaceStore } from '../workspace.store';
import { QuestionsPageComponent } from './questions-page.component';

const q = (id: string) => ({ id, text: `${id}?`, why: 'w', answer: 'text' as const, path: `/${id}` });
// As a participant's store holds it: stage 1 had nothing for them, and is gone.
const scenarioType: ScenarioType = {
  id: 'k', version: '1', name: 'K', drafts: [],
  stages: [{ number: 0, title: 'Context', questions: [q('audience')] }, { number: 2, title: 'Briefing', questions: [q('rules'), q('channels')] }]
};
const answered: AnsweredView = { id: 'rules', stage: 2, value: 'No real malware.', who: 'stated', by: 'lee', via: 'person', time: '2026-12-01T09:00:00Z' };
const progress = {
  scenarioTypeId: 'k', scenarioTypeVersion: '1', stage: 2, stageTitle: 'Briefing', lastStage: true, open: [], answered: [answered], draftsDue: [], delegated: false,
  gate: { passes: false, findings: [
    { severity: 'stop', code: 'QUESTION_OPEN', message: "'patientZero' is not answered.", stage: 1, questionId: 'patientZero' },
    { severity: 'warning', code: 'BANNED_TERM', message: 'Rules says “hack back”.', stage: 2, questionId: 'rules' }
  ] }
} as unknown as Progress;

async function render(asParticipant: boolean) {
  TestBed.configureTestingModule({
    providers: [{ provide: BuilderApiService, useValue: {} }, {
      provide: WorkspaceStore, useValue: {
        scenarioId: signal(7), scenarioType: signal(scenarioType), progress: signal(progress), selectedStage: signal(2), canEdit: signal(false),
        asParticipant: signal(asParticipant), answers: signal(new Map([[answered.id, answered]])), answer: (id: string) => id === answered.id ? answered : undefined
      }
    }]
  });
  const fixture = TestBed.createComponent(QuestionsPageComponent);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

describe('QuestionsPageComponent', () => {
  it('shows a participant the stage by its number, what participants read of it, and nothing of its gate or checks', async () => {
    const root = await render(true);

    expect(root.querySelector('h1')?.textContent).toContain('Briefing');
    expect(root.querySelector('.sub')?.textContent?.trim()).toBe('Stage 2');
    expect(root.querySelector('.tally')?.textContent?.replace(/\s+/g, '')).toBe('1of2answered');
    expect(root.querySelectorAll('app-question-row')).toHaveLength(2);
    expect(root.querySelector('[data-testid="read-only"]')?.textContent).toContain('You see what participants read');
    expect(root.querySelector('app-gate-panel')).toBeNull();
    expect(root.textContent).not.toContain('hack back');
    expect(root.textContent).not.toContain('patientZero');
  });

  it('shows another reader the gate and what the checks found, and says who changes the scenario', async () => {
    const root = await render(false);

    expect(root.querySelector('[data-testid="read-only"]')?.textContent?.trim()).toBe('You can read this scenario. Its owners and editors change it.');
    expect(root.querySelector('app-gate-panel')).not.toBeNull();
    expect(root.textContent).toContain('hack back');
  });
});
