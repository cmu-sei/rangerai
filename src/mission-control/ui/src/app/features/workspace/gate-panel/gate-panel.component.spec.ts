import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Gate } from '../../../core/models/builder.model';
import { GatePanelComponent } from './gate-panel.component';

async function render(gate: Gate, lastStage = false, canAdvance = true): Promise<ComponentFixture<GatePanelComponent>> {
  const fixture = TestBed.createComponent(GatePanelComponent);
  fixture.componentRef.setInput('gate', gate);
  fixture.componentRef.setInput('lastStage', lastStage);
  fixture.componentRef.setInput('canAdvance', canAdvance);
  await fixture.whenStable();
  return fixture;
}

const buttons = (f: ComponentFixture<unknown>) =>
  Array.from((f.nativeElement as HTMLElement).querySelectorAll('button')).map(b => b.textContent?.trim());

describe('GatePanelComponent', () => {
  it('counts open questions instead of listing them, and offers nothing yet', async () => {
    const open = (id: string) => ({ severity: 'stop' as const, code: 'QUESTION_OPEN', message: `'${id}' is not answered.`, stage: 0 });
    const fixture = await render({ passes: false, findings: [open('headcount'), open('timeSlot')] });
    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';

    expect(text).toContain('2 questions open');
    expect(text).not.toContain("'headcount' is not answered.");
    expect(buttons(fixture)).toEqual([]);
  });

  it('names a missing draft, which no row shows', async () => {
    const fixture = await render({
      passes: false,
      findings: [{ severity: 'stop', code: 'DRAFT_MISSING', message: "The executiveSummary draft isn't written yet.", stage: 2 }]
    });

    expect((fixture.nativeElement as HTMLElement).textContent).toContain("The executiveSummary draft isn't written yet.");
  });

  it('offers Advance when the gate passes, and says so on the last stage', async () => {
    expect(buttons(await render({ passes: true, findings: [] }))).toEqual(['Open the next stage']);

    const last = await render({ passes: true, findings: [] }, true);
    expect(buttons(last)).toEqual([]);
    expect((last.nativeElement as HTMLElement).textContent).toContain('last stage');
  });

  it("doesn't offer the next stage to someone who can't change the scenario", async () => {
    expect(buttons(await render({ passes: true, findings: [] }, false, false))).toEqual([]);
  });

  it('lists what the checks found under the gate, by the answer’s label, and never as what holds the stage', async () => {
    const fixture = await render({
      passes: true,
      findings: [
        { severity: 'stop', code: 'ATTACK_UNKNOWN_TECHNIQUE', message: 'T9999 isn’t an ATT&CK technique.', stage: 2, questionId: 'attackTechniques', item: 1, hint: 'Take the id from the technique lookup.' },
        { severity: 'warning', code: 'ANSWER_IS_PLACEHOLDER', message: '“TBD” in ’rulesOfEngagement’ is a placeholder, not an answer.', stage: 1, questionId: 'rulesOfEngagement' }
      ]
    });
    fixture.componentRef.setInput('questions', [{ id: 'attackTechniques', label: 'ATT&CK Techniques', text: 'Which?', why: '', answer: 'list', path: '/scenario/attackTechniques' }]);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;

    // The stage still closes: a stop from a check keeps the scenario from being executed, not the stage from closing.
    expect(buttons(fixture)).toEqual(['Open the next stage']);
    expect(root.querySelector('.checks .summary')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('1 stop Fix it before the scenario can be executed. 1 warning');
    const rows = Array.from(root.querySelectorAll('.checks li')).map(li => li.textContent?.replace(/\s+/g, ' ').trim());
    expect(rows).toEqual([
      'ATT&CK Techniques, item 2: T9999 isn’t an ATT&CK technique. Take the id from the technique lookup.',
      'Rules of Engagement: “TBD” in ’rulesOfEngagement’ is a placeholder, not an answer.'
    ]);
    expect(Array.from(root.querySelectorAll('.checks li')).map(li => li.getAttribute('data-severity'))).toEqual(['stop', 'warning']);
  });

  it('says what holds the stage without the checks’ messages, and shows no checks when there are none', async () => {
    const fixture = await render({
      passes: false,
      findings: [
        { severity: 'stop', code: 'QUESTION_OPEN', message: "'fog' is not answered.", stage: 3, questionId: 'fog' },
        { severity: 'warning', code: 'EVENT_NO_TIME', message: 'Event E2 has no time.', stage: 3, questionId: 'keyEvents', item: 1 }
      ]
    });
    const root = fixture.nativeElement as HTMLElement;

    expect(root.querySelector('.gate .text')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('1 question open.');
    expect(root.querySelector('.checks .summary')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('1 warning Nothing is stopped.');
    expect((await render({ passes: true, findings: [] })).nativeElement.querySelector('.checks')).toBeNull();
  });
});
