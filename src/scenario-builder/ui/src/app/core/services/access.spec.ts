import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { Router, provideRouter } from '@angular/router';
import { Me } from '../models/builder.model';
import { can, canDeploy, canEdit, canOwn } from './access';
import { administerGuard } from './administer.guard';
import { MeService } from './me.service';

const admin: Me = { user: 'ada', admin: true, roles: ['Administrator'], permissions: ['Administer', 'CreateScenarios', 'SeeAllScenarios', 'DeployAny'] };
const operator: Me = { user: 'ro', admin: false, roles: ['Range Operator'], permissions: ['SeeAllScenarios', 'DeployAny'] };
const nobody: Me = { user: 'pat', admin: false, roles: [], permissions: [] };

describe('access', () => {
  it('reads app-wide permissions, and an older API by its admin flag', () => {
    expect(can(admin, 'Administer')).toBe(true);
    expect(can(operator, 'Administer')).toBe(false);
    expect(can({ user: 'dev', admin: true }, 'Administer')).toBe(true);
    expect(can({ user: 'dev', admin: true }, 'CreateScenarios')).toBe(false);
    expect(can(null, 'Administer')).toBe(false);
  });

  it('follows the scenario table: owners own, owners and editors edit, owners, deployers and Range Operators deploy', () => {
    expect([canOwn(nobody, 'Owner'), canOwn(nobody, 'Editor'), canOwn(admin, null)]).toEqual([true, false, true]);
    expect([canEdit(nobody, 'Editor'), canEdit(nobody, 'Deployer'), canEdit(operator, null)]).toEqual([true, false, false]);
    expect([canDeploy(nobody, 'Deployer'), canDeploy(nobody, 'Editor'), canDeploy(operator, null)]).toEqual([true, false, true]);
  });
});

describe('administerGuard', () => {
  function guard(me: Me) {
    TestBed.configureTestingModule({ providers: [provideRouter([]), { provide: MeService, useValue: { me: signal(me) } }] });
    return TestBed.runInInjectionContext(() => administerGuard({} as never, { url: '/admin' } as never));
  }

  it('lets an Administrator into Admin', () => expect(guard(admin)).toBe(true));

  it('sends anyone else back to the list', () => {
    const result = guard(operator);
    expect(TestBed.inject(Router).serializeUrl(result as never)).toBe('/');
  });
});
