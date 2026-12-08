import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { can } from './access';
import { MeService } from './me.service';

/** Admin is for Administrators: anyone else goes back to the scenario list. The API refuses them anyway. */
export const administerGuard: CanActivateFn = () =>
  can(inject(MeService).me(), 'Administer') ? true : inject(Router).createUrlTree(['/']);
