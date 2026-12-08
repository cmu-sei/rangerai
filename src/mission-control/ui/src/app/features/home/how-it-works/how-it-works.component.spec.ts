import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { HelpService } from '../../../shared/help/help.service';
import { HowItWorksComponent } from './how-it-works.component';

/** Element.animate as a spy (jsdom has none), and the reduced-motion setting asked for. */
function motion(reduced: boolean) {
  const animate = vi.fn((_frames: Keyframe[], _options: KeyframeAnimationOptions) => ({ cancel: vi.fn() }) as unknown as Animation);
  (Element.prototype as unknown as { animate: unknown }).animate = animate;
  vi.stubGlobal('matchMedia', (query: string) => ({ matches: reduced && query.includes('reduce'), media: query, addEventListener() {}, removeEventListener() {} }));
  return animate;
}

async function render() {
  localStorage.clear();
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(HowItWorksComponent);
  await fixture.whenStable();
  return { fixture, root: fixture.nativeElement as HTMLElement };
}

describe('HowItWorksComponent', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    delete (Element.prototype as unknown as { animate?: unknown }).animate;
  });

  it('shows the four steps, each with its drawing, and plays the drawings in one loop', async () => {
    const animate = motion(false);
    const { root } = await render();

    const steps = Array.from(root.querySelectorAll('.steps li'));
    expect(steps.map(s => s.querySelector('.name')?.textContent?.trim())).toEqual(['Build', 'Get ready', 'Execute', 'Review']);
    expect(steps.map(s => s.querySelector('.n')?.textContent?.trim())).toEqual(['01', '02', '03', '04']);
    expect(steps.every(s => s.querySelector('svg.art[aria-hidden="true"]'))).toBe(true);
    expect(animate).toHaveBeenCalledTimes(root.querySelectorAll('.art [data-a]').length);
    expect(animate.mock.calls[0][1]).toEqual({ duration: 12000, iterations: Infinity });
  });

  it('keeps still, at the finished drawing, when reduced motion is asked for', async () => {
    const animate = motion(true);
    await render();

    expect(animate).not.toHaveBeenCalled();
  });

  it('hides, and remembers it, until the Guide brings it back', async () => {
    motion(true);
    const { root } = await render();

    Array.from(root.querySelectorAll('button')).find(b => b.textContent?.trim() === 'Hide')!.click();

    expect(TestBed.inject(HelpService).welcomeDismissed()).toBe(true);
    expect(localStorage.getItem('sb.help.welcomeDismissed')).toBe('1');
  });
});
