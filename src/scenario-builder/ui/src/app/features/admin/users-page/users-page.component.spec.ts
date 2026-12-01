import { signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { LocalUser } from '../../../core/models/builder.model';
import { AdminApiService } from '../../../core/services/admin-api.service';
import { MeService } from '../../../core/services/me.service';
import { UsersPageComponent } from './users-page.component';

const users: LocalUser[] = [
  { username: 'admin', roles: ['Administrator'], disabled: false, lockedOut: false, createdAt: '2026-11-30T10:00:00Z', lastSignInAt: null },
  { username: 'pat', displayName: 'Pat', roles: ['Content Developer'], disabled: false, lockedOut: true, createdAt: '2026-11-30T10:00:00Z' }
];

async function render() {
  const admin = {
    users: vi.fn(() => of(users)),
    createUser: vi.fn((u: { username: string }) => of({ ...users[1], username: u.username })),
    updateUser: vi.fn(() => of(users[1])),
    resetPassword: vi.fn(() => of(undefined))
  };
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: AdminApiService, useValue: admin },
      { provide: MeService, useValue: { me: signal({ user: 'admin', admin: true, mode: 'Local', roles: ['Administrator'], permissions: ['Administer', 'ManageUsers'] }) } }
    ]
  });
  const fixture = TestBed.createComponent(UsersPageComponent);
  await fixture.whenStable();
  return { fixture, admin, root: fixture.nativeElement as HTMLElement };
}

function type(root: HTMLElement, selector: string, value: string) {
  const input = root.querySelector<HTMLInputElement>(selector)!;
  input.value = value;
  input.dispatchEvent(new Event('input'));
}

const row = (root: HTMLElement, name: string) => [...root.querySelectorAll<HTMLElement>('.user')].find(u => u.textContent?.includes(name))!;
const press = (el: HTMLElement, label: string) => [...el.querySelectorAll<HTMLButtonElement>('button')].find(b => b.textContent?.trim() === label)!.click();

describe('UsersPageComponent', () => {
  it('lists users, saying who is locked out', async () => {
    const { root } = await render();
    expect(row(root, 'Pat').textContent).toContain('Locked out');
    expect(row(root, 'admin').textContent).toContain('never signed in');
  });

  it('adds a user with the roles ticked', async () => {
    const { fixture, root, admin } = await render();
    type(root, 'input[name="username"]', 'sam');
    type(root, 'input[name="password"]', 'sams-password');
    await fixture.whenStable();
    root.querySelector<HTMLButtonElement>('form.create button[type="submit"]')!.click();
    expect(admin.createUser).toHaveBeenCalledWith({ username: 'sam', password: 'sams-password', displayName: undefined, roles: ['Content Developer'] });
  });

  it('changes roles, disables, and sets a new password', async () => {
    const { fixture, root, admin } = await render();
    const pat = row(root, 'Pat');
    [...pat.querySelectorAll<HTMLInputElement>('input[type="checkbox"]')][2].click();
    expect(admin.updateUser).toHaveBeenCalledWith('pat', { roles: ['Content Developer', 'Range Operator'] });
    press(pat, 'Disable');
    expect(admin.updateUser).toHaveBeenCalledWith('pat', { disabled: true });
    press(pat, 'Set password');
    await fixture.whenStable();
    type(row(root, 'Pat'), 'input[type="password"]', 'a-new-password');
    await fixture.whenStable();
    press(row(root, 'Pat'), 'Set');
    expect(admin.resetPassword).toHaveBeenCalledWith('pat', 'a-new-password');
  });

  it('says why when the last Administrator would go', async () => {
    const { fixture, root, admin } = await render();
    admin.updateUser.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
      status: 409, error: { code: 'LAST_ADMINISTRATOR', message: 'That would leave no enabled Administrator.' }
    })));
    press(row(root, 'admin'), 'Disable');
    await fixture.whenStable();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain('no enabled Administrator');
  });
});
