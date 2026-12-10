import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { MeService } from '../core/me.service';
import { TopBarComponent } from './top-bar.component';

describe('TopBarComponent', () => {
  const providers = [provideRouter([]), provideHttpClient(), provideHttpClientTesting(), { provide: MeService, useValue: { me: signal({ user: 'lee', signedIn: true }) } }];

  // First here: the name is written out on the first top bar of a page load only.
  it('writes the name out once for a page load, until its last letter is done', async () => {
    TestBed.configureTestingModule({ providers });
    const first = TestBed.createComponent(TopBarComponent);
    await first.whenStable();
    const root = first.nativeElement as HTMLElement;
    const written = root.querySelector('.brand .written')!;
    expect(written.getAttribute('aria-hidden')).toBe('true');
    expect(Array.from(written.querySelectorAll('tspan')).map(t => t.textContent).join('')).toBe('Chronicle');
    expect(root.querySelector('.product')!.classList).toContain('writing');

    // An earlier letter's end bubbles up and is not the end
    written.querySelector('tspan')!.dispatchEvent(new Event('animationend', { bubbles: true }));
    await first.whenStable();
    expect(root.querySelector('.written')).not.toBeNull();

    written.querySelector('tspan:last-of-type')!.dispatchEvent(new Event('animationend', { bubbles: true }));
    await first.whenStable();
    expect(root.querySelector('.written')).toBeNull();
    expect(root.querySelector('.product')!.classList).not.toContain('writing');
    expect(root.querySelector('.brand')!.textContent!.trim()).toBe('Chronicle');

    const second = TestBed.createComponent(TopBarComponent);
    await second.whenStable();
    expect((second.nativeElement as HTMLElement).querySelector('.written')).toBeNull();
  });

  it('ends with the person, whose menu holds light or dark and Sign out', async () => {
    TestBed.configureTestingModule({ providers });
    const fixture = TestBed.createComponent(TopBarComponent);
    await fixture.whenStable();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('header > :last-child')!.tagName.toLowerCase()).toBe('app-profile-menu');
    expect(root.querySelector('.name')!.textContent).toBe('lee');
    expect(root.querySelector('header > button.theme')).toBeNull();
  });
});
