import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { ChronicleApiService } from '../../core/chronicle-api.service';
import { LocalUser } from '../../core/chronicle.model';
import { UsersComponent } from './users.component';

const admin: LocalUser = { username: 'admin', roles: ['Administrator'], disabled: false, lockedOut: false, createdAt: '2026-11-30T00:00:00Z' };
const kim: LocalUser = { username: 'kim', roles: [], disabled: false, lockedOut: true, createdAt: '2026-11-30T00:00:00Z' };

async function render(overrides: Partial<Record<string, unknown>> = {}) {
  const api = {
    users: vi.fn(() => of([admin, kim])),
    addUser: vi.fn(() => of({ ...kim, username: 'jo' })),
    updateUser: vi.fn(() => of(kim)),
    resetPassword: vi.fn(() => of(undefined)),
    ...overrides
  };
  TestBed.configureTestingModule({ providers: [{ provide: ChronicleApiService, useValue: api }] });
  const fixture = TestBed.createComponent(UsersComponent);
  await fixture.whenStable();
  return { fixture, root: fixture.nativeElement as HTMLElement, api, component: fixture.componentInstance };
}

describe('UsersComponent', () => {
  it('lists users with their roles and whether they are locked out', async () => {
    const { root } = await render();
    expect(root.querySelector('[data-user="kim"]')!.textContent).toContain('Locked out');
    const adminBox = Array.from(root.querySelectorAll<HTMLLabelElement>('[data-user="admin"] .role')).find(l => l.textContent?.includes('Administrator'))!;
    expect(adminBox.querySelector('input')!.checked).toBe(true);
  });

  it('gives a role, disables, and sets a password', async () => {
    const { fixture, root, api, component } = await render();
    const box = Array.from(root.querySelectorAll<HTMLLabelElement>('[data-user="kim"] .role')).find(l => l.textContent?.includes('Range Operator'))!;
    box.querySelector('input')!.click();
    expect(api.updateUser).toHaveBeenCalledWith('kim', { roles: ['Range Operator'] });

    const [disable, reset] = Array.from(root.querySelectorAll<HTMLButtonElement>('[data-user="kim"] .actions button'));
    disable.click();
    expect(api.updateUser).toHaveBeenCalledWith('kim', { disabled: true });

    component.ask = () => 'a-new-password';
    reset.click();
    await fixture.whenStable();
    expect(api.resetPassword).toHaveBeenCalledWith('kim', 'a-new-password');
  });

  it('says so when a change would leave no Administrator', async () => {
    const refusal = new HttpErrorResponse({
      status: 409,
      error: { code: 'LAST_ADMINISTRATOR', detail: 'That would leave no enabled Administrator, and nobody could manage users.' }
    });
    const { fixture, root } = await render({ updateUser: vi.fn(() => throwError(() => refusal)) });
    root.querySelector<HTMLButtonElement>('[data-user="admin"] .actions button')!.click();
    await fixture.whenStable();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain('no enabled Administrator');
  });
});
