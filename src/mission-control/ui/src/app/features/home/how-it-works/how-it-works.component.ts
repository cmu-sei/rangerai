import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, afterNextRender, inject } from '@angular/core';
import { WELCOME_STEPS } from '../../../shared/help/help-content';
import { HelpService } from '../../../shared/help/help.service';

type Kind = 'draw' | 'pop' | 'move';

/** One 12-second loop for all four drawings; each piece waits for its moment, plays, holds, and resets at the end. */
const LOOP = 12000;
const FRAMES: Record<Kind, [Keyframe, Keyframe]> = {
  draw: [{ strokeDashoffset: 1 }, { strokeDashoffset: 0 }],
  pop: [{ opacity: 0, transform: 'scale(0.3)' }, { opacity: 1, transform: 'scale(1)' }],
  move: [{ transform: 'translateX(8px)' }, { transform: 'translateX(64px)' }]
};

/**
 * The home page's "How it works": the four steps from a plan to its lessons (Build, Get ready, Execute, Review), each
 * with a small line drawing that plays left to right, one step after another, then starts again. With reduced motion
 * asked for, nothing plays and the drawings show their finished state. Hide puts it away; the Guide brings it back.
 */
@Component({
  selector: 'app-how-it-works',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './how-it-works.component.html',
  styleUrls: ['./how-it-works.component.scss']
})
export class HowItWorksComponent {
  protected readonly help = inject(HelpService);
  protected readonly steps = WELCOME_STEPS;
  private readonly host = inject(ElementRef<HTMLElement>);
  private animations: Animation[] = [];

  constructor() {
    afterNextRender(() => this.play());
    inject(DestroyRef).onDestroy(() => this.animations.forEach(a => a.cancel()));
  }

  protected hide(): void {
    this.help.dismissWelcome();
  }

  private play(): void {
    if (typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches) {
      return;
    }
    const pieces = (this.host.nativeElement as HTMLElement).querySelectorAll<SVGElement>('.art [data-a]');
    pieces.forEach(el => {
      if (typeof el.animate !== 'function') {
        return;
      }
      const kind = el.dataset['a'] as Kind;
      const [from, to] = FRAMES[kind];
      const at = Number(el.dataset['at']);
      const d = Number(el.dataset['d'] ?? 0.05);
      const easing = kind === 'move' ? 'linear' : 'ease-out';
      this.animations.push(el.animate([
        { ...from, offset: 0 },
        { ...from, offset: at, easing },
        { ...to, offset: at + d },
        { ...to, offset: 0.95, easing: 'ease-in' },
        { ...from, offset: 1 }
      ], { duration: LOOP, iterations: Infinity }));
    });
  }
}
