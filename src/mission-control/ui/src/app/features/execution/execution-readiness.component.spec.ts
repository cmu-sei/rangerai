import { TestBed } from '@angular/core/testing';
import { ReadinessFinding } from '../../core/models/execution.model';
import { ExecutionReadinessComponent } from './execution-readiness.component';

const finding = (code: string, severity: string, plannedEventId: string | undefined, message: string, hint?: string): ReadinessFinding =>
  ({ code, severity, message, stage: 0, plannedEventId, hint });
const proposed = finding('ASSIGNMENT_PROPOSED', 'stop', 'pe-e3', '“Staff report locked files in chat” is proposed, not confirmed.', 'Open the event and press Confirm: it is one click.');
const refused = finding('ASSIGNMENT_NOT_SCHEDULED', 'stop', 'pe-e5', 'ghosts will not carry out “The CISO calls” as things stand. It says: Not scheduled: this event has no time.');
const uncarried = finding('EVENT_UNCARRIED', 'warning', 'pe-e4', '“Backup server goes offline” has nobody to carry it out.');

async function render(findings: ReadinessFinding[]) {
  const fixture = TestBed.createComponent(ExecutionReadinessComponent);
  fixture.componentRef.setInput('findings', findings);
  const opened: string[] = [];
  fixture.componentInstance.open.subscribe(id => opened.push(id));
  await fixture.whenStable();
  return { root: fixture.nativeElement as HTMLElement, opened };
}

const text = (el: Element | null | undefined) => el?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
/** Each finding as its tone and its words: the message, then the hint under it. */
const items = (root: HTMLElement, label: string) =>
  Array.from(root.querySelectorAll(`ul[aria-label="${label}"] li`))
    .map(li => [li.getAttribute('data-tone'), [text(li.querySelector('[data-code]')), text(li.querySelector('small'))].filter(Boolean).join(' ')]);

describe('ExecutionReadinessComponent', () => {
  it('lists what stops the start first, each with what to do, then what is only worth knowing', async () => {
    const { root } = await render([proposed, refused, uncarried]);

    expect(text(root.querySelector('h2'))).toBe('Before you start');
    expect(text(root.querySelector('[data-testid="readiness-summary"]'))).toBe('2 things stop the start. Settle each, or start anyway and say why.');
    expect(items(root, 'Stops the start')).toEqual([
      ['bad', '“Staff report locked files in chat” is proposed, not confirmed. Open the event and press Confirm: it is one click.'],
      ['bad', 'ghosts will not carry out “The CISO calls” as things stand. It says: Not scheduled: this event has no time.']
    ]);
    expect(text(root.querySelector('summary'))).toBe('1 to know about');
    expect(items(root, 'To know about')).toEqual([['warn', '“Backup server goes offline” has nobody to carry it out.']]);
    expect(root.querySelector('details')!.open).toBe(true);
  });

  it('opens a finding’s event', async () => {
    const { root, opened } = await render([proposed, uncarried]);

    root.querySelector<HTMLButtonElement>('button[data-code="ASSIGNMENT_PROPOSED"]')!.click();
    root.querySelector<HTMLButtonElement>('button[data-code="EVENT_UNCARRIED"]')!.click();

    expect(opened).toEqual(['pe-e3', 'pe-e4']);
  });

  it('says nothing stops the start when there are only warnings, and keeps a long list of them closed', async () => {
    const many = Array.from({ length: 6 }, (_, i) => finding('EVENT_UNCARRIED', 'warning', `pe-e${i}`, `Event ${i} has nobody to carry it out.`));
    const { root } = await render(many);

    expect(text(root.querySelector('[data-testid="readiness-summary"]'))).toBe('Nothing stops the start.');
    expect(root.querySelector('ul[aria-label="Stops the start"]')).toBeNull();
    expect(text(root.querySelector('summary'))).toBe('6 to know about');
    expect(root.querySelector('details')!.open).toBe(false);
  });

  it('shows what is found on events the person can’t see as a line, with nothing to open', async () => {
    const { root } = await render([finding('EVENTS_NOT_SHOWN', 'stop', undefined, '1 event you can’t see isn’t ready.', 'A designer of the scenario can see and settle them.')]);

    expect(root.querySelector('button')).toBeNull();
    expect(items(root, 'Stops the start')).toEqual([['bad', '1 event you can’t see isn’t ready. A designer of the scenario can see and settle them.']]);
    expect(text(root.querySelector('[data-testid="readiness-summary"]'))).toBe('1 thing stops the start. Settle it, or start anyway and say why.');
  });
});
