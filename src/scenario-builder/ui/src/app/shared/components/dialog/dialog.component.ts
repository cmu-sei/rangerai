import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, afterNextRender, inject, input, output } from '@angular/core';
import { CdkTrapFocus } from '@angular/cdk/a11y';

/**
 * A modal dialog over a dimmed page: Escape or a click outside closes it, the first field (or the primary button) takes
 * focus when it opens, Tab stays inside it, and focus goes back where it was when it closes. The content is projected;
 * give its heading the id named by labelledBy.
 */
@Component({
  selector: 'app-dialog',
  standalone: true,
  imports: [CdkTrapFocus],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '(document:keydown.escape)': 'closed.emit()' },
  template: `
    <div class="sb-scrim" (click)="outside($event)">
      <div class="sb-dialog" role="dialog" aria-modal="true" cdkTrapFocus [attr.aria-labelledby]="labelledBy()" [style.width]="width()">
        <ng-content />
      </div>
    </div>`
})
export class DialogComponent {
  readonly labelledBy = input.required<string>();
  /** Wider than the default 540px, for a form. */
  readonly width = input<string | null>(null);
  readonly closed = output<void>();

  private readonly host = inject(ElementRef<HTMLElement>);

  constructor() {
    const before = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    afterNextRender(() => {
      const root = this.host.nativeElement as HTMLElement;
      (root.querySelector<HTMLElement>('input, select, textarea') ?? root.querySelector<HTMLElement>('.primary') ?? root.querySelector<HTMLElement>('button'))?.focus();
    });
    inject(DestroyRef).onDestroy(() => before?.focus());
  }

  protected outside(event: MouseEvent): void {
    if (event.target === event.currentTarget) {
      this.closed.emit();
    }
  }
}
