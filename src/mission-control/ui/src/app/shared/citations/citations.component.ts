import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { Citation, PassageView } from '../../core/models/builder.model';
import { BuilderApiService, errorMessage } from '../../core/services/builder-api.service';

/** The quote's place in the passage, whatever the whitespace between its words; null when it isn't there. */
export function quoteIn(text: string, quote: string | undefined): { before: string; quote: string; after: string } | null {
  const words = (quote ?? '').split(/\s+/).filter(Boolean);
  if (!words.length) {
    return null;
  }
  const found = new RegExp(words.map(w => w.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('\\s+')).exec(text);
  return found ? { before: text.slice(0, found.index), quote: found[0], after: text.slice(found.index + found[0].length) } : null;
}

/** "page 2", or the heading a DOCX passage is under; nothing for a source with neither. */
export function placeOf(c: { page?: number; heading?: string }): string {
  return c.page ? `page ${c.page}` : c.heading ?? '';
}

/**
 * The passages an answer or a proposal cites, as chips: each names its source and its page (or heading). Opening one
 * shows the passage, read from the API then, with the quoted words marked. A source that has been removed keeps its
 * chip, which says so; its passage can't be opened, and only the quote is left.
 */
@Component({
  selector: 'app-citations',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (citations().length) {
      <div class="citations">
        <span class="lead">From</span>
        @for (c of citations(); track $index) {
          <button type="button" class="sb-pill" [class.warn]="c.removed" [attr.aria-expanded]="open() === $index" (click)="toggle($index)">
            {{ c.name }}@if (place(c); as where) {<span class="place">{{ where }}</span>}@if (c.removed) {<span class="place">removed</span>}
          </button>
        }
        @if (opened(); as c) {
          <div class="passage" role="region" [attr.aria-label]="'Passage from ' + c.name">
            <div class="where">{{ c.name }}@if (place(c); as where) {, {{ where }}}, passage {{ c.passage }} of {{ c.of }}</div>
            @if (c.removed) {
              <p class="note">This source was removed from the scenario, so the passage can’t be opened.@if (c.quote) { What the answer quoted: }</p>
              @if (c.quote) { <blockquote><mark>{{ c.quote }}</mark></blockquote> }
            } @else if (error(); as problem) {
              <p class="note">{{ problem }}</p>
            } @else if (passage(); as p) {
              @if (marked(); as m) {
                <blockquote>{{ m.before }}<mark>{{ m.quote }}</mark>{{ m.after }}</blockquote>
              } @else {
                <blockquote>{{ p.text }}</blockquote>
              }
            } @else {
              <p class="note">Opening the passage…</p>
            }
          </div>
        }
      </div>
    }`,
  styles: [`
    .citations { display: flex; flex-wrap: wrap; align-items: center; gap: 4px; margin-top: 4px; font-size: var(--sb-small); }
    .lead { color: var(--sb-faint); }
    .place { color: var(--sb-faint); }
    .passage { flex-basis: 100%; margin-top: 2px; padding: 8px 10px; border: 1px solid var(--sb-line); border-radius: var(--sb-radius); background: var(--sb-canvas); }
    .where { font-weight: 500; color: var(--sb-ink); }
    .note { margin: 4px 0 0; color: var(--sb-muted); }
    blockquote { margin: 6px 0 0; max-height: 260px; overflow: auto; white-space: pre-wrap; overflow-wrap: anywhere; color: var(--sb-body); }
    mark { background: var(--sb-attention-soft); color: var(--sb-ink); }
  `]
})
export class CitationsComponent {
  readonly citations = input<Citation[]>([]);
  readonly scenarioId = input.required<number>();

  private readonly api = inject(BuilderApiService);

  /** The chip that is open, by its place in the list; null for none. */
  protected readonly open = signal<number | null>(null);
  protected readonly passage = signal<PassageView | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly opened = computed(() => {
    const at = this.open();
    return at === null ? null : this.citations()[at] ?? null;
  });
  protected readonly marked = computed(() => quoteIn(this.passage()?.text ?? '', this.opened()?.quote));
  protected readonly place = placeOf;

  protected toggle(index: number): void {
    if (this.open() === index) {
      this.open.set(null);
      return;
    }
    this.open.set(index);
    this.passage.set(null);
    this.error.set(null);
    const c = this.citations()[index];
    if (c.removed) {
      return;
    }
    this.api.getPassage(this.scenarioId(), c.source, c.passage).subscribe({
      next: p => this.open() === index && this.passage.set(p),
      error: e => this.open() === index && this.error.set(errorMessage(e))
    });
  }
}
