import { Routes } from '@angular/router';
import { administerGuard } from './core/services/administer.guard';
import { signedInGuard } from './core/services/sign-in.interceptor';

export const routes: Routes = [
  {
    path: '',
    canActivate: [signedInGuard],
    loadComponent: () => import('./features/home/home.component').then(m => m.HomeComponent)
  },
  {
    path: 'scenarios/:id',
    canActivate: [signedInGuard],
    loadChildren: () => import('./features/workspace/workspace.routes').then(m => m.WORKSPACE_ROUTES)
  },
  {
    path: 'admin',
    canActivate: [signedInGuard, administerGuard],
    loadChildren: () => import('./features/admin/admin.routes').then(m => m.ADMIN_ROUTES)
  },
  // Local mode's sign-in form, and a Local user's own password.
  {
    path: 'login',
    loadComponent: () => import('./features/account/login.component').then(m => m.LoginComponent)
  },
  {
    path: 'password',
    canActivate: [signedInGuard],
    loadComponent: () => import('./features/account/password.component').then(m => m.PasswordComponent)
  },
  { path: '**', redirectTo: '' }
];
