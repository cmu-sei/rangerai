import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AppSwitcherComponent } from './app-switcher.component';
import { ProfileMenuComponent } from './profile-menu.component';

/** Whether the name has been written: once per page load, not again on each page's own top bar. */
let written = false;

/** The other Ranger apps and the product, top left, and the person's menu (light or dark, Sign out) on the right, as Mission Control's bar has. */
@Component({
  selector: 'app-top-bar',
  standalone: true,
  imports: [RouterLink, AppSwitcherComponent, ProfileMenuComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header class="bar">
      <app-switcher self="chronicle" />
      <a class="brand" routerLink="/">
        <span class="mark" aria-hidden="true"></span>
        <span class="product" [class.writing]="writing()">Chronicle
          @if (writing()) {
            <svg class="written" aria-hidden="true" (animationend)="dried($event)">
              <text y="50%">
                @for (letter of name; track $index) {
                  <tspan [style.animation-delay.ms]="300 + $index * 110">{{ letter }}</tspan>
                }
              </text>
            </svg>
          }
        </span>
      </a>
      <app-profile-menu />
    </header>`,
  styles: [`
    :host { display: block; flex: none; }
    .bar {
      display: flex; align-items: center; gap: 8px; height: 48px; padding: 0 16px;
      background: var(--ch-surface); border-bottom: 1px solid var(--ch-line);
    }
    .brand { display: flex; align-items: center; gap: 8px; font-weight: 600; color: var(--ch-ink); text-decoration: none; }
    .mark { width: 14px; height: 14px; border-radius: 4px; background: var(--ch-coral); }
    app-profile-menu { margin-left: auto; }
    /* On the first load only: the name is written out, a letter at a time. Each letter's outline is traced in the
       coral ink, then it fills in. It is SVG text laid over the name (which holds the place, unseen, meanwhile), so
       nothing in the bar moves; when the last letter is done the name itself shows again. */
    .product { position: relative; }
    .product.writing { color: transparent; }
    .written { position: absolute; inset: 0; width: 100%; height: 100%; overflow: visible; pointer-events: none; }
    /* Nudged up to sit exactly on the name beneath it (Inter's middle is a little above its box's), so nothing shifts at the end. */
    .written text { dominant-baseline: central; transform: translateY(-0.75px); }
    .written tspan {
      fill: var(--ch-ink); stroke: var(--ch-coral); stroke-width: 0.6; stroke-opacity: 0; stroke-linejoin: round;
      stroke-dasharray: 90;
      animation: write 0.85s cubic-bezier(0.45, 0.05, 0.55, 0.95) both;
    }
    @keyframes write {
      0% { stroke-dashoffset: 90; stroke-opacity: 1; fill-opacity: 0; }
      62% { stroke-dashoffset: 0; stroke-opacity: 1; fill-opacity: 0; }
      100% { stroke-dashoffset: 0; stroke-opacity: 0; fill-opacity: 1; }
    }
    @media (prefers-reduced-motion: reduce) {
      .product.writing { color: inherit; }
      .written { display: none; }
    }
  `]
})
export class TopBarComponent {
  /** The name's letters, for the writing. */
  protected readonly name = [...'Chronicle'];
  /** The name being written out, on the first top bar of a page load until its last letter is done. */
  protected readonly writing = signal(!written);

  constructor() {
    written = true;
  }

  /** The last letter is done (the earlier letters' ends bubble up too). */
  protected dried(event: AnimationEvent): void {
    if ((event.target as Element).matches('tspan:last-of-type')) this.writing.set(false);
  }
}
