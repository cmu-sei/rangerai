import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { ModelUse } from '../../../core/models/builder.model';
import { AdminApiService } from '../../../core/services/admin-api.service';
import { MeService } from '../../../core/services/me.service';
import { ModelUsePageComponent } from './model-use-page.component';

const use: ModelUse = {
  calls: 40,
  retries: 3,
  byModel: [{ model: 'us.anthropic.claude-sonnet-5-5', calls: 40, input: 210000, output: 9000, cacheRead: 180000, cacheWrite: 6000, missing: 0 }],
  stopReasons: [{ reason: 'tool_calls', calls: 30 }, { reason: 'stop', calls: 9 }, { reason: 'error', calls: 1 }]
};

async function render(modelUse = of(use)) {
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: AdminApiService, useValue: { modelUse: vi.fn(() => modelUse) } },
      { provide: MeService, useValue: { me: signal({ user: 'admin', admin: true, mode: 'Local', roles: ['Administrator'], permissions: ['Administer'] }) } }
    ]
  });
  const fixture = TestBed.createComponent(ModelUsePageComponent);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

describe('ModelUsePageComponent', () => {
  it('shows the totals across scenarios', async () => {
    const root = await render();

    expect(root.querySelector('h1')?.textContent).toBe('Model Use');
    expect(root.querySelector('[data-testid="model-use-calls"]')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('40 calls, 3 made again after the model was busy');
    expect(Array.from(root.querySelectorAll('tbody tr')).map(r => Array.from(r.children).map(c => c.textContent?.trim())))
      .toEqual([['us.anthropic.claude-sonnet-5-5', '40', '210,000', '180,000', '6,000', '9,000']]);
    expect(root.querySelector('[data-testid="model-use-endings"]')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('How calls ended: called a tool 30, finished 9, failed 1.');
  });

  it('says why when the totals can\'t be read', async () => {
    const root = await render(throwError(() => new Error('The API is down.')));

    expect(root.querySelector('[role="alert"]')?.textContent).toContain('The API is down.');
    expect(root.querySelector('app-model-use')).toBeNull();
  });
});
