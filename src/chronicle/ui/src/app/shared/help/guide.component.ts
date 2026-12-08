import { ChangeDetectionStrategy, Component, ElementRef, afterRenderEffect, computed, inject, viewChild } from '@angular/core';
import { CONCEPTS, GLOSSARY, PAGES, Term } from './help-content';
import { GuideSection, HelpService } from './help.service';

function editable(target: EventTarget | null): boolean {
  return target instanceof HTMLElement && (target.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName));
}

/**
 * The Guide: help that slides in beside the work without blocking it. What this page is for, how Chronicle works,
 * and every term it uses, with one search across all three. `?` opens it from anywhere but a text field; Escape closes it.
 */
@Component({
  selector: 'app-guide',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './guide.component.html',
  styleUrls: ['./guide.component.scss'],
  host: { '(document:keydown)': 'key($event)' }
})
export class GuideComponent {
  protected readonly help = inject(HelpService);
  private readonly search = viewChild<ElementRef<HTMLInputElement>>('search');
  private readonly body = viewChild<ElementRef<HTMLElement>>('body');

  protected readonly sections: { id: GuideSection; label: string }[] = [
    { id: 'page', label: 'On This Page' },
    { id: 'how', label: 'How It Works' },
    { id: 'glossary', label: 'Glossary' }
  ];
  protected readonly concepts = CONCEPTS;
  protected readonly glossary = [...GLOSSARY].sort((a, b) => a.term.localeCompare(b.term));
  protected readonly letters = this.glossary.reduce<{ letter: string; terms: Term[] }[]>((groups, term) => {
    const letter = term.term[0].toUpperCase();
    const last = groups.at(-1);
    if (last?.letter === letter) last.terms.push(term);
    else groups.push({ letter, terms: [term] });
    return groups;
  }, []);

  protected readonly pageHelp = computed(() => PAGES[this.help.page()]);

  /** What the search finds in the glossary, the concepts and the pages; null with nothing typed. */
  protected readonly results = computed(() => {
    const words = this.help.query().trim().toLowerCase();
    if (!words) return null;
    const has = (...texts: string[]) => texts.some(t => t.toLowerCase().includes(words));
    const terms = this.glossary.filter(t => has(t.term, t.definition, t.where));
    const concepts = this.concepts.filter(c => has(c.title, ...c.body, ...(c.points ?? []).flatMap(pt => [pt.lead, pt.body])));
    const pages = Object.values(PAGES).filter(p => has(p.name, p.lead, ...p.steps, p.done ?? '', ...(p.notes ?? [])));
    return { terms, concepts, pages, count: terms.length + concepts.length + pages.length };
  });

  private wasOpen = false;

  constructor() {
    // Opening focuses the search; opening at a concept or term scrolls to it.
    afterRenderEffect(() => {
      const open = this.help.open();
      const focus = this.help.focus();
      this.help.section();
      if (open && !this.wasOpen) this.search()?.nativeElement.focus({ preventScroll: true });
      this.wasOpen = open;
      const body = this.body()?.nativeElement;
      if (open && focus) body?.querySelector(`[data-id="${focus}"]`)?.scrollIntoView?.({ block: 'start' });
      else if (open) body?.scrollTo?.({ top: 0 });
    });
  }

  protected pick(section: GuideSection): void {
    this.help.focus.set(null);
    this.help.section.set(section);
  }

  protected jump(letter: string): void {
    this.body()?.nativeElement.querySelector(`[data-id="letter-${letter}"]`)?.scrollIntoView?.({ block: 'start', behavior: 'smooth' });
  }

  protected searched(event: Event): void {
    this.help.query.set((event.target as HTMLInputElement).value);
  }

  protected key(event: KeyboardEvent): void {
    if (event.key === '?' && !event.ctrlKey && !event.metaKey && !event.altKey && !editable(event.target)) {
      event.preventDefault();
      this.help.toggle();
    } else if (event.key === 'Escape' && this.help.open()) {
      this.help.close();
    }
  }
}
