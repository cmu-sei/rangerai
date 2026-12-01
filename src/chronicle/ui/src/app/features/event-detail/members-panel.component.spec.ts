import { TestBed } from '@angular/core/testing';
import { HttpErrorResponse } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { ChronicleApiService } from '../../core/chronicle-api.service';
import { Member } from '../../core/chronicle.model';
import { MembersPanelComponent } from './members-panel.component';

async function render(members: Member[], overrides: Partial<Record<string, unknown>> = {}) {
  const api = {
    members: vi.fn(() => of(members)),
    setMember: vi.fn(() => of({ username: 'lee', rung: 'excon' })),
    removeMember: vi.fn(() => of(undefined)),
    ...overrides
  };
  TestBed.configureTestingModule({ providers: [{ provide: ChronicleApiService, useValue: api }] });
  const fixture = TestBed.createComponent(MembersPanelComponent);
  fixture.componentRef.setInput('chronicleId', 'harbor-ttx');
  await fixture.whenStable();
  return { fixture, root: fixture.nativeElement as HTMLElement, api };
}

describe('MembersPanelComponent', () => {
  it('lists the members and adds one at a rung', async () => {
    const { fixture, root, api } = await render([{ username: 'dana', rung: 'designer' }]);
    expect(root.querySelector('[data-member="dana"] select')!.getAttribute('aria-label')).toBe('Rung for dana');

    const input = root.querySelector<HTMLInputElement>('input[name="username"]')!;
    input.value = 'lee';
    input.dispatchEvent(new Event('input'));
    const rung = root.querySelector<HTMLSelectElement>('select[name="rung"]')!;
    rung.value = 'excon';
    rung.dispatchEvent(new Event('change'));
    await fixture.whenStable();
    root.querySelector<HTMLButtonElement>('form button[type="submit"]')!.click();
    expect(api.setMember).toHaveBeenCalledWith('harbor-ttx', 'lee', 'excon');
  });

  it('says why when the last Designer can not go', async () => {
    const refusal = new HttpErrorResponse({
      status: 409,
      error: { code: 'LAST_DESIGNER', detail: "That's the record's last Designer. Make someone else a Designer first." }
    });
    const { fixture, root } = await render([{ username: 'dana', rung: 'designer' }], { removeMember: vi.fn(() => throwError(() => refusal)) });
    root.querySelector<HTMLButtonElement>('[data-member="dana"] .remove')!.click();
    await fixture.whenStable();
    expect(root.querySelector('[role="alert"]')!.textContent).toContain('last Designer');
  });
});
