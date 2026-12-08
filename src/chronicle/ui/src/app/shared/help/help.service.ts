import { Injectable, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router } from '@angular/router';
import { filter, map } from 'rxjs';
import { PageId } from './help-content';

export type GuideSection = 'page' | 'how' | 'glossary';

/** The page a URL shows, for the Guide's "On This Page". */
export function pageOf(url: string): PageId {
  const path = url.split(/[?#]/)[0];
  if (/^\/events\/[^/]+\/subscribers(\/|$)/.test(path)) return 'subscribers';
  if (/^\/events\/[^/]+/.test(path)) return 'event';
  const first = path.split('/')[1];
  return first === 'login' || first === 'password' || first === 'users' ? first : 'events';
}

/** The Guide's state: whether it is open, on which section, what is searched for, and the page the person is on. */
@Injectable({ providedIn: 'root' })
export class HelpService {
  private readonly router = inject(Router);

  readonly open = signal(false);
  readonly section = signal<GuideSection>('page');
  readonly query = signal('');
  /** A concept or term the Guide scrolls to and marks when it opens. */
  readonly focus = signal<string | null>(null);

  readonly page = toSignal(
    this.router.events.pipe(filter(e => e instanceof NavigationEnd), map(e => pageOf(e.urlAfterRedirects))),
    { initialValue: pageOf(this.router.url) }
  );

  private returnFocus: HTMLElement | null = null;

  /** Opens the Guide on a section, at a concept or term if given. Closing it gives the focus back to what had it. */
  show(section: GuideSection = 'page', focus: string | null = null): void {
    if (!this.open()) {
      this.returnFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    }
    this.section.set(section);
    this.query.set('');
    this.focus.set(focus);
    this.open.set(true);
  }

  close(): void {
    if (!this.open()) return;
    this.open.set(false);
    this.returnFocus?.focus();
    this.returnFocus = null;
  }

  toggle(): void {
    if (this.open()) this.close();
    else this.show();
  }
}
