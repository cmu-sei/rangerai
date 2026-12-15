import { ComponentFixture, TestBed } from '@angular/core/testing';
import { AnsweredView, ScenarioType, Progress } from '../../../core/models/builder.model';
import { StageRailComponent } from './stage-rail.component';

const q = (id: string) => ({ id, text: `${id}?`, why: 'w', answer: 'text' as const, path: `/${id}` });
const scenarioType: ScenarioType = {
  id: 'k', version: '1', name: 'K', drafts: [],
  stages: [
    { number: 0, title: 'Engagement context', questions: [q('a'), q('b')] },
    { number: 1, title: 'Objectives', questions: [q('c'), q('d'), q('e')] },
    { number: 2, title: 'Premise', questions: [q('f')] }
  ]
};
const answered = (id: string, stage: number): AnsweredView =>
  ({ id, stage, value: 'x', who: 'stated', by: 'dev', via: 'person', time: '2026-10-30T09:00:00Z' });

function progress(overrides: Partial<Progress>): Progress {
  return {
    scenarioTypeId: 'k', scenarioTypeVersion: '0.1.0', stage: 1, stageTitle: 'Objectives', lastStage: false,
    gate: { passes: false, findings: [] },
    open: [], answered: [answered('a', 0), answered('b', 0), answered('c', 1)], draftsDue: [], delegated: false, ...overrides
  };
}

async function render(p: Progress, selected = 1): Promise<ComponentFixture<StageRailComponent>> {
  const fixture = TestBed.createComponent(StageRailComponent);
  fixture.componentRef.setInput('scenarioType', scenarioType);
  fixture.componentRef.setInput('progress', p);
  fixture.componentRef.setInput('selected', selected);
  await fixture.whenStable();
  return fixture;
}

const stages = (f: ComponentFixture<unknown>) =>
  Array.from((f.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>('button.stage'));

describe('StageRailComponent', () => {
  it('counts a participant’s stage from what they are given: an answered question they don’t read is neither open nor answered', async () => {
    // Stage 1 as a participant's store holds it (d is exercise control's, and gone), and progress as the API gives it to them.
    const theirs = { ...scenarioType, stages: scenarioType.stages.map(s => s.number === 1 ? { ...s, questions: [q('c'), q('e')] } : s) };
    const rail = TestBed.createComponent(StageRailComponent);
    rail.componentRef.setInput('scenarioType', theirs);
    rail.componentRef.setInput('progress', progress({ answered: [answered('a', 0), answered('b', 0), answered('c', 1)] }));
    rail.componentRef.setInput('plain', true);
    await rail.whenStable();

    expect(stages(rail)[1].querySelector('.count')?.textContent?.trim()).toBe('1/2');
    expect(stages(rail)[1].querySelector('.note')?.textContent?.trim()).toBe('1 open');
  });

  it('says only how much of the open stage is answered to someone who reads part of the scenario, not what its gate waits for', async () => {
    const some = TestBed.createComponent(StageRailComponent);
    some.componentRef.setInput('scenarioType', scenarioType);
    some.componentRef.setInput('progress', progress({ answered: [answered('c', 1), answered('d', 1), answered('e', 1)] }));
    some.componentRef.setInput('plain', true);
    await some.whenStable();

    expect(stages(some)[1].querySelector('.note')?.textContent?.trim()).toBe('Open');   // not "Draft due"
    some.componentRef.setInput('progress', progress({}));
    await some.whenStable();
    expect(stages(some)[1].querySelector('.note')?.textContent?.trim()).toBe('2 open');
  });

  it('shows each stage with its answered count and its state', async () => {
    const rows = stages(await render(progress({})));

    expect(rows.map(r => r.dataset['state'])).toEqual(['done', 'open', 'locked']);
    expect(rows[0].textContent).toContain('2/2');
    expect(rows[1].textContent).toContain('1/3');
    expect(rows[2].textContent).toContain('Opens after stage 1');
  });

  it('marks the selected stage and emits the one clicked', async () => {
    const fixture = await render(progress({}), 0);
    const picked: number[] = [];
    fixture.componentInstance.select.subscribe(n => picked.push(n));

    expect(stages(fixture)[0].getAttribute('aria-current')).toBe('step');
    stages(fixture)[2].click();

    expect(picked).toEqual([2]);
  });
});
