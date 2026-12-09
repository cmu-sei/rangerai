import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { MeService } from '../core/me.service';
import { TopBarComponent } from './top-bar.component';

describe('TopBarComponent', () => {
  const providers = [provideRouter([]), provideHttpClient(), provideHttpClientTesting(), { provide: MeService, useValue: { me: signal({ user: 'lee', signedIn: true }) } }];

  // First here: the quill is on the first top bar of a page load only.
  it('writes under the name once for a page load, until the ink has faded', async () => {
    TestBed.configureTestingModule({ providers });
    const first = TestBed.createComponent(TopBarComponent);
    await first.whenStable();
    const root = first.nativeElement as HTMLElement;
    expect(root.querySelector('.brand')!.textContent!.trim()).toBe('Chronicle');
    const writing = root.querySelector('.writing')!;
    expect(writing.getAttribute('aria-hidden')).toBe('true');

    // The quill's own end bubbles up and is not the end
    writing.querySelector('.quill')!.dispatchEvent(new Event('animationend', { bubbles: true }));
    await first.whenStable();
    expect(root.querySelector('.writing')).not.toBeNull();

    writing.dispatchEvent(new Event('animationend'));
    await first.whenStable();
    expect(root.querySelector('.writing')).toBeNull();

    const second = TestBed.createComponent(TopBarComponent);
    await second.whenStable();
    expect((second.nativeElement as HTMLElement).querySelector('.writing')).toBeNull();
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
