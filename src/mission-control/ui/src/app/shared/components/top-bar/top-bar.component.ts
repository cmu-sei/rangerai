import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { can } from '../../../core/services/access';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { MeService } from '../../../core/services/me.service';
import { AppSwitcherComponent } from '../app-switcher/app-switcher.component';
import { ProfileMenuComponent } from '../profile-menu/profile-menu.component';

/** Whether the rocket has flown: once per page load, not again on each page's own top bar. */
let launched = false;

/**
 * The thin bar across the top: the other Ranger apps, the product, where you are and the page's own navigation on the left;
 * Admin (for admins) and the person's menu on the right; the Guide is the menu's first item.
 */
@Component({
  selector: 'app-top-bar',
  standalone: true,
  imports: [RouterLink, RouterLinkActive, AppSwitcherComponent, ProfileMenuComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <header class="bar">
      <app-switcher self="mission-control" />
      <a class="brand" routerLink="/">
        <span class="mark" aria-hidden="true"></span>
        Mission Control
        @if (launch()) {
          <span class="launch" aria-hidden="true" (animationend)="landed($event)">
            <span class="puff p1"></span><span class="puff p2"></span><span class="puff p3"></span>
            <svg class="rocket" viewBox="0 0 8 14">
              <path class="flame" d="M3 10.5 4 14 5 10.5Z" />
              <path class="fin" d="M2.2 6.5 0 11 2.2 10ZM5.8 6.5 8 11 5.8 10Z" />
              <path class="body" d="M4 0C5.9 1.8 5.9 5 5.8 10.5H2.2C2.1 5 2.1 1.8 4 0Z" />
              <circle class="window" cx="4" cy="5" r="1" />
            </svg>
          </span>
        }
      </a>
      @if (crumb()) {
        <span class="sep" aria-hidden="true">/</span>
        <span class="crumb">{{ crumb() }}</span>
      }
      <div class="page"><ng-content /></div>
      <div class="tools">
        @if (administer()) {
          <a class="admin" routerLink="/admin" routerLinkActive="active">Admin</a>
        }
        <app-profile-menu />
      </div>
    </header>`,
  styles: [`
    :host { display: block; flex: none; }
    .bar {
      display: flex; align-items: center; gap: 10px; height: 48px; padding: 0 16px;
      /* One line height for everything in the bar, so the product, the name, the page's links and the pills share a centre. */
      line-height: normal;
      background: var(--sb-surface); border-bottom: 1px solid var(--sb-line);
    }
    .brand { display: flex; align-items: center; gap: 8px; font-weight: 600; color: var(--sb-ink); text-decoration: none; }
    /* On the first load only: a small rocket after the name lifts off in a puff of smoke and is gone. Its place then
       closes, the margin cancelling the brand's gap, so the rest of the bar settles back without a jump. */
    .launch {
      position: relative; flex: none; width: 8px; height: 14px; margin-left: -2px; pointer-events: none;
      animation: stow 0.3s 1.9s ease-in-out forwards;
    }
    .rocket {
      position: absolute; inset: 0; width: 8px; height: 14px; overflow: visible;
      animation: lift 1.5s 0.4s cubic-bezier(0.55, 0, 0.9, 0.4) both;
    }
    .body { fill: var(--sb-person); }
    .fin { fill: var(--sb-agent); }
    .window { fill: var(--sb-surface); }
    .flame { fill: var(--sb-attention); transform-origin: 4px 10.5px; animation: flicker 0.12s 0.4s linear 12 alternate both; }
    .puff {
      position: absolute; bottom: -1px; width: 5px; height: 5px; border-radius: 50%;
      background: var(--sb-faint); opacity: 0;
      animation: puff 1s 0.5s ease-out both;
    }
    .p1 { left: -3px; --dx: -4px; }
    .p2 { left: 1.5px; --dx: 0px; animation-delay: 0.55s; }
    .p3 { left: 6px; --dx: 4px; animation-delay: 0.6s; }
    @keyframes lift {
      0% { transform: translate(0, 0); opacity: 1; }
      8% { transform: translate(-0.4px, 0); }
      14% { transform: translate(0.4px, 0); }
      20% { transform: translate(0, 0); }
      65% { opacity: 1; }
      100% { transform: translate(0, -34px); opacity: 0; }
    }
    @keyframes stow { to { width: 0; margin-left: -8px; } }
    @keyframes flicker { from { transform: scaleY(0.6); } to { transform: scaleY(1.15); } }
    @keyframes puff {
      0% { opacity: 0; transform: translate(0, 0) scale(0.3); }
      20% { opacity: 0.55; }
      100% { opacity: 0; transform: translate(var(--dx), -3px) scale(1.6); }
    }
    @media (prefers-reduced-motion: reduce) { .launch { display: none; } }
    .mark {
      width: 14px; height: 14px; border-radius: 4px;
      background: linear-gradient(135deg, var(--sb-person) 0 50%, var(--sb-agent) 50% 100%);
    }
    .sep { color: var(--sb-faint); }
    .brand, .sep { flex: none; }
    /* A long scenario name gives way before the page's navigation does. */
    .crumb { min-width: 0; color: var(--sb-muted); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 40vw; }
    /* Kept clear of Admin on the right, which would otherwise read as one more of the page's links. */
    .page { flex: none; display: flex; align-items: center; height: 100%; margin-right: 14px; }
    .page:empty { display: none; }
    /* Product / where you are / the page's links: the second separator, silent to screen readers as the first is. */
    /* No margin after it: the first link's own padding is the gap. */
    .page::before { content: '/' / ''; color: var(--sb-faint); }
    .tools { flex: none; display: flex; align-items: center; gap: 10px; margin-left: auto; }
    .admin {
      padding: 4px 8px; border-radius: var(--sb-pill); font: 500 var(--sb-small) var(--sb-font);
      color: var(--sb-muted); text-decoration: none;
      &:hover, &.active { color: var(--sb-ink); background: var(--sb-canvas); }
    }
  `]
})
export class TopBarComponent {
  readonly crumb = input<string | null>(null);
  /** The rocket after the name, on the first top bar of a page load until it has flown. */
  protected readonly launch = signal(!launched);

  constructor() {
    launched = true;
  }

  /** The rocket has flown and its place has closed (not a flame's, a puff's or the flight's own end, which bubble up). */
  protected landed(event: AnimationEvent): void {
    if (event.target === event.currentTarget) this.launch.set(false);
  }
  protected readonly me = inject(MeService).me;
  protected readonly administer = computed(() => can(this.me(), 'Administer'));
}
