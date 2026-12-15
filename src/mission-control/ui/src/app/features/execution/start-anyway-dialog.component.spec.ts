import { TestBed } from '@angular/core/testing';
import { ReadinessFinding } from '../../core/models/execution.model';
import { StartAnywayDialogComponent } from './start-anyway-dialog.component';

const stops: ReadinessFinding[] = [
  { code: 'ASSIGNMENT_PROPOSED', severity: 'stop', stage: 0, plannedEventId: 'pe-e3', message: '“Staff report locked files in chat” is proposed, not confirmed.' },
  { code: 'ASSIGNMENT_NEEDS_APPROVAL', severity: 'stop', stage: 0, plannedEventId: 'pe-e5', message: '“Ransom note” waits for approval in ghosts.' }
];

async function render(inputs: { busy?: boolean; error?: string } = {}) {
  const fixture = TestBed.createComponent(StartAnywayDialogComponent);
  fixture.componentRef.setInput('stops', stops);
  fixture.componentRef.setInput('busy', inputs.busy ?? false);
  fixture.componentRef.setInput('error', inputs.error ?? null);
  const started: string[] = [];
  const closed = vi.fn();
  fixture.componentInstance.start.subscribe(r => started.push(r));
  fixture.componentInstance.closed.subscribe(closed);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  const button = (label: string) => Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find(b => b.textContent?.trim() === label)!;
  const type = async (value: string) => {
    const field = root.querySelector<HTMLTextAreaElement>('textarea[name="reason"]')!;
    field.value = value;
    field.dispatchEvent(new Event('input'));
    await fixture.whenStable();
  };
  return { fixture, root, started, closed, button, type };
}

describe('StartAnywayDialogComponent', () => {
  it('lists what isn’t ready and asks why the person starts anyway', async () => {
    const { root } = await render();

    expect(root.querySelector('h2')?.textContent?.trim()).toBe('Start anyway?');
    expect(Array.from(root.querySelectorAll('.sb-checks li')).map(li => li.textContent?.trim())).toEqual(stops.map(s => s.message));
    expect(root.querySelector('label')?.textContent).toContain('Your reason is kept in the execution’s record.');
  });

  it('won’t start without a reason, and a blank one is none', async () => {
    const { button, type, started } = await render();

    expect(button('Start anyway').disabled).toBe(true);
    await type('   ');
    expect(button('Start anyway').disabled).toBe(true);
    button('Start anyway').click();
    expect(started).toEqual([]);
  });

  it('starts with the reason, trimmed', async () => {
    const { button, type, started } = await render();

    await type('  The NPC emails are optional today. ');
    expect(button('Start anyway').disabled).toBe(false);
    button('Start anyway').click();

    expect(started).toEqual(['The NPC emails are optional today.']);
  });

  it('shows why the API refused, and stays open while it is asked', async () => {
    const { root, button, closed } = await render({ busy: true, error: 'Starting anyway needs a reason: say why in a sentence.' });

    expect(root.querySelector('[role="alert"]')?.textContent?.trim()).toBe('Starting anyway needs a reason: say why in a sentence.');
    button('Cancel').click();
    expect(closed).not.toHaveBeenCalled();
  });

  it('closes on Cancel', async () => {
    const { button, closed } = await render();

    button('Cancel').click();

    expect(closed).toHaveBeenCalledTimes(1);
  });
});
