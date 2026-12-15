import { TestBed } from '@angular/core/testing';
import { AssignmentView } from '../../core/models/execution.model';
import { AssignmentComponent } from './assignment.component';

async function render(assignment: AssignmentView, canConfirm = true) {
  const fixture = TestBed.createComponent(AssignmentComponent);
  fixture.componentRef.setInput('assignment', assignment);
  fixture.componentRef.setInput('canConfirm', canConfirm);
  await fixture.whenStable();
  const root = fixture.nativeElement as HTMLElement;
  return { root, text: root.textContent?.replace(/\s+/g, ' ').trim() ?? '' };
}

describe('AssignmentComponent', () => {
  it('offers Confirm for what an app proposed', async () => {
    const { root, text } = await render({ id: 'a', by: 'ghosts', how: 'Chat message workflow', reference: 'chat', state: 'proposed', standing: 'proposed' });

    expect(text).toContain('GHOSTS matched this event to: Chat message workflow.');
    expect(root.querySelector('button')?.textContent?.trim()).toBe('Confirm');
  });

  it('says a draft is approved in the app that drafted it', async () => {
    const { root, text } = await render({ id: 'a', by: 'ghosts', how: 'Draft workflow “Drop a ransom note”', reference: 'draft-1', state: 'needsApproval', standing: 'stated' });

    expect(text).toContain('so it drafted something new: Draft workflow “Drop a ransom note”. A person approves it in GHOSTS before it can run.');
    expect(root.querySelector('button')).toBeNull();
    expect(root.querySelector('.sb-pill')!.classList).toContain('agent');
  });

  it('says in the app’s own words why it will not carry the event out, whichever app it is, when nothing was drafted', async () => {
    const how = 'Not scheduled: this event has no time, and Steamfitter carries out an event only at its time. Give it a time and Steamfitter will schedule it.';
    const { root, text } = await render({ id: 'a', by: 'steamfitter', how, state: 'needsApproval', standing: 'stated' });

    expect(root.querySelector('.sb-pill')?.textContent?.trim()).toBe('Steamfitter');
    expect(root.querySelector('p')?.textContent?.replace(/\s+/g, ' ').trim()).toBe(`Steamfitter will not carry this event out as things stand. It says: ${how}`);
    expect(text).not.toContain('drafted');
    expect(text).not.toContain('approves');
    expect(root.querySelector('button')).toBeNull();
    // Amber, a status; not violet, which is for what was proposed or drafted.
    expect(root.querySelector('.sb-pill')!.classList).toContain('warn');
    expect(root.querySelector('.sb-pill')!.classList).not.toContain('agent');
  });
});
