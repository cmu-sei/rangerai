import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AppSwitcherComponent } from './app-switcher.component';
import { ProfileMenuComponent } from './profile-menu.component';

/** Whether the quill has written: once per page load, not again on each page's own top bar. */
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
        <span class="product">Chronicle
          @if (writing()) {
            <span class="writing" aria-hidden="true" (animationend)="dried($event)">
              <svg class="inkline" viewBox="0 0 100 3" preserveAspectRatio="none">
                <path pathLength="100" d="M1 2C20 .8 35 2.8 52 1.6S82 .9 99 1.9" />
              </svg>
              <span class="pen">
                <svg class="quill" viewBox="0 0 12 14">
                  <g class="scrawl">
                    <path class="vane" d="M2.2 11.4C3 7.6 5.8 3 11.3.7 11.2 4.6 8.6 8.6 3.4 11.6Z" />
                    <path class="notch" d="M8.9 5.9 10.3 5.6M5.2 6.4 4.6 7.6" />
                    <path class="shaft" d="M1.9 12.1 9.6 3.1" />
                    <path class="nib" d="M1 13 2 11.9" />
                  </g>
                </svg>
              </span>
            </span>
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
    /* On the first load only: a quill writes a line under the name and lifts away, then the ink fades. It is drawn
       over the bar, so nothing in the bar moves. */
    .product { position: relative; }
    .writing { position: absolute; inset: 0; pointer-events: none; animation: dry 0.6s 2.1s ease forwards; }
    .inkline { position: absolute; left: 0; bottom: -5px; width: 100%; height: 3px; overflow: visible; }
    .inkline path {
      fill: none; stroke: var(--ch-coral); stroke-width: 1.5; stroke-linecap: round; vector-effect: non-scaling-stroke;
      stroke-dasharray: 100; stroke-dashoffset: 100;
      animation: draw 0.95s 0.55s cubic-bezier(0.45, 0.05, 0.55, 0.95) both;
    }
    /* The nib's place on the line; the quill hangs from it. */
    .pen { position: absolute; left: 0; bottom: -4px; width: 0; height: 0; animation: write 0.95s 0.55s cubic-bezier(0.45, 0.05, 0.55, 0.95) both; }
    .quill {
      position: absolute; left: -1px; top: -13px; width: 12px; height: 14px; overflow: visible; transform-origin: 1px 13px;
      animation: quill 1.75s 0.3s ease-in-out both;
    }
    .scrawl { animation: scrawl 0.08s 0.55s ease-in-out 12 alternate both; }
    .vane { fill: var(--ch-coral-wash); stroke: var(--ch-coral); stroke-width: 0.9; stroke-linejoin: round; }
    .shaft { fill: none; stroke: var(--ch-coral-ink); stroke-width: 0.8; stroke-linecap: round; }
    .notch { fill: none; stroke: var(--ch-surface); stroke-width: 0.8; stroke-linecap: round; }
    .nib { fill: none; stroke: var(--ch-slate); stroke-width: 1.3; stroke-linecap: round; }
    @keyframes draw { to { stroke-dashoffset: 0; } }
    @keyframes dry { to { opacity: 0; } }
    @keyframes write { from { left: 0; } to { left: 100%; } }
    @keyframes quill {
      0% { opacity: 0; transform: translate(-2px, -5px) rotate(-8deg); }
      14% { opacity: 1; transform: translate(0, 0) rotate(0); }
      68% { opacity: 1; transform: translate(0, 0) rotate(0); }
      100% { opacity: 0; transform: translate(5px, -12px) rotate(22deg); }
    }
    @keyframes scrawl { from { transform: translate(0, 0.6px); } to { transform: translate(0, -0.6px); } }
    @media (prefers-reduced-motion: reduce) { .writing { display: none; } }
  `]
})
export class TopBarComponent {
  /** The quill under the name, on the first top bar of a page load until its line has faded. */
  protected readonly writing = signal(!written);

  constructor() {
    written = true;
  }

  /** The ink has faded (not the line's, the pen's or the quill's own end, which bubble up). */
  protected dried(event: AnimationEvent): void {
    if (event.target === event.currentTarget) this.writing.set(false);
  }
}
