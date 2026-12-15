import { TestBed } from '@angular/core/testing';
import { ModelUse } from '../../core/models/builder.model';
import { ModelUseComponent, endingLabel } from './model-use.component';

async function render(use: ModelUse) {
  const fixture = TestBed.createComponent(ModelUseComponent);
  fixture.componentRef.setInput('use', use);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

const text = (root: HTMLElement, id: string) => root.querySelector(`[data-testid="${id}"]`)?.textContent?.replace(/\s+/g, ' ').trim();

const use: ModelUse = {
  calls: 14,
  retries: 2,
  byModel: [
    { model: 'us.anthropic.claude-sonnet-5-5', calls: 12, input: 48200, output: 3100, cacheRead: 40000, cacheWrite: 2000, missing: 0 },
    { model: 'gemma4:26b', calls: 2, input: 900, output: 60, cacheRead: 0, cacheWrite: 0, missing: 1 }
  ],
  stopReasons: [{ reason: 'tool_calls', calls: 8 }, { reason: 'stop', calls: 4 }, { reason: 'length', calls: 1 }, { reason: 'timeout', calls: 1 }]
};

describe('ModelUseComponent', () => {
  it('shows the calls, the tokens by model and how the calls ended', async () => {
    const root = await render(use);

    expect(text(root, 'model-use-calls')).toBe('14 calls, 2 made again after the model was busy');
    const rows = Array.from(root.querySelectorAll('tbody tr')).map(r => Array.from(r.children).map(c => c.textContent?.trim()));
    expect(rows).toEqual([
      ['us.anthropic.claude-sonnet-5-5', '12', '48,200', '40,000', '2,000', '3,100'],
      ['gemma4:26b', '2', '900', '0', '0', '60']
    ]);
    expect(Array.from(root.querySelectorAll('thead th')).map(h => h.textContent?.trim()))
      .toEqual(['Model', 'Calls', 'Input tokens', 'From cache', 'To cache', 'Output tokens']);
    expect(text(root, 'model-use-endings')).toBe('How calls ended: called a tool 8, finished 4, reached the output limit 1, stopped answering 1.');
  });

  it('says so when some calls came with no counts', async () => {
    const root = await render(use);

    expect(text(root, 'model-use-missing')).toBe('1 of 14 calls came with no token counts, so the totals are short by that call.');
  });

  it('says nothing about missing counts when every call has them, nor about retries when there were none', async () => {
    const root = await render({ ...use, retries: 0, calls: 1, byModel: [{ ...use.byModel[0], calls: 1 }], stopReasons: [{ reason: 'stop', calls: 1 }] });

    expect(root.querySelector('[data-testid="model-use-missing"]')).toBeNull();
    expect(text(root, 'model-use-calls')).toBe('1 call');
  });

  it('says there are none yet', async () => {
    const root = await render({ calls: 0, retries: 0, byModel: [], stopReasons: [] });

    expect(text(root, 'model-use-none')).toBe('No model calls recorded yet.');
    expect(root.querySelector('table')).toBeNull();
  });

  it('puts each ending in plain words, and shows one it does not know as it is', () => {
    expect(['stop', 'tool_calls', 'length', 'content_filter', 'error', 'timeout', 'cancelled', 'none', 'end_turn'].map(endingLabel)).toEqual([
      'finished', 'called a tool', 'reached the output limit', 'filtered', 'failed', 'stopped answering', 'cancelled', 'ended without a reason', 'end_turn'
    ]);
  });
});
