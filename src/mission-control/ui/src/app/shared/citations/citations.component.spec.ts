import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { Citation, PassageView } from '../../core/models/builder.model';
import { BuilderApiService } from '../../core/services/builder-api.service';
import { CitationsComponent, quoteIn } from './citations.component';

const report: Citation = { source: 12, name: 'Incident report', passage: 3, of: 7, offset: 2400, page: 2, quote: 'the generator failed at 02:10' };
const passage: PassageView = {
  source: { id: 12, name: 'Incident report' }, passage: 3, of: 7, offset: 2400, page: 2,
  text: 'The storm reached the harbor at 01:40.\n\nAt the substation the generator\nfailed at 02:10, and the transfer switch stayed in manual.'
};

async function render(citations: Citation[], getPassage = vi.fn(() => of(passage))) {
  TestBed.configureTestingModule({ providers: [{ provide: BuilderApiService, useValue: { getPassage } }] });
  const fixture = TestBed.createComponent(CitationsComponent);
  fixture.componentRef.setInput('citations', citations);
  fixture.componentRef.setInput('scenarioId', 7);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const chips = () => Array.from(root.querySelectorAll<HTMLButtonElement>('button.sb-pill'));
  const open = async (index: number) => {
    chips()[index].click();
    await fixture.whenStable();
  };
  return { fixture, root, chips, open, getPassage };
}

const words = (text: string | null | undefined) => (text ?? '').replace(/\s+/g, ' ').trim();

describe('CitationsComponent', () => {
  it('shows a chip for each citation, with its source and its page or heading', async () => {
    const { root, chips } = await render([report, { source: 13, name: 'Review.docx', passage: 1, of: 2, heading: 'Root cause' }, { source: 14, name: 'Notes', passage: 1, of: 1 }]);

    expect(chips().map(c => words(c.textContent))).toEqual(['Incident reportpage 2', 'Review.docxRoot cause', 'Notes']);
    expect(chips().every(c => c.getAttribute('aria-expanded') === 'false')).toBe(true);
    expect(root.querySelector('.passage')).toBeNull();
  });

  it('shows nothing for an answer that cites nothing', async () => {
    const { root } = await render([]);

    expect(root.textContent?.trim()).toBe('');
  });

  it('opening a chip shows the passage with the quote marked', async () => {
    const { root, chips, open, getPassage } = await render([report]);

    await open(0);

    expect(getPassage).toHaveBeenCalledWith(7, 12, 3);
    expect(chips()[0].getAttribute('aria-expanded')).toBe('true');
    expect(words(root.querySelector('.where')?.textContent)).toBe('Incident report, page 2, passage 3 of 7');
    expect(root.querySelector('blockquote')?.textContent).toBe(passage.text);
    // The quote is found across the passage's own line break.
    expect(root.querySelector('mark')?.textContent).toBe('the generator\nfailed at 02:10');
  });

  it('closes on a second click, and reads the passage again the next time', async () => {
    const { root, open, getPassage } = await render([report]);

    await open(0);
    await open(0);

    expect(root.querySelector('.passage')).toBeNull();
    await open(0);
    expect(getPassage).toHaveBeenCalledTimes(2);
  });

  it('shows the whole passage, unmarked, for a citation without a quote', async () => {
    const { root, open } = await render([{ ...report, quote: undefined }]);

    await open(0);

    expect(root.querySelector('blockquote')?.textContent).toBe(passage.text);
    expect(root.querySelector('mark')).toBeNull();
  });

  it('removed source chip says removed, and opens to the quote without asking for the passage', async () => {
    const { root, chips, open, getPassage } = await render([{ ...report, removed: true }]);

    expect(words(chips()[0].textContent)).toBe('Incident reportpage 2removed');
    expect(chips()[0].classList.contains('warn')).toBe(true);
    await open(0);

    expect(getPassage).not.toHaveBeenCalled();
    expect(root.querySelector('.note')?.textContent).toContain('was removed from the scenario');
    expect(root.querySelector('mark')?.textContent).toBe('the generator failed at 02:10');
  });

  it('says why when the passage can’t be read', async () => {
    const refused = new HttpErrorResponse({ status: 404, error: { code: 'CITATION_UNKNOWN', message: 'Scenario 7 has no source 12. It may have been removed.' } });
    const { root, open } = await render([report], vi.fn(() => throwError(() => refused)));

    await open(0);

    expect(root.querySelector('.note')?.textContent).toContain('It may have been removed.');
    expect(root.querySelector('blockquote')).toBeNull();
  });

  it('finds a quote whatever its whitespace, and takes its marks as text', () => {
    expect(quoteIn('Cost (a+b)* is $5 today.', 'Cost (a+b)*  is $5')).toEqual({ before: '', quote: 'Cost (a+b)* is $5', after: ' today.' });
    expect(quoteIn('The generator failed.', 'the switch')).toBeNull();
    expect(quoteIn('The generator failed.', undefined)).toBeNull();
  });
});
