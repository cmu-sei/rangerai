import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Me } from '../../core/models/builder.model';
import { MeService } from '../../core/services/me.service';
import { LoginComponent, reload } from './login.component';

async function render(me: Me | null, returnUrl?: string) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: MeService, useValue: { me: signal(me) } }]
  });
  const fixture = TestBed.createComponent(LoginComponent);
  if (returnUrl) fixture.componentRef.setInput('returnUrl', returnUrl);
  await fixture.whenStable();
  return { fixture, root: fixture.nativeElement as HTMLElement, backend: TestBed.inject(HttpTestingController) };
}

function type(root: HTMLElement, name: string, value: string) {
  const input = root.querySelector<HTMLInputElement>(`input[name="${name}"]`)!;
  input.value = value;
  input.dispatchEvent(new Event('input'));
}

describe('LoginComponent', () => {
  afterEach(() => vi.restoreAllMocks());

  it('signs in and goes back to the page asked for', async () => {
    const to = vi.spyOn(reload, 'to').mockImplementation(() => {});
    const { fixture, root, backend } = await render({ user: '', admin: false, signedIn: false, mode: 'Local' }, '/scenarios/3');
    type(root, 'username', ' admin ');
    type(root, 'password', 'secret');
    await fixture.whenStable();
    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    const request = backend.expectOne('/api/auth/login');
    expect(request.request.body).toEqual({ username: 'admin', password: 'secret' });
    request.flush(null, { status: 204, statusText: 'No Content' });
    await fixture.whenStable();
    expect(to).toHaveBeenCalledWith('/scenarios/3');
  });

  it('says so when the username and password are refused, and stays on the form', async () => {
    const to = vi.spyOn(reload, 'to').mockImplementation(() => {});
    const { fixture, root, backend } = await render({ user: '', admin: false, signedIn: false, mode: 'Local' }, 'https://evil.example/');
    type(root, 'username', 'admin');
    type(root, 'password', 'wrong');
    await fixture.whenStable();
    root.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();
    backend.expectOne('/api/auth/login').flush({ code: 'SIGN_IN_FAILED' }, { status: 401, statusText: 'Unauthorized' });
    await fixture.whenStable();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain("didn't sign you in");
    expect(to).not.toHaveBeenCalled();
  });

  it('sends a Keycloak deployment to Keycloak instead', async () => {
    const to = vi.spyOn(reload, 'to').mockImplementation(() => {});
    await render({ user: '', admin: false, signedIn: false, mode: 'Keycloak' }, '/scenarios/3');
    expect(to).toHaveBeenCalledWith('/api/auth/login?returnUrl=%2Fscenarios%2F3');
  });
});
