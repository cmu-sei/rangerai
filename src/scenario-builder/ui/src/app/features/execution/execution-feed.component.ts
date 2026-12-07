import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { FeedItem } from '../../core/models/execution.model';
import { feedSource, feedText, feedTime, feedTitle } from './execution-view';

/** What is happening: everything the apps and people report in the execution's record, newest first, on its clock. */
@Component({
  selector: 'app-execution-feed',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="feed" aria-labelledby="feed-title">
      <h2 id="feed-title">What is happening</h2>
      <p class="sub">Everything the apps and people report, newest first.</p>
      @if (entries().length) {
        <ol aria-label="Reports">
          @for (e of entries(); track e.sequence) {
            <li [attr.data-kind]="e.kind">
              <time>{{ e.time }}</time>
              <div><strong>{{ e.title }}</strong>{{ e.text }}<span class="src">{{ e.source }}</span></div>
            </li>
          }
        </ol>
      } @else {
        <p class="empty">Nothing reported yet. Starting the execution is the first entry.</p>
      }
    </section>`,
  styles: [`
    .feed { border: 1px solid var(--sb-line); border-radius: var(--sb-radius); background: var(--sb-surface); }
    h2 { padding: 12px 16px 4px; font-size: 14px; }
    .sub { margin: 0; padding: 0 16px 10px; font-size: var(--sb-small); color: var(--sb-muted); border-bottom: 1px solid var(--sb-line); }
    ol { margin: 0; padding: 0; list-style: none; max-height: 70vh; overflow: auto; }
    li { display: grid; grid-template-columns: 62px 1fr; gap: 10px; padding: 9px 16px; border-bottom: 1px solid var(--sb-line); font-size: var(--sb-small); color: var(--sb-body); }
    li:last-child { border-bottom: 0; }
    time { font-family: var(--sb-mono); color: var(--sb-muted); }
    strong { font-weight: 500; color: var(--sb-ink); }
    .src { display: block; margin-top: 2px; color: var(--sb-muted); }
    .empty { margin: 0; padding: 14px 16px; font-size: var(--sb-small); color: var(--sb-muted); }
  `]
})
export class ExecutionFeedComponent {
  readonly feed = input<FeedItem[]>([]);

  protected readonly entries = computed(() => {
    const feed = this.feed();
    return feed.map(f => {
      const text = feedText(f);
      return { sequence: f.sequence, kind: f.kind, time: feedTime(f, feed), title: feedTitle(f), text: text ? ` ${text.endsWith('.') ? text : text + '.'}` : '.', source: feedSource(f) };
    });
  });
}
