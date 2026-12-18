import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of } from 'rxjs';
import { BuilderApiService } from '../../../../core/services/builder-api.service';
import { AnsweredView, AnswerValue, PeopleAnswer, ScenarioTypeQuestion } from '../../../../core/models/builder.model';
import { QuestionRowComponent } from './question-row.component';

const audience: ScenarioTypeQuestion = {
  id: 'audienceType', label: 'Civilian or military', text: 'Civilian or military audience?', why: 'Sets vocabulary.', recommended: 'Civilian',
  answer: 'choice', options: ['Civilian', 'Military', 'Mixed'], path: '/engagement/audienceType'
};
const objectives: ScenarioTypeQuestion = {
  id: 'objectives', text: 'What should teams practise?', why: 'IDs.', answer: 'list', path: '/objectives'
};

function answer(overrides: Partial<AnsweredView>): AnsweredView {
  return { id: 'audienceType', stage: 0, value: 'Civilian', who: 'stated', by: 'dev', via: 'person', time: '2026-10-29T12:00:00Z', ...overrides };
}

async function render(question: ScenarioTypeQuestion, given?: AnsweredView): Promise<{ fixture: ComponentFixture<QuestionRowComponent>; saved: AnswerValue[] }> {
  const fixture = TestBed.createComponent(QuestionRowComponent);
  fixture.componentRef.setInput('question', question);
  fixture.componentRef.setInput('answer', given);
  const saved: AnswerValue[] = [];
  fixture.componentInstance.save.subscribe(v => saved.push(v));
  await fixture.whenStable();
  return { fixture, saved };
}

function el<T extends HTMLElement>(fixture: ComponentFixture<unknown>, selector: string): T {
  return (fixture.nativeElement as HTMLElement).querySelector(selector) as T;
}

describe('QuestionRowComponent', () => {
  it('names the question by its short label, with the full question beneath', async () => {
    const { fixture } = await render(audience);

    expect(el(fixture, '.label').textContent?.trim()).toBe('Civilian or military');
    expect(el(fixture, '.question').textContent?.trim()).toBe('Civilian or military audience?');
  });

  it('falls back to the id, spaced out, when a question has no label', async () => {
    const { fixture } = await render(objectives);

    expect(el(fixture, '.label').textContent?.trim()).toBe('Objectives');
  });

  it('offers the recommended answer as one click while editing', async () => {
    const { fixture, saved } = await render(audience);
    el<HTMLButtonElement>(fixture, 'button.edit').click();
    await fixture.whenStable();

    el<HTMLButtonElement>(fixture, 'button.use-recommended').click();

    expect(saved).toEqual(['Civilian']);
  });

  it('shows "open" for a question with no answer', async () => {
    const { fixture } = await render(audience);

    expect(el(fixture, '.status').textContent?.trim()).toBe('open');
  });

  it('shows "proposed by agent" for an agent-proposed answer', async () => {
    const { fixture } = await render(audience, answer({ who: 'proposed', via: 'agent', reason: 'Most likely.' }));

    expect(el(fixture, '.status').textContent?.trim()).toBe('proposed by agent');
    expect(el(fixture, '.reason').textContent).toContain('Most likely.');
  });

  it('shows "answered" for a stated answer, with who gave it', async () => {
    const { fixture } = await render(audience, answer({}));

    expect(el(fixture, '.status').textContent?.trim()).toBe('answered');
    expect(el(fixture, '.meta').textContent).toContain('dev');
  });

  it('saves a choice through the select', async () => {
    const { fixture, saved } = await render(audience, answer({}));
    el<HTMLButtonElement>(fixture, 'button.edit').click();
    await fixture.whenStable();

    const select = el<HTMLSelectElement>(fixture, 'select');
    select.value = 'Mixed';
    select.dispatchEvent(new Event('change'));
    el<HTMLButtonElement>(fixture, 'button.save').click();

    expect(saved).toEqual(['Mixed']);
  });

  it('opens the choice editor on the current answer, even when it is not the first option', async () => {
    const { fixture, saved } = await render(audience, answer({ value: 'Mixed' }));
    el<HTMLButtonElement>(fixture, 'button.edit').click();
    await fixture.whenStable();

    expect(el<HTMLSelectElement>(fixture, 'select').value).toBe('Mixed');
    el<HTMLButtonElement>(fixture, 'button.save').click();
    expect(saved).toEqual(['Mixed']);
  });

  it('can pick the first option when another one is the answer', async () => {
    const { fixture, saved } = await render(audience, answer({ value: 'Mixed' }));
    el<HTMLButtonElement>(fixture, 'button.edit').click();
    await fixture.whenStable();

    const select = el<HTMLSelectElement>(fixture, 'select');
    select.value = 'Civilian';
    select.dispatchEvent(new Event('change'));
    el<HTMLButtonElement>(fixture, 'button.save').click();

    expect(saved).toEqual(['Civilian']);
  });

  it('edits a list one item per line, dropping blank lines', async () => {
    const { fixture, saved } = await render(objectives);
    el<HTMLButtonElement>(fixture, 'button.edit').click();
    await fixture.whenStable();

    const area = el<HTMLTextAreaElement>(fixture, 'textarea');
    area.value = 'Assess under uncertainty\n\n  Decide who leads ';
    area.dispatchEvent(new Event('input'));
    el<HTMLButtonElement>(fixture, 'button.save').click();

    expect(saved).toEqual([['Assess under uncertainty', 'Decide who leads']]);
  });

  it('offers no edit when the stage is not open', async () => {
    const { fixture } = await render(audience);
    fixture.componentRef.setInput('editable', false);
    await fixture.whenStable();

    expect(el(fixture, 'button.edit')).toBeNull();
  });

  it('keeps the why a click away while not editing', async () => {
    const { fixture } = await render(audience);
    const toggle = el<HTMLButtonElement>(fixture, 'button.why-toggle');
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(el(fixture, '.why-text')).toBeNull();

    toggle.click();
    await fixture.whenStable();

    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(el(fixture, '.why-text').textContent?.trim()).toBe('Sets vocabulary.');
  });

  it('shows the timeline with each event’s time, and hands its editing to the Timeline page', async () => {
    TestBed.configureTestingModule({ providers: [provideRouter([{ path: 'scenarios/:id/questions', children: [] }])] });
    const keyEvents: ScenarioTypeQuestion = { id: 'keyEvents', label: 'Key Events', text: 'What happens, and when?', why: 'The timeline.', answer: 'events', path: '/scenario/keyEvents' };
    const { fixture, saved } = await render(keyEvents, answer({
      id: 'keyEvents', value: [{ id: 'E1', title: 'Phishing email', offset: '00:05:00' }, 'Kickoff call']
    }));

    const items = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.items.events li')).map(li => li.textContent?.replace(/\s+/g, ' ').trim());
    expect(items).toEqual(['00:05Phishing email', 'Kickoff call']);
    expect(el(fixture, 'button.edit')).toBeNull();
    const link = el<HTMLAnchorElement>(fixture, 'a.timeline-link');
    expect(link.textContent?.trim()).toBe('Open the timeline');
    expect(link.getAttribute('href')).toContain('timeline');
    expect(saved).toEqual([]);
  });

  describe('a people answer', () => {
    const people: ScenarioTypeQuestion = { id: 'personas', label: 'Simulated Users', text: 'Who is on the network?', why: 'NPCs.', answer: 'people', path: '/network/people' };
    const stored = {
      groups: [{ id: 'pool-office-staff', name: 'Office staff', count: 4, role: 'Office worker', organization: 'KBWA' }],
      named: [{ id: 'persona-dana-whitlock', name: 'Dana Whitlock', role: 'Plant operator', group: 'pool-office-staff' }, { id: 'persona-priya-raman', name: 'Priya Raman' }]
    };
    const cells = (fixture: ComponentFixture<unknown>, table: string) =>
      Array.from((fixture.nativeElement as HTMLElement).querySelectorAll(`table.${table} tbody tr`))
        .map(tr => Array.from(tr.querySelectorAll('td')).map(td => td.textContent?.replace(/\s+/g, ' ').trim()));
    const type = (input: HTMLInputElement | HTMLSelectElement, value: string, event = 'input') => {
      input.value = value;
      input.dispatchEvent(new Event(event));
    };

    it('shows the groups with how many people, the named people with their group, and the total', async () => {
      const { fixture } = await render(people, answer({ id: 'personas', value: stored }));

      expect(cells(fixture, 'groups')).toEqual([['4', 'Office staff', 'Office worker', 'KBWA', '1 of 4 named: Dana Whitlock']]);
      expect(cells(fixture, 'named')).toEqual([['Dana Whitlock', 'Plant operator', '', 'Office staff', ''], ['Priya Raman', '', '', 'None', '']]);
      expect(el(fixture, '.total').textContent?.replace(/\s+/g, ' ').trim()).toBe('5 simulated users: 4 in groups, 1 named on their own.');
      expect(el(fixture, '.row').classList).toContain('people');
    });

    it('saves the groups and people as edited, without the rows left empty', async () => {
      const { fixture, saved } = await render(people, answer({ id: 'personas', value: stored }));
      el<HTMLButtonElement>(fixture, 'button.edit').click();
      await fixture.whenStable();

      type(el<HTMLInputElement>(fixture, 'table.groups td.count input'), '6', 'change');
      el<HTMLButtonElement>(fixture, 'button.add-group').click();
      await fixture.whenStable();
      const names = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll<HTMLInputElement>('input.group-name'));
      type(names[1], 'Guards');
      el<HTMLButtonElement>(fixture, 'button.add-person').click();
      await fixture.whenStable();
      el<HTMLButtonElement>(fixture, 'button.save').click();

      expect(saved).toEqual([{
        groups: [{ ...stored.groups[0], count: 6 }, { id: expect.stringMatching(/^pool-[0-9a-f]{10}$/), name: 'Guards', count: 1 }],
        named: stored.named
      }]);
    });

    it('keeps a new group’s members through a rename, and waits for a name before saving a row that says something', async () => {
      const { fixture, saved } = await render(people, answer({ id: 'personas', value: { groups: [], named: [{ id: 'persona-priya-raman', name: 'Priya Raman' }] } }));
      const root = fixture.nativeElement as HTMLElement;
      el<HTMLButtonElement>(fixture, 'button.edit').click();
      await fixture.whenStable();
      el<HTMLButtonElement>(fixture, 'button.add-group').click();
      await fixture.whenStable();
      type(el<HTMLInputElement>(fixture, 'input.group-name'), 'Guards');
      await fixture.whenStable();
      const select = root.querySelector<HTMLSelectElement>('table.named select')!;
      type(select, Array.from(select.options).find(o => o.textContent?.trim() === 'Guards')!.value, 'change');
      await fixture.whenStable();

      // Cleared: the group has a member and no name, so nothing is saved and the editor says why.
      type(el<HTMLInputElement>(fixture, 'input.group-name'), '');
      await fixture.whenStable();
      el<HTMLButtonElement>(fixture, 'button.save').click();
      expect(saved).toEqual([]);
      expect(el(fixture, '.unnamed').textContent).toContain('Give every group and person a name');

      // Named again, Priya is still one of it; its id doesn't say its name.
      type(el<HTMLInputElement>(fixture, 'input.group-name'), 'Back office');
      await fixture.whenStable();
      el<HTMLButtonElement>(fixture, 'button.save').click();
      const value = saved[0] as PeopleAnswer;
      expect(value.groups).toEqual([{ id: expect.stringMatching(/^pool-[0-9a-f]{10}$/), name: 'Back office', count: 1 }]);
      expect(value.named).toEqual([{ id: 'persona-priya-raman', name: 'Priya Raman', group: value.groups[0].id }]);
    });

    it('keeps the edit on screen when the stored answer changes meanwhile, so what is saved is what is shown', async () => {
      const { fixture, saved } = await render(people, answer({ id: 'personas', value: stored }));
      el<HTMLButtonElement>(fixture, 'button.edit').click();
      await fixture.whenStable();
      type(el<HTMLInputElement>(fixture, 'table.groups td.count input'), '6', 'change');

      // The assistant adds a group while the row is open.
      fixture.componentRef.setInput('answer', answer({ id: 'personas', value: { ...stored, groups: [...stored.groups, { id: 'pool-guards', name: 'Guards', count: 2 }] } }));
      await fixture.whenStable();

      expect(el<HTMLInputElement>(fixture, 'table.groups td.count input').value).toBe('6');
      expect((fixture.nativeElement as HTMLElement).querySelectorAll('input.group-name').length).toBe(1);
      el<HTMLButtonElement>(fixture, 'button.save').click();
      expect(saved).toEqual([{ groups: [{ ...stored.groups[0], count: 6 }], named: stored.named }]);
    });

    it('says a group is short of its named members while it is edited', async () => {
      const { fixture } = await render(people, answer({ id: 'personas', value: { groups: [{ id: 'g', name: 'Operators', count: 1 }], named: [{ name: 'Dana', group: 'g' }, { name: 'Sam', group: 'g' }] } }));
      el<HTMLButtonElement>(fixture, 'button.edit').click();
      await fixture.whenStable();

      expect(el(fixture, '.short').textContent?.replace(/\s+/g, ' ').trim()).toBe('Operators has 1 person and 2 named members. Raise its count to 2 or move one out.');
    });

    it('shows an older scenario’s sentence as making no NPCs, and drops it when the groups cover it', async () => {
      const { fixture, saved } = await render(people, answer({ id: 'personas', value: { groups: [], named: stored.named, unstructured: 'Four office staff.' } }));

      expect(el(fixture, '.sentence').textContent).toContain('no NPCs are made for it');
      expect(el(fixture, '.sentence q').textContent).toBe('Four office staff.');

      el<HTMLButtonElement>(fixture, 'button.edit').click();
      await fixture.whenStable();
      el<HTMLButtonElement>(fixture, 'button.add-group').click();
      await fixture.whenStable();
      type(el<HTMLInputElement>(fixture, 'input.group-name'), 'Office staff');
      type(el<HTMLInputElement>(fixture, 'table.groups td.count input'), '4', 'change');
      el<HTMLButtonElement>(fixture, 'button.clear-sentence').click();
      await fixture.whenStable();
      el<HTMLButtonElement>(fixture, 'button.save').click();

      expect(saved).toEqual([{ groups: [{ id: expect.stringMatching(/^pool-[0-9a-f]{10}$/), name: 'Office staff', count: 4 }], named: stored.named }]);
    });
  });

  it('shows a question that doesn’t apply as that, with the reason, not as a value', async () => {
    const { fixture } = await render(objectives, answer({ id: 'objectives', value: null as unknown as AnswerValue, notApplicable: true, reason: 'A drill with one fixed goal.' }));

    expect(el(fixture, '.not-applicable').textContent?.trim()).toBe('Doesn’t apply');
    expect(el(fixture, '.reason').textContent?.trim()).toBe('A drill with one fixed goal.');
    expect(el(fixture, '.items')).toBeNull();
    expect(el(fixture, '.row').getAttribute('data-status')).toBe('answered');
  });

  it('records that a question doesn’t apply only with a reason', async () => {
    const { fixture, saved } = await render(objectives);
    const reasons: string[] = [];
    fixture.componentInstance.notApplicable.subscribe(r => reasons.push(r));

    el<HTMLButtonElement>(fixture, 'button.edit').click();
    await fixture.whenStable();
    el<HTMLButtonElement>(fixture, 'button.doesnt-apply').click();
    await fixture.whenStable();
    const save = el<HTMLButtonElement>(fixture, 'button.save-not-applicable');
    expect(save.disabled).toBe(true);

    const area = el<HTMLTextAreaElement>(fixture, 'textarea.reason-field');
    area.value = ' A drill with one fixed goal. ';
    area.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    save.click();

    expect(reasons).toEqual(['A drill with one fixed goal.']);
    expect(saved).toEqual([]);
  });

  it('lists what the checks found in the answer, each with what to do', async () => {
    const { fixture } = await render(objectives, answer({ id: 'objectives', value: ['T1566 Phishing', 'T9999 Made Up'] }));
    fixture.componentRef.setInput('findings', [
      { severity: 'stop', code: 'ATTACK_UNKNOWN_TECHNIQUE', message: 'T9999 isn’t an ATT&CK technique.', stage: 2, questionId: 'objectives', item: 1, hint: 'Take the id from the technique lookup.' },
      { severity: 'warning', code: 'OBJECTIVE_UNSERVED', message: 'No event serves objective O1.', stage: 2, questionId: 'objectives' }
    ]);
    await fixture.whenStable();

    const findings = Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('.finding'));
    expect(findings.map(f => f.getAttribute('data-severity'))).toEqual(['stop', 'warning']);
    expect(findings[0].textContent?.replace(/\s+/g, ' ').trim()).toBe('Stop: Item 2: T9999 isn’t an ATT&CK technique. Take the id from the technique lookup.');
    expect(findings[1].textContent?.replace(/\s+/g, ' ').trim()).toBe('Warning: No event serves objective O1.');
  });

  it('cited answer shows a chip, which opens the passage', async () => {
    const getPassage = vi.fn(() => of({ source: { id: 12, name: 'Incident report' }, passage: 3, of: 7, offset: 2400, page: 2, text: 'There the generator failed at 02:10.' }));
    TestBed.configureTestingModule({ providers: [{ provide: BuilderApiService, useValue: { getPassage } }] });
    const cited = answer({ who: 'proposed', via: 'agent', reason: 'It is what happened.', citations: [{ source: 12, name: 'Incident report', passage: 3, of: 7, page: 2, quote: 'generator failed' }] });
    const fixture = TestBed.createComponent(QuestionRowComponent);
    fixture.componentRef.setInput('question', audience);
    fixture.componentRef.setInput('answer', cited);
    fixture.componentRef.setInput('scenarioId', 7);
    await fixture.whenStable();

    const chip = el<HTMLButtonElement>(fixture, 'app-citations button.sb-pill');
    expect(chip.textContent).toContain('Incident report');
    expect(chip.textContent).toContain('page 2');
    chip.click();
    await fixture.whenStable();

    expect(getPassage).toHaveBeenCalledWith(7, 12, 3);
    expect(el(fixture, 'app-citations mark').textContent).toBe('generator failed');
  });

  it('an answer that cites nothing has no chips', async () => {
    const { fixture } = await render(audience, answer({}));

    expect(el(fixture, 'app-citations')).toBeNull();
  });
});
