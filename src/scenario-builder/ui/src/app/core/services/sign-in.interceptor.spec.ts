import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter, Router } from '@angular/router';
import { signal } from '@angular/core';
import { Me } from '../models/builder.model';
import { MeService } from './me.service';
import { SIGN_IN, returnPath, signInInterceptor, signInUrl, signedInGuard } from './sign-in.interceptor';

describe('signInInterceptor', () => {
  function setup() {
    const signIn = vi.fn();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([signInInterceptor])),
        provideHttpClientTesting(),
        { provide: SIGN_IN, useValue: signIn }
      ]
    });
    return {
      signIn,
      http: TestBed.inject(HttpClient),
      backend: TestBed.inject(HttpTestingController)
    };
  }

  it('sends the browser to sign in when the API says there is no session', () => {
    const { signIn, http, backend } = setup();
    http.get('/api/me').subscribe({ error: () => {} });
    backend.expectOne('/api/me').flush(null, { status: 401, statusText: 'Unauthorized' });
    expect(signIn).toHaveBeenCalledTimes(1);
  });

  it('leaves other errors to the page', () => {
    const { signIn, http, backend } = setup();
    http.get('/api/scenarios/9').subscribe({ error: () => {} });
    backend.expectOne('/api/scenarios/9').flush(null, { status: 403, statusText: 'Forbidden' });
    expect(signIn).not.toHaveBeenCalled();
  });

  it('comes back to the page it left', () => {
    expect(signInUrl('/scenarios/3?x=1')).toBe('/api/auth/login?returnUrl=%2Fscenarios%2F3%3Fx%3D1');
  });

  it('says which sign-in the API asked for, and leaves a refused sign-in to the form', () => {
    const { signIn, http, backend } = setup();
    http.get('/api/scenarios').subscribe({ error: () => {} });
    backend.expectOne('/api/scenarios').flush(null, { status: 401, statusText: 'Unauthorized', headers: { 'X-Auth-Mode': 'Local' } });
    expect(signIn).toHaveBeenCalledWith('Local');

    http.post('/api/auth/login', {}).subscribe({ error: () => {} });
    backend.expectOne('/api/auth/login').flush(null, { status: 401, statusText: 'Unauthorized' });
    expect(signIn).toHaveBeenCalledTimes(1);
  });

  it('only goes back to a page on this site, and never to the form itself', () => {
    expect(returnPath('/scenarios/3?x=1')).toBe('/scenarios/3?x=1');
    expect(returnPath('https://evil.example/')).toBe('/');
    expect(returnPath('//evil.example/')).toBe('/');
    expect(returnPath('/login?returnUrl=%2F')).toBe('/');
    expect(returnPath(undefined)).toBe('/');
  });
});

describe('signedInGuard', () => {
  function guard(me: Me | null) {
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: MeService, useValue: { me: signal(me) } }] });
    return TestBed.runInInjectionContext(() => signedInGuard({} as never, { url: '/scenarios/3' } as never));
  }

  it('sends a signed-out person to the sign-in form in Local mode, coming back after', () => {
    const result = guard({ user: '', admin: false, signedIn: false, mode: 'Local' });
    expect(TestBed.inject(Router).serializeUrl(result as never)).toBe('/login?returnUrl=%2Fscenarios%2F3');
  });

  it.each<[Me | null]>([[{ user: 'admin', admin: true, signedIn: true, mode: 'Local' }], [{ user: 'dev', admin: true, signedIn: false, mode: 'None' }], [null]])(
    'lets everyone else through (%o)',
    me => expect(guard(me)).toBe(true)
  );
});
