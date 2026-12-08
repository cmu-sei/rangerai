import { ApplicationRef, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Me } from '../../../core/models/builder.model';
import { MeService } from '../../../core/services/me.service';
import { HelpService } from '../../help/help.service';
import { ProfileMenuComponent } from './profile-menu.component';

async function render(me: Me | null) {
  TestBed.configureTestingModule({ providers: [{ provide: MeService, useValue: { me: signal(me) } }] });
  const fixture = TestBed.createComponent(ProfileMenuComponent);
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

const settle = () => TestBed.inject(ApplicationRef).whenStable();

describe('ProfileMenuComponent', () => {
  afterEach(() => document.body.querySelectorAll('app-profile-menu, div[ng-version]').forEach(e => e.remove()));

  it('is a pill with the initial and name, and opens to light or dark mode and Sign out', async () => {
    const root = await render({ user: 'admin', admin: true, signedIn: true });
    const pill = root.querySelector<HTMLButtonElement>('button.pill')!;
    expect(pill.querySelector('.avatar')!.textContent?.trim()).toBe('a');
    expect(pill.querySelector('.name')!.textContent).toBe('admin');
    expect(root.querySelector('[role="menu"]')).toBeNull();

    pill.click();
    await settle();
    expect(pill.getAttribute('aria-expanded')).toBe('true');
    expect(root.querySelector('.who')!.textContent).toContain('admin');
    const items = [...root.querySelectorAll('[role="menuitem"]')].map(i => i.textContent?.trim());
    expect(items).toEqual(['Guide', expect.stringMatching(/^(Dark|Light) mode$/), 'Sign out']);
    const form = root.querySelector('form')!;
    expect(form.getAttribute('method')).toBe('post');
    expect(form.getAttribute('action')).toBe('/api/auth/logout');
  });

  it('opens the Guide from its first item, and closes the menu', async () => {
    const root = await render({ user: 'admin', admin: false, signedIn: true });
    const help = TestBed.inject(HelpService);
    root.querySelector<HTMLButtonElement>('button.pill')!.click();
    await settle();

    root.querySelector<HTMLButtonElement>('[role="menuitem"]')!.click();
    await settle();

    expect(help.open()).toBe(true);
    expect(root.querySelector('[role="menu"]')).toBeNull();
    help.close();
    // The item is gone with the menu, so closing the Guide gives the focus back to the pill.
    expect(document.activeElement).toBe(root.querySelector('button.pill'));
  });

  it('switches between light and dark from the menu', async () => {
    localStorage.setItem('sb-theme', 'light');
    const root = await render({ user: 'admin', admin: false, signedIn: true });
    root.querySelector<HTMLButtonElement>('button.pill')!.click();
    await settle();
    const theme = root.querySelector<HTMLButtonElement>('.item.theme')!;
    expect(theme.textContent?.trim()).toBe('Dark mode');
    theme.click();
    await settle();
    expect(document.documentElement.dataset['theme']).toBe('dark');
    expect(theme.textContent?.trim()).toBe('Light mode');
    localStorage.removeItem('sb-theme');
  });

  it('offers no Sign out without a Keycloak login', async () => {
    const root = await render({ user: 'dev', admin: true });
    root.querySelector<HTMLButtonElement>('button.pill')!.click();
    await settle();
    expect(root.querySelector('.who')).toBeNull();
    expect(root.querySelector('.off')!.textContent?.trim()).toBe('Sign-in is off');
    expect([...root.querySelectorAll('[role="menuitem"]')].map(i => i.textContent?.trim())).toEqual(['Guide', expect.stringMatching(/mode$/)]);
  });

  it('closes on Escape and on a click outside', async () => {
    const root = await render({ user: 'admin', admin: false, signedIn: true });
    const pill = root.querySelector<HTMLButtonElement>('button.pill')!;
    pill.click();
    await settle();
    root.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await settle();
    expect(root.querySelector('[role="menu"]')).toBeNull();

    pill.click();
    await settle();
    document.body.click();
    await settle();
    expect(root.querySelector('[role="menu"]')).toBeNull();
  });
  it('shows the roles, and in Local mode offers Change password before Sign out', async () => {
    const root = await render({ user: 'admin', admin: true, signedIn: true, mode: 'Local', roles: ['Administrator', 'Range Operator'], permissions: [] });
    root.querySelector<HTMLButtonElement>('button.pill')!.click();
    await settle();
    expect(root.querySelector('.who .roles')!.textContent).toBe('Administrator · Range Operator');
    const items = [...root.querySelectorAll('[role="menuitem"]')].map(i => i.textContent?.trim());
    expect(items).toEqual(['Guide', expect.stringMatching(/mode$/), 'Change password', 'Sign out']);
  });

  it('offers Sign out but no password with Keycloak', async () => {
    const root = await render({ user: 'lee', admin: false, signedIn: true, mode: 'Keycloak', roles: [], permissions: [] });
    root.querySelector<HTMLButtonElement>('button.pill')!.click();
    await settle();
    expect(root.querySelector('.who .roles')).toBeNull();
    expect([...root.querySelectorAll('[role="menuitem"]')].map(i => i.textContent?.trim())).toEqual(['Guide', expect.stringMatching(/mode$/), 'Sign out']);
  });

  it('says sign-in is off in None mode', async () => {
    const root = await render({ user: 'dev', admin: true, signedIn: false, mode: 'None', roles: [], permissions: [] });
    root.querySelector<HTMLButtonElement>('button.pill')!.click();
    await settle();
    expect(root.querySelector('.off')!.textContent?.trim()).toBe('Sign-in is off');
    expect(root.querySelector('form')).toBeNull();
  });
});
