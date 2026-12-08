import { signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { Me, Member, MembershipRole } from '../../../core/models/builder.model';
import { BuilderApiService } from '../../../core/services/builder-api.service';
import { MeService } from '../../../core/services/me.service';
import { WorkspaceStore } from '../workspace.store';
import { MembersPageComponent } from './members-page.component';

const members: Member[] = [{ username: 'lee', role: 'Owner' }, { username: 'pat', role: 'Editor' }];

async function render(role: MembershipRole | null, me: Me = { user: 'lee', admin: false, roles: [], permissions: [] }) {
  const api = {
    getMembers: vi.fn(() => of(members)),
    putMember: vi.fn((_: number, username: string, r: MembershipRole) => of({ username, role: r })),
    removeMember: vi.fn(() => of(undefined))
  };
  const store = { scenarioId: signal(7), yourRole: signal(role), refresh: vi.fn() };
  TestBed.configureTestingModule({
    providers: [
      { provide: BuilderApiService, useValue: api },
      { provide: WorkspaceStore, useValue: store },
      { provide: MeService, useValue: { me: signal(me) } }
    ]
  });
  const fixture = TestBed.createComponent(MembersPageComponent);
  await fixture.whenStable();
  return { fixture, api, store, root: fixture.nativeElement as HTMLElement };
}

describe('MembersPageComponent', () => {
  it('lets an owner add, change and remove members', async () => {
    const { fixture, root, api } = await render('Owner');
    const input = root.querySelector<HTMLInputElement>('input[name="username"]')!;
    input.value = 'sam';
    input.dispatchEvent(new Event('input'));
    const select = root.querySelector<HTMLSelectElement>('select[name="role"]')!;
    select.value = 'Deployer';
    select.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    root.querySelector<HTMLButtonElement>('form.add button[type="submit"]')!.click();
    expect(api.putMember).toHaveBeenCalledWith(7, 'sam', 'Deployer');

    const pat = root.querySelector<HTMLSelectElement>('select[aria-label="Role of pat"]')!;
    pat.value = 'Participant';
    pat.dispatchEvent(new Event('change'));
    expect(api.putMember).toHaveBeenCalledWith(7, 'pat', 'Participant');

    root.querySelector<HTMLButtonElement>('button[aria-label="Remove pat"]')!.click();
    expect(api.removeMember).toHaveBeenCalledWith(7, 'pat');
  });

  it('shows the members, not the controls, to anyone else', async () => {
    const { root } = await render('Editor', { user: 'pat', admin: false, roles: [], permissions: [] });
    expect(root.querySelector('form.add')).toBeNull();
    expect(root.querySelector('select')).toBeNull();
    expect([...root.querySelectorAll('.pill')].map(p => p.textContent)).toEqual(['Owner', 'Editor']);
  });

  it("says what the API says when a change can't be made, such as the last owner stepping down", async () => {
    const { fixture, root, api } = await render('Owner');
    api.putMember.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
      status: 409, error: { code: 'LAST_OWNER', message: 'Every scenario keeps at least one owner.' }
    })));
    const lee = root.querySelector<HTMLSelectElement>('select[aria-label="Role of lee"]')!;
    lee.value = 'Editor';
    lee.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain('at least one owner');
  });
});
