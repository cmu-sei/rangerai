import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { ProposalView } from '../../../../core/models/builder.model';
import { BuilderApiService } from '../../../../core/services/builder-api.service';
import { ProposalCardComponent } from './proposal-card.component';

const proposal: ProposalView = {
  id: 4, questionId: 'headcount', before: '20 people', after: '32 people', reason: 'The planning email counts 32.', proposedBy: 'dev', status: 'pending',
  citations: [{ source: 12, name: 'Planning email', passage: 1, of: 1, quote: '32 attendees' }]
};

async function render(given: ProposalView) {
  const getPassage = vi.fn(() => of({ source: { id: 12, name: 'Planning email' }, passage: 1, of: 1, offset: 0, text: 'We have confirmed 32 attendees for the tabletop.' }));
  TestBed.configureTestingModule({ providers: [{ provide: BuilderApiService, useValue: { getPassage } }] });
  const fixture = TestBed.createComponent(ProposalCardComponent);
  fixture.componentRef.setInput('proposal', given);
  fixture.componentRef.setInput('scenarioId', 7);
  await fixture.whenStable();
  return { fixture, root: fixture.nativeElement as HTMLElement, getPassage };
}

describe('ProposalCardComponent', () => {
  it('shows what the proposal cites, and opens the passage before the owner decides', async () => {
    const { fixture, root, getPassage } = await render(proposal);

    const chip = root.querySelector<HTMLButtonElement>('button.sb-pill')!;
    expect(chip.textContent).toContain('Planning email');
    chip.click();
    await fixture.whenStable();

    expect(getPassage).toHaveBeenCalledWith(7, 12, 1);
    expect(root.querySelector('mark')?.textContent).toBe('32 attendees');
    expect(Array.from(root.querySelectorAll('.actions button')).map(b => b.textContent?.trim())).toEqual(['Discard', 'Apply']);
  });

  it('has no chips for a proposal that cites nothing', async () => {
    const { root } = await render({ ...proposal, citations: undefined });

    expect(root.querySelector('button.sb-pill')).toBeNull();
  });
});
